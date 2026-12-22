# Skyfall: product truth for the website

Register: brand (Persuade). One page, one job: get a Windows user to download Skyfall and trust it enough to run it.

## What it is
A free, open-source (MIT) voice and screen agent for Windows 10 (2004+) and 11. You say or type what you want; it does the steps in the app under your pointer. Version 0.2.0, MVP preview.

## Mechanism (what only Skyfall can show)
Hold **Ctrl+Alt+Space** to talk, tap it to type. A small gold star, the companion, appears at your pointer, shows what it heard, flies to each place it acts, ticks off its plan, and writes the answer beside your pointer. No window opens over your work.

## The four modes
- **Background** (default): acts inside the app through Windows' accessibility layer. Your pointer never moves; keep working.
- **Drive**: uses the real mouse and keyboard. Off until you allow it. Touch the mouse and it stops.
- **Guide**: points, circles and draws arrows on screen. Never clicks or types.
- **Dry run**: plans everything and shows where it would act. Does nothing.

## Safety facts
- Asks before sending or submitting, paying, deleting or discarding, installing or changing the system, passwords and signing in. Everyday steps just run.
- The approval pill waits 60 s by default. No answer means no.
- Esc twice within a second stops everything, in every mode, and can't be turned off.
- Password fields are blacked out of every screenshot and never read.

## Privacy facts
- No telemetry. Nothing is captured or sent while idle.
- While a request runs, a screenshot and the names of buttons go to the model company you chose. It asks once per company first.
- With a local model (Ollama, LM Studio) and on-device speech (NVIDIA Parakeet v3, Whisper), nothing leaves the PC.
- Cloud speech is optional: then the voice clip, or the text of a spoken reply, goes to that company.
- An installed copy asks github.com whether there is a newer release.

## Models
Claude, GPT, Gemini, OpenRouter, Ollama, LM Studio. An offline demo needs no key.

## Native
C#/.NET and WPF. No Electron, no Python, no local server, no browser extension. One process.

## Honest limits (never hide)
MVP preview. Builds aren't code-signed yet, so SmartScreen may warn: More info, then Run anyway. About 275 MB. Real tasks need a model key or a local model.

## Links
Download: https://github.com/abd-farith/skyfall/releases/latest/download/Skyfall-Setup.exe
Source: https://github.com/abd-farith/skyfall

## Commitments
- Tagline: "Talk or type. It gets things done for you."
- Night sky and starlight. One warm accent (gold) for primary action, selection and focus only. No gradients. Status is an icon plus words.
- Never name competing products. No invented users, quotes, numbers or logos.
- The site keeps the product's promise: no trackers, no third-party requests, self-hosted fonts.
