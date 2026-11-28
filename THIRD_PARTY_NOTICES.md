# Third-party notices

This project includes code and data from the third-party sources listed below.

## 1. ccusage (v20.1.2)

- Project: https://github.com/ryoppippi/ccusage
- Pinned tag: `v20.1.2`
- Licence: MIT

`src/CodexUsage` is a C# port of the Codex usage and pricing logic of ccusage v20.1.2
(the Rust sources under `rust/adapters/codex`, `rust/adapters/common`, `rust/crates/ccusage-core`
and `rust/crates/ccusage`). The port is not affiliated with or endorsed by the ccusage authors.

The full licence text from `LICENSE` in the ccusage repository follows:

```
MIT License

Copyright (c) 2025 ryoppippi

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## 2. LiteLLM model price data

- File: `src/CodexUsage/Pricing/Data/litellm-pricing.json` (`model_prices_and_context_window.json`)
- Source: https://github.com/BerriAI/litellm at commit `6627d4f61848a467a11931acda439426273bffc4`
- Licence: MIT, copyright BerriAI (LiteLLM)

The file is the model pricing dataset that LiteLLM publishes. The ccusage v20.1.2 snapshot pins the
same commit. Its licence is the MIT licence of the LiteLLM repository. Refer to that repository's
`LICENSE` file for the full text.

## 3. models.dev pricing and catalogue data

- Files: `src/CodexUsage/Pricing/Data/models-dev-pricing.json`, `src/CodexUsage/Pricing/Data/models-dev-catalog-rules.json`
- Source: https://models.dev (API: https://models.dev/api.json)
- Licence: see https://models.dev

These files are derived from the models.dev catalogue, as in ccusage v20.1.2. The licence terms for
the catalogue data were not verified. Check https://models.dev for the current terms before
redistributing the data.

## 4. NuGet packages

- ZstdSharp.Port (MIT): https://github.com/oleg-st/ZstdSharp
- Tomlyn (BSD-2-Clause): https://github.com/xoofx/Tomlyn
