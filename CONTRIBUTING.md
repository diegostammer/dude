# Contributing to DUDE

Thanks for your interest! DUDE is in an early stage, so the most useful contributions right now are:
- feedback on the [feature catalog](docs/features/)
- feedback on the [roadmap](docs/roadmap.md)
- compatibility reports for database versions

## Ground rules

- **Clean room.** DUDE re-implements capabilities that other database tools also offer. Never copy code, text, icons or artwork from another product, open source or not. Write it yourself, from public documentation and your own understanding.
- **Every feature has a catalog entry and a test.** Tests reference catalog IDs with the `[Feature("…")]` attribute. CI fails when a feature in a finished milestone has no passing test.
- **Every feature and every setting has an end-to-end test that works the way a user does.** The test drives the real window: it clicks buttons and menu items, types, presses keys and drags, and finds controls by what a user sees or a screen reader announces. `tests/Dude.App.Tests/User.cs` provides these actions. Calling view-model methods directly does not count as an end-to-end test. `scripts/e2e_coverage.py` fails the local CI when any control, command or setting is not operated by such a test.
- **Unit tests cover 100% of the code.** Every assembly must keep 100% line and branch coverage (`scripts/coverage.sh --all`). Exclude code only when it cannot run under test, and give the reason with the exclusion.
- **Run the local CI before opening a pull request.** Run `scripts/ci-local.sh`, available once milestone M1 lands.

## Licensing of contributions

By contributing, you agree that your contribution is licensed under the GNU GPL v3.0 or later, **including the additional permission in [`LICENSING.md`](LICENSING.md)**, which allows linking with proprietary database client libraries.

## Commit style

- Use small, focused commits with a clear subject line in the imperative mood.
- Sign off is not required.
