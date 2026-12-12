# Strand

[![CI](https://github.com/keith-grant/strand/actions/workflows/ci.yml/badge.svg)](https://github.com/keith-grant/strand/actions/workflows/ci.yml)

Strand is a desktop writing tool for fiction, built around the idea that a manuscript can be broken down into nested scenes without losing the ability to edit it as a continuous document.

Scenes can contain prose and other scenes at any level of nesting. Writers can work on an individual scene, a chapter or the entire manuscript using the same editing surface. Scenes can be collapsed, expanded and reorganised as the manuscript develops.

## Features

- Continuous editing of recursively nested scenes.
- Create, split, merge, move and collapse scenes.
- Manuscript tree with individual and aggregate word counts.
- Undo and redo, including structural editing operations.
- British English spelling and offline grammar checking.
- Autosave and Markdown export.
- Self-contained SQLite project files.

## Technology

- Tauri 2 and Rust
- TypeScript and Vite
- CodeMirror 6
- SQLite
- Harper grammar checker

## Getting started

Strand currently targets Windows.

### Prerequisites

- Node.js 22.12+
- pnpm
- Rust (MSVC toolchain)
- Visual Studio 2022 Build Tools (C++ workload)
- WebView2 Runtime

### Building and running

| Command | Description |
|---|---|
| `pnpm install` | Install dependencies |
| `pnpm tauri dev` | Run the application in development mode |
| `pnpm tauri build` | Build the desktop application |
| `pnpm build` | Type-check and build the frontend |

## Testing

| Command | Description |
|---|---|
| `pnpm test` | Run all test suites |
| `pnpm test:unit` | Run TypeScript unit tests |
| `pnpm test:rust` | Run Rust unit and integration tests |
| `pnpm test:application` | Run application acceptance and integration tests |
| `pnpm test:setup` | Install the .NET SDK required by the application tests |

Before running the application tests for the first time, run `pnpm test:setup`.

Application tests use Reqnroll, FlaUI and Playwright .NET to exercise the real desktop application. They require an unlocked Windows desktop and English Windows spelling support.

## Repository layout

| Directory | Contents |
|---|---|
| `src/` | Application frontend |
| `src/editor/` | Editor and scene manipulation |
| `src/checking/` | Spelling and grammar checking |
| `src/ui/` | User interface components |
| `src-tauri/` | Rust backend and desktop integration |
| `features/` | Gherkin acceptance scenarios |
| `tests/application/` | Application testing infrastructure |

## Project files

Strand stores manuscripts in self-contained SQLite databases (`.strand`), including narrative structure, prose, dictionary entries and project settings.

Manuscripts can be exported as a single Markdown document.