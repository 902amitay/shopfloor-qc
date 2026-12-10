# Contributing

Thanks for your interest in ShopFloor QC. Please follow the [Code of Conduct](CODE_OF_CONDUCT.md). Looking for a place to start? Browse the
[good first issues](https://github.com/902amitay/shopfloor-qc/labels/good%20first%20issue) and
[help wanted](https://github.com/902amitay/shopfloor-qc/labels/help%20wanted) issues, or ask in
[Discussions](https://github.com/902amitay/shopfloor-qc/discussions).

1. Branch from `main` using `feature/<short-name>` (or `fix/<short-name>`). Never push directly to `main`.
2. Keep changes small and covered by tests:
   - `dotnet test ShopFloorQc.sln`
   - `cd dashboard && npm ci && npm run lint && npm test && npm run build`
3. The build treats warnings as errors and runs the .NET recommended analyzers; fix findings rather than suppressing them (suppressions need a justification comment).
4. Dependencies: prefer well-maintained MIT/Apache-2.0/BSD packages, pin versions (`Directory.Packages.props`, `package-lock.json`), and note new dependencies and their licenses in the PR.
5. Never commit secrets, credentials, real plant IP addresses or production data. CI runs gitleaks on every PR.
6. Open a pull request into `main` with a summary, test evidence and rollback notes. Merges require a maintainer review and green CI.
