# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Product direction (read first)

Skyfall is a Windows voice + screen assistant: the user says or types what they want, and Skyfall acts in the app under the pointer. **The user experience must be simple. The whole product is four things:**

1. **Talk or type**: one shortcut. Tap it to type, hold it to talk.
2. **Switch modes easily**: one obvious control, one keystroke. No digging through settings.
3. **Response**: a short answer shown near the pointer.
4. **Actions**: Skyfall does the steps in the app, with Stop always within reach.

Anything beyond those four (extra windows, panels, onboarding steps, settings, status chrome) has to justify itself or be removed. Prefer fewer surfaces, fewer words and fewer clicks. Never put a Skyfall surface over the app being worked in. Activity/history opens only when the user asks for it.

## Commands

`dotnet` is at `C:\Program Files\dotnet\dotnet.exe` if it isn't on PATH. Target is .NET 10 (`net10.0-windows10.0.22621.0` for Windows projects).

```powershell
dotnet build Skyfall.slnx                       # build everything (also builds FixtureApp, which integration tests need)
dotnet test Skyfall.slnx                        # all tests
dotnet test tests\Skyfall.Core.Tests            # unit tests only: offline, no screen, ~1 s
dotnet test tests\Skyfall.Core.Tests --filter "FullyQualifiedName~SafetyTests"   # one class
dotnet test tests\Skyfall.Core.Tests --filter "FullyQualifiedName~SafetyTests.MethodName"  # one test
dotnet run --project src\Skyfall.App            # run the app (single instance; `--background` starts in tray)
dotnet run --project tools\Skyfall.FixtureApp   # the test target app, by hand
```

`Skyfall.Windows.Tests` drive the real FixtureApp with capture, UI Automation and input, so they need an interactive desktop. The on-device speech test is opt-in: `SKYFALL_SPEECH_TEST=1` (optionally `SKYFALL_SPEECH_MODEL=large-v3-turbo`, `large-v3`, `parakeet:v3` or `canary:180m-flash`; default: the recommended model); it downloads the model on first run.

Useful environment variables when running the app:
- `SKYFALL_SHOW_IN_CAPTURE=1`: Skyfall's windows are normally excluded from screen capture (so the model never sees them), which also hides them from screenshot tools. Set this for UI checks and screenshots; dev only.
- `SKYFALL_THEME=light|dark`: force a theme instead of following Windows.
- `SKYFALL_UPDATE_FEED=<folder or URL>`: an installed copy checks this Velopack feed instead of GitHub Releases (to test an update without publishing).

To rerun first-run setup, delete `%LOCALAPPDATA%\Skyfall\settings.json`. User data lives in `%LOCALAPPDATA%\Skyfall` (settings, SQLite history, models, logs); API keys are in Windows Credential Manager as `Skyfall:<KEY_NAME>`, never in settings.

## Architecture

Three projects, one process (no Python, no local server):

- **`Skyfall.Core`**: the brain. No Windows APIs; fully unit-testable. Agent loop, command language, safety, model providers, speech-to-text abstractions, stores.
- **`Skyfall.Windows`**: everything touching the OS: screen capture + UI Automation reader (FlaUI), executors, `SendInput` driver and low-level hooks, Credential Manager, WASAPI mic and on-device speech: Whisper (Whisper.net, Vulkan/CUDA) and NVIDIA Parakeet/Canary (sherpa-onnx NuGet, CPU only, int8).
- **`Skyfall.App`**: WPF (+ WPF-UI) shell. `Services/Engine.cs` wires Core and Windows together; `Services/Requests.cs` is the one place requests start from (current mode and its order, consent check, follow-up conversation, recall); the command bar, voice and Activity all call it and listen to its `Starting`/`Finished` events. `Services/Shell.cs` owns tray, shortcut handling (hold = talk, tap = command bar), voice and window lifetimes; `Views/Ambient.cs` holds the pointer-first surfaces: `CommandBar` (input, mic, four-mode switch). Everything after Enter is the companion (`Views/CompanionWindow`: listening, heard words, steps, the answer typed out beside the spark via `Answer()`) plus `InkWindow` drawings that point at elements, with the answer typed under the latest drawing when there is one (`WriteBelowLatest`); there are no result cards, by the user's choice. `PaletteWindow` is "Activity", a timeline opened only from the tray; don't route new behaviour through it.

### Request flow

Text or speech → `InstantCommands` (simple things like "scroll down" run without a model) or the planner → **`AgentRunner`**. The planner model gets a screenshot plus a numbered UI Automation element list (password fields blacked out, never read) and streams back **one command per line**; each line is parsed (`Commands/CommandParser`) and dispatched as soon as it is complete. The loop then looks again, until `done`, a turn/time limit, or stuck-loop detection.

The planner is meant to finish jobs on its own (the user's priority: little or no human involvement). It writes a checklist first with `task add` / `task done N` (`Core/Agent/TaskPlan`), which is fed back every turn; its short reasoning lines are kept in the history. Before accepting `done` the runner pushes back once each for a question asked instead of acting (unless the request was itself a question) and unticked plan steps; after acting, the decision model (the vendor's quick model) checks a fresh screenshot instead of another planner turn. Planning starts on the quick model and moves to the user's chosen model for the rest of a request when it gets hard (`Core/Agent/PlannerRouter`: failing steps, stuck, long plan, many turns, doubted done). Each task logs a timing trace to `skyfall.log`. Screen reads are cut down: settle returns once the app stops drawing, and `SnapshotOptions.MayReuseElements` reuses the last element list when nothing acted and the screen is unchanged; the shortcut press prewarms it (`Engine.Prewarm`). Repeated failures get "try a different approach" nudges before it hands back. Budgets: 20 turns (25 Drive), 8 minutes not counting approval waits. The prompt's GET IT DONE YOURSELF section is the policy; keep new rules consistent with it.

**Single dispatch path, a hard rule:** every command, whatever produced it (planner, instant command, replay, "type it into the app"), goes through `AgentRunner`: `SafetyGate` → approval (`IConfirmationBroker`, the approval pill) → executor. Never call an executor directly. Safety is rules first (`DenyRules`, `RiskVocabulary`), then optionally a small decision model (`ModelDecider`).

Approvals follow a "mixed" policy (the user's choice): a `GateDecision` that asks is either `Critical` or go-ahead, and `AgentRunner` passes that on as `ConfirmRequest.ProceedOnTimeout`. The user wants approvals only for important actions: an element without risk words is allowed outright (`plain-control`), the decider's risk only asks at 0.8+, and an unreadable decider answer falls back to the offline heuristic (never "maximum risk"). Critical (send/submit/save/delete/pay/sign-in/close words via `RiskVocabulary.KindOf`, `save-chord` for Ctrl+S, `close`, `send-chord`, `delete-chord`, `delete-files`, `password-field`, `sensitive-field`, `risky-dialog`, `run-ask`) waits for an explicit Allow and times out to no (`ConfirmSeconds`, default 60). Everything else that asks goes ahead after `AgentOptions.GoAheadCountdown` (8 s) unless cancelled. `Critical` is separate from `AlwaysAsk` (which still means "even with approvals off"). The pill's clock is `Core/Agent/ApprovalCountdown` (hover pauses; only the clock or a click gives yes; Cancel, Esc, Stop and closing are no); `ConfirmWindow`/`ConfirmPresenter` in `Views/Overlays.cs` draw it and never take focus. New risk words must be sorted into a kind in `RiskVocabulary` (a test checks).

`AgentMode` (in `Agent/Contracts.cs`) picks the executor: `DryRun` (show only), `Background` (default, acts through UI Automation, pointer never moves), `Drive` (real mouse/keyboard, off until allowed, user input takes over), `Guide` (points and draws, never acts). Esc twice stops everything in every mode. Drive can also `run "…"` a PowerShell line (`Windows/Actions/ShellRunner`: as the user, no window, no input, 60 s, killed on stop, output fed back as data). `Safety/ShellRules` judges it: the never-type `DenyRules` refuse; deleting/moving/installing/system/registry/network/process changes always ask with the exact command (even with approvals off); read-only commands run; the rest go to the risk check. Other modes refuse `run`. When a Background step fails with `NeedsDrive` and the user has allowed Drive (`AgentOptions.DriveHandoff`, user or voice requests only), `DispatchAsync` shows a go-ahead pill and runs just that command through the Drive executor, then continues in Background. A request is pinned to the app it started in for its whole run (`Core/Agent/TargetLock`, used by `Engine`): neither the user switching apps nor an app Skyfall `open`s moves it; Drive isn't pinned. While locked and covered, `ScreenSource` captures only that app. The UI learns about progress only through `AgentEvent` records. `Core/Agent/ModeIntent` lets a request's wording pick Guide or Dry run for that one request (used in `Requests.RunAsync`); it never picks an acting mode. Voice: `Core/Voice/VoiceActivity` detects speech over the mic level with an adaptive noise floor (start on raw readings with short dips allowed, end on a smoothed level; tuned for noise-suppressed mics that read ~0 in silence, see the opt-in `MicLevelProbe` test); quiet clips are raised (at most 8x) with `AudioClip.Louder` before transcription, only true silence (`AudioClip.SilencePeak`) is dropped, phrases with under `VoiceActivity.MinVoicedMs` of actual voice are ignored, and `SpeechFilter.IsLikelyNoise` drops invented phrases ("Thank you.", "Gracias.", a lone "you") in every voice path; the opt-in `SpeechModelTests` check quiet speech and pure noise end to end; tap-to-talk sends on silence, hold-to-talk on release; on-device speech previews words about once a second (`Engine.InterimTranscriptAsync`, `Microphone.Peek`). On-device models are listed in `Core/Voice/SpeechModels` (pinned Hugging Face revisions with SHA-256 per file; Whisper ids and `models\ggml-<id>.bin` paths must stay as they are, other models get a folder each); `Windows/Voice/LocalSpeech` downloads and loads them behind `ILocalSpeech` (`LocalWhisper`, `LocalSherpa`). `SpeechModels.DefaultFor` recommends Parakeet when the speech language (else the Windows display language) is one of its 25, else Whisper Turbo; `CanaryLanguage` picks Canary's language (setting, then Windows language, then English), and Canary clips over 30 s are cut at pauses (`AudioClip.SplitAtPauses`). Live mode (`Services/LiveVoice`, toggled by double-tapping the shortcut or the tray): mic stays open, `VoiceActivity` cuts phrases, each is transcribed and submitted; talking stops spoken replies, a new phrase stops a running task first, and it switches off after 10 quiet minutes. The companion appears at the pointer on shortcut press (`Appear`), and lands with a green ripple when `TaskVerified` confirms the result (`Landed`).

**AI tools (MCP):** `Services/McpHost.cs` hosts an MCP server in-process with the official C# SDK (`ModelContextProtocol.AspNetCore`). It runs streamable HTTP on 127.0.0.1 (`AiToolsPort`, default 47615) behind a bearer token kept as `Skyfall:MCP_TOKEN`. There is also a current-user named pipe for `Skyfall.exe --mcp-stdio` (handled in `App.xaml.cs` before the single-instance check). It is off until `AllowAiTools` is set (Settings › General) and starts and stops with that setting. Tool logic lives in `Core/Automation/AutomationBridge` (no SDK types, unit-tested). Every call becomes a `Requests.RunAutomationAsync` request with `RequestOrigin.Automation`, so it takes the single dispatch path. AI tools never get Drive (refused by name, and a missing mode while the user is in Drive falls back to Background), get one request at a time ("busy"), and send `act`/`point` as `TaskRequest.Lines`. Keep it that way: never give the bridge a way around `Requests`.

Providers (`Core/Providers`): Anthropic via the official SDK, OpenAI/Gemini/OpenAI-compatible servers via HTTP, and an offline `DemoProvider` that needs no key.

## Releases

Installed copies come from [Velopack](https://velopack.io) (per-user, no admin, quiet updates). How it fits:

- `build\pack.ps1 -Version X.Y.Z` publishes `src/Skyfall.App` self-contained for win-x64 and runs `vpk pack` into `artifacts\Releases` (`SkyfallApp-win-Setup.exe`, full/delta nupkgs, `releases.win.json`). `vpk` is pinned in `.config/dotnet-tools.json`; keep it on the same version as the `Velopack` package in `Skyfall.App.csproj`. A publish-only target (`SkyfallTrimNatives`) drops Whisper's Linux/x86/arm64 natives; CUDA and Vulkan stay (the user chose to keep CUDA).
- The pack id is `SkyfallApp`, never `Skyfall`: Velopack installs to `%LOCALAPPDATA%\<packId>` and deletes that whole folder on uninstall, while `%LOCALAPPDATA%\Skyfall` is user data that must survive.
- `App.Main` (App.xaml is a Page, `StartupObject` is set) runs `VelopackApp.Build().Run()` before WPF, except for `--mcp-stdio` (stdout is protocol only and a bridge launch must never restart into an update). A launch while Skyfall is already running (it only wakes that instance) sets `SetAutoApplyOnStartup(false)`, because Velopack would otherwise stop the running copy mid-task to install a waiting update. The uninstall hook removes the Run value via `Services/LoginItem`, which also points "Start with Windows" at the install's root launcher.
- `Services/Updates.cs` checks the GitHub feed a minute after start and every 12 h, downloads quietly, and only shows the tray line "Restart to update to X"; otherwise Velopack applies it on the next start. No update windows, no setting. Builds from source (`!IsInstalled`) never check.
- Cutting a release: push tag `vX.Y.Z` (`-beta.N` = pre-release). `.github/workflows/release.yml` runs the unit tests (not `Skyfall.Windows.Tests`, which need a desktop), downloads the previous release for a delta, packs, publishes with `vpk upload github`, then renames the installer asset to `Skyfall-Setup.exe` (the README links to `releases/latest/download/Skyfall-Setup.exe`). Builds are unsigned until a `SIGN_PARAMS` secret (signtool arguments) exists. Creating tags, releases or secrets is public: ask first.
- `main` is protected by a ruleset with no bypass: changes go through a pull request with the **Build and test** check (`.github/workflows/ci.yml`) passing, merged by rebase or squash (no merge commits, linear history); force-push and deletion are blocked, and `v*` tags can't be moved or deleted. Start new work on a branch from `origin/main`, which (and local `publish`) holds only the public history; never push branches that carry the older history.
- UIAccess (overlays above Start/Search) is deferred: it needs a trusted-signed exe under Program Files, which the per-user install can't give. Keep `uiAccess="false"` in `app.manifest`.

## UI conventions

- "Night sky and starlight" design: colours live **only** in `src/Skyfall.App/Controls/ThemeTokens.cs` (light and dark defined separately) and are referenced via `DynamicResource`. One warm accent, used only for primary action, selection and focus. No gradients.
- Overlays (companion, ink drawings, approval pill) keep the night palette in both themes.
- Type follows the Windows ramp (12/14/20/28, Segoe UI Variable). Status always has an icon plus words, never colour alone. No text-glyph icons (`XamlIconTests` checks this).
- Errors are shown in plain words with a one-click fix, not stack traces.
