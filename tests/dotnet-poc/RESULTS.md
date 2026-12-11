# Execution assessment — 11 December 2026

**The proposed architecture works for the selected Strand behaviours. I recommend
a staged migration, with process reuse available, rather than requiring a new
application for every scenario.** This proof of concept is complete; no full-suite
migration has been performed.

The final verification executed all ten scenarios five times: three suites with
fresh processes and two suites with process reuse. **50/50 scenario executions
passed, without retries, and all five suites passed cleanup.** A separate deliberate
failure with a native Save As dialog open also passed its cleanup checks. Both
reuse suites ran successfully after that failure probe.

The measurements are preserved in [evaluation.json](evaluation.json). Detailed
TRX results, Playwright traces and lifecycle events remain in the ignored local
`artifacts/<run>/` directories identified in that file. The final verification used
the same compiled test assembly throughout.

| Lifecycle | Complete suites | Scenarios passed | Total suite time | Median |
|---|---:|---:|---:|---:|
| Reuse after successful scenarios | 2 | 20/20 | 62.396–63.632 s | 63.014 s |
| Fresh process for each scenario | 3 | 30/30 | 99.307–99.514 s | 99.326 s |

These are complete `dotnet test` times, excluding builds and package restore but
including tracing, fixture setup and teardown. Scenario timers alone totalled
55.1–56.4 seconds per reuse suite and 73.4 seconds per fresh suite. Consequently,
the complete-time difference includes additional suite-level cleanup/verification
overhead and must not be attributed entirely to application startup.

There were 37 application launches in the final regular runs. Launch-to-editor-ready
time was **1.046–1.271 seconds, median 1.127 seconds**. Reuse suites launched twice
(initial launch plus the hybrid scenario's restart); fresh suites launched eleven
times. All regular closes were graceful. The last incremental application rebuild
took 21.2 seconds; a clean Rust build was not benchmarked.

All of the following scenarios were implemented and executed successfully. Times
are median scenario durations, including scenario hooks and fixture construction.

| Scenario | Reuse | Fresh |
|---|---:|---:|
| Hybrid nested edit, native Save As, real restart and identity preservation | 12.018 s | 11.984 s |
| Moving a scene to a different parent preserves its contents | 5.215 s | 6.808 s |
| Redoing scene extraction restores the same structure | 4.643 s | 6.593 s |
| Undoing scene extraction restores the original structure | 4.638 s | 6.520 s |
| Copying a selection across a boundary copies just the prose | 5.262 s | 6.972 s |
| Arrow keys step into a scene, one boundary per press | 4.903 s | 6.936 s |
| Arrow keys step out of a scene, one boundary per press | 4.978 s | 6.840 s |
| Typing at the chapter's end belongs to the chapter | 4.715 s | 6.708 s |
| Typing at the chapter's start belongs to the chapter | 4.586 s | 6.898 s |
| Typing over a selection running into a scene keeps the scene | 4.776 s | 7.078 s |

The nine existing scenarios are verbatim copies: three selected scenarios from
`features/05-restructure-and-undo.feature` and all six scenarios from
`features/07-continuous-editing.feature`. Their wording and expected results were
checked against the originals. Existing tests were neither edited nor removed.

The editor operations retain geometry-based mouse input, exact caret/selection
offset checks, actual keyboard typing, arrow navigation, command shortcuts and
locator drag-and-drop. The copy scenario uses the web context menu and real Windows
clipboard. No input is replaced by direct editor-state mutation. The hybrid scenario
uses FlaUI to click the native File menu and Save as item, then operate the native
dialog. Playwright and FlaUI attach to the same owned Strand process, from the same
.NET test host. Restart checks create a genuinely new application process.

**No production source change, fixture-loading facility or application observation
hook was required.** The normal production frontend runs with the actual Rust
backend and SQLite storage. Every launch checks that `window.__strand` is absent.
The only application configuration differences are the generated POC identity and
debugging arguments, supplied by an overlay in this directory. The regular frontend
and Cargo build outputs are regenerated; the POC executable is copied separately.

Fixture descriptions are materialized through ordinary UI commands in an unsaved
project. Exact selection and caret checks use a read-only DOM observer, not a new
application API. Ownership and structure are asserted against SQLite after a normal
save. The original live-model helper also synchronized editor contents before
reading the model, but the observation point is now explicitly persisted state.
The selected expectations are preserved; this approach should not automatically be
extended to scenarios whose subject is unsaved state or autosave timing.

The native-dialog failure probe is recorded in
`artifacts/20261211-201353-646-reuse/`. It first verified that the owned native dialog
was open, then threw the expected error. After a three-second graceful-close wait,
cleanup terminated the owned process tree. Its `cleanup.json` confirms process exit,
closed debugging port and removal of the temporary directory. The native diagnostic
tree records the Save As window. The overall probe took 19.574 seconds, including
failure diagnostics. Its single failed NUnit result is intentional and is excluded
from the 50 regular executions above.

Implementation did expose integration problems, which were fixed rather than
hidden with retries:

- The WebView2 environment variable for additional browser arguments did not enable
  debugging in this build. An explicit Tauri overlay argument works, with port zero
  allocating a free port published in the isolated profile.
- FlaUI's `MenuItem.Items` expansion helper failed on the Win32 File menu. Direct
  FlaUI clicks and a bounded lookup of the owned popup worked consistently.
- Attaching FlaUI using the lifecycle owner's `Process` object allowed disposal of
  that object. Attaching by PID gives FlaUI its own wrapper.
- The first fresh-process suite passed its ten scenarios but failed final cleanup
  bookkeeping. Reopening old numeric PIDs is unreliable; final verification now
  retains and checks the actual owned process handles.
- Initial empty-editor placeholder and Playwright result-deserialization mistakes
  in the new driver were corrected. Package restore's initial SQLite warning was
  resolved by updating the dependency; the final build had zero warnings/errors.

An earlier five-suite reuse batch also passed 50 scenarios without retries. Those
runs, development failures and the fresh-process bookkeeping failure are excluded
from the final measurements above. The completed final runs were:

| Mode | Run IDs |
|---|---|
| Fresh | `20261211-200841-995-fresh`, `20261211-201021-708-fresh`, `20261211-201201-039-fresh` |
| Reuse | `20261211-201413-740-reuse`, `20261211-201517-579-reuse` |

There are still limits to this evidence:

- This is one Windows 10 machine, WebView2 158.0.4370.61, an interactive desktop and
  a debug executable. It establishes feasibility, not a long-term flake rate.
- Native menu clicks move the physical pointer and require desktop focus. Background,
  locked-desktop and parallel-desktop execution were not demonstrated. The native
  selectors were exercised with English Windows controls.
- The DOM observer covers the short, fully rendered documents in these scenarios.
  Large virtualized documents, collapsed/empty-boundary assertions and the remaining
  acceptance behaviours need their own evaluation.
- Saving to inspect a model is suitable here, but is not a universal replacement for
  observations in unsaved-project and autosave scenarios.
- Harness profile cleanup was verified. Strand's own normal profile-cleanup behaviour
  remains the responsibility of the unchanged existing smoke test.
- No comparison run of the existing simulated-browser suite was timed. These numbers
  compare the two POC lifecycle modes only.
- The POC still has application-specific driver code. Removing the old simulated
  backend and two harnesses may simplify maintenance, but overall maintenance savings
  have not yet been demonstrated by migrating the whole suite.

The development setup is confined to this directory's SDK/package caches and the
normal ignored build outputs; the system PATH was not changed. The first .NET CLI
build also generated its standard development HTTPS certificate; later runner/setup
commands disable that automatic generation. Versions are pinned in `global.json`,
the project file and `packages.lock.json`. See [README.md](README.md) for reproducible
commands. A final process inspection found **zero remaining POC Strand or WebView2
processes**. Only `tests/dotnet-poc/` contains repository additions.

Proceeding with a staged migration is justified by the actual editor, native UI,
persistence and cleanup results. Preserve the existing suites until equivalent
coverage exists, keep process reuse as a measured option, and decide observation
needs case by case. No further migration work has been started.
