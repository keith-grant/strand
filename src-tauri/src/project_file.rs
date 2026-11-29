//! The project file: a SQLite database holding the nodes, the book's spelling dictionary and its settings.
//!
//! The format version is kept in SQLite's `user_version`:
//! 0 = files from before it was recorded (project and nodes tables only);
//! 1 = adds the `dictionary` table (words the author added to the book's spelling dictionary);
//! 2 = adds the `settings` table (per-book settings, one JSON value per key).
//! Older files load with defaults for what they lack, and are upgraded on their next save.
//!
//! A book's structure (which scene sits inside which) is checked when it's loaded and before it's saved: a damaged
//! file isn't opened, and a damaged book isn't written over a good file.

use rusqlite::{params, Connection, ErrorCode, OpenFlags, OptionalExtension};
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::path::Path;

pub const FORMAT_VERSION: i64 = 2;

const NOT_A_PROJECT: &str = "That file isn’t a Strand project.";

#[derive(Serialize, Deserialize, Debug, Clone, PartialEq)]
pub struct Node {
    pub id: String,
    pub title: String,
    pub prose: String,
}

/// Per-book settings. Missing keys (older files, or settings added later) take their defaults.
#[derive(Serialize, Deserialize, Debug, Clone, PartialEq)]
#[serde(default, rename_all = "camelCase")]
pub struct Settings {
    /// Grammar checking on for this book.
    pub grammar: bool,
    /// Harper rules the author turned off for this book.
    pub grammar_off_rules: Vec<String>,
}

impl Default for Settings {
    fn default() -> Self {
        Settings { grammar: true, grammar_off_rules: Vec::new() }
    }
}

#[derive(Serialize, Deserialize, Debug, Clone, PartialEq)]
pub struct Project {
    pub root: String,
    pub nodes: Vec<Node>,
    #[serde(default)]
    pub words: Vec<String>,
    #[serde(default)]
    pub settings: Settings,
}

fn err(e: impl std::fmt::Display) -> String {
    e.to_string()
}

/// SQLite's errors, except that "not a database" says what that means here.
fn sqlite(e: rusqlite::Error) -> String {
    if e.sqlite_error_code() == Some(ErrorCode::NotADatabase) {
        NOT_A_PROJECT.into()
    } else {
        e.to_string()
    }
}

// ---- Structure ----

/// The scenes a node's prose refers to, in order: the id in each `{{node:id}}`. Anything else that merely looks
/// similar is just text, as in the editor.
fn references(prose: &str) -> Vec<&str> {
    let mut out = Vec::new();
    let mut rest = prose;
    while let Some(at) = rest.find("{{node:") {
        let after = &rest[at + "{{node:".len()..];
        let len = after.find(|c: char| !(c.is_ascii_alphanumeric() || c == '-')).unwrap_or(after.len());
        if len > 0 && after[len..].starts_with("}}") {
            out.push(&after[..len]);
            rest = &after[len + 2..];
        } else {
            rest = after;
        }
    }
    out
}

/// Checks the book is one tree: the manuscript is there, no two scenes share an id, every reference leads to a
/// scene, and every scene appears exactly once inside the manuscript (so none is inside itself). The same rules as
/// the editor's own check. On failure, says what's wrong, naming the scene.
pub fn validate(project: &Project) -> Result<(), String> {
    let mut by_id = HashMap::new();
    for node in &project.nodes {
        if let Some(other) = by_id.insert(node.id.as_str(), node) {
            return Err(format!("“{}” and “{}” have the same id", other.title, node.title));
        }
    }
    let Some(&root) = by_id.get(project.root.as_str()) else {
        return Err("the manuscript itself is missing".into());
    };
    let mut walk = Walk { by_id: &by_id, placed: HashSet::new(), path: Vec::new() };
    walk.visit(root)?;
    match project.nodes.iter().find(|n| !walk.placed.contains(n.id.as_str())) {
        Some(stray) => Err(format!("“{}” isn’t part of the manuscript", stray.title)),
        None => Ok(()),
    }
}

/// A walk down the tree from the manuscript.
struct Walk<'a> {
    by_id: &'a HashMap<&'a str, &'a Node>,
    /// Every node reached so far.
    placed: HashSet<&'a str>,
    /// The node being visited and those it's inside.
    path: Vec<&'a str>,
}

impl<'a> Walk<'a> {
    fn visit(&mut self, node: &'a Node) -> Result<(), String> {
        self.placed.insert(&node.id);
        self.path.push(&node.id);
        for id in references(&node.prose) {
            let Some(&child) = self.by_id.get(id) else {
                return Err(format!("“{}” refers to a scene that isn’t there", node.title));
            };
            if self.path.contains(&id) {
                return Err(format!("“{}” is inside itself", child.title));
            }
            if self.placed.contains(id) {
                return Err(format!("“{}” appears in more than one place", child.title));
            }
            self.visit(child)?;
        }
        self.path.pop();
        Ok(())
    }
}

// ---- Saving and loading ----

/// Write the whole project, replacing whatever the file held. Refuses a book whose structure is damaged, and a file
/// that isn't a Strand project; either way the file is left as it was.
pub fn save(path: &Path, project: &Project) -> Result<(), String> {
    validate(project).map_err(|problem| format!("the book’s structure is damaged ({problem})"))?;
    write(path, project)
}

/// Write the project in one transaction, so a failure part way through leaves the file as it was.
fn write(path: &Path, project: &Project) -> Result<(), String> {
    let mut db = Connection::open(path).map_err(sqlite)?;
    let tx = db.transaction().map_err(sqlite)?;
    tx.execute_batch(
        "CREATE TABLE IF NOT EXISTS project (singleton INTEGER PRIMARY KEY CHECK(singleton=1), root TEXT NOT NULL);
         CREATE TABLE IF NOT EXISTS nodes (id TEXT PRIMARY KEY, title TEXT NOT NULL, prose TEXT NOT NULL);
         CREATE TABLE IF NOT EXISTS dictionary (word TEXT PRIMARY KEY);
         CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
         DELETE FROM nodes; DELETE FROM dictionary; DELETE FROM settings;",
    )
    .map_err(sqlite)?;
    tx.execute("INSERT OR REPLACE INTO project VALUES (1, ?1)", [&project.root]).map_err(sqlite)?;
    for n in &project.nodes {
        tx.execute("INSERT INTO nodes VALUES (?1, ?2, ?3)", params![n.id, n.title, n.prose]).map_err(sqlite)?;
    }
    for w in &project.words {
        tx.execute("INSERT OR IGNORE INTO dictionary VALUES (?1)", [w]).map_err(sqlite)?;
    }
    if let serde_json::Value::Object(settings) = serde_json::to_value(&project.settings).map_err(err)? {
        for (key, value) in settings {
            tx.execute("INSERT INTO settings VALUES (?1, ?2)", params![key, value.to_string()]).map_err(sqlite)?;
        }
    }
    tx.pragma_update(None, "user_version", FORMAT_VERSION).map_err(sqlite)?;
    tx.commit().map_err(sqlite)
}

/// Read a project. Refuses files that aren't Strand projects, were saved by a newer Strand, or hold a damaged book.
pub fn load(path: &Path) -> Result<Project, String> {
    if !path.is_file() {
        return Err(format!("There’s no file at {}.", path.display()));
    }
    let db = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY).map_err(sqlite)?;
    let version: i64 = db.pragma_query_value(None, "user_version", |r| r.get(0)).map_err(sqlite)?;
    if version > FORMAT_VERSION {
        return Err("This project was saved by a newer version of Strand.".into());
    }
    let has_table = |name: &str| {
        db.query_row("SELECT count(*) > 0 FROM sqlite_master WHERE type='table' AND name=?1", [name], |r| r.get::<_, bool>(0)).map_err(sqlite)
    };
    if !has_table("project")? || !has_table("nodes")? {
        return Err(NOT_A_PROJECT.into());
    }
    let damaged = |problem: &str| format!("This project file is damaged: {problem}.");
    let root = db.query_row("SELECT root FROM project WHERE singleton=1", [], |r| r.get(0)).optional().map_err(sqlite)?;
    let root = root.ok_or_else(|| damaged("the manuscript itself is missing"))?;
    let mut stmt = db.prepare("SELECT id, title, prose FROM nodes").map_err(sqlite)?;
    let nodes = stmt
        .query_map([], |r| Ok(Node { id: r.get(0)?, title: r.get(1)?, prose: r.get(2)? }))
        .map_err(sqlite)?
        .collect::<Result<Vec<_>, _>>()
        .map_err(sqlite)?;
    let words = if has_table("dictionary")? {
        let mut stmt = db.prepare("SELECT word FROM dictionary ORDER BY word").map_err(sqlite)?;
        let words = stmt.query_map([], |r| r.get(0)).map_err(sqlite)?.collect::<Result<Vec<String>, _>>().map_err(sqlite)?;
        words
    } else {
        Vec::new()
    };
    let mut settings = serde_json::Map::new();
    if has_table("settings")? {
        let mut stmt = db.prepare("SELECT key, value FROM settings").map_err(sqlite)?;
        let rows = stmt.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?))).map_err(sqlite)?;
        for row in rows {
            let (key, value) = row.map_err(sqlite)?;
            settings.insert(key, serde_json::from_str(&value).map_err(err)?);
        }
    }
    let settings = serde_json::from_value(serde_json::Value::Object(settings)).map_err(err)?;
    let project = Project { root, nodes, words, settings };
    validate(&project).map_err(|problem| damaged(&problem))?;
    Ok(project)
}

/// Unit tests: checking a book's structure.
#[cfg(test)]
mod tests {
    use super::*;

    fn node(id: &str, title: &str, prose: &str) -> Node {
        Node { id: id.into(), title: title.into(), prose: prose.into() }
    }

    fn book(root: &str, nodes: Vec<Node>) -> Project {
        Project { root: root.into(), nodes, words: vec![], settings: Settings::default() }
    }

    /// Manuscript, with The Letter inside it and An Aside inside that.
    fn good() -> Vec<Node> {
        vec![
            node("root", "Manuscript", "Before {{node:letter}} after."),
            node("letter", "The Letter", "She read it. {{node:aside}}"),
            node("aside", "An Aside", "Quietly."),
        ]
    }

    #[test]
    fn references_are_found_in_order() {
        assert_eq!(references("A {{node:one}} b {{node:2f9c-4d1e}}{{node:x}}"), vec!["one", "2f9c-4d1e", "x"]);
    }

    #[test]
    fn text_that_only_looks_like_a_reference_is_ignored() {
        assert_eq!(references("{{node:}} {{node:a b}} {{node:open {{node:real}} {{node:end"), vec!["real"]);
    }

    #[test]
    fn a_well_formed_book_passes() {
        assert_eq!(validate(&book("root", good())), Ok(()));
    }

    #[test]
    fn the_manuscript_must_be_there() {
        assert_eq!(validate(&book("gone", good())), Err("the manuscript itself is missing".into()));
    }

    #[test]
    fn scenes_must_not_share_an_id() {
        let mut nodes = good();
        nodes.push(node("aside", "Another Aside", ""));
        assert_eq!(validate(&book("root", nodes)), Err("“An Aside” and “Another Aside” have the same id".into()));
    }

    #[test]
    fn every_reference_must_lead_to_a_scene() {
        let mut nodes = good();
        nodes.pop();
        assert_eq!(validate(&book("root", nodes)), Err("“The Letter” refers to a scene that isn’t there".into()));
    }

    #[test]
    fn a_scene_must_not_appear_twice() {
        let mut nodes = good();
        nodes[0].prose.push_str("{{node:aside}}");
        assert_eq!(validate(&book("root", nodes)), Err("“An Aside” appears in more than one place".into()));
    }

    #[test]
    fn a_scene_must_not_be_inside_itself() {
        let mut nodes = good();
        nodes[2].prose = "{{node:letter}}".into();
        assert_eq!(validate(&book("root", nodes)), Err("“The Letter” is inside itself".into()));
    }

    #[test]
    fn every_scene_must_be_part_of_the_manuscript() {
        let mut nodes = good();
        nodes.push(node("stray", "Cut Scene", "Left over."));
        assert_eq!(validate(&book("root", nodes)), Err("“Cut Scene” isn’t part of the manuscript".into()));
    }
}

/// Integration tests: saving and loading real SQLite files.
#[cfg(test)]
mod with_sqlite {
    use super::*;
    use std::path::PathBuf;

    /// A temporary file path that's removed when dropped.
    struct TempFile(PathBuf);
    impl TempFile {
        fn new(name: &str) -> Self {
            let path = std::env::temp_dir().join(format!("strand-test-{}-{name}.strand", std::process::id()));
            let _ = std::fs::remove_file(&path);
            TempFile(path)
        }
    }
    impl Drop for TempFile {
        fn drop(&mut self) {
            let _ = std::fs::remove_file(&self.0);
        }
    }

    fn sample() -> Project {
        Project {
            root: "root".into(),
            nodes: vec![
                Node { id: "root".into(), title: "Manuscript".into(), prose: "Before {{node:child}} after.".into() },
                Node { id: "child".into(), title: "The Letter".into(), prose: "She read the note. “Quoted”, émigré.".into() },
            ],
            words: vec!["Anna".into(), "Strand".into()],
            settings: Settings { grammar: false, grammar_off_rules: vec!["SentenceCapitalization".into()] },
        }
    }

    fn sorted(mut p: Project) -> Project {
        p.nodes.sort_by(|a, b| a.id.cmp(&b.id));
        p
    }

    /// A version-0 file (just the project and nodes tables) with the given SQL run on it afterwards.
    fn old_file(file: &TempFile, then: &str) {
        let db = Connection::open(&file.0).unwrap();
        db.execute_batch(
            "CREATE TABLE project (singleton INTEGER PRIMARY KEY CHECK(singleton=1), root TEXT NOT NULL);
             CREATE TABLE nodes (id TEXT PRIMARY KEY, title TEXT NOT NULL, prose TEXT NOT NULL);
             INSERT INTO project VALUES (1, 'root');
             INSERT INTO nodes VALUES ('root', 'Manuscript', 'Text.');",
        )
        .unwrap();
        db.execute_batch(then).unwrap();
    }

    #[test]
    fn round_trip_keeps_everything() {
        let file = TempFile::new("round-trip");
        save(&file.0, &sample()).unwrap();
        assert_eq!(sorted(load(&file.0).unwrap()), sorted(sample()));
    }

    #[test]
    fn saving_again_replaces_the_previous_contents() {
        let file = TempFile::new("replace");
        save(&file.0, &sample()).unwrap();
        let mut smaller = sample();
        smaller.nodes.truncate(1);
        smaller.nodes[0].prose = "Only text.".into();
        smaller.words = vec![];
        smaller.settings = Settings::default();
        save(&file.0, &smaller).unwrap();
        assert_eq!(load(&file.0).unwrap(), smaller);
    }

    #[test]
    fn records_the_format_version() {
        let file = TempFile::new("version");
        save(&file.0, &sample()).unwrap();
        let db = Connection::open(&file.0).unwrap();
        let version: i64 = db.pragma_query_value(None, "user_version", |r| r.get(0)).unwrap();
        assert_eq!(version, FORMAT_VERSION);
    }

    #[test]
    fn old_files_load_with_defaults() {
        let file = TempFile::new("old");
        old_file(&file, "");
        let project = load(&file.0).unwrap();
        assert!(project.words.is_empty());
        assert_eq!(project.settings, Settings::default());
        assert_eq!(project.nodes[0].prose, "Text.");
    }

    #[test]
    fn unknown_settings_and_missing_keys_are_tolerated() {
        let file = TempFile::new("settings");
        save(&file.0, &sample()).unwrap();
        let db = Connection::open(&file.0).unwrap();
        db.execute_batch("DELETE FROM settings WHERE key = 'grammarOffRules'; INSERT INTO settings VALUES ('fromTheFuture', '42');").unwrap();
        drop(db);
        let project = load(&file.0).unwrap();
        assert!(!project.settings.grammar);
        assert!(project.settings.grammar_off_rules.is_empty());
    }

    #[test]
    fn newer_files_are_refused() {
        let file = TempFile::new("newer");
        save(&file.0, &sample()).unwrap();
        Connection::open(&file.0).unwrap().pragma_update(None, "user_version", FORMAT_VERSION + 1).unwrap();
        assert!(load(&file.0).unwrap_err().contains("newer version"));
    }

    #[test]
    fn duplicate_dictionary_words_are_stored_once() {
        let file = TempFile::new("words");
        let mut p = sample();
        p.words.push("Anna".into());
        save(&file.0, &p).unwrap();
        assert_eq!(load(&file.0).unwrap().words, vec!["Anna".to_string(), "Strand".to_string()]);
    }

    // ---- Failures ----

    #[test]
    fn a_file_that_isnt_a_database_is_refused() {
        let file = TempFile::new("text");
        std::fs::write(&file.0, "Chapter One\n\nIt was a dark and stormy night, and this is plainly not a database.").unwrap();
        assert_eq!(load(&file.0).unwrap_err(), NOT_A_PROJECT);
    }

    #[test]
    fn another_programs_database_is_refused() {
        let file = TempFile::new("other");
        Connection::open(&file.0).unwrap().execute_batch("CREATE TABLE recipes (name TEXT);").unwrap();
        assert_eq!(load(&file.0).unwrap_err(), NOT_A_PROJECT);
    }

    #[test]
    fn an_empty_file_is_refused() {
        let file = TempFile::new("empty");
        std::fs::write(&file.0, "").unwrap();
        assert_eq!(load(&file.0).unwrap_err(), NOT_A_PROJECT);
    }

    #[test]
    fn a_missing_file_is_reported_as_missing() {
        let file = TempFile::new("missing");
        assert_eq!(load(&file.0).unwrap_err(), format!("There’s no file at {}.", file.0.display()));
    }

    #[test]
    fn a_damaged_book_is_refused_naming_the_problem() {
        let file = TempFile::new("damaged");
        old_file(&file, "UPDATE nodes SET prose = 'Text. {{node:gone}}';");
        assert_eq!(load(&file.0).unwrap_err(), "This project file is damaged: “Manuscript” refers to a scene that isn’t there.");
    }

    #[test]
    fn a_file_without_its_manuscript_is_refused() {
        let file = TempFile::new("no-root");
        old_file(&file, "DELETE FROM project;");
        assert_eq!(load(&file.0).unwrap_err(), "This project file is damaged: the manuscript itself is missing.");
    }

    #[test]
    fn a_damaged_book_is_not_saved_and_the_file_keeps_its_contents() {
        let file = TempFile::new("refuse-save");
        save(&file.0, &sample()).unwrap();
        let mut damaged = sample();
        damaged.nodes.pop();
        let error = save(&file.0, &damaged).unwrap_err();
        assert_eq!(error, "the book’s structure is damaged (“Manuscript” refers to a scene that isn’t there)");
        assert_eq!(sorted(load(&file.0).unwrap()), sorted(sample()));
    }

    #[test]
    fn a_save_that_fails_part_way_leaves_the_file_as_it_was() {
        // Two nodes with the same id get past the deletes and the first insert, then fail.
        let file = TempFile::new("atomic");
        save(&file.0, &sample()).unwrap();
        let mut clash = sample();
        clash.nodes.push(clash.nodes[1].clone());
        assert!(write(&file.0, &clash).is_err());
        assert_eq!(sorted(load(&file.0).unwrap()), sorted(sample()));
    }

    #[test]
    fn saving_over_a_file_that_isnt_a_project_leaves_it_untouched() {
        let file = TempFile::new("overwrite-text");
        let text = "Notes that happen to be in the way.";
        std::fs::write(&file.0, text).unwrap();
        assert_eq!(save(&file.0, &sample()).unwrap_err(), NOT_A_PROJECT);
        assert_eq!(std::fs::read_to_string(&file.0).unwrap(), text);
    }
}
