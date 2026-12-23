# Contributing to Screen Session Timer

Thanks for taking an interest. This is a personal open-source project, so small, focused changes are the easiest to review and merge.

## Getting started

See the README and `docs/` for the Windows, Chrome and Android build and setup instructions.

## Before opening a pull request

- Run the checks in `tests/` where they cover your change, and try the timer manually. Once the CI workflows are added (see "Releases and automatic updates" in the README), CI also runs the Chrome tests, Android unit tests and the Windows build/tests on every pull request.
- Once the release workflow is added, merging to `master` automatically publishes a release to devices with automatic updates on (see "Releases and automatic updates" in the README). Put `[no release]` in the merge commit message for changes that should not ship yet, such as docs-only changes.

- Keep the change scoped to one thing, and explain the why in the PR description.
- Match the existing code style rather than reformatting unrelated code.
- Never commit secrets, tokens, API keys or personal data. If a change needs configuration, add a placeholder to the example config instead.
- For UI changes, check keyboard navigation and screen reader behaviour; accessibility is a first-class concern in this project.

## Reporting bugs and ideas

Use the issue templates. For security issues, please follow SECURITY.md if present, or report privately rather than opening a public issue.
