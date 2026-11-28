# CodexWidget — Windows desktop widget for Codex token usage & cost

## Context
The user wants a small Windows desktop widget showing **today's total Codex tokens and estimated USD cost**. Hovering should show a tooltip with **today's tokens and cost by model** and **month-to-date by model**. The numbers must be computed exactly the way ccusage computes them. The user chose a **C# port** of ccusage's logic, with no runtime dependency on Node or ccusage.

ccusage v20.1.2 (github.com/ryoppippi/ccusage, MIT) is now Rust:
- The Codex logic is in `rust/adapters/codex` (~6.5k lines) and pricing in `rust/crates/ccusage-core/src/pricing` (~7k lines).
- Both crates are `publish = false`, so they can't be used as a library.

The port is **pinned to tag v20.1.2**. The goal is JSON byte-identical to `ccusage codex daily|monthly --json` on ccusage's own golden fixtures.

Environment:
- `c:\GitRepo\CodexWidget` is empty and not a git repo.
- .NET 8, 9 and 10 SDKs are installed. There is no Rust toolchain.
- Node 22 is installed and is used only to run `npx ccusage@20.1.2` for cross-checking.
- `~/.codex/sessions` doesn't exist yet, so verification uses ccusage's fixtures.

The research notes, with Rust file:line references, are in the session scratchpad: `C:\Users\jjarz\AppData\Local\Temp\claude\928c3ce2fe93d7fd\d4664b90-f458-4888-9ee8-9370d73b369c\scratchpad\ccusage\`. Port by reading the pinned Rust files directly (`https://raw.githubusercontent.com/ryoppippi/ccusage/v20.1.2/rust/...`). Don't hand that reading to subagents.

---

## Step 0 — Explore subagent cost fix (from /usage)
Built-in `Explore` runs on Opus in this setup; the transcripts show `claude-opus-5-5` on every turn. Override it at user level with a cheaper model.

**Create `C:\Users\jjarz\.claude\agents\Explore.md`:**
```markdown
---
name: Explore
description: Read-only search agent for broad fan-out searches — when answering means sweeping many files, directories, or naming conventions and you only need the conclusion, not the file dumps. It reads excerpts rather than whole files, so it locates code; it doesn't review or audit it. Specify search breadth: "medium" for moderate exploration, "very thorough" for multiple locations and naming conventions.
model: sonnet
tools: Read, Glob, Grep, Bash, WebFetch, WebSearch
---

You are a read-only code search agent. Find the files, symbols, call sites and wiring that answer the question you were given, then report the conclusion with file:line references.

- Never create, edit, move or delete files, and never run commands that change state (installs, builds, git commits, uploads). Use Bash only for read-only commands such as ls, git log, git grep.
- Locate with Glob and Grep first; read only the excerpts you need, not whole files.
- Match the breadth you were asked for: "quick" is a targeted lookup, "medium" a moderate sweep, "very thorough" covers multiple locations and naming conventions.
- Report concisely: what you found, where (file:line), and what you could not find. Don't paste large file contents.
```

**Memory:** add `feedback` memory `subagent-cost` and a pointer line in `MEMORY.md`. The note: the user is cost-sensitive about subagents (Explore was 87% of usage). Do deep source reading directly; keep Explore for locating code; prefer `model: sonnet`/`haiku` when spawning.

---

## Solution layout (`c:\GitRepo\CodexWidget`, .NET 10)
```
CodexWidget.sln
src/CodexUsage/            classlib net10.0  — the ccusage port (NuGet: ZstdSharp.Port, Tomlyn)
src/CodexWidget/           WPF net10.0-windows (UseWPF + UseWindowsForms for NotifyIcon)
tools/CodexUsage.Cli/      console — emits ccusage-format JSON for diffing
tests/CodexUsage.Tests/    xUnit — golden + ported unit tests
THIRD_PARTY_NOTICES.md     ccusage MIT licence + LiteLLM/models.dev data attribution
```

### `src/CodexUsage` — port map (C# file ← Rust source at v20.1.2)
| C# | Ports | Key rules |
|---|---|---|
| `Paths/CodexHomes.cs` | `codex/src/paths.rs`, `adapters/common/src/roots.rs`, `walk.rs`, `discovery.rs` | `CODEX_HOME` is comma-separated: trim each entry, drop blanks, expand `~`, dedupe. The default is `~/.codex`. Scan `sessions/`, then `archived_sessions/`, or the home itself if neither exists. The walk is DFS in ordinal path order. Match `*.jsonl` and `*.jsonl.zst`. Dedupe on (home, relative path minus `.zst`); the first one seen wins. File index is a global sequence. |
| `Paths/RolloutReader.cs` | `reader.rs` | Read plain or zstd JSONL line by line. |
| `Parsing/Wire.cs` | `types.rs`, `types/wire.rs` | Token-field aliases: `prompt_tokens`, `completion_tokens`, `cache_read_input_tokens`, etc. Each usage value is Missing, Malformed or Decoded. Numeric strings are accepted. Cached is capped at input; cache-creation is capped at input − cached. `total` = given value, else input + output. |
| `Parsing/Timestamps.cs` | `parser.rs:718`, `timestamp.rs`, `core/date_utils.rs` | Strict ISO in 4 shapes only (0 or exactly 3 fractional digits, `Z` or `±HH:MM`). A number is ms if > 1e10, else seconds. |
| `Parsing/SessionParser.cs` | `parser.rs`, `parser/usage.rs`, `parser/model.rs`, `parser/exec.rs` | **Line dispatch:** skip a first-line `session_meta`. **Model:** from `turn_context`; else `gpt-5` with fallback=true. `codex-auto-review` follows the dated timeline. **`token_count`:** delta = `last_token_usage` if the cumulative total advanced, else total − previous. The baseline advances even when the record is malformed or has a bad timestamp. **Empty usage** is dropped. **Tier:** `thread_settings_applied` sets it; a missing key keeps the previous tier, an unknown value clears it. **Compaction:** pair `token_usage_record` with `compacted`, in either order. Suppress it when the next advancing `token_count` already accounts for it. **Headless/exec path** as in `exec.rs`. |
| `Replay/ReplayPlan.cs`, `Parsing/ReplayFilter.cs` | `replay.rs`, `parser/replay_filter.rs` | **Fork metadata** comes from the first line. **Parent stream:** the parent's recordless events, cut at the first event after `forked_at`. Skip the longest prefix or KMP-suffix match on all 6 usage numbers. Handle thread-id own/foreign markers. Skip copied compactions. **Run in two passes.** |
| `Aggregate/Dedupe.cs` | `aggregate/dedupe.rs` | **Key:** (ts ms, model, 6 usage numbers, occurrence). Response-id records are kept once per id. **Pairing:** match recorded events to recordless ones at each fork depth. **Settlement:** collapse to one per fork depth; the lowest file index wins. **Tier merge order:** Standard > Ultrafast > Fast > Flex. |
| `Aggregate/Accumulate.cs`, `Aggregate/Aggregator.cs` | `aggregate/accumulate.rs`, `types/bucket.rs`, `aggregate.rs` | Group by the local date in the report timezone (system local by default), daily or monthly. Models are keyed by the resolved pricing name. **Long context is per event:** `input > threshold` (from the price row; default 200k) puts all four counts into the `long_context_*` buckets. Configured-tier copies are recorded. Time-dependent prices are bucketed per ms. |
| `Speed/CodexSpeed.cs` | `codex/src/speed.rs` | Read `config.toml`: top-level `service_tier`, overridden by `profiles.<profile>.service_tier`. The policy is auto, standard, flex or fast. |
| `Pricing/*.cs` | `core/pricing/{litellm,models_dev,rows,row,keys,resolve,rates,speed,data,builtin_pricing,fetch}.rs`, `ccusage/src/http.rs`, `model_aliases.rs` | **Layers, in order:** LiteLLM, builtin (fills gaps), curated, models.dev tiers, models.dev catalogue. **Resolution order:** literal key, normalized identity, vendor index, built-in aliases, case-insensitive retry, then fuzzy longest-key match with price-neutral suffixes. **Cache defaults** by key prefix. **Rates:** `cache_read_rate_at`, `cache_creation_rate`, `whole_request_rates`. **Speed multipliers** from the override JSON files. **Online:** fetch the LiteLLM JSON and use an ETag cache in `%LOCALAPPDATA%\CodexWidget\http-cache`; if that fails, use the embedded data. |
| `Pricing/Data/*` (embedded resources) | `ccusage-pricing-snapshots` | **LiteLLM JSON** at the commit pinned for v20.1.2 (`6627d4f61848a467a11931acda439426273bffc4`). Apply the `litellm_filter.rs` "embedded" rules from `litellm-sources.json` at load time, keeping the same 12 fields plus `provider_specific_entry.fast/flex`. Also embed `models-dev-pricing.json`, `models-dev-catalog-rules.json` and `{fast,flex,ultrafast}-multiplier-overrides.json`. |
| `Report/CostCalculator.cs` | `codex/src/report.rs`, `report/cost.rs` | **Cost** = standard cost + Σ tier cost × (multiplier − 1). The short/long split formula uses `min` clamps. **Keep the exact f64 term order.** Unpriced models cost 0 and get flagged `missingPricing`. Models are summed in ordinal name order. |
| `Report/JsonReport.cs` | `codex/src/report/json.rs`, `core/output/json.rs` | `inputTokens` = input − cached − cacheCreation. `cacheReadTokens` = cached. `totals.unpricedModels`. Integral floats print as integers; everything else uses the shortest round-trip form (`double.ToString("R")`). |
| `UsageService.cs` | — | Public API: `Load(now, tz, PricingMode, SpeedPolicy)` returns a `UsageSnapshot`. It holds a **Today** and a **MonthToDate** section, each with totals, cost, and a per-model list of tokens, cost and `isFallback`. It also lists the unpriced models. |

**Scope:** daily and monthly report kinds only. **Out of scope:**
- weekly and session reports, and table rendering
- printing diagnostics
- the date-bound file pre-filter, which is only an optimisation (read all files, then filter events)
- symlink deferral

### `tools/CodexUsage.Cli`
`codexusage daily|monthly|today --json [--offline] [--timezone Z] [--since] [--until] [--speed auto|standard|flex|fast]`. Honour the `CCUSAGE_TEST_NOW` env var to mirror ccusage.

### `src/CodexWidget` (WPF)
- **Window:** borderless, transparent rounded card about 230×70. `ShowInTaskbar=False`, drag with `DragMove()`, position saved.
  - Caption: "Codex today".
  - Main line: `1.23M tokens · $4.56`.
- **Tooltip:** a custom `ToolTip` with a short `InitialShowDelay` and a long `ShowDuration`. It has two tables, each listing model | tokens | cost with a total row:
  - **Today**
  - **Month to date (Nov 2026)**
  - Fallback-attributed models are marked "≈"; unpriced models show "no price".
- **Right-click menu, also on the tray `NotifyIcon`:**
  - Refresh now
  - Always on top ✓
  - Start with Windows ✓ (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`)
  - Pricing: Online/Offline
  - Exit
- **Refresh:**
  - Load at startup.
  - Reload every 60 s on a `DispatcherTimer`. This also handles the midnight rollover.
  - Watch each sessions dir with a `FileSystemWatcher`, debounced to 3 s.
  - Compute with `Task.Run` off the UI thread.
  - Revalidate online pricing at most every 6 h.
- **Settings:** `%APPDATA%\CodexWidget\settings.json`.
- **Debug:** a `--now <iso>` arg (and `CODEX_HOME`) to preview fixture data.

### `tests/CodexUsage.Tests`
- **Golden tests:** port `seed(root)` from `rust/crates/ccusage/tests/golden/codex.rs` as a C# fixture builder. It writes the `work` home (whose `config.toml` sets flex) and the `personal` home, sets the mtimes, and sets `CODEX_HOME=work,personal`.
  - Run with TZ=UTC, now=`2026-01-02T12:00:00Z`, offline pricing.
  - Compare against these snapshots, copied from `rust/crates/ccusage/tests/snapshots/` into `Golden/` with the header stripped: `golden__codex__daily__json`, `monthly`, `json_speed_{standard,fast,flex}`, `json_tz_tokyo`, `json_window` and `statusline__today_json`.
  - Expected totals: 598494 tokens and $0.69656925.
- **Issue fixtures:**
  - `issue_1970.jsonl` (spawned child, missing parent): 1010 total.
  - `issue_2046.jsonl` (foreign marker plus own records): 16,000 input / 4,000 cached / 200 output / 20,200 total / $0.17.
- **Ported unit tests:** `parser/usage/tests.rs`, `parser/model/tests.rs`, `replay_filter/tests.rs`, and `pricing/tests/embedded-cases.tsv` as data-driven resolver and rate cases.

---

## Implementation order
1. **Step 0** (Explore override + memory).
2. **Scaffold:** `dotnet new sln`, classlib, console, wpf and xunit; add the project references.
3. **Download pinned assets** into `src/CodexUsage/Pricing/Data/` and the golden snapshots and fixtures into `tests/`.
4. **Port in this order:** paths/reader → wire/timestamps → session parser → accumulate + cost + JSON (no forks) → pricing.
   - Get the golden daily JSON matching for non-fork data first.
   - Then add replay, dedupe pairing and settlement until all goldens are byte-identical.
5. **CLI**, then a cross-check against real ccusage.
6. **WPF widget** on `UsageService`.
7. **README:** build/run instructions and how to re-sync with a newer ccusage tag (diff `rust/adapters/codex` and `crates/ccusage-core/src/pricing` between tags).

## Verification
1. `dotnet test` passes: all golden snapshots are byte-identical and the issue fixtures match.
2. **Cross-check:** seed the golden tree into a temp dir, then run both of these with `CODEX_HOME=<work>,<personal>`, `TZ=UTC` and `CCUSAGE_TEST_NOW=2026-01-02T12:00:00Z`, and `diff` the outputs:
   - `npx -y ccusage@20.1.2 codex daily --offline --json --timezone UTC`
   - `dotnet run --project tools/CodexUsage.Cli -- daily --offline --json --timezone UTC`
   - Repeat for `monthly`, `--speed fast|flex`, and online mode (no `--offline`).
3. **Widget:** `dotnet run --project src/CodexWidget -- --now 2026-01-02T12:00:00Z` with `CODEX_HOME` pointing at the seeded tree.
   - The card should show 554,525 tokens and $0.58, matching the `statusline today` golden.
   - Hover and check that the per-model today and month-to-date rows match the CLI's daily and monthly JSON.
   - Test drag, the menu items, persistence after a restart, and the auto-refresh when a fixture file is appended.
4. Once real Codex sessions exist, compare the widget with `npx ccusage@latest codex daily` for today.
