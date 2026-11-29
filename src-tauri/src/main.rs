#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
mod grammar;
mod project_file;
mod spelling;

use project_file::Project;
use std::path::Path;

type CmdResult<T> = Result<T, String>;

/// The book named on the command line, to open at start-up: `strand --open <file>`.
struct StartupFile(Option<String>);

/// The file after `--open` in the command-line arguments, if there is one.
fn file_to_open(args: impl IntoIterator<Item = String>) -> Option<String> {
    let mut args = args.into_iter();
    while let Some(arg) = args.next() {
        if arg == "--open" {
            return args.next();
        }
    }
    None
}

#[tauri::command]
fn startup_file(file: tauri::State<'_, StartupFile>) -> Option<String> {
    file.0.clone()
}

#[tauri::command]
fn save_project(path: String, project: Project) -> CmdResult<()> {
    project_file::save(Path::new(&path), &project)
}
#[tauri::command]
fn load_project(path: String) -> CmdResult<Project> {
    project_file::load(Path::new(&path))
}
#[tauri::command]
fn export_markdown(path: String, prose: String) -> CmdResult<()> {
    std::fs::write(path, prose).map_err(|e| e.to_string())
}

#[tauri::command]
async fn spell_check(speller: tauri::State<'_, spelling::Speller>, language: String, texts: Vec<String>) -> CmdResult<spelling::Checked> {
    speller.check(language, texts).await
}
#[tauri::command]
async fn spell_suggest(speller: tauri::State<'_, spelling::Speller>, language: String, word: String) -> CmdResult<Vec<String>> {
    speller.suggest(language, word).await
}
#[tauri::command]
async fn grammar_check(grammar: tauri::State<'_, grammar::Grammar>, texts: Vec<String>) -> CmdResult<Vec<Vec<grammar::GrammarIssue>>> {
    grammar.check(texts).await
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_clipboard_manager::init())
        .manage(StartupFile(file_to_open(std::env::args().skip(1))))
        .manage(spelling::Speller::start())
        .manage(grammar::Grammar::start())
        .invoke_handler(tauri::generate_handler![startup_file, save_project, load_project, export_markdown, spell_check, spell_suggest, grammar_check])
        .run(tauri::generate_context!())
        .expect("error running Strand");
}

/// Unit tests: reading the command line.
#[cfg(test)]
mod tests {
    use super::file_to_open;

    fn args(list: &[&str]) -> Vec<String> {
        list.iter().map(|a| a.to_string()).collect()
    }

    #[test]
    fn the_file_after_open_is_the_one_to_open() {
        assert_eq!(file_to_open(args(&["--open", "C:/Books/My novel.strand"])), Some("C:/Books/My novel.strand".into()));
    }

    #[test]
    fn without_open_there_is_nothing_to_open() {
        assert_eq!(file_to_open(args(&[])), None);
        assert_eq!(file_to_open(args(&["novel.strand"])), None);
    }

    #[test]
    fn open_with_no_file_after_it_is_ignored() {
        assert_eq!(file_to_open(args(&["--open"])), None);
    }
}
