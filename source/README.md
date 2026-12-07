# GGUF Health Check (`gguf-health`)

A fast, **read-only** command-line tool that checks GGUF model files and gives each one a plain verdict:
**GOOD**, **WARNING** or **BAD**, with the reason, the tensor name and what to do about it.

It catches broken downloads and damaged files before you load them: NaN or infinite weights,
absurd outlier weights, zeroed-out blocks, cut-off files, broken headers, missing or mixed-up
parts of split models, and files whose quant label does not match what is actually inside.

One small self-contained binary for Windows and Linux. No Python, no runtime install, no network.

```text
$ gguf-health models/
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
- No network access of any kind. No telemetry.

## Install

Download the binary for your system from the release page and check it against `SHA256SUMS.txt`.

**Windows (x64)**
```powershell
Get-FileHash .\gguf-health.exe -Algorithm SHA256   # compare with SHA256SUMS.txt
.\gguf-health.exe --help
```

**Linux (x64)**
```sh
sha256sum -c SHA256SUMS.txt --ignore-missing
chmod +x gguf-health
./gguf-health --help
```

Put it anywhere on your `PATH` if you like. There is nothing to install and nothing to uninstall.

## Usage

```text
gguf-health [options] <file-or-folder> [more files or folders]
```

| Option | What it does |
|---|---|
| `--quick` | Default. Every structural check plus sampled windows of every tensor (about 1 MB per tensor). |
| `--full` | Read and check every byte. |
| `-r`, `--recursive` | Also scan sub-folders. Folders are **not** recursive by default. |
| `--no-split` | Scan one part of a split model on its own instead of the whole set. |
| `--warn-ratio N` | Outlier ratio that raises a Warning (default 1000). |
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
gguf-health model.gguf                        # quick check of one file
gguf-health --full model.gguf                 # read every byte
gguf-health ~/models                          # every GGUF in a folder (not sub-folders)
gguf-health -r ~/models -q                    # whole tree, one line each
gguf-health model-00001-of-00003.gguf         # checks all three parts as one model
gguf-health --sha256 ~/.ollama/models/blobs   # Ollama blobs: verify content hash against the blob name
gguf-health --manifest ~/manifests/m.json model.gguf      # record a known-good state
gguf-health --verify ~/manifests/m.json model.gguf        # later: did anything change?
gguf-health --compare good-copy.gguf suspect-copy.gguf    # which tensors differ?
gguf-health --json --tensors model.gguf > report.json     # for scripts and CI
```

Progress and status lines go to stderr; results go to stdout, so `--json` output is always clean.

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
  "tool": "gguf-health 0.1.0",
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
| Outlier: largest weight / median weight >= 1000 (warn) or >= 100000 (bad) | `outlier` | WARNING / BAD | A weight hundreds or thousands of times larger than normal is a classic sign of a flipped bit or damaged block. |
| A tensor is entirely zero | `zero-tensor` | WARNING | Real weights are almost never all zero. |
| Three or more tensors entirely zero | `zero-tensors` | BAD | Large parts of the model are missing. |
| >= 50% of a tensor's blocks are zero (embeddings excepted) | `zero-blocks` | WARNING | Part of the file was probably never written. |
| Split set: a part is missing | `split-missing` | BAD | The model cannot load. |
| Split set: part number, part count or total tensor count disagree with the metadata | `split-order`, `split-count`, `split-tensors` | BAD | Parts come from different downloads. |
| File-name quant label disagrees with `general.file_type` | `label-mismatch` | WARNING | Renamed or mislabeled file. |
| Label says one quant but < 10% of the weight data uses it | `label-actual` | WARNING | What is inside is not what the label says. |
| SHA-256 does not match the expected hash or Ollama blob name | `sha256-mismatch` | BAD | Not the file it should be. |
| Manifest / compare: tensor data differs | `manifest-changed`, `compare-changed` | BAD | Names exactly which tensors changed. |

`info` findings (coverage, quick-mode note, hash matches) never change the verdict.

**Outlier test details.** For each 2-D (or larger) tensor with at least 4096 values, the tool decodes
the weights and compares the largest absolute value with the median absolute value (a robust "typical
size" that a few bad values cannot drag around). 1-D tensors such as norms and biases skip this test,
because their values legitimately differ a lot; they still get every NaN/Inf and structural check.
For types where only block scales are checked, the same test runs on the block scales.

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
| Layout and size only | IQ1_M, MXFP4, Q8_K, I8, I16, I32, I64 |

Every report says how many tensors were checked at each depth. Types the tool cannot check are
reported as "not checked", never guessed. Every decoder is tested bit-for-bit against output from the
GGUF format's Python reference implementation.

## Limits

- Thresholds are heuristics. They are set to avoid false alarms on normal models, but an unusual model
  can still trip a WARNING. Use `--details` and `--compare` with another copy before deleting anything.
- Quick mode samples tensor data; `--full` reads everything.
- IQ1_M, MXFP4 and the IQ2/IQ3 families are not fully decoded yet (see the table above).
- GGUF version 1 and big-endian files are reported as not checkable.
- The tool checks that the file is intact. It does not judge how good the model's answers are.

## Build from source

Requires the .NET 8 SDK. No NuGet packages beyond the .NET SDK itself.

```sh
dotnet build source/GgufHealthCheck.sln -c Release
dotnet run --project test/GgufHealthCheck.Tests            # unit tests (dependency-free runner)
dotnet run --project source/GgufHealthCheck.Cli -- --help
```

Release binaries (self-contained, single file, trimmed) for both systems plus `SHA256SUMS.txt`:

```sh
sh installer/publish.sh 0.1.0                                   # Linux/macOS shell
powershell -ExecutionPolicy Bypass -File installer/publish.ps1  # Windows
```

The test fixtures in `test/fixtures` are tiny synthetic GGUF files made by the test project
(`GgufHealthCheck.Tests --write-fixtures <dir>`); no real model is needed or included.

## Using the engine in your own app

`GgufHealthCheck.Core` is a plain .NET 8 library with no dependencies:

```csharp
using GgufHealthCheck.Core;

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

To be decided before the first public release.
