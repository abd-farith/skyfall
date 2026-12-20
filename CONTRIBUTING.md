# Contributing to Skyfall

Thanks for helping. Bug reports, ideas and pull requests are all welcome.

## Before you start

- **Bugs and ideas:** [open an issue](https://github.com/abd-farith/skyfall/issues/new/choose) first. For anything bigger than a small fix, please agree on the approach in the issue before writing code.
- **Security problems:** don't open an issue; see [SECURITY.md](SECURITY.md).
- **Keep it simple.** The whole product is four things: talk or type, switch modes, a short answer near the pointer, and actions with Stop always within reach. New windows, panels, settings or onboarding steps have to justify themselves. Fewer surfaces, fewer words and fewer clicks win.

## Build and test

You need Windows 10 (2004) or later and the .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build Skyfall.slnx                 # build everything
dotnet test tests\Skyfall.Core.Tests      # unit tests: offline, no screen, about a second
dotnet test Skyfall.slnx                  # also the integration tests (need an interactive desktop)
dotnet run --project src\Skyfall.App      # run it
```

The [README](README.md#building-testing-and-developing) and [CLAUDE.md](CLAUDE.md) explain the architecture.

## Ground rules for code

- **One dispatch path.** Every command, whatever produced it, goes through `AgentRunner`: safety gate, then approval, then executor. Never call an executor directly, and never give a new feature a way around it.
- **Safety words have a kind.** A new risk word in `RiskVocabulary` must be sorted into a kind (a test checks this).
- **Core stays testable.** `Skyfall.Core` has no Windows APIs. Put OS work in `Skyfall.Windows` and UI in `Skyfall.App`.
- **UI conventions.** Colours live only in `Controls/ThemeTokens.cs` (light and dark), one warm accent, no gradients, and the Windows type ramp. Status always has an icon and words, never colour alone. No text-glyph icons.
- **Errors in plain words**, with a one-click fix where possible, never a stack trace.
- Add or update unit tests for behaviour you change.

## Pull requests

- Keep a pull request to one feature or fix, with one commit per feature. Write commit subjects in the `type(scope): summary` style used in the history (`feat`, `fix`, `docs`, `build`, `ci`, `chore`).
- Say what changed, why, and how you tested it. Screenshots help for anything visible (start Skyfall with `$env:SKYFALL_SHOW_IN_CAPTURE = "1"`, or its windows are hidden from screenshots).
- CI (**Build and test**) must pass. `main` only changes through pull requests, merged by rebase or squash.
- Releases are cut by the maintainer by tagging `vX.Y.Z`.

By contributing you agree that your work is released under the project's [MIT license](LICENSE), and to follow the [code of conduct](CODE_OF_CONDUCT.md).
