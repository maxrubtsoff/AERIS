<p align="center">
  <img src="docs/assets/aeris-icon.png" alt="AERIS" width="96" height="96" />
</p>

<h1 align="center">AERIS</h1>

<p align="center">
  <strong>Universal voice &amp; visual desktop AI agent for Windows 10/11</strong><br />
  Controls apps, windows, files, browsers, and OS devices across all monitors.<br />
  Supports <strong>Sign in with ChatGPT (OAuth 2.0 + PKCE)</strong>, OpenAI, OpenRouter, Anthropic (Claude), DeepSeek, and local servers (Ollama / LM Studio).
</p>

<p align="center">
  <strong>English</strong> · <a href="README.ru.md">Русский</a> · <a href="https://github.com/maxrubtsoff/AERIS/releases/latest">Download Release</a>
</p>

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="AERIS Living Drop States — Idle, Listening, Speaking, Working, Muted" width="820" />
</p>

---

## Features

- **60 FPS Living Drop Overlay (`Liquid Glass Iris`):** lightweight floating orb pinned above windows with damped-spring animation, one-click microphone mute toggle, instant emergency stop (`Ctrl+Alt+F9`), and a minimal dark icon menu.
- **Spot-Eyes Architecture (Separate Brain & Eyes):**
  - **Brain** understands commands, invokes native Windows tools, and manages multi-step tasks at high speed.
  - **Eyes** engage on demand for single-frame visual inspection, coordinate detection, and UI verification — without streaming every frame through heavy vision models.
- **Universal Windows OS Primitives (No Hardcoded App Scripts):**
  - Multi-monitor window control (`activate_window`: focus, minimize, maximize, restore, snap left/right, move across monitors, close).
  - Native application discovery & launch (`launch_app`: Win32, UWP/Microsoft Store, App Paths).
  - Clipboard (`clipboard`: text, images, files), system devices (`system_device`: volume, mic, Wi-Fi, Bluetooth, media controls), HTTP fetcher (`fetch_url`), PowerShell (`shell`), background web search (`web_search`), and GUI interaction (UI Automation + mouse/keyboard).
- **Open Model Configurator & ChatGPT Subscription Support:**
  - **Sign in with ChatGPT (OAuth 2.0 + PKCE):** connect your ChatGPT Plus/Pro account in one click without an API key, auto-fetch your plan's available models, and auto-refresh tokens encrypted in Windows DPAPI.
  - Works with **OpenAI Responses API**, **OpenAI-compatible Chat Completions** (OpenRouter, DeepSeek, Mistral, Ollama, LM Studio), and **Anthropic Messages API (Claude)**.
  - Configurable **Reasoning Effort** (`none` / `low` / `medium` / `high`).
  - Secret-free configuration export/import and automatic hot-reload of `settings.json`.
- **Local Activation, Privacy & Spending Control:**
  - Offline speech recognition (**Whisper** on CUDA GPU or CPU) plus optional cloud STT (Inworld or any OpenAI-compatible `/audio/transcriptions` endpoint).
  - Instant local stop hotkey (`Ctrl+Alt+F9`), Stop button, or voice keyword.
  - Per-app, window, and site exclusions, local secret masking, DPAPI encryption for keys/tokens/proxy credentials, and session/daily/monthly spending limits.

## Interface

| General | Models & Network |
| :---: | :---: |
| ![General](docs/assets/settings-general.png) | ![Models and Network](docs/assets/settings-models.png) |

## Requirements

- **OS:** Windows 10 (19041+) or Windows 11 (`x64`)
- **Build from source:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Local speech (optional):** Python 3.11+ with `faster-whisper` / `sherpa-onnx` (setup scripts in `tools/`)

## Quick Start

- **Prebuilt binary:** download the archive from [Releases](https://github.com/maxrubtsoff/AERIS/releases/latest), extract it, and run `Aeris.exe`.
- **Build from source:**

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Run unit tests (offline, $0 cloud cost)
dotnet test tests/Aeris.Tests/Aeris.Tests.csproj -c Release

# Build
dotnet build src/Aeris/Aeris.csproj -c Release

# Publish standalone single-file Aeris.exe (win-x64)
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o artifacts/release/AERIS
```

### First-Time Setup
1. Right-click the floating **Drop** → **Settings** → **Models & Network**.
2. Click **Sign in with ChatGPT** (to use your ChatGPT subscription allowance) **or** add an API key / custom connection (OpenRouter, Anthropic, DeepSeek, Ollama, LM Studio).
3. Pick models for **Brain** and **Eyes**, choose **Reasoning Effort** (`low` is recommended by default), and click **Save**.
4. Click the Drop or say the wake word (configurable in **General**) and give your task.

## Project Structure

```text
AERIS/
├── src/
│   ├── Aeris/            # WPF desktop app: Drop overlay, Settings UI, NativeAgent loop, Windows UIA/Input/Capture, speech
│   ├── Aeris.Cloud/      # Model adapters (Responses, Chat Completions, Anthropic), ChatGPT OAuth PKCE, usage accounting
│   └── Aeris.Core/       # Core policies: speech routing, privacy masking, approvals, screen geometry
├── tests/
│   ├── Aeris.Tests/      # Fast unit tests (1,000+ tests, zero cloud calls)
│   └── Aeris.WindowsTests/ # WPF UI, settings, and Windows OS primitive integration tests
├── tools/                # Dev, local STT preparation, and release packaging scripts
└── docs/                 # Quick-start guide and UI screenshots
```

## Security & Privacy

- All API keys, ChatGPT OAuth tokens, and proxy passwords are encrypted locally via Windows **DPAPI (`CurrentUser`)** under `%LOCALAPPDATA%\AERIS\`.
- Exported configuration files never include secrets, tokens, or proxy credentials.
- Build artifacts, logs, and local user settings are strictly ignored by Git.

## License

Released under the [MIT License](LICENSE).
