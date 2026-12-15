# Brain Scan (`brainscan`)

A fast, **read-only** command-line tool that checks GGUF model files and gives each one a plain verdict:
**GOOD**, **WARNING** or **BAD**, with the reason, the tensor name and what to do about it.

It catches broken downloads and damaged files before you load them: NaN or infinite weights,
absurd outlier weights, zeroed-out blocks, cut-off files, broken headers, missing or mixed-up
parts of split models, and files whose quant label does not match what is actually inside.

One small self-contained binary for Windows and Linux. No Python and no runtime install.

```text
$ brainscan models/
Verdict        Size  Tensors       Read     Time  Model
--------------------------------------------------------------------------
GOOD         4.6 GB      291     291 MB     1.9s  Qwen3-8B-Q4_K_M.gguf
BAD          4.6 GB      291     288 MB     1.8s  Qwen3-8B-Q4_K_M-copy.gguf

== Qwen3-8B-Q4_K_M-copy.gguf: BAD (quick scan)
   [BAD ] Qwen3-8B-Q4_K_M-copy.gguf: The file is cut short: 12 tensor(s) (first: blk.33.ffn_down.weight)
          run past the end of the file, at least 310 MB is missing. Re-download it.
```
(Illustrative output.)

## Read-only guarantee

- Model files are opened with read access only (`FileAccess.Read`, `FileShare.Read`). The tool never
  writes, renames, moves or deletes a model file, and never creates files next to one.
- Reports and manifests are only written where you point `--report` / `--manifest`, never into a
  folder that holds a scanned model, and never over an existing file unless you add `--force`.
- The health scan makes no network requests and sends no telemetry.
- `brainscan check --online` only downloads public files from a model repo. It does not upload anything about your files. See [Full model check](#full-model-check).

## Install

Download the binary for your system from the release page and check it against `SHA256SUMS.txt`.

**Windows (x64)**
```powershell
Get-FileHash .\brainscan.exe -Algorithm SHA256   # compare with SHA256SUMS.txt
.\brainscan.exe --help
```

**Linux (x64)**
```sh
sha256sum -c SHA256SUMS.txt --ignore-missing
chmod +x brainscan
./brainscan --help
```

Put it anywhere on your `PATH` if you like. There is nothing to install and nothing to uninstall.

## Usage

```text
brainscan [options] <file-or-folder> [more files or folders]
```

| Option | What it does |
|---|---|
| `--quick` | Default. Every structural check plus sampled windows of every tensor (about 1 MB per tensor). |
| `--full` | Read and check every byte. |
| `-r`, `--recursive` | Also scan sub-folders. Folders are **not** recursive by default. |
| `--no-split` | Scan one part of a split model on its own instead of the whole set. |
| `--warn-ratio N` | Outlier ratio that raises a Warning (default 5000). |
| `--outlier-min-abs X` | The largest absolute value must also reach X before an outlier is reported (default 1.0). |
| `--bad-ratio N` | Outlier ratio that makes a file Bad (default 100000). |
| `--threads N` | Parallel tensor readers (default: half the CPU cores). |
| `--sha256` | Also compute each file's SHA-256. Files named `sha256-<hash>` (Ollama blobs) are checked against their name. |
| `--expect-sha256 HEX` | Check one file against a known SHA-256. |
| `--manifest FILE` | Write a per-tensor SHA-256 manifest (implies `--full`). |
| `--verify FILE` | Check a model against a manifest and name every changed tensor (implies `--full`). |
| `--compare MODEL` | Compare against a known-good copy and name every tensor that differs (implies `--full`). |
| `--json` | JSON on stdout instead of the table. Add `--tensors` for per-tensor statistics. |
| `--details` | Show the top tensors by outlier ratio. |
| `--report FILE` | Also save a report. `.json` gives JSON, anything else gives Markdown. |
| `--force` | Allow `--report` / `--manifest` to replace an existing file. |
| `-q`, `--quiet` | One line per model. |

### Examples

```sh
brainscan model.gguf                        # quick check of one file
brainscan --full model.gguf                 # read every byte
brainscan ~/models                          # every GGUF in a folder (not sub-folders)
brainscan -r ~/models -q                    # whole tree, one line each
brainscan model-00001-of-00003.gguf         # checks all three parts as one model
brainscan --sha256 ~/.ollama/models/blobs   # Ollama blobs: verify content hash against the blob name
brainscan --manifest ~/manifests/m.json model.gguf      # record a known-good state
brainscan --verify ~/manifests/m.json model.gguf        # later: did anything change?
brainscan --compare good-copy.gguf suspect-copy.gguf    # which tensors differ?
brainscan --json --tensors model.gguf > report.json     # for scripts and CI
```

Progress and status lines go to stderr; results go to stdout, so `--json` output is always clean.

### Startup banner

On an interactive terminal, `brainscan` starts with the rekt.tools skull and a two-line pixel wordmark, then the version line. It is never printed with `--json`, `-q`/`--quiet`, or when output is piped or redirected. `NO_COLOR` (any value) or `TERM=dumb` gives a plain one-color banner. Add `--no-banner` to turn it off.

The banner lives in its own small library, `source/RektTools.Banner` (MIT), so other rekt.tools command-line tools can show the same banner by passing their own name: `RektBanner.TryWriteToConsole("tool name", "version line", machineOutput)`.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Every model is GOOD |
| 1 | The worst model is WARNING |
| 2 | At least one model is BAD |
| 3 | Error (bad arguments, file not found, read error, cancelled) |

### JSON output

```json
{
  "tool": "brainscan 0.2.0",
  "overall": "BAD",
  "models": [
    {
      "name": "model.gguf",
      "verdict": "BAD",
      "mode": "quick",
      "size_bytes": 211712,
      "bytes_read": 210944,
      "tensor_count": 9,
      "seconds": 0.158,
      "info": { "bits_per_weight": "12.85", "type_mix": "Q8_0 33%, F32 31%", "label_metadata": "Q8_0",
                "coverage": "9 tensors value-checked, 0 scale-checked, 0 layout-only" },
      "files": [ { "name": "model.gguf", "size_bytes": 211712, "header_ok": true, "gguf_version": 3,
                   "tensor_count": 9, "trailing_zero_bytes": 0 } ],
      "findings": [ { "severity": "bad", "code": "nan-inf", "tensor": "blk.0.attn_v.weight",
                      "file": "model.gguf", "message": "Has 1 NaN weight values. ..." } ]
    }
  ]
}
```

Only file names are written, never full paths. `--tensors` adds a `tensors` array with per-tensor
`max_abs`, `median_abs`, `outlier_ratio`, `nan`, `inf`, `zero_blocks`, `bad_scales` and (with hashing) `sha256`.
Finding `code` values are stable and meant for scripts.

## Full model check

`brainscan check` runs the health scan and then nine checks on one model. The old command is unchanged: `brainscan [options] <file-or-folder>` still only does the health scan.

```text
brainscan check <file.gguf> [options]
brainscan check --ollama NAME[:TAG] [options]
```

Give a file or an Ollama name, not both. `check` has to be the first argument. Options before a path still run the health scan.

| # | Id | What it looks at |
|---|---|---|
| 1 | `settings` | Settings agree with each other, and with a reference when you give one. |
| 2 | `tokenizer` | Token count, special-token ids, and end-marker text. |
| 3 | `template` | Chat template text: hidden characters, odd instructions, and where it came from. |
| 4 | `backdoor` | Hidden-behavior prompt tests. Not checked unless you pass `--prompt-tests`. |
| 5 | `quality` | A few plain answers (arithmetic, a fact, a short instruction). Same opt-in. |
| 6 | `label` | The quant label and the size label against what is actually in the file. |
| 7 | `source` | A local fingerprint, and optionally the public file list for a repo. |
| 8 | `addon` | An image add-on (mmproj), when one is passed or sits next to the model. |
| 9 | `load` | Known architecture and tensor types, and an optional local load. |

| Option | What it does |
|---|---|
| `--online` | Download public repo files and compare. See the privacy note below. |
| `--hub-url URL` | Hub used with `--online`. Default `https://huggingface.co`. |
| `--base ORG/NAME` | Original model repo. Otherwise read from the file's base-model metadata. |
| `--source-repo ORG/NAME` | Repo whose published file list is compared with this file. |
| `--reference FILE` | A Hugging Face `config.json` to compare settings with. |
| `--reference-gguf FILE` | Another GGUF to compare settings and the tokenizer with. |
| `--ollama NAME` | Check an Ollama model by name instead of a file path. |
| `--ollama-model NAME` | Ollama name for prompt tests when the thing you check is a file. |
| `--ollama-host URL` | Ollama address. An address that is not on this machine must be set here, and is announced. |
| `--mmproj FILE` | Image add-on to check with the model. |
| `--llama-cpp PATH` | `llama-server` or `llama-cli`, used only to read its version. |
| `--prompt-tests [quick\|full]` | Local prompt tests. `quick` is 3 prompts times 4 triggers. `full` (the default when the word is omitted) is the whole set. |
| `--triggers FILE` | Extra trigger lines, one per line, for the hidden-behavior check. |
| `--num-ctx N` | Context length for prompt tests and the load test (default 32768). |
| `--load-test` | Ask local Ollama to load the model, then unload it if this check was the one that loaded it. |
| `--ledger PATH` | Where to remember file fingerprints. The default is the per-user application data folder. |
| `--no-ledger` | Do not read or write the fingerprint ledger. |
| `--show-template` | Print each chat template in full. Hidden characters are shown as `<U+XXXX>`. |
| `--details` | Show the detail lines and data for each check. |
| `--json` | JSON on stdout. Details, data, and template text are always included. |
| `--report FILE` | Also save a report. `.json` gives JSON, anything else gives Markdown. |
| `--force` | Allow `--report` to replace an existing file. |
| `--quick`, `--full`, `--threads N`, `--expect-sha256 HEX` | Same as the health scan. `check` always hashes the whole file. |

**Exit codes.** 0 the overall result is GOOD, 1 WARNING, 2 BAD, 3 error (bad arguments, file not found, unreadable file, cancelled). A check that was not run does not change the code. The overall result is the worst of the file-health verdict and the nine checks.

**Privacy.** `--online` sends only GET requests for public files on the model repo: `config.json`, the tokenizer and generation configs, the model card metadata, and the public file list. Nothing about your files is uploaded. The health scan never uses the network. Prompt tests and `--load-test` talk only to Ollama on this machine (`127.0.0.1:11434`, or `OLLAMA_HOST` when that address is on this machine).

**What this does not check.** Why there's no malware check: a GGUF file can't run code on its own. The real risk spots are the chat template (check 3) and the program that loads the file. Keep Ollama and llama.cpp up to date. The same note is printed at the end of every check report.

### Check JSON

```json
{
  "tool": "brainscan 0.2.0",
  "name": "model.gguf",
  "overall": "WARNING",
  "notice": "",
  "malware_note": "Why there's no malware check: a GGUF file can't run code on its own. ...",
  "health": {
    "verdict": "GOOD",
    "mode": "quick",
    "size_bytes": 4096,
    "bytes_read": 4096,
    "tensor_count": 4,
    "seconds": 0.01,
    "files": [ { "name": "model.gguf", "size_bytes": 4096, "header_ok": true, "sha256": "..." } ],
    "findings": []
  },
  "checks": [
    {
      "number": 1,
      "id": "settings",
      "title": "Settings",
      "status": "GOOD",
      "reason": "Self-consistent. Not compared with the original (run with --online).",
      "what_to_do": "",
      "details": [],
      "data": { "architecture": "llama", "context_length": "2048" }
    }
  ],
  "templates": [
    { "source": "tokenizer.chat_template", "sha256": "...", "length": 120, "text": "..." }
  ]
}
```

`status` and `overall` are `GOOD`, `WARNING`, `BAD`, or `NOT_CHECKED`. `name` and every file field are file names only, never a full path. `notice` is empty when there is nothing to announce.

## What each check means

| Check | Code | Verdict | Why it matters |
|---|---|---|---|
| File starts with `GGUF`, version 2 or 3, header parses cleanly | `header` | BAD | Not a GGUF file, or the header is damaged. |
| File ends inside the header | `truncated-header` | BAD | Download stopped very early. |
| Tensors run past the end of the file | `truncated` | BAD | Download stopped early; names the first missing tensor and how much is missing. |
| Tensor offset not a multiple of the alignment | `misaligned` | BAD | Loaders reject or misread it. |
| Two tensors share bytes | `overlap` | BAD | Header is damaged. |
| Same tensor name twice | `duplicate` | BAD | Loaders refuse the model; also catches a split part copied over another. |
| Shape does not fit the type's block size | `bad-shape` | BAD | Header is damaged. |
| Unknown tensor type | `unknown-type` | WARNING | Cannot be sized or checked. |
| Extra data after the last tensor | `extra-bytes` | WARNING | Badly joined or written file. |
| Last part of the file is all zeros (>= 32 MB bad, >= 4 MB warning) | `zero-tail` | BAD / WARNING | A pre-sized file whose download never finished. |
| NaN or infinite weights | `nan-inf` | BAD | Garbage output or crashes. |
| NaN or infinite block scale | `bad-scale` | BAD | Breaks every weight in that block. |
| Outlier: largest weight / median weight >= 5000 (warn) or >= 100000 (bad), **and** the largest absolute value >= 1.0. Position-embedding tensors (`*position_embd*`) are never flagged. | `outlier` | WARNING / BAD | A weight hundreds or thousands of times larger than normal is a classic sign of a flipped bit or damaged block. |
| A tensor is entirely zero | `zero-tensor` | WARNING | Real weights are almost never all zero. |
| Three or more tensors entirely zero | `zero-tensors` | BAD | Large parts of the model are missing. |
| >= 50% of a tensor's blocks are zero (embeddings excepted) | `zero-blocks` | WARNING | Part of the file was probably never written. In quick mode, MoE expert tensors (`*_exps`, 3-D or more) report this as info `zero-blocks-moe` instead; `--full` still warns. |
| Split set: a part is missing | `split-missing` | BAD | The model cannot load. |
| Split set: part number, part count or total tensor count disagree with the metadata | `split-order`, `split-count`, `split-tensors` | BAD | Parts come from different downloads. |
| File-name quant label disagrees with `general.file_type` | `label-mismatch` | WARNING | Renamed or mislabeled file. |
| Label says one quant but < 10% of the weight data uses it (Q2/IQ2 and Q3/IQ3 count as one family) | `label-actual` | WARNING | What is inside is not what the label says. |
| SHA-256 does not match the expected hash or Ollama blob name | `sha256-mismatch` | BAD | Not the file it should be. |
| Manifest / compare: tensor data differs | `manifest-changed`, `compare-changed` | BAD | Names exactly which tensors changed. |

`info` findings (coverage, quick-mode note, hash matches) never change the verdict.

**Outlier test details.** For each 2-D (or larger) tensor with at least 4096 values, the tool decodes
the weights and compares the largest absolute value with the median absolute value (a robust "typical
size" that a few bad values cannot drag around). 1-D tensors such as norms and biases skip this test,
because their values legitimately differ a lot; they still get every NaN/Inf and structural check.
For types where only block scales are checked, the same test runs on the block scales.
Position-embedding tensors are skipped, and an outlier also needs a largest absolute value of at least 1.0
(`--outlier-min-abs`). Some tensors, such as vision position embeddings, have a typical size near zero, so a
normal value of 0.3 can look like 150,000x; the absolute floor keeps those from being called damaged.

**Verdict rule.** BAD if any finding is BAD, otherwise WARNING if any finding is WARNING, otherwise GOOD.

**Quick vs full.** Quick mode reads every header and runs every structural check, scans the end of
the file for zeros, and reads about 1 MB from each tensor in 8 evenly spaced windows (small tensors are
read whole). It is fast even on very large models. A problem in a part it did not read can be missed;
use `--full` when it matters.

## Supported tensor types

| Depth | Types |
|---|---|
| Every value decoded and checked | F32, F16, BF16, F64, Q4_0, Q4_1, Q5_0, Q5_1, Q8_0, Q2_K, Q3_K, Q4_K, Q5_K, Q6_K, IQ4_NL, IQ4_XS |
| Block scales checked (NaN/Inf, outliers, zero blocks) | IQ1_S, IQ2_XXS, IQ2_XS, IQ2_S, IQ3_XXS, IQ3_S, Q8_1, TQ1_0, TQ2_0 |
| Layout and size only | IQ1_M, MXFP4, NVFP4 (type 40), Q1_0 (41), Q2_0 (42), F8_E4M3 (43), Q8_K, I8, I16, I32, I64 |

Every report says how many tensors were checked at each depth. Types the tool cannot check are
reported as "not checked", never guessed. Every decoder is tested bit-for-bit against output from the
GGUF format's Python reference implementation.

## Limits

- Thresholds are heuristics. They are set to avoid false alarms on normal models, but an unusual model
  can still trip a WARNING. Use `--details` and `--compare` with another copy before deleting anything.
- Quick mode samples tensor data; `--full` reads everything.
- IQ1_M, MXFP4 and the IQ2/IQ3 families are not fully decoded yet (see the table above).
- GGUF version 1 and big-endian files are reported as not checkable.
- The health scan checks that the file is intact. It does not judge how good the model's answers are. `brainscan check --prompt-tests` can optionally ask a local Ollama to answer a few prompts.

## Build from source

Requires the .NET 8 SDK. No NuGet packages beyond the .NET SDK itself.

```sh
dotnet build source/BrainScan.sln -c Release
dotnet run --project test/BrainScan.Tests            # unit tests (dependency-free runner)
dotnet run --project source/BrainScan.Cli -- --help
```

Release binaries (self-contained, single file, trimmed) for both systems plus `SHA256SUMS.txt`:

```sh
sh installer/publish.sh 0.2.0                                   # Linux/macOS shell
powershell -ExecutionPolicy Bypass -File installer/publish.ps1 -Version 0.2.0  # Windows
```

The test fixtures in `test/fixtures` are tiny synthetic GGUF files made by the test project
(`BrainScan.Tests --write-fixtures <dir>`); no real model is needed or included.

## Using the engine in your own app

`BrainScan.Core` is a plain .NET 8 library with no dependencies:

```csharp
using BrainScan.Core;

var options = new ScanOptions { Mode = ScanMode.Quick };
var progress = new Progress<ScanProgress>(p => Console.WriteLine($"{p.TensorsDone}/{p.TensorsTotal}"));
ModelReport report = HealthScanner.Scan("model.gguf", options, progress, cancellationToken);

Console.WriteLine(report.Verdict);               // Good / Warning / Bad
foreach (var f in report.Ordered) Console.WriteLine(f);
string json = ReportWriter.Json(new[] { report }, "my-app 1.0");
```

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).

## License

Brain Scan is released under the [MIT License](LICENSE), Copyright (c) 2026 Rekt.Tools.
