# CodexWidget

A Windows desktop widget that shows today's Codex tokens and estimated cost, with a per-model tooltip for today and month to date.

The numbers are computed exactly like `ccusage codex daily` and `ccusage codex monthly`. The code is a C# port pinned to ccusage **v20.1.2**. No Node.js is needed at runtime.

## Layout

- `CodexWidget.slnx`: solution file
- `src/CodexUsage/`: class library, the ccusage port (usage parsing, pricing, reports)
- `src/CodexWidget/`: WPF desktop widget (net10.0-windows)
- `tools/CodexUsage.Cli/`: console tool that prints ccusage-format JSON
- `tests/CodexUsage.Tests/`: xUnit golden and ported unit tests

## Requirements

- .NET 10 SDK
- Windows

## Build and test

```bash
dotnet build CodexWidget.slnx
dotnet test
```

## Run the widget

```bash
dotnet run --project src/CodexWidget
```

After the first load, a refresh reads only the session files that changed.

Debugging options:

- `--now <iso>`: use a fixed "now", for example `--now 2026-01-02T12:00:00Z`.
- `--config <path>`: use this `ccusage.json` instead of discovering one.
- `CODEX_HOME`: comma-separated list of Codex homes to read, for example `CODEX_HOME=work,personal`. The default is `~/.codex`.

Files used by the widget:

- Settings: `%APPDATA%\CodexWidget\settings.json`
- Online pricing cache: `%LOCALAPPDATA%\CodexWidget\http-cache`

Right-click menu (also on the tray icon):

- Refresh now
- Always on top
- Start with Windows
- Pricing: Auto (ccusage.json) / Online / Offline
- Exit

The widget follows the user's `ccusage.json` (discovered like ccusage does, except the working directory is not searched; `--config` overrides). It honours the custom model prices, mode, timezone, offline setting and Codex speed. It ignores date windows (`since`/`until`), `noCost` and display options. "Pricing: Auto" (the default) uses the config's offline setting; Online and Offline override it. The file is watched and changes refresh the widget after about 3 s. The tooltip footer shows the effective pricing, the config path (or "none") and any config error.

Left-clicking the widget opens the usage window (Esc, a click elsewhere or a second click closes it; dragging still moves the widget). It has three tabs: Daily (today by hour), Monthly (the current month by day) and 3 Months (this month and the previous two, by day). Each tab shows a chart stacked by model, with a Cost / Tokens switch and a hover readout, and a table of tokens and cost per model. The Daily and Monthly totals are the same numbers as `ccusage codex daily` / `monthly`. On a daylight-saving change the repeated hour is merged into one bar.

Hovering over the widget shows today's and month-to-date usage by model. Fallback-attributed models are marked "≈", and unpriced models show "no price".

## CLI

```bash
codexusage daily|monthly|today --json [--offline] [--timezone Z] [--since D] [--until D] [--speed auto|standard|flex|fast]
```

Run it from source with:

```bash
dotnet run --project tools/CodexUsage.Cli -- daily --json --offline
```

Set `CCUSAGE_TEST_NOW` to fix the current time. Note that the released ccusage ignores `CCUSAGE_TEST_NOW` (it needs the `test-clock` cargo feature), so only `daily`/`monthly` outputs are comparable with it on fixture data.

