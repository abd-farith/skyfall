# Security policy

Skyfall sees your screen and acts in your apps, so security problems matter a lot here. Thank you for reporting them privately.

## Supported versions

Only the [latest release](https://github.com/abd-farith/skyfall/releases/latest) gets fixes. Installed copies update themselves, so a fix reaches people in the next release.

## Reporting a vulnerability

**Please don't open a public issue.** Report it privately through GitHub instead: **[Report a vulnerability](https://github.com/abd-farith/skyfall/security/advisories/new)** (the Security tab › Report a vulnerability). Only the maintainer can see it.

Please include:

- what an attacker could do, and what they need first (for example, a web page you visit, or an app running on the same PC)
- steps to reproduce, and the Skyfall version (Settings › About)
- the diagnostic report from **Settings › About › Copy report** if it helps (it holds no keys, no requests and nothing from your screen)

You'll get a reply as soon as the maintainer can look at it. Once it's fixed and released, the advisory is published with credit to you, unless you'd rather stay anonymous.

## What counts

Anything that breaks the promises in the README's [Safety](README.md#safety) and [Privacy](README.md#privacy-what-leaves-your-pc) sections, for example:

- getting Skyfall to send, delete, pay, sign in or run a command **without** the approval it should ask for
- text or images on screen (a web page, a document, an email) steering Skyfall into an action its safety rules should refuse or ask about
- reading or sending the contents of password fields, or API keys leaving Credential Manager
- reaching the AI tools (MCP) server without its token, from another user, or from another machine
- an update, download or installer that could be swapped for someone else's code

Model mistakes that the safety gate and approvals still catch are bugs, not vulnerabilities: please [open an issue](https://github.com/abd-farith/skyfall/issues/new/choose) for those.
