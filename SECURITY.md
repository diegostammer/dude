# Security Policy

DUDE stores database credentials and runs SQL against production systems, so we take security reports seriously.

## Reporting a vulnerability

Do **not** open a public issue. Use GitHub's
[private vulnerability reporting](https://github.com/diegostammer/dude/security/advisories/new) for this repository.

Please include the affected version, platform, steps to reproduce and the impact you see. You will get an acknowledgement as soon as possible.

## Design principles

- Credentials live in the operating system's keychain. Where no keychain is available, they are stored in an AES-GCM-encrypted file protected by a master password. They are never written to logs.
- Workspace exports never contain secrets.
- The AI assistant sends schema metadata only when the user turns that on. It never sends row data without explicit consent.
- Plugins are verified by SHA-256 hash before loading.
