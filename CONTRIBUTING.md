# Contributing

1. Install the .NET 10 SDK, Node 22 or newer, npm, git, curl and bash.
2. Run `bash scripts/setup.sh` once. It restores .NET tools and packages, installs the site's dependencies and Playwright's Chromium.
3. Activate the hooks: `git config core.hooksPath scripts/hooks`.
4. Make your change with tests. Run `bash scripts/check.sh`; it must pass before every commit.

Commits follow Conventional Commits (`feat:`, `fix:`, `test:`, `docs:`, `chore:`, `ci:` …), in the imperative mood, with a subject of at most 72 characters.
