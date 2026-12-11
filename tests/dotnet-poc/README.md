# Strand .NET application-testing proof of concept

An isolated Reqnroll/NUnit project driving the real Strand executable through
Playwright .NET and FlaUI/UIA3. This is an experiment, not a replacement for the
existing test commands. See [RESULTS.md](RESULTS.md) for the execution assessment.

## Run

Requirements: Windows with an unlocked interactive desktop, WebView2, and Strand's
existing pnpm/Rust/MSVC build tools. Run one desktop automation suite at a time;
the native menu clicks move the system pointer. No standalone Playwright browser
installation is needed.

The setup script downloads the official x64 .NET SDK 10.0.405, verifies its SHA512,
and extracts it into this directory's ignored `.tools/dotnet`. NuGet packages and
the .NET CLI home also stay here. It does not change the system PATH or install
workloads. Review that setup before running it.

From the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/setup.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/build-app.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/run.ps1

# Repeat the complete suite, with no scenario retries:
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/run.ps1 -NoBuild -Runs 5

# Compare a fresh application for each scenario:
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/run.ps1 -NoBuild -Runs 3 -Lifetime fresh

# Deliberately fail the hybrid scenario with its native Save As dialog open:
powershell -NoProfile -ExecutionPolicy Bypass -File tests/dotnet-poc/run.ps1 -NoBuild -FailureProbe
```

`-Filter 'TestCategory=hybrid'` selects just the hybrid scenario. `-NoBuild` reuses
the compiled C# project; rebuild after editing it. Rebuild the app after changing
Strand. Execution policy is scoped to the invoked PowerShell process.

`build-app.ps1` uses the existing Cargo compilation cache and normal production
frontend build, then copies the executable to `app/strand.exe`. Its generated
Tauri overlay preserves the existing window settings, gives the app a separate
identity, and enables a loopback debugging port allocated by WebView2. It does
not edit the production configuration or source. Build outputs in the ordinary
`dist` and Cargo target directories are regenerated, as with a normal app build.

## What is exercised

There are ten scenarios: the new native/web/save/restart scenario and nine existing
scenarios copied without changing their steps or assertions:

| Source | Scenarios |
|---|---|
| `Features/Hybrid.feature` | Nested boundary edit, native File > Save as, native file dialog, SQLite assertions, actual application restart, text/hierarchy/identity preservation |
| `features/05-restructure-and-undo.feature` | Move a scene to another parent; undo extraction; redo extraction |
| `features/07-continuous-editing.feature` | Both arrow-key navigation cases; cross-boundary copy; cross-boundary replacement; typing at the chapter's start and end |

The original features, bindings, drivers, unit tests and smoke tests are untouched.
The deferred cross-child deletion policy is outside this experiment.

## Driver and assertions

`StrandDriver` is scenario-scoped through Reqnroll constructor injection.
`ApplicationSession` owns the real process and Playwright connection; the same PID
is attached by `WindowsDesktop` using FlaUI. Windows-specific implementation lives
in those concrete components; there are no speculative platform interfaces.

Fixture steps describe the required manuscript in memory. Before the first editor
operation, the driver builds that manuscript through ordinary typing and New scene
commands in a new, unsaved project. It asserts the exact assembled fixture text and
unsaved status. There is no fixture-loading IPC command or simulated backend.

Caret and selection operations retain the old driver's geometry, mouse dragging
and arrow-key movements. `Driver/editor-dom.js` only reads DOM text, boundary
attributes and browser selection. It checks exact document offsets, including the
side of nested boundaries. It neither assigns selection nor dispatches input nor
uses application globals or CodeMirror internals. Its scope is the short, fully
rendered POC documents; virtualized or collapsed documents need separate evaluation.

Ownership and structure assertions use a real save followed by a read-only SQLite
connection. Thus original scenarios remain unsaved throughout fixture setup and
the actions under test. The first model assertion creates an assertion checkpoint
through the normal Save dialog; later assertions save any pending changes first.
This observes persisted model state, whereas the old driver called a live-model
hook that synchronized the editor. The expected prose, relationships, child counts,
assembled prose and graph-validity checks are preserved. The distinction matters
for future scenarios specifically testing unsaved state or autosave timing.

Cross-boundary copying uses the existing web context menu and reads the actual
Windows clipboard. The hybrid scenario uses native controls via FlaUI. Other
commands use keyboard shortcuts where their invocation mechanism is incidental.
No production application changes or test-only application hooks are used. Each
launch explicitly checks that `window.__strand` is absent.

## Lifecycle, timing and diagnostics

The default `reuse` mode retains a process after successful scenarios. Each scenario
gets a new unsaved project and unique output file. A new project resets the editor;
the driver verifies the empty initial state before fixture input. Successful scenarios
leave a saved project, so the next reset does not need a discard shortcut or hook.
Files stay in the run's unique temporary directory until teardown. Failure closes
the owned process; the next scenario starts afresh. `fresh` uses the same driver
but closes normally after every successful scenario. The hybrid scenario always
performs a genuine close/relaunch, regardless of mode.

Each launch gets its own profile and dynamically allocated CDP port. Normal close
is requested first; failed scenarios may require forced process-tree termination.
The harness verifies owned application exits, closed debugging ports and deletion
of the run's temporary resources. It does not claim to test Strand's own normal
profile-cleanup behaviour; that remains covered by the existing smoke test.

Every run writes to ignored `artifacts/<run>/`:

- `results.trx`: NUnit/Reqnroll results, step output and scenario durations.
- `events.jsonl`: process IDs, launch/close times and scenario times including hooks.
- `wall-time.json`: complete `dotnet test` elapsed time, excluding the build.
- `cleanup.json`: cleanup results, temporary path, process IDs and ports.
- Playwright trace ZIPs; on failures, a web screenshot, native UI tree and app log.

The deliberately injected failure must appear in the TRX, and cleanup must pass,
for `-FailureProbe` to succeed. Its NUnit scenario is intentionally reported failed.
There are bounded waits for readiness and UI state, but no scenario retries.

The two attachment details discovered during implementation are kept explicit:
the environment variable for additional WebView2 arguments did not enable debugging
in this build, so the overlay sets the argument; and FlaUI's `MenuItem.Items`
expansion helper failed on this Win32 menu, so the driver clicks File and locates
the owned popup directly with a bounded wait.

Do not remove the old infrastructure or migrate the remaining scenarios on the
basis of this experiment alone. That is a separate decision.
