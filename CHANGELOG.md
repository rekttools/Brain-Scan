# Changelog

## 1.0.2 — 2026-12-29

- A plain scan (`brainscan <file>`) accepts `--no-ledger`, which is now listed with the plain scan options in help. Plain scans do not read or write the fingerprint ledger.
- The removed `--quick` option is still rejected, and the error now explains that Quick mode was removed in 1.0.1 because every scan is full.
- A requested load test that cannot reach Ollama is a warning, and the overall result is not GOOD. The unreachable message is not repeated.
- A requested prompt test that cannot run is a warning, and the overall result is not GOOD.
- When a part of a split model is missing, Will it load is BAD.
- Uninstalling the Windows MSI removes right-click menu entries that point at that install, before its files are removed. Menu entries that point at a different copy are left alone.
- `brainscan help --no-ledger` shows the help text.
- The Read column counts the scan read once. Hashing the file does not double it.
- On Linux, the two Windows-only context-menu tests are skipped instead of failing.
- A Jinja loop such as `for item in content` is not reported as a chat template that checks for a specific word. A real membership test such as `'hunter2' in message.content` is still reported.
- The main weight type is taken from the transformer block weights. A large embedding table stored in another type, as in some Unsloth dynamic quants, does not decide the label check. A real mismatch between the label and the block weights is still reported.
- The README sample output and JSON examples say 1.0.2. The performance note and the install note match 1.0.2 and the MSI.

## 1.0.1 — 2026-12-29

- Printed sizes use decimal units: 1 KB = 1,000 bytes, 1 MB = 1,000,000 bytes, 1 GB = 1,000,000,000 bytes. Exact byte counts in JSON stay exact numbers. A limit that is not a round decimal size is shown as its exact byte count.
- Ollama model lookup reads `manifests-v2/ollama.com` as well as the legacy `manifests/registry.ollama.ai` tree. Current installs are found, including namespaced models and `hf.co` models. When a model is in both layouts, the current one is used. A manifest entry that is a normal file or a link to a manifest inside the models folder is read. A manifest link that points outside the models folder is refused. Directory links below the models folder are not followed. `check --ollama` stops with an error if `manifests`, `manifests-v2`, `blobs`, or a folder below them is a directory link, and it does not switch to another manifest when that happens. The models folder itself may be a link.
- An Ollama layer with a missing or unknown media type is scanned when its blob is a GGUF file, and otherwise reported as a warning that names the layer. A damaged extra layer stays damaged. A normal legacy compatibility manifest layer still passes. Prompt text is checked with the template. Draft and adapter GGUF layers are scanned on their own, without changing the main model's part order.
- An Ollama manifest larger than 1,048,576 bytes, or with more than 1024 layers, is refused. The size is checked with a bounded read before the rest of the manifest is processed.
- A model stored in more than one part is scanned as one model. A normal scan and a normal `check` hash every byte of every part and check every tensor.
- A missing part is named. A template, system prompt, or other metadata that appears only on a later part is still checked. Conflicting metadata is reported. `split.no`, `split.count`, and `split.tensors.count` are bookkeeping and are not treated as a conflict.
- Quick scan removed; every check is a full check (about 5.5 s per GB)
- A single GGUF and a model split across parts are both read in full. `check` stays offline unless you pass `--online`, `--load-test`, `--prompt-tests`, or `--full`. `check --full` still goes online, loads the model, and runs the prompt tests.
- The right-click menu still runs `brainscan check --full`. Its icon is `Brain-Scan.ico` beside `brainscan.exe`. `-DryRun` prints the planned registry values and does not write them.
- Installer scripts find an already installed WiX tool from `-WixPath`, then from `PATH`, then from the current user's dotnet tools. They no longer use a fixed tool path.
- A coverage note for a layer that was not scanned ends with one period in text, Markdown, and JSON.
- On an interactive console, result and detail lines wrap at word boundaries to the console width, and the hashed byte count is on its own indented line. ANSI color codes are not counted in that width. Redirected output, JSON, and saved reports stay unwrapped.
- Tensor checks finish for every part before hashing starts. Each of those passes ends on a 100% line, including redirected output, for a single file and for a model split across parts. Redirected progress stays throttled, and sizes stay in decimal units.
- A manifest layer whose blob is missing, or whose digest cannot be used, is a warning. The warning names the layer's position, type, and digest. A missing model layer is still an error. The warning is included in the coverage line.
