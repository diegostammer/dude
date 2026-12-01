# Contributing to DUDE

Thanks for your interest! DUDE is in an early stage, so the most useful contributions right now are:
- feedback on the [feature catalog](docs/features/)
- feedback on the [roadmap](docs/roadmap.md)
- compatibility reports for database versions

## Ground rules

- **Clean room.** DUDE re-implements capabilities that other database tools also offer. Never copy code, text, icons or artwork from another product, open source or not. Write it yourself, from public documentation and your own understanding.
- **Every feature has a catalog entry and a test.** Tests reference catalog IDs with the `[Feature("…")]` attribute. CI fails when a feature in a finished milestone has no passing test.
- **Core libraries have 100% coverage.** `Dude.Sdk`, `Dude.Core`, `Dude.Sql` and `Dude.Tools` must keep 100% line and branch coverage.
- **Run the local CI before opening a pull request.** Run `scripts/ci-local.sh`, available once milestone M1 lands.

## Licensing of contributions

By contributing, you agree that your contribution is licensed under the GNU GPL v3.0 or later. Your contribution is also subject to any additional permissions listed in the `LICENSE` notice, such as permission to link with proprietary database client libraries, if the project adopts it.

## Commit style

- Use small, focused commits with a clear subject line in the imperative mood.
- Sign off is not required.
