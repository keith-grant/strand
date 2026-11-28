//! Spell checking. On Windows this uses the system spell checker (the Windows Spell Checking API), driven from
//! one dedicated thread that owns the COM objects; Tauri commands talk to that thread over a channel.
//! Other platforms currently get a checker that finds nothing, so the app still builds and runs there.
//!
//! The platform's part is behind two small traits (`Engine` makes a `Checker` for a language), so everything else
//! here (choosing the language, the worker thread, skipping blank text) can be tested with a fake one.

use serde::Serialize;
use std::collections::HashMap;
use std::sync::mpsc::{channel, Receiver, Sender};

#[derive(Serialize, Debug, PartialEq)]
pub struct Issue {
    /// Offset and length in UTF-16 code units, which is also how JavaScript measures strings.
    pub start: u32,
    pub length: u32,
    /// "suggest": misspelt, ask for suggestions. "replace": a known slip with one fix (e.g. "teh").
    /// "delete": a repeated word.
    pub action: &'static str,
    pub replacement: Option<String>,
}

#[derive(Serialize, Debug, PartialEq)]
pub struct Checked {
    /// The language actually used, which differs from the one asked for if that isn't installed.
    pub language: String,
    pub issues: Vec<Vec<Issue>>,
}

/// The language used when the one asked for isn't installed.
const FALLBACK: &str = "en-US";

/// A spell checker for one language.
trait Checker {
    fn check(&self, text: &str) -> Result<Vec<Issue>, String>;
    fn suggest(&self, word: &str) -> Result<Vec<String>, String>;
}

/// The platform's spell checking: makes a checker for a language, or None if that language isn't installed.
trait Engine {
    type Checker: Checker;
    fn create(&mut self, language: &str) -> Result<Option<Self::Checker>, String>;
}

type Reply<T> = Sender<Result<T, String>>;

enum Request {
    Check { language: String, texts: Vec<String>, reply: Reply<Checked> },
    Suggest { language: String, word: String, reply: Reply<Vec<String>> },
}

pub struct Speller(Sender<Request>);

impl Speller {
    pub fn start() -> Speller {
        Speller::start_with(imp::engine)
    }

    /// Start the worker thread. The engine is made on that thread, which keeps it: COM objects belong to the
    /// thread that made them.
    fn start_with<E: Engine + 'static>(engine: impl FnOnce() -> E + Send + 'static) -> Speller {
        let (tx, rx) = channel();
        std::thread::Builder::new().name("spelling".into()).spawn(move || serve(engine(), rx)).expect("couldn't start the spelling thread");
        Speller(tx)
    }

    async fn ask<T: Send + 'static>(&self, request: impl FnOnce(Reply<T>) -> Request) -> Result<T, String> {
        let (reply, answer) = channel();
        self.0.send(request(reply)).map_err(|e| e.to_string())?;
        tauri::async_runtime::spawn_blocking(move || answer.recv().map_err(|e| e.to_string()))
            .await
            .map_err(|e| e.to_string())??
    }

    pub async fn check(&self, language: String, texts: Vec<String>) -> Result<Checked, String> {
        self.ask(|reply| Request::Check { language, texts, reply }).await
    }

    pub async fn suggest(&self, language: String, word: String) -> Result<Vec<String>, String> {
        self.ask(|reply| Request::Suggest { language, word, reply }).await
    }
}

/// Checkers by language, each made on first use. A language that isn't installed is remembered as such.
struct Checkers<E: Engine> {
    engine: E,
    by_language: HashMap<String, Option<E::Checker>>,
}

impl<E: Engine> Checkers<E> {
    /// The checker for `language`, or for US English if that one isn't installed, with the language it's for.
    fn get(&mut self, language: &str) -> Result<(String, &E::Checker), String> {
        let mut found = None;
        for tag in [language, FALLBACK] {
            if !self.by_language.contains_key(tag) {
                let checker = self.engine.create(tag)?;
                self.by_language.insert(tag.to_string(), checker);
            }
            if self.by_language[tag].is_some() {
                found = Some(tag.to_string());
                break;
            }
        }
        let Some(tag) = found else {
            return Err(format!("Windows has no spell checker installed for {language}. Add the language under Settings › Time & language › Language."));
        };
        let checker = self.by_language[&tag].as_ref().expect("found above");
        Ok((tag, checker))
    }
}

/// The worker thread: answer requests until the Speller is dropped.
fn serve<E: Engine>(engine: E, requests: Receiver<Request>) {
    let mut checkers = Checkers { engine, by_language: HashMap::new() };
    for request in requests {
        match request {
            Request::Check { language, texts, reply } => {
                let result = checkers.get(&language).and_then(|(language, checker)| {
                    let issues = texts
                        .iter()
                        .map(|text| if text.trim().is_empty() { Ok(Vec::new()) } else { checker.check(text) })
                        .collect::<Result<Vec<_>, _>>()?;
                    Ok(Checked { language, issues })
                });
                let _ = reply.send(result);
            }
            Request::Suggest { language, word, reply } => {
                let _ = reply.send(checkers.get(&language).and_then(|(_, checker)| checker.suggest(&word)));
            }
        }
    }
}

#[cfg(windows)]
mod imp {
    use super::{Checker, Engine, Issue};
    use windows::core::{PCWSTR, PWSTR};
    use windows::Win32::Globalization::*;
    use windows::Win32::System::Com::*;

    fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }

    /// Read a string Windows allocated for us, then free it.
    unsafe fn take(p: PWSTR) -> Option<String> {
        if p.is_null() {
            return None;
        }
        let s = unsafe { p.to_string() }.ok();
        unsafe { CoTaskMemFree(Some(p.0 as *const core::ffi::c_void)) };
        s
    }

    /// The Windows Spell Checking API, set up on the thread that calls this.
    pub fn engine() -> WindowsSpelling {
        // Failure here (already initialised) is harmless; creating the factory reports any real problem.
        let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        WindowsSpelling { factory: None }
    }

    pub struct WindowsSpelling {
        factory: Option<ISpellCheckerFactory>,
    }

    impl WindowsSpelling {
        fn try_create(&mut self, language: &str) -> windows::core::Result<Option<ISpellChecker>> {
            if self.factory.is_none() {
                self.factory = Some(unsafe { CoCreateInstance(&SpellCheckerFactory, None, CLSCTX_INPROC_SERVER) }?);
            }
            let factory = self.factory.as_ref().unwrap();
            let tag = wide(language);
            if !unsafe { factory.IsSupported(PCWSTR(tag.as_ptr())) }?.as_bool() {
                return Ok(None);
            }
            Ok(Some(unsafe { factory.CreateSpellChecker(PCWSTR(tag.as_ptr())) }?))
        }
    }

    impl Engine for WindowsSpelling {
        type Checker = ISpellChecker;
        fn create(&mut self, language: &str) -> Result<Option<ISpellChecker>, String> {
            self.try_create(language).map_err(|e| e.to_string())
        }
    }

    impl Checker for ISpellChecker {
        fn check(&self, text: &str) -> Result<Vec<Issue>, String> {
            check_text(self, text).map_err(|e| e.to_string())
        }
        fn suggest(&self, word: &str) -> Result<Vec<String>, String> {
            suggestions(self, word).map_err(|e| e.to_string())
        }
    }

    /// What Windows suggests doing about an error, in Strand's terms; None for anything Strand doesn't offer.
    pub(super) fn action_name(action: CORRECTIVE_ACTION) -> Option<&'static str> {
        match action {
            CORRECTIVE_ACTION_GET_SUGGESTIONS => Some("suggest"),
            CORRECTIVE_ACTION_REPLACE => Some("replace"),
            CORRECTIVE_ACTION_DELETE => Some("delete"),
            _ => None,
        }
    }

    fn check_text(checker: &ISpellChecker, text: &str) -> windows::core::Result<Vec<Issue>> {
        let mut issues = Vec::new();
        let text = wide(text);
        let errors = unsafe { checker.Check(PCWSTR(text.as_ptr())) }?;
        loop {
            let mut error = None;
            unsafe { errors.Next(&mut error) }.ok()?; // S_FALSE, with no error, marks the end
            let Some(error) = error else { break };
            let Some(action) = action_name(unsafe { error.CorrectiveAction() }?) else { continue };
            let replacement = if action == "replace" { unsafe { error.Replacement().ok().and_then(|p| take(p)) } } else { None };
            issues.push(Issue { start: unsafe { error.StartIndex() }?, length: unsafe { error.Length() }?, action, replacement });
        }
        Ok(issues)
    }

    fn suggestions(checker: &ISpellChecker, word: &str) -> windows::core::Result<Vec<String>> {
        let word = wide(word);
        let list = unsafe { checker.Suggest(PCWSTR(word.as_ptr())) }?;
        let mut out = Vec::new();
        while out.len() < 8 {
            let mut item = [PWSTR::null()];
            let mut fetched = 0u32;
            unsafe { list.Next(&mut item, Some(&mut fetched)) }.ok()?;
            if fetched == 0 {
                break;
            }
            if let Some(s) = unsafe { take(item[0]) } {
                out.push(s);
            }
        }
        Ok(out)
    }
}

#[cfg(not(windows))]
mod imp {
    use super::{Checker, Engine, Issue};

    /// No spell checker yet: every language is available, and nothing is ever misspelt.
    pub struct NoSpelling;

    pub fn engine() -> NoSpelling {
        NoSpelling
    }

    impl Engine for NoSpelling {
        type Checker = NoSpelling;
        fn create(&mut self, _language: &str) -> Result<Option<NoSpelling>, String> {
            Ok(Some(NoSpelling))
        }
    }

    impl Checker for NoSpelling {
        fn check(&self, _text: &str) -> Result<Vec<Issue>, String> {
            Ok(Vec::new())
        }
        fn suggest(&self, _word: &str) -> Result<Vec<String>, String> {
            Ok(Vec::new())
        }
    }
}

/// Unit tests: choosing the language, the worker thread and blank text, with a fake in place of the platform's
/// spell checker.
#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::{Arc, Mutex};

    type Log = Arc<Mutex<Vec<String>>>;

    /// A fake platform with the given languages installed. Records what it's asked to do; "broken" fails.
    struct Fake {
        installed: Vec<&'static str>,
        log: Log,
    }

    /// Finds each "teh" (fix: "the"), and fails on the text "FAIL".
    struct FakeChecker {
        language: String,
        log: Log,
    }

    impl Engine for Fake {
        type Checker = FakeChecker;
        fn create(&mut self, language: &str) -> Result<Option<FakeChecker>, String> {
            self.log.lock().unwrap().push(format!("create {language}"));
            if language == "broken" {
                return Err("no spell checker factory".into());
            }
            Ok(self.installed.contains(&language).then(|| FakeChecker { language: language.into(), log: self.log.clone() }))
        }
    }

    impl Checker for FakeChecker {
        fn check(&self, text: &str) -> Result<Vec<Issue>, String> {
            self.log.lock().unwrap().push(format!("check {text}"));
            if text == "FAIL" {
                return Err("checker failed".into());
            }
            Ok(text.match_indices("teh").map(|(i, _)| Issue { start: i as u32, length: 3, action: "replace", replacement: Some("the".into()) }).collect())
        }
        fn suggest(&self, word: &str) -> Result<Vec<String>, String> {
            Ok(vec![format!("{word} ({})", self.language)])
        }
    }

    fn speller(installed: Vec<&'static str>) -> (Speller, Log) {
        let log = Log::default();
        let shared = log.clone();
        (Speller::start_with(move || Fake { installed, log: shared }), log)
    }

    fn check(speller: &Speller, language: &str, texts: &[&str]) -> Result<Checked, String> {
        tauri::async_runtime::block_on(speller.check(language.into(), texts.iter().map(|t| t.to_string()).collect()))
    }

    fn suggest(speller: &Speller, language: &str, word: &str) -> Result<Vec<String>, String> {
        tauri::async_runtime::block_on(speller.suggest(language.into(), word.into()))
    }

    #[test]
    fn each_text_is_checked_and_blank_ones_are_skipped() {
        let (speller, log) = speller(vec!["en-GB"]);
        let checked = check(&speller, "en-GB", &["sat on teh mat", "", "   ", "fine"]).unwrap();
        let teh = Issue { start: 7, length: 3, action: "replace", replacement: Some("the".into()) };
        assert_eq!(checked, Checked { language: "en-GB".into(), issues: vec![vec![teh], vec![], vec![], vec![]] });
        assert_eq!(*log.lock().unwrap(), vec!["create en-GB", "check sat on teh mat", "check fine"]);
    }

    #[test]
    fn the_language_asked_for_is_used_when_installed() {
        let (speller, _) = speller(vec!["en-GB", "en-US"]);
        assert_eq!(check(&speller, "en-GB", &["text"]).unwrap().language, "en-GB");
        assert_eq!(suggest(&speller, "en-GB", "colour").unwrap(), vec!["colour (en-GB)"]);
    }

    #[test]
    fn us_english_is_used_when_the_language_isnt_installed() {
        let (speller, _) = speller(vec!["en-US"]);
        assert_eq!(check(&speller, "en-GB", &["text"]).unwrap().language, "en-US");
        assert_eq!(suggest(&speller, "en-GB", "colour").unwrap(), vec!["colour (en-US)"]);
    }

    #[test]
    fn without_either_language_the_writer_is_told_what_to_install() {
        let (speller, _) = speller(vec![]);
        let error = check(&speller, "en-GB", &["text"]).unwrap_err();
        assert!(error.contains("no spell checker installed for en-GB"), "{error}");
    }

    #[test]
    fn checkers_are_made_once_per_language() {
        // Including remembering that en-GB isn't installed, rather than asking again each time.
        let (speller, log) = speller(vec!["en-US"]);
        for _ in 0..3 {
            check(&speller, "en-GB", &["text"]).unwrap();
        }
        let made: Vec<String> = log.lock().unwrap().iter().filter(|l| l.starts_with("create")).cloned().collect();
        assert_eq!(made, vec!["create en-GB", "create en-US"]);
    }

    #[test]
    fn a_failure_is_reported_and_the_next_request_still_works() {
        let (speller, _) = speller(vec!["en-GB"]);
        assert_eq!(check(&speller, "en-GB", &["fine", "FAIL"]).unwrap_err(), "checker failed");
        assert_eq!(check(&speller, "en-GB", &["fine"]).unwrap().issues, vec![vec![]]);
    }

    #[test]
    fn a_platform_failure_is_reported() {
        let (speller, _) = speller(vec![]);
        assert_eq!(check(&speller, "broken", &["text"]).unwrap_err(), "no spell checker factory");
    }

    #[test]
    fn requests_fail_rather_than_wait_forever_if_the_worker_has_stopped() {
        let speller = Speller::start_with(|| -> Fake { panic!("spelling thread stopping, as this test intends") });
        assert!(check(&speller, "en-GB", &["text"]).is_err());
        assert!(suggest(&speller, "en-GB", "word").is_err());
    }

    #[cfg(windows)]
    #[test]
    fn windows_corrective_actions_are_translated() {
        use windows::Win32::Globalization::*;
        assert_eq!(imp::action_name(CORRECTIVE_ACTION_GET_SUGGESTIONS), Some("suggest"));
        assert_eq!(imp::action_name(CORRECTIVE_ACTION_REPLACE), Some("replace"));
        assert_eq!(imp::action_name(CORRECTIVE_ACTION_DELETE), Some("delete"));
        assert_eq!(imp::action_name(CORRECTIVE_ACTION_NONE), None);
    }
}

/// Integration tests: spell checking with Windows' own spell checker.
#[cfg(all(test, windows))]
mod with_windows {
    use super::*;

    fn marked(text: &str, issue: &Issue) -> String {
        let utf16: Vec<u16> = text.encode_utf16().collect();
        String::from_utf16_lossy(&utf16[issue.start as usize..(issue.start + issue.length) as usize])
    }

    #[test]
    fn finds_misspellings_with_utf16_offsets() {
        let speller = Speller::start();
        let texts = vec!["“Quoted” émigrés sat on teh mat.".to_string(), "All fine here.".to_string(), String::new()];
        let checked = tauri::async_runtime::block_on(speller.check("en-GB".into(), texts.clone())).unwrap();
        assert_eq!(checked.issues.len(), 3);
        let words: Vec<String> = checked.issues[0].iter().map(|i| marked(&texts[0], i)).collect();
        assert_eq!(words, vec!["teh"]);
        assert!(checked.issues[1].is_empty() && checked.issues[2].is_empty());
    }

    #[test]
    fn suggests_corrections() {
        let speller = Speller::start();
        let suggestions = tauri::async_runtime::block_on(speller.suggest("en-GB".into(), "recieve".into())).unwrap();
        assert!(suggestions.iter().any(|s| s == "receive"), "got {suggestions:?}");
    }
}
