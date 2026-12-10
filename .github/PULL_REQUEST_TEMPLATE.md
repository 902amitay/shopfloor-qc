## Summary

<!-- What does this change do, and why? Link the issue it closes, e.g. "Closes #123". -->

## Test evidence

<!-- Paste the relevant output, or describe what you ran. -->
- [ ] `dotnet test ShopFloorQc.sln`
- [ ] `cd dashboard && npm ci && npm run lint && npm test && npm run build` (if the dashboard changed)

## Checklist

- [ ] The change is small and focused, and has tests.
- [ ] Docs and `CHANGELOG.md` are updated where relevant.
- [ ] No secrets, credentials, real plant IP addresses or production data.
- [ ] New dependencies are pinned and their licenses are noted below.

## Rollback notes

<!-- How can this be reverted safely? -->
