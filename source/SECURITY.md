# Security policy

GGUF Health Check reads untrusted files, so parser bugs matter. The header parser caps string sizes,
counts and nesting depth, and every tensor offset is bounds-checked before it is read.

## Reporting a vulnerability

Please report security problems privately, not in a public issue.

Contact: <!-- TODO: add a private contact address or enable GitHub private vulnerability reporting -->

Include the tool version (`gguf-health --version`), your OS, and a way to reproduce the problem.
A small crafted file is ideal; please do not send real model files.

## Supported versions

Only the latest release receives fixes.
