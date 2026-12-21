<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/saathi-mark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/saathi-mark-light.svg">
    <img src="assets/saathi-mark.svg" alt="Saathi" width="56" height="56">
  </picture>
</p>

<h1 align="center">Saathi</h1>

<p align="center">
  A calm, local-first voice and screen companion for your desktop.
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-171717?style=flat" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/Windows-desktop%20%2B%20CLI-232325?style=flat" alt="Windows desktop and CLI">
  <img src="https://img.shields.io/badge/macOS%20%7C%20Linux-CLI%20%2B%20source-232325?style=flat" alt="macOS and Linux">
  <img src="https://img.shields.io/badge/UI-Astryx-c85525?style=flat" alt="Astryx UI">
</p>

<p align="center">
  <img src="assets/saathi-hero.png" alt="Saathi studio workspace" width="760">
</p>

Saathi watches your screen, listens while you speak, runs common commands locally in about a millisecond without calling a model, guides you with on-screen annotations, or operates apps safely in the background with your consent. Bring any API key — including a single **Groq** key for both fast vision planning and Whisper hearing — or run offline with Ollama and local Whisper.

---

## Quick setup

### Windows (one command)

Requires **Python 3.11+** (or [uv](https://docs.astral.sh/uv/)), **.NET 10 SDK**, and **Node.js 20+** (optional, for the Astryx Control Center).

```powershell
git clone https://github.com/shivasharma12342012-commits/Saathi.git
cd Saathi
.\Setup.cmd
```

`Setup.cmd` creates `.venv`, installs the Python engine, builds the **Astryx Control Center (`ui-web/`)**, compiles the native Windows host (`desktop-windows/`), adds a `Saathi` Desktop shortcut, and walks you through picking your model provider.

Launch anytime afterwards:

```powershell
.\Saathi.cmd
```

### macOS & Linux

```bash
git clone https://github.com/shivasharma12342012-commits/Saathi.git
cd Saathi
./setup.sh
```

---

## One-key Groq quickstart

Groq covers **both** the vision planner and fast speech-to-text hearing with one key (`GROQ_API_KEY`):

1. Get a key at [console.groq.com/keys](https://console.groq.com/keys).
2. Open **Saathi → Control Center → Models and keys**, pick **Groq** (`meta-llama/llama-4-scout-17b-16e-instruct`), and save `GROQ_API_KEY` (stored in Windows Credential Manager — never written to config files).
3. In **Voice and hearing**, pick **Groq — Whisper Large v3 Turbo** (`groq:whisper-large-v3-turbo`) or leave it on **Automatic** — Saathi falls back to Groq Whisper automatically when Groq is your model and no OpenAI key is saved.

Other supported providers: **OpenRouter**, **OpenAI**, **Anthropic**, **Gemini**, **DeepSeek**, **Ollama** (local, no key), **ChatGPT / Codex CLI**, and **Demo** (scripted offline dry-run sandbox).

---

## How it works

```mermaid
flowchart LR
    S[Screen frames<br/>change-gated] --> P[Planner model<br/>streaming lines]
    V[Voice / text] --> I{Instant router<br/>English + Hinglish}
    I -->|match| G[Safety gate<br/>rules & consent]
    I -->|task| P
    P -->|each line| G
    G --> E[Native executor<br/>UIA / PostMessage / SendInput]
    E --> D[Your desktop]
    D -->|fresh frames| S
    U[Esc x2 / mouse move] -.->|hard stop or pause| E
```

- **Pre-warmed TLS keep-alive pools** open provider and STT connections asynchronously on startup so the first turn skips DNS and TLS handshakes.
- **Six-clock telemetry** logs `See`, `Send`, `Think`, `Act`, `App`, and `Check` latency for every step, displayed in the Astryx Control Center and `saathi timeline`.
- **Loopback-only bridge**: the Windows host talks to the Python brain over `127.0.0.1` WebSocket with mutual HMAC-SHA256 owner proofs and strips inherited `*_API_KEY` environment variables from the child process.

---

## Commands

All original subcommands remain supported alongside shorter Saathi aliases:

| Command | Alias | Purpose |
|---|---|---|
| `saathi setup` | — | Interactive setup for provider, Groq/API key guidance, and hearing model |
| `saathi start` | `serve` | Start the local brain server (`--ui` also serves the Astryx Control Center on `127.0.0.1:14200`) |
| `saathi do "<task>"` | `run` | Run a single request (`--dry-run` default, `--live` to inject input, `--preset turbo\|balanced\|precision`) |
| `saathi check` | `doctor` | Inspect displays, frame grab, microphone, keys, and local servers (`--ping` tests API access) |
| `saathi timeline` | `replay` | Print recorded runs and Six-Clock timing tables |
| `saathi speed` | `bench` | Benchmark capture and provider latency |
| `saathi routine` | — | Manage reusable multi-step desktop workflows (`list`, `add`, `show`, `remove`) |
| `saathi mcp` | — | Run Saathi as an MCP server for Claude Code, Cursor, Codex, and other tools |

### Speed presets

| Preset | Max frame edge | JPEG quality | Target FPS | Use when |
|---|---|---|---|---|
| `turbo` | `960 px` | `65` | `6` | Fastest response with Groq / fast Flash models and local decider |
| `balanced` | `1280 px` | `70` | `4` | Default mix of speed and readability |
| `precision` | `1920 px` | `80` | `3` | Dense code editors, spreadsheets, and small targets |

---

## Zero-LLM instant commands (English & Hinglish)

These run locally through the safety gate with no model call and no API key:

- **Navigation & scrolling:** `scroll down`, `scroll up 5`, `page down`, `half a page`, `again`, `neeche scroll karo`, `upar scroll karo`
- **Browser tabs & history:** `new tab`, `naya tab`, `close tab`, `tab band karo`, `reopen tab`, `next tab`, `previous tab`, `reload`, `go back`, `wapas jao`, `go forward`, `aage jao`, `address bar`, `find`
- **Editing:** `copy`, `copy karo`, `paste`, `paste karo`, `cut`, `select all`, `save`, `save karo`, `undo`, `undo karo`, `redo`
- **Windows & audio:** `snap left`, `snap right`, `minimize`, `maximize`, `switch window`, `close window`, `window band karo`, `mute`, `volume up`, `volume down`
- **Apps & actions:** `open <app or URL>`, `press <chord>`, `click`, `double click`, `right click`, `type "<text>"`

---

## Project layout

| Path | What lives here |
|---|---|
| `src/saathi/` | Python brain: streaming planner, instant router, safety gate, providers, STT, routines, MCP server |
| `ui-web/` | **Astryx React 19 Control Center** (`@astryxdesign/core` + `@astryxdesign/theme-neutral` + Lucide) |
| `desktop-windows/` | Native .NET 10 WPF host: tray, overlay, hooks, UI Automation, Credential Manager, loopback UI host |
| `app/` | macOS Swift client source |
| `clients/` | Rust preview clients and packaging |
| `protocol/` | Wire contract (`saathi-protocol.v1.json`) |
| `assets/` | Original Saathi geometric marks and hero artwork |
| `tests/` | Automated unit, integration, and protocol test suites |

---

## Safety and privacy

- **Explicit consent before anything leaves your PC.** The disclosure dialog lists every service receiving screen frames or voice before connecting.
- **Private mode & password protection.** Capture can be scoped to one app via `PrintWindow`. UI Automation skips `IsPassword` fields and blacks out password rectangles in frames.
- **Instant human control.** Pressing **Esc twice** stops all running actions immediately. Moving the mouse or typing pauses execution.
- **No secrets on disk.** API keys stay in Windows Credential Manager (or macOS Keychain / process env vars), never inside config TOML files or logs. Output redaction strips `Bearer`, `sk-`, `gsk_`, `AIza`, JWT, and URL credentials automatically.
- **Windows UIPI note.** Non-elevated processes cannot send input to or hook elevated (administrator) windows.

---

## MCP server

Expose Saathi to coding agents over stdio or loopback HTTP:

```bash
saathi mcp                    # stdio
saathi mcp --http 127.0.0.1:8766
```

---

## Verification

```powershell
# Python tests
.venv\Scripts\python.exe -m pytest tests/test_key_vendor_aliases.py tests/test_voice_missing_key.py tests/test_server.py tests/test_providers.py tests/test_firstrun.py tests/test_windows_display.py -q

# Astryx Control Center production build
cd ui-web && npm.cmd run build

# Windows host build + self-test (includes live E2E against Python brain)
dotnet build desktop-windows\Saathi.Windows.csproj -c Release
desktop-windows\bin\Release\net10.0-windows\Saathi.exe --self-test
```

---

## License

MIT License — see [LICENSE](LICENSE). Upstream MIT attribution is documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
