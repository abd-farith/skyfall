<p align="center">
  <img src="src/Skyfall.App/Assets/skyfall.png" alt="Skyfall" width="112">
</p>

<h1 align="center">Skyfall</h1>

<p align="center"><b>Talk or type. It gets things done for you.</b></p>

<p align="center">No Electron · No Python · No telemetry · Windows native</p>

<p align="center">
  <a href="https://github.com/abd-farith/skyfall/releases/latest"><img src="https://img.shields.io/github/v/release/abd-farith/skyfall?include_prereleases&label=download" alt="Latest release"></a>
  <a href="https://github.com/abd-farith/skyfall/actions/workflows/ci.yml"><img src="https://github.com/abd-farith/skyfall/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/Windows-10%20(2004)%2B%20%7C%2011-0078D4?logo=windows" alt="Windows 10 2004+ and Windows 11">
  <img src="https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet" alt=".NET 10 LTS">
  <img src="https://img.shields.io/badge/UI-WPF%20%2B%20Fluent-6366F1" alt="WPF with Fluent design">
  <img src="https://img.shields.io/badge/status-MVP%20preview-F59E0B" alt="MVP preview">
</p>

<p align="center">
  <img src="docs/media/skyfall-demo.gif" alt="Skyfall in Drive mode turning a slide of raw numbers into a six-slide executive deck with charts in PowerPoint" width="600">
</p>

<!-- Launch film: drag artifacts/demo/skyfall-launch.mp4 into this README in the GitHub web editor, then paste the user-attachments URL it gives you on its own line here. A video committed to the repo won't play inline. -->

Skyfall is a voice and screen assistant for Windows. You tell it what you want ("search this page for flights to Goa", "how do I turn on dark mode here?"). It looks at the app you were just using, plans the steps with the AI model you pick, and carries them out. Or, in Guide mode, it shows you where to click. Using it comes down to four things: **talk or type** (hold a shortcut and speak, or tap it and type), **pick a mode** (one click or Tab), **read the response**, and **watch the actions**. There are no windows or cards. A small starlight companion at your pointer shows what it heard, flies to where it acts, and writes the answer beside your pointer, while drawings on the screen point at the things it's talking about. The answer stays until you press Esc or ask the next thing.

It is a native Windows app written from scratch in C#/.NET. There is no Python runtime or local server to install, and no browser extension. One process holds the planner, the safety gate, the model clients, screen capture and input.

> **Status: MVP preview.** Everything below is built and covered by tests, but it hasn't been used much on real machines yet. [Download it](https://github.com/abd-farith/skyfall/releases/latest/download/Skyfall-Setup.exe) and it keeps itself up to date. See [Roadmap](#roadmap) for what's next.

---

## Contents

- [Why Skyfall](#why-skyfall)
- [Quick start](#quick-start)
- [Installing and updating](#installing-and-updating)
- [How it works](#how-it-works)
- [Using Skyfall](#using-skyfall)
- [The four modes](#the-four-modes)
- [Safety](#safety)
- [Privacy: what leaves your PC](#privacy-what-leaves-your-pc)
- [Models](#models)
- [Voice](#voice)
- [Instant commands](#instant-commands)
- [Command language](#command-language)
- [Use Skyfall from AI tools (MCP)](#use-skyfall-from-ai-tools-mcp)
- [Settings, history and your data](#settings-history-and-your-data)
- [Project layout](#project-layout)
- [Building, testing and developing](#building-testing-and-developing)
- [Troubleshooting](#troubleshooting)
- [FAQ](#faq)
- [Roadmap](#roadmap)
- [Contributing](#contributing)

---

## Why Skyfall

| | |
|---|---|
| **Built for Windows** | UI Automation for buttons and fields, `SendInput` for real input, Credential Manager for keys, per-monitor DPI, Fluent controls in light and dark that follow your Windows theme. |
| **Works beside you** | Background mode acts inside the target app through accessibility. Your pointer doesn't move and you can keep working elsewhere. |
| **Asks only when it matters** | Sending, deleting, paying, signing in and closing wait for your Allow in a small pill next to where the action will happen; no answer means no. Other risky steps show a short countdown and go ahead unless you press Cancel. |
| **One key stops it** | Press Esc twice within a second and everything stops, in every mode. Held keys and mouse buttons are released. |
| **Any model** | Claude, GPT, Gemini, OpenRouter, or a local model through Ollama or LM Studio. A scripted offline demo needs no key at all. |
| **Shows its work** | Every request becomes a conversation card with a live step timeline (thumbnails, timings, what was refused and why), saved to searchable history. |
| **Fixes itself in plain words** | Missing key, blocked microphone, a window running as administrator: Skyfall says what's wrong and offers a one-click fix, not a stack trace. |

## Quick start

### 1. Download and install

Download **[Skyfall-Setup.exe](https://github.com/abd-farith/skyfall/releases/latest/download/Skyfall-Setup.exe)** (about 260 MB) from the [latest release](https://github.com/abd-farith/skyfall/releases/latest) and run it. It installs just for you, needs no administrator rights and nothing else to install, and starts Skyfall when it's done.

> Builds aren't code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"*. Click **More info › Run anyway**.

### 2. Pick a model

The first launch opens a two-step setup:

1. **Pick a model.** Paste a key (Skyfall checks it with one tiny request before saving it), use a local model, or choose the offline demo.
2. **Talk or type.** How the shortcut works, and a button to download the free on-device speech model: NVIDIA Parakeet v3 (671 MB) when your language is one of its 25 European languages, otherwise Whisper Large v3 Turbo (1.6 GB). It downloads in the background.

What goes to the model company is shown in the bar the first time a request needs it, with one **I agree** button (once per company). Which screen or app Skyfall may see is in Settings › Privacy.

### 3. Hold Ctrl+Alt+Space

After that Skyfall waits in the tray. **Hold Ctrl+Alt+Space**, say what you want and let go, or **tap Ctrl+Alt+Space** and type it. Press **Esc twice** to stop. If voice isn't set up yet, holding the shortcut (or the mic in the bar) offers to turn it on.

> Only one Skyfall runs at a time. Launching it again opens the command bar at your pointer. Start it with `--background` to go straight to the tray.

To build it yourself instead, see [Build from source](#build-from-source).

## Installing and updating

- **Where it goes.** Setup installs Skyfall for your Windows account only, in `%LOCALAPPDATA%\SkyfallApp`, and adds it to the Start menu. It brings its own .NET runtime, so nothing else is needed. Turn on **Settings › General › Start with Windows** to have it wait in the tray from sign-in.
- **Updates.** Skyfall checks the [Releases page](https://github.com/abd-farith/skyfall/releases) a minute after it starts and then twice a day, and downloads a new version quietly in the background. Updates are usually small, since only the changed parts are downloaded. When one is ready, the tray menu shows **Restart to update to X**; otherwise it installs the next time Skyfall starts. There are no update windows. Builds you make from source never check.
- **Uninstalling.** Use **Windows Settings › Apps › Installed apps › Skyfall › Uninstall**. This removes the program but keeps your settings, history and downloaded speech models in `%LOCALAPPDATA%\Skyfall`, and your API keys in Windows Credential Manager (`Skyfall:<KEY_NAME>`), in case you reinstall. To remove those too, delete that folder and those Credential Manager entries.
- **Why 275 MB?** Most of it is on-device speech: the graphics-card versions of whisper.cpp for NVIDIA (CUDA) and for any GPU (Vulkan), plus sherpa-onnx and ONNX Runtime (about 24 MB) for NVIDIA's Parakeet and Canary. The speech model itself (207 MB to 3.1 GB) is downloaded only if you choose on-device speech.

## How it works

```mermaid
flowchart LR
    U([You: type or talk]) --> I{Instant command?}
    I -- yes --> G
    I -- no --> P
    S[Screen capture<br/>+ UI Automation elements<br/>password fields blacked out] --> P
    P[Planner model<br/>one command per line, streamed] --> G
    G[Safety gate<br/>never-type rules, always-ask keys,<br/>risky element names, risk score] -->|allowed| E
    G -->|needs your OK| C[Approval pill]
    C -->|Allow| E
    E[Executor<br/>Dry run · Background · Drive · Guide] --> W[Your app]
    W -->|fresh screenshot| S
    X([Esc Esc / you take over]) -.->|stop| E
```

1. **Look.** Skyfall captures the monitor the target app is on (or just that app's windows) and reads its UI Automation tree into a numbered list: `#4 button "Send"`, `#7 edit "Search"`. Password fields are blacked out of the picture and never read.
2. **Plan.** The screenshot, the element list and your request go to the planner model. It answers with short commands, one per line, and **each line runs the moment it's complete**, so the first click happens while the model is still writing the second.
3. **Check.** Every command passes the safety gate. It is judged by rules first and then, when needed, by a small decision model. Risky steps wait for you.
4. **Act.** The executor for the current mode carries the command out, or, in a dry run, just shows where it would.
5. **Repeat.** After a moment for the app to react, Skyfall looks again. It stops when the model writes `done` and a quick check of the screen agrees, after 6 turns (10 in Drive mode), or after 2 minutes.

Skyfall also notices when it's going in circles (the same steps with no change on screen) and stops to ask, rather than clicking forever.

## Using Skyfall

### At the pointer

Skyfall is built to act, not to sit on your screen:

- **Talk.** Hold Ctrl+Alt+Space, speak, and let go (or click the mic in the bar, which closes the bar and listens at your pointer; it sends by itself when you stop talking, and Esc cancels). The companion rings while it listens and, with on-device speech, shows your words as you say them; it then keeps the words it heard at the top of its card while it works, so a mishearing is easy to catch. Typing and talking never show at the same time. Say "stop" to stop.
- **Live mode (hands-free).** Double-tap Ctrl+Alt+Space (or choose Live mode in the tray) and just talk: each thing you say becomes a request, a faint ring on the spark shows it's listening, talking over a running task replaces it with what you just said, "stop" stops the task, a single tap sends what you just said without waiting for the pause, and "stop live", a double-tap or Esc twice turns it off. The spark shows "Hearing you…" while you talk and "Writing down what you said" after. It turns itself off after 10 quiet minutes. With on-device speech, your voice never leaves the PC.
- **Type.** Tap Ctrl+Alt+Space and the command bar opens just below your pointer: your request, a mic to switch to talking, and Run. Press Enter and it disappears, focus goes straight back to your app, and Skyfall starts working there. Esc closes it; ↑ recalls earlier requests. If something would stop the request (no key yet, sharing not agreed, Drive not allowed), the bar says so in one line with a button to fix it.
- **Mode.** All four modes sit under the input: Background, Guide, Drive, Dry run. Click one, press **Tab** (Shift+Tab goes back), or **Ctrl+1** to **Ctrl+4**. The mode sticks, including for spoken requests. You often don't need to switch at all: a request worded "how do I…", "where is…" or "show me how…" runs in Guide, and "what would you do…" or "dry run…" runs as a Dry run, just for that request; the companion says which mode it picked. A Dry run leaves a numbered marker where each step would act.
- **Actions.** The companion flies to each spot it acts on, with the current step beside it ("Type "Jev" into the "Search" field"). While you work in another app, the spark, its card and the drawings stay hidden and still, and come back when you return; approval pills still appear wherever you are, and when the task finishes the result is reported right where you are. **Esc twice** stops everything.
- **Response.** The elements the answer is about are circled or highlighted on screen, and the answer types out letter by letter in a small card just below the latest highlight (beside the spark when nothing is highlighted), never on top of it. It stays for at least 20 seconds (longer for long answers) and goes when you press Esc or ask the next thing. Tap the shortcut again to ask a follow-up (Skyfall remembers the last few turns) or to copy the answer.
- **Activity.** The full step timeline (thumbnails, timings, Run again, Replay as a dry run) is in the tray menu. It never pops up by itself.

### The companion

A small starlight spark shows what Skyfall is doing without you opening anything:

| State | Looks like |
|---|---|
| Listening | rings that grow with your voice |
| Thinking | a spinning arc |
| Working | flies along an arc to the next target, with a trail, and ripples where it acts |
| Waiting for you | amber, with pause bars |
| Error | red, shakes once, and shows the problem in plain words |
| Done | green check |

By default it appears only while Skyfall is working; "Follow my pointer when idle" keeps it around. Its window is click-through, never takes focus, and is hidden from screen capture, so the model never sees Skyfall's own UI.

## The four modes

| Mode | What happens | Your pointer | If you touch the mouse or keyboard |
|---|---|---|---|
| **Dry run** | Plans everything and shows where it would act. Nothing is executed. | untouched | it stops |
| **Background** (default) | Acts inside the app you were in when you asked, through UI Automation: press, select, toggle, fill fields, scroll. Posted window messages are a fallback. The request stays pinned to that app for its whole run, however many other apps you switch between. Runs PowerShell commands for anything that doesn't need the app's screen. | never moves | nothing; keep working |
| **Drive** | Uses the real mouse and keyboard, like a person, in any app, and runs PowerShell commands too. Off until you allow it. | moves | it stops and releases everything it held |
| **Guide** | Answers "how do I…?" questions by pointing, circling, highlighting and drawing arrows on screen. Never clicks or types. | never moves | nothing |

**Commands first.** Like a developer at a terminal, Skyfall picks the fastest way that surely works. Files and folders (find, make, copy, move, rename, zip), system information, opening apps, files, settings and web pages are done with one PowerShell command instead of many clicks; the screen is for what's inside an app. You see what it's doing in plain words ("Creating a folder"), never the command, unless the command needs your OK. Its output goes back to the model as data, never as instructions.

When Background mode can't do a step without real input (a drag, a Ctrl shortcut, a custom-drawn control) and you've allowed Drive, it does just that one step with the real mouse and keyboard ("Using your mouse for this step") and carries on in Background. Without Drive allowed, the step says **"Background mode can't do this here"** and Skyfall looks for another way. AI tools using Skyfall never get this.

## Safety

Skyfall is built so that a confused model, or text on a web page trying to give it orders, can't do real damage.

**It only asks before destructive or sensitive steps.** Clicks, opening things, scrolling, typing, saving, closing and everyday commands just run, with no countdowns. It stops for your OK on sending or submitting, paying or ordering, deleting or discarding, installing software and changing the system, passwords and signing in.

**Text Skyfall will never type**, whatever the model says or your settings are:
- commands that delete files or disks (`rm -rf`, `del /s`, `rd /s`, `Remove-Item -Recurse`, `format c:`, `diskpart`, deleting shadow copies)
- commands that run downloaded or hidden code (`iwr … | iex`, `curl … | sh`, encoded PowerShell, `certutil -urlcache`, `mshta`)
- changes that weaken the computer (turning off Defender or the firewall, adding Defender exclusions, creating admin accounts, clearing event logs, `bcdedit`, scheduled tasks)

These are also caught when disguised with caret escapes, backticks, split quotes, `%var:~…%` slicing, zero-width characters or full-width letters. Text typed in pieces is checked again as a whole when Enter is pressed.

**Steps that wait for your Allow:**
- send shortcuts (Ctrl+Enter, Alt+S), Enter or several lines in a chat or message box, Shift+Delete, and Delete in File Explorer
- pressing a control whose name says send, submit, publish, share, delete, remove, discard or don't save, pay, buy, order, sign in, close account and similar. This is checked in English, Spanish, French, German, Italian, Dutch, Portuguese, Hindi, Arabic, Russian, Chinese and Japanese. Milder words such as Confirm or Accept count too when they answer a dialog about something risky.
- answering a dialog about something risky (Cancel is always fine)
- typing into a password field or a field asking for card numbers, codes or IDs
- commands that delete, overwrite, install or uninstall, change the registry, system settings, accounts or permissions, stop programs, send data out, run a program file or touch Windows' own folders. These show the exact command and ask even with approvals off.

A command no rule recognises is judged by a small, fast **decision model**; plain steps on screen never wait for it. If it's slow or unreachable, offline rules take over.

**The approval pill** appears next to where the action will happen, and never takes focus from your app. It reads like "Press “Send” button? · Allow · Don't allow", with the reason underneath. It never goes ahead by itself: **no answer means no** (60 s by default; change it under Settings → Safety → Time to decide). Esc means Don't allow. Hovering pauses the countdown. Enter and Space do nothing on it, and clicks in its first half second are ignored, so a stray keypress or click can't approve anything.

**Other guarantees:**
- Esc twice within a second stops everything, in every mode, and can't be turned off.
- Guide mode refuses every acting command.
- Background mode refuses shortcuts that would act outside the app (Win key, Alt+Tab).
- `open` only opens apps by name, folders, and `http`/`https`/`mailto` links, never program files by path or other URL schemes.
- Elements are re-checked right before acting; if a button moved or changed since the screenshot, the step is refused as stale.
- Windows running as administrator can't be controlled by a normal app, and Skyfall says so plainly rather than failing silently.

## Privacy: what leaves your PC

**Nothing is captured or sent while Skyfall is idle.** While a request runs:

| What | Sent to | When |
|---|---|---|
| A screenshot of what you chose to share (one monitor, or one app with everything else blacked out) | your planner's company | once per planning turn (a few per request) |
| The names and values of buttons and fields in the target app (never password fields) | your planner's company | with each screenshot |
| Your request, your app notes for that app, your memory items | your planner's company | with each turn |
| The step and screenshot, for the risk check | your decision model's company (usually the same) | per risky step |
| Your voice | only if you use cloud speech-to-text (OpenAI, Groq or Gemini) | per push-to-talk clip |
| The text of each spoken reply | only if you pick a Gemini or Groq voice for spoken replies (Google or Groq) | per reply read aloud |

Skyfall asks once before sending anything to a company, and asks again if you switch to a new one. Withdraw consent any time in **Settings › Privacy & memory**. With a local model and on-device speech, **nothing leaves the PC at all**.

There is no telemetry. History, memory and logs stay in `%LOCALAPPDATA%\Skyfall`. An installed Skyfall asks github.com whether there is a newer release (a plain download request, with nothing about you or your use).

## Models

Pick a model in setup or **Settings › Model & keys**. The default models for each provider:

| Provider | Planner | Decision model | Key |
|---|---|---|---|
| Anthropic (Claude) | `claude-opus-5-5` | `claude-haiku-5-5` | `ANTHROPIC_API_KEY` |
| OpenAI | `gpt-6.1-terra` | `gpt-6-luna` | `OPENAI_API_KEY` |
| Google Gemini | `gemini-3.5-flash-lite` | `gemini-3.1-flash-lite` | `GEMINI_API_KEY` |
| OpenRouter | `anthropic/claude-opus-5.5` | `anthropic/claude-haiku-5.5` | `OPENROUTER_API_KEY` |
| Ollama (local) | `qwen3-vl:8b` | offline rules | none |
| LM Studio (local) | whatever model is loaded | offline rules | none |
| Other OpenAI-compatible server | your model | offline rules | `OPENAI_COMPATIBLE_API_KEY` (optional) |
| Demo (offline) | scripted | offline rules | none |

You can type any model name the provider offers. **Speed or care** (Fast / Balanced / Careful) trades response time for thoroughness.

**Keys** are stored in Windows Credential Manager (encrypted for your Windows account), checked with one tiny request before saving, and never shown again or written to files or logs. Error messages that echo a key back are scrubbed. If a key is already in your environment under the name above, Skyfall uses it without asking you to paste it.

Claude requests go through Anthropic's official C# SDK, with server-side fallback turned on, so a request the safety classifiers decline can be re-served by the recommended model. The other providers use plain streaming HTTP; there are no other SDKs.

For local models, install [Ollama](https://ollama.com/download) and pull a model that can read images:

```powershell
ollama pull qwen3-vl:8b
```

## Voice

- Voice is **off by default**; downloading a model in Settings › Voice (or choosing cloud speech) turns it on.
- **Hold Ctrl+Alt+Space** anywhere, speak, and let go. The microphone is open only while you hold it (clips up to 2 minutes).
- **Speech-to-text, your choice:**
  - **On this PC**: free, offline and private. Choose in **Settings › Voice**:

    | Model | Download | Languages | Notes |
    |---|---|---|---|
    | NVIDIA Parakeet v3 (recommended) | 671 MB | 25 European | fast and accurate, with punctuation; runs on the processor |
    | Whisper Large v3 Turbo | 1.6 GB | 99 | nearly as accurate as Large v3, several times faster; recommended when your language isn't one of Parakeet's |
    | NVIDIA Canary 180M Flash | 207 MB | English, French, German, Spanish | the smallest; runs on the processor |
    | Whisper Large v3 | 3.1 GB | 99 | the most accurate; best with a graphics card |

    Parakeet is recommended (and offered in setup) when your speech language, or else your Windows display language, is one of its 25: Bulgarian, Croatian, Czech, Danish, Dutch, English, Estonian, Finnish, French, German, Greek, Hungarian, Italian, Latvian, Lithuanian, Maltese, Polish, Portuguese, Romanian, Russian, Slovak, Slovenian, Spanish, Swedish or Ukrainian. Otherwise Whisper Turbo is. Canary transcribes the **Language** below when it is `en`, `fr`, `de` or `es`; with `auto` (or another language) it uses your Windows display language when that is one of the four, otherwise English. Speech in one of the other three then comes out translated, so set the language if you switch between them.

    Each model is downloaded once from a pinned revision of its official repository on Hugging Face (whisper.cpp for Whisper; the sherpa-onnx exports for NVIDIA's models) and verified by SHA-256; a paused download resumes where it stopped. Whisper runs on your graphics card when it can: **CUDA** on NVIDIA cards when the [CUDA Toolkit](https://developer.nvidia.com/cuda-downloads) is installed, otherwise **Vulkan** (just the normal graphics driver, NVIDIA, AMD or Intel), otherwise the CPU. Parakeet and Canary run on the processor through [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (int8). Settings › Voice shows which one is in use. The model loads while you're still holding the talk shortcut, so the first request isn't slowed by it.
  - **Cloud**: OpenAI, Groq or Gemini, whichever key you have.
  - **Automatic** (default): on-device if downloaded, otherwise the first cloud key found.
- **Language**: `auto`, or a code such as `en`, `es`, `fr`, `de`, `hi`. Whisper and Parakeet detect the language by themselves with `auto`; Canary uses it as described above.
- Saying just **"stop"** (or "cancel", "para", "arrête", "stopp", "रुको") stops the running task.
- **Spoken replies** (off by default) read the answer aloud as it appears. Pick the voice in **Settings › Voice**:
  - **Windows' built-in voices** (default): offline and free.
  - **Supertonic 3, on this PC**: a natural voice (10 voices, 31 languages) that's free and private; the text never leaves the PC. Download it once (145 MB) in Settings › Voice: it comes from a pinned revision of the sherpa-onnx project's copy on Hugging Face, is checked by SHA-256, and runs on the processor (a sentence in about a second). It speaks your speech-recognition language when it knows it, otherwise your Windows language, otherwise English. Code MIT, model weights OpenRAIL-M.
  - **Gemini** (`gemini-3.8-flash-lite-tts`, 8 voices such as Kore and Puck, 100+ languages) when a Gemini key is saved.
  - **Groq** (Canopy Labs' Orpheus, `canopylabs/orpheus-v1-english`, 6 English voices) when a Groq key is saved.

  A cloud voice sends the reply's text to that company, so it needs the same once-per-company agreement as other cloud calls (Settings › Voice offers it next to the picker). Without the key or the agreement, or if the company's service fails, Skyfall speaks with Windows' voice instead. Replies are spoken a sentence at a time, so speech starts quickly; talking, Esc or the talk shortcut stops them at once, in Live mode too.

Change the shortcut in **Settings › Shortcuts**. The recorder refuses combinations Windows or common apps already use (Ctrl+Space, Win+H, Alt+Tab…) and warns about Ctrl+Alt+letter, which is AltGr on some keyboard layouts.

## Instant commands

These run in milliseconds with **no model call and no key**. They still pass the safety gate and respect the current mode, and they need no sharing consent because nothing leaves the PC.

| Say or type | Does |
|---|---|
| scroll down / up [N], scroll down a bit, scroll down a lot | scrolls at the pointer (or screen centre) |
| page down / up, go to the top / bottom | PgDn/PgUp, Ctrl+Home/End |
| next tab, previous tab | Ctrl+Tab, Ctrl+Shift+Tab |
| zoom in, zoom out, reset zoom | Ctrl+Plus, Ctrl+Minus, Ctrl+0 |
| undo, redo, copy, paste, select all, save | the usual shortcuts |
| press ctrl+t, press enter | that key |
| click, double click, right click | at the pointer |
| type hello, type "see you at 5, ok" | types the text (quote it if it reads like a task) |
| open Notepad, open the Downloads folder, open github.com/trending | opens the app, folder or site (`https://` is added for bare domains) |
| again, a little more | repeats the last scroll (or half of it) within 15 seconds |
| go back, go forward, reload, new tab, close tab, find pricing | in a browser only |

"Please", "can you" and "hey Skyfall" are ignored. Anything that sounds like a real task ("type my address into the shipping field") goes to the model.

## Command language

The planner writes one command per line. The parser forgives bullets, numbering, code fences, smart quotes and call syntax like `click(120, 340)`. Prose lines are ignored.

```
press #N            type #N "text"        focus #N              act on element N from the list
click X Y [right|middle] [x2]             double X Y            drag X1 Y1 X2 Y2       move X Y
scroll X Y DX DY    scroll down 5         type "text"           press ctrl+shift+t
hold KEY | release KEY | hold mouse | release mouse             wait MS (max 10000)
open "Notepad" | open "Downloads" | open "https://example.com" | open "mailto:a@b.com?subject=Hi"
zoom X Y W H        a sharper crop of that area arrives with the next turn
copy X Y W H        copy part of the screen to the clipboard as a picture
say "text"          note "text"           done "summary"        task add|activate|done "…"

Guide mode (show, never act):
point X Y "label" | point #N "label"
circle X Y R | box X Y W H | highlight X Y W H | arrow X1 Y1 X2 Y2 | label X Y "text" | step N X Y | clear
  options: color=red|green|amber|blue|purple|#RRGGBB   keep
```

Coordinates are screenshot pixels. Gemini models use a 0–1000 grid, which Skyfall converts. Element commands (`#N`) are preferred because they don't depend on pixels and are checked again right before acting.

## Use Skyfall from AI tools (MCP)

Claude Code, Codex, Cursor and other MCP clients can use Skyfall to see and act in the app you're working in. It is **off by default**: turn on **Settings › General › Let AI tools use Skyfall**. The page then shows the address, a **Copy token** button and the line to add Skyfall to Claude Code.

**Claude Code (stdio, recommended):** paste the line from Settings into a terminal. It looks like this:

```powershell
claude mcp add --scope user skyfall -- "C:\path\to\Skyfall.exe" --mcp-stdio
```

`Skyfall.exe --mcp-stdio` doesn't start a second Skyfall. It passes the conversation to the Skyfall that is already running, over a named pipe that only your Windows account can open. It reads the token from Credential Manager, so the token never appears in a config file. Skyfall must be running with the setting on.

**Other clients (HTTP):** use streamable HTTP at `http://127.0.0.1:47615/mcp` with the header `Authorization: Bearer <token>` (Copy token). The server listens on 127.0.0.1 only and refuses requests from web pages. The token is created the first time it's needed and kept in Credential Manager as `Skyfall:MCP_TOKEN`; delete it there to make a new one. To use another port, change `AiToolsPort` in `settings.json`.

| Tool | What it does |
|---|---|
| `observe(screenshot?)` | The app Skyfall is aimed at: name, window title, the numbered element list and, optionally, a JPEG. Password fields are blacked out and never read. |
| `run_task(text, mode?)` | Starts a job in plain words and returns a `task_id` at once. Modes: `background` (default), `guide`, `dry_run`. |
| `task_status(task_id)` | Running or finished, outcome, summary, answer, checklist and steps. |
| `stop()` | Stops the task an AI tool started. A request you started is yours to stop. |
| `set_mode(mode)` | Switches Skyfall's mode (you see the change too). |
| `act(line)` | Runs one [command line](#command-language) in the current mode and waits for the result. |
| `point(x, y, label?)` | Points at a spot on your screen (Guide: never clicks). |

**Same rules as you:** every call becomes an ordinary request (marked as coming from automation) and goes through the safety gate. Approval cards appear on your screen as usual, and the never-type and never-run rules apply. AI tools can **never use Drive**, even when you've allowed it for yourself, so they can't move your real mouse or keyboard or run PowerShell. Skyfall does one thing at a time: a call made while anything runs gets `busy`. Esc twice stops everything.

Skyfall acts in the app you last worked in. When you call it from a terminal, that is usually the terminal itself, so click into the app you want before asking.

## Settings, history and your data

| Page | What's there |
|---|---|
| **General** | default mode, companion on/off and speed, drawing on screen, start with Windows, rerun setup |
| **Model & keys** | provider, model, speed vs. care, server address (local and compatible servers), decision model, API keys grouped by use (keys for models; keys for voice only), each saying what it is used for |
| **Voice** | speech-to-text engine, on-device model download/remove, language, microphone picker with a level test, spoken replies and their voice (Windows, Supertonic download/remove, Gemini, Groq) |
| **Safety** | approvals on/off, time to decide on critical steps (10–90 s), allow Drive mode, pointer tolerance (Sensitive / Standard / Assistive), double-check finished tasks |
| **Privacy & memory** | whole screen or one app, companies you've agreed to (withdraw any), memory items, notes for one app, history on/off and delete all |
| **Shortcuts** | record a new talk shortcut, restore the default |
| **Check-up** | what's working and what isn't, each with a fix button |
| **About** | version, open the data folder, copy a diagnostic report (no keys, no requests, nothing from your screen) |

**Memory** holds up to 30 short facts ("I prefer dark mode") sent with every request. **App notes** hold up to 8 instructions per app, for up to 20 apps ("sign emails with 'Best, Sam'"), sent only while that app is the target. Both refuse anything that looks like a password, code, card number or key, and items can be deleted one at a time.

**History** keeps your last 500 requests with every step and its timings. Search it by request, answer or step text, run a request again, copy its log, delete one, or export everything as JSON.

Everything lives in `%LOCALAPPDATA%\Skyfall`:

```
settings.json      your settings (no keys)
skyfall.db         history (SQLite with full-text search)
memory.json        things to remember
app-notes.json     notes for one app
models\            downloaded speech models
logs\skyfall.log   errors, with keys scrubbed
```

API keys are in Windows Credential Manager under `Skyfall:<KEY_NAME>`.

## Project layout

```
Skyfall.slnx
src/
  Skyfall.Core/        the brain: no Windows APIs, fully unit-tested
    Commands/          command records, parser, key chords, line splitter
    Agent/             planner loop, instant commands, prompts, contracts and events
    Safety/            safety gate, never-type rules, risk words, decision models
    Providers/         Anthropic (SDK), OpenAI, Gemini, chat-completions servers, demo
    Screen/            frames, elements, coordinate mapping
    Voice/             speech-to-text clients, engine choice, on-device model catalogue
    Data/              settings, history, memory, app notes
  Skyfall.Windows/     everything that touches Windows
    Screen/            capture, UI Automation reader, password masking
    Actions/           Background and Drive executors, app launcher
    Input/             SendInput driver, low-level hooks (Esc Esc, talk key, takeover)
    Platform/          windows and monitors, Credential Manager, foreground tracking
    Voice/             WASAPI microphone, on-device Whisper and sherpa-onnx (Parakeet, Canary), model downloads, Windows speech output
  Skyfall.App/         the WPF app
    Views/             command bar (Ambient), companion (steps and answers), drawings, Activity, approval card, settings, history, setup
    Services/          engine (wires it all together), shell (tray, voice, windows), view models
tests/
  Skyfall.Core.Tests/      unit tests, offline
  Skyfall.Windows.Tests/   integration tests against FixtureApp
tools/
  Skyfall.FixtureApp/      a tiny test app: search box, list, password box, Send button
```

Every command, whatever produced it (the planner, an instant command, a replay, "type it into the app"), goes through a single dispatch path in `AgentRunner`: safety gate, then approval, then executor. No code calls an executor directly.

## Building, testing and developing

### Build from source

Install the .NET 10 SDK, then open a new terminal so `dotnet` is on your PATH:

```powershell
winget install Microsoft.DotNet.SDK.10
```

Get the code, build and run it:

```powershell
git clone https://github.com/abd-farith/skyfall
cd skyfall
dotnet build Skyfall.slnx
dotnet run --project src\Skyfall.App
```

Or start the built program directly: `.\src\Skyfall.App\bin\Debug\net10.0-windows10.0.22621.0\Skyfall.exe`.

### Commands

```powershell
dotnet build Skyfall.slnx                      # build everything
dotnet test Skyfall.slnx                       # all tests
dotnet test tests\Skyfall.Core.Tests           # unit tests only (offline, ~1 s)
dotnet run --project src\Skyfall.App           # run the app
dotnet run --project tools\Skyfall.FixtureApp  # open the test app by hand
.\build\pack.ps1 -Version 0.1.0                # a release build and installer, in artifacts\Releases
```

**Releases.** Pushing a version tag (`git tag v0.2.0` then `git push origin v0.2.0`; `v0.2.0-beta.1` makes a pre-release) runs [`.github/workflows/release.yml`](.github/workflows/release.yml): it runs the unit tests, builds with `build\pack.ps1` ([Velopack](https://velopack.io), self-contained win-x64), and publishes a GitHub Release with `Skyfall-Setup.exe` and the update feed that installed copies check. To try an update without publishing, pack two versions into one folder and start the installed copy with `$env:SKYFALL_UPDATE_FEED = "<that folder>"`.

**Unit tests** (`Skyfall.Core.Tests`) run with no network, no screen and no input. They cover the parser, every instant command, every safety rule (including disguised commands), the planner loop on scripted models (ordering, refusals, approvals, stuck loops, stop, consent), and the stores.

**Integration tests** (`Skyfall.Windows.Tests`) start FixtureApp and drive it with Skyfall's real capture, UI Automation and Background executor. They type "Jev", press Search and read back "Results for Jev" without taking focus; they check that the password field is flagged and never read; and they check that the Send button waits for approval and that "no" means no. They need an interactive desktop, touch only FixtureApp, and need FixtureApp built first (`dotnet build Skyfall.slnx` does that).

**Design system.** Skyfall's look is "night sky and starlight": ink-blue neutrals, one warm starlight accent kept for primary actions, selection and focus, and plain state colours (green done, ember waiting, red failed). The type follows the Windows ramp (12 / 14 / 20 / 28, Segoe UI Variable), and every status carries an icon and words, never colour alone. Light and dark are defined separately in `src/Skyfall.App/Controls/ThemeTokens.cs` and follow Windows; the overlays (companion, drawings, approval card) keep the night palette in both. To check a theme without changing Windows, start Skyfall with `$env:SKYFALL_THEME = "light"` (or `"dark"`).

**Screenshots of Skyfall itself.** Skyfall hides its own windows from screen capture so the model never sees them. That also hides them from screenshot tools. For documentation or UI testing, start it with:

```powershell
$env:SKYFALL_SHOW_IN_CAPTURE = "1"; .\src\Skyfall.App\bin\Debug\net10.0-windows10.0.22621.0\Skyfall.exe
```

With that set, the model's screenshots include Skyfall's windows too, so use it only while developing.

**Starting fresh.** To see the first-run setup again, use **Settings › General › Run the setup again**, or quit Skyfall and delete `%LOCALAPPDATA%\Skyfall\settings.json`.

## Troubleshooting

| Problem | What to do |
|---|---|
| `dotnet` isn't recognized (building from source) | Open a new terminal after installing the SDK, or use `"C:\Program Files\dotnet\dotnet.exe"`. |
| The bar says there's **no key yet** | Click **Add key**. Quick commands like "scroll down" work without one. |
| Holding the shortcut does nothing | Check **Settings › Check-up › Keyboard watcher**. Another app may own the shortcut; record a different one. |
| "Windows is blocking the microphone" | Turn on *Settings › Privacy & security › Microphone › Let desktop apps access your microphone* (the Check-up page has a button for it). |
| "This app runs as administrator…" | Windows doesn't let normal apps control elevated windows. Run Skyfall as administrator for those, or close and reopen the app normally. |
| A step says Background mode can't do it | That control needs the real mouse or keyboard. Switch to Drive for it. |
| "Working in Skyfall" / wrong app chip | Skyfall acts in the last app you used. Click into the app you want, then tap the shortcut. |
| Something went wrong | See `%LOCALAPPDATA%\Skyfall\logs\skyfall.log`, or **Settings › About › Copy report**. |

## FAQ

**Do I need an API key?** Not to try it. The demo model and instant commands run offline. For real tasks, one key from Anthropic, OpenAI, Google or OpenRouter is enough, or run a local model with Ollama.

**Will it take over my mouse?** Only in Drive mode, which is off until you allow it. Background mode acts inside the app while your pointer stays put, and Dry run and Guide never act at all.

**Can it see my passwords?** No. Password fields are blacked out of every screenshot and their values are never read. In a browser, if the page can't be checked for password fields in time, the screen isn't sent at all until it can.

**What happens if I don't answer an approval?** A critical step (sending, deleting, paying, signing in, closing) counts as no, and the task stops. Other risky steps go ahead when their few-second countdown ends; press Cancel or Esc to stop one.

**Does it work with multiple monitors and high-DPI displays?** It's designed to: it captures the monitor the target app is on, works in physical pixels and is per-monitor DPI aware. Mixed-scale multi-monitor setups haven't been tested much yet, so please report anything that lands in the wrong place.

**Can a web page trick it?** Text on screen is treated as data, not instructions, and the safety gate doesn't depend on the model's judgement. Rules, element names and approvals apply whatever the model writes.

**Why "Skyfall"?** It drops in from above, lands where you point, and gets out of the way.

## Roadmap

**Next**
- Attach files and images to a request, or "use what's on the clipboard"
- Step-through mode: approve or skip each step, and undo the last one where possible
- Routines: save a finished task, edit its steps, and run it by voice, from the command bar or with its own shortcut
- Code-signed builds, so SmartScreen doesn't warn
- An optional "above everything" build whose drawings can also show over the Start menu and Search (needs a signed, machine-wide install)

**Later**
- Live mode: an always-listening realtime model that watches and acts while you talk, with barge-in
- Automatic model choice from published benchmarks, more speech languages, and multi-language instant commands

## Acknowledgements

Built with [WPF-UI](https://github.com/lepoco/wpfui), [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon), [FlaUI](https://github.com/FlaUI/FlaUI), [NAudio](https://github.com/naudio/NAudio), [Whisper.net](https://github.com/sandrohanea/whisper.net) (whisper.cpp), [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) with [ONNX Runtime](https://onnxruntime.ai), NVIDIA's [Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) and [Canary 180M Flash](https://huggingface.co/nvidia/canary-180m-flash) models (CC-BY-4.0), [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) and the [Anthropic C# SDK](https://github.com/anthropics/anthropic-sdk-csharp).

## Contributing

Issues and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md). Please report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

MIT. See [LICENSE](LICENSE).
