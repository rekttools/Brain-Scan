# Contributing

Thanks for helping. A few ground rules keep this tool trustworthy:

1. **Read-only stays read-only.** Model files may only be opened with read access. No code path may
   write, rename, move or delete a model file, or write anything into a model's folder.
2. **Offline by default.** The health scan, the default `check`, and the tests work fully offline.
   Network access to the model hub is optional and happens only when the user passes `--online` or `--full`.
3. **No guessing.** If a tensor type cannot be decoded, report it as not checked. A new decoder needs
   a golden test whose output matches a reference implementation (see `Dequant_MatchesReferenceGoldenVectors`
   and the `--dump-golden` helper in the test project).
4. **No real models in the repo.** Tests use tiny synthetic fixtures built in code
   (`test/BrainScan.Tests/Fixtures.cs`). Keep any committed fixture under 1 MB (1,000,000 bytes).
5. **Plain language.** Every finding says what is wrong, where, and why it matters.
6. **Stable codes.** Finding `code` values and exit codes are part of the public interface.

## Workflow

```sh
dotnet build source/BrainScan.sln
dotnet run --project test/BrainScan.Tests
```

All tests must pass. New checks need a fixture that triggers them and one that does not.
Keep pull requests small and focused, and describe how you tested them.
