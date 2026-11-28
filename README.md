# CodexWidget

A Windows desktop widget that shows today's Codex tokens and estimated cost, with a per-model tooltip for today and month to date.

The numbers are computed exactly like `ccusage codex daily` and `ccusage codex monthly`. The code is a C# port pinned to ccusage **v20.1.2**. No Node.js is needed at runtime.

## Layout

- `CodexWidget.sln`: solution file
- `src/CodexUsage/`: class library, the ccusage port (usage parsing, pricing, reports)
- `src/CodexWidget/`: WPF desktop widget (net10.0-windows)
- `tools/CodexUsage.Cli/`: console tool that prints ccusage-format JSON
- `tests/CodexUsage.Tests/`: xUnit golden and ported unit tests

## Requirements

- .NET 10 SDK
- Windows

## Build and test

```bash
dotnet build CodexWidget.sln
dotnet test
```

## Run the widget

```bash
dotnet run --project src/CodexWidget
```

Debugging options:

- `--now <iso>`: use a fixed "now", for example `--now 2026-01-02T12:00:00Z`.
- `CODEX_HOME`: comma-separated list of Codex homes to read, for example `CODEX_HOME=work,personal`. The default is `~/.codex`.

Files used by the widget:

- Settings: `%APPDATA%\CodexWidget\settings.json`
- Online pricing cache: `%LOCALAPPDATA%\CodexWidget\http-cache`

Right-click menu (also on the tray icon):

- Refresh now
- Always on top
- Start with Windows
- Pricing: Online / Offline
- Exit

Hovering over the widget shows today's and month-to-date usage by model. Fallback-attributed models are marked "≈", and unpriced models show "no price".

## CLI

```bash
codexusage daily|monthly|today --json [--offline] [--timezone Z] [--since D] [--until D] [--speed auto|standard|flex|fast]
```

Run it from source with:

```bash
dotnet run --project tools/CodexUsage.Cli -- daily --json --offline
```

Set `CCUSAGE_TEST_NOW` to fix the current time, as ccusage does for tests.

