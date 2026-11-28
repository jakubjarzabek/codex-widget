# CodexWidget — conventions for every agent working here

C# port of ccusage **v20.1.2** Codex usage/cost logic, plus a WPF desktop widget. Full design: [PLAN.md](PLAN.md).

**Reference source (read-only, pinned):** `.ref/ccusage/` — the Rust lives under `.ref/ccusage/rust/`
(codex adapter: `rust/adapters/codex/src`, shared adapter code: `rust/adapters/common/src`,
core: `rust/crates/ccusage-core/src`, pricing: `rust/crates/ccusage-core/src/pricing`,
pricing data/filter: `rust/crates/ccusage-pricing-snapshots`). Read Rust from these local files with Read/Grep.
Never WebFetch GitHub for source — WebFetch returns a summary, and the port needs the exact code.

## Fidelity rules — output must be byte-identical to `ccusage codex … --json`
- Port behaviour 1:1, edge cases included. When unsure, follow the Rust, not intuition.
  Mark each port with a comment naming its origin: `// Port of parser.rs: visit_codex_session_entry`.
- Rust `u64` → `ulong` internally. Port `saturating_*` / `checked_*` with `CodexUsage.Common.Sat`.
  Public API records may expose `long`.
- Rust `f64` → `double`. Keep the **exact order of floating-point operations** (`a + b + c` ≠ `a + (b + c)`).
- `BTreeMap<String, _>` / sorted strings → `SortedDictionary`/sorting with `StringComparer.Ordinal`. Never culture-sensitive comparisons.
- Always `CultureInfo.InvariantCulture` for number/date parsing and formatting — this machine runs **pl-PL (decimal comma)**.
- JSON: `System.Text.Json`. Mirror serde visitor semantics (duplicate keys, wrong types, numeric strings, null).
  When the Rust behaviour depends on key order or duplicates, enumerate properties in document order instead of `TryGetProperty`.
- Timestamps are UTC milliseconds (`long`). Report-timezone conversion uses `TimeZoneInfo`; IANA ids like `Asia/Tokyo` and `UTC` must work.
- The library never writes to the console. Diagnostics/warnings are out of scope: drop the emission, keep the control flow identical.
- **Out of scope:** weekly/session reports, table output, statusline except `today` JSON, diagnostics printing,
  the date-bound file pre-filter (read all files, then filter events), symlink deferral, parallelism
  (process files sequentially in the deterministic order the Rust results are equivalent to).

## Layout (`src/CodexUsage`, namespace = `CodexUsage.<Folder>`)
| Folder | Contents |
|---|---|
| `Common/` | `Sat` (u64 saturating helpers), small shared utilities |
| `Model/` | `types.rs`, `types/bucket.rs` — `CodexServiceTier`, `CodexRawUsage`, `CodexTokenUsageEvent`, `CodexUsageBucket`, `TierBuckets`, `ConfiguredTiers`, `CodexModelUsage`, `CodexGroup` |
| `Parsing/` | `types/wire.rs` (Wire), timestamps, `parser.rs` + `parser/*` (SessionParser, usage, model, exec, ReplayFilter) |
| `Paths/` | `paths.rs`, common `roots/walk/discovery`, `reader.rs` (CodexHomes, RolloutReader) |
| `Speed/` | `speed.rs` (CodexSpeed) |
| `Replay/` | `replay.rs` |
| `Aggregate/` | `aggregate.rs`, `aggregate/*` |
| `Pricing/` | `ccusage-core/src/pricing*`, `model_aliases.rs`, `http.rs`; `Pricing/Data/*` = embedded resources |
| `Report/` | `report.rs`, `report/cost.rs`, `report/json.rs`, core JSON float output, statusline today JSON |

Other projects: `tools/CodexUsage.Cli` (console), `src/CodexWidget` (WPF, net10.0-windows), `tests/CodexUsage.Tests` (xUnit).

## Contracts — don't change these signatures; ask the orchestrator in your report if one must change
- `src/CodexUsage/Report/CodexReport.cs` — `ReportRequest` + `CodexReport.RenderJson` (used by the CLI and the golden tests).
- `src/CodexUsage/UsageService.cs` — `UsageService` / `UsageSnapshot` (used by the widget).
- `src/CodexUsage/Model/CodexServiceTier.cs`, `src/CodexUsage/Common/Sat.cs`.

## Building & testing — several agents work in this tree at the same time
- Always use a private artifacts dir named after your task id:
  `dotnet build src/CodexUsage --artifacts-path .artifacts/<task-id>`
  `dotnet test tests/CodexUsage.Tests --artifacts-path .artifacts/<task-id> --filter "FullyQualifiedName~CodexUsage.Tests.<Area>"`
- Only edit the files your task says you own. If the build fails *only* because of someone else's files,
  don't touch them: carry on with your own work, retry the build later, and mention it in your report.
- Don't edit any `.csproj` unless your task says so — ask in your report instead.
- Tests: xUnit in `tests/CodexUsage.Tests/<Area>/`, namespace `CodexUsage.Tests.<Area>`. When porting Rust unit tests,
  keep the inputs and expected values exactly and the names recognisable (PascalCase of the Rust name).
  Use `internal` freely; the test project has `InternalsVisibleTo`.
- Never run `git commit/stash/reset/checkout/clean`. No network access unless your task says so.

## Final report (keep it short — the orchestrator reads it, not the user)
1. Files created/changed.  2. Rust → C# mapping, and anything deliberately skipped.
3. Build + test result (pass/fail counts).  4. Open questions or uncertain spots, with Rust `file:line`.
