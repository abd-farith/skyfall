## What and why

<!-- What does this change, and what problem does it solve? Link the issue: "Fixes #123". -->

## How it was tested

<!-- Unit tests, the integration tests, or by hand (what you did and saw). Add screenshots for anything visible. -->

## Checklist

- [ ] `dotnet test tests\Skyfall.Core.Tests` passes
- [ ] Every new action goes through `AgentRunner` (safety gate, approval, executor)
- [ ] No new window, panel or setting without a good reason
- [ ] README or CLAUDE.md updated if behaviour changed
