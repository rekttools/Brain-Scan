# Changelog

## 1.0.1 — 2026-12-29

- Ollama model lookup reads `manifests-v2/ollama.com` as well as the legacy `manifests/registry.ollama.ai` tree. Current installs are found, including namespaced models and `hf.co` models. When a model is in both layouts, the current one is used. A manifest entry that is a normal file or a link to the manifest is read. Directory links are not followed.
- A model stored in more than one part is scanned as one model. A normal scan and a normal `check` hash every byte of every part and check every tensor. That does not turn on `check --full`.
- A missing part is named. A template, system prompt, or other metadata that appears only on a later part is still checked. Conflicting metadata is reported. `split.no`, `split.count`, and `split.tensors.count` are bookkeeping and are not treated as a conflict.
- Quick scan removed; every check is a full check (about 5.5 s per GB)
- A single GGUF and a model split across parts are both read in full. `check` stays offline unless you pass `--online`, `--load-test`, `--prompt-tests`, or `--full`. `check --full` still goes online, loads the model, and runs the prompt tests. `--quick` is not an option.
- The right-click menu still runs `brainscan check --full`. Its icon is `Brain-Scan.ico` beside `brainscan.exe`. `-DryRun` prints the planned registry values and does not write them.
- Installer scripts find an already installed WiX tool from `-WixPath`, then from `PATH`, then from the current user's dotnet tools. They no longer use a fixed tool path. Build and test code no longer depends on a retired projects folder.
