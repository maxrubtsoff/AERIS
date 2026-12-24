<p align="center">
  <img src="docs/assets/aeris-icon.png" alt="AERIS" width="96" height="96" />
</p>

<h1 align="center">AERIS</h1>

<p align="center">
  <strong>Talk to your Windows PC — and watch it actually get things done.</strong><br />
  An open-source voice &amp; screen AI assistant that operates your apps, browser, files, and settings across all monitors.<br />
  Works right out of the box with your <strong>ChatGPT subscription</strong> — no API key required.
</p>

<p align="center">
  <a href="https://github.com/maxrubtsoff/AERIS/releases/latest"><strong>⬇ Download for Windows</strong></a>
  &nbsp;·&nbsp;
  <strong>English</strong>
  &nbsp;·&nbsp;
  <a href="README.ru.md">Русский</a>
</p>

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="AERIS Living Drop — Idle, Listening, Speaking, Working, Muted" width="820" />
</p>

---

## What AERIS Can Do For You

Just speak naturally — AERIS understands what's on your screen and completes multi-step tasks across any Windows app:

- **Smart multi-monitor window layout:** *“Snap my editor to the left, put the browser on the right, and move the messenger to the second monitor.”*
- **Email & message drafts:** *“Open my mail, draft a polite reply to the latest email, and leave it open so I can review and send.”*
- **Visual guidance on screen:** *“Point on the screen where the export button or setting is hidden in this app.”*
- **Hands-free PC control:** *“Lower the volume to 20%, pause the video, and turn off Bluetooth.”*
- **Cross-app workflows in one phrase:** *“Check the latest exchange rate, save the chart, and send it to a colleague on Telegram.”*

No macros. No pre-recorded scripts. AERIS adapts to whatever app is open on your computer.

## Why People Choose AERIS

- **Use your existing ChatGPT subscription:** Sign in with your ChatGPT Plus or Pro account in one click — no developer API billing needed. Prefer another model? Switch anytime to OpenAI, Claude, DeepSeek, OpenRouter, or 100% local Ollama / LM Studio.
- **Fast and lightweight:** Unlike heavy screen-streaming agents, AERIS only looks at your screen when visual context is actually needed — faster responses, lower token usage.
- **Always one click away, never in your way:** A smooth 60 FPS floating Drop stays neatly above your apps. Mute the mic in one click right on the Drop, or stop any action instantly with `Ctrl+Alt+F9` or by saying “Stop”.
- **Built for privacy:** Block sensitive apps, windows, or websites from ever being seen. All keys, tokens, and proxy passwords stay encrypted locally on your PC.

## Get Started in 30 Seconds

1. Download **`AERIS-v1.0.0-rc.2-win-x64.zip`** from [**Releases**](https://github.com/maxrubtsoff/AERIS/releases/latest) and extract it anywhere.
2. Run **`Aeris.exe`**. On first launch, AERIS will notify you and offer one-click automatic installation of the local **Whisper** speech engine (`~950 MB` for CPU or `~2.6 GB` with NVIDIA GPU acceleration — no manual Python install required).
3. Right-click the Drop → **Settings** → **Models & Network** → click **Sign in with ChatGPT** *(or add your preferred API key / local Ollama server)* and click **Save**.
4. Click the Drop (or say the wake word) and tell AERIS what to do.

## Clean, Minimal Interface

| General | Models & Network |
| :---: | :---: |
| ![General Settings](docs/assets/settings-general.png) | ![Models and Network Settings](docs/assets/settings-models.png) |

---

## Under the Hood (For Developers)

- **Spot-Eyes Split Architecture:** Separates a fast primary **Brain** (tool orchestration & multi-step planning) from an on-demand **Eyes** model for single-frame coordinate detection and visual verification.
- **Multi-Provider & Open Config:**
  - Official **Sign in with ChatGPT** (OAuth 2.0 + PKCE) with live plan model discovery and automatic token refresh.
  - Native adapters for **OpenAI Responses API**, **OpenAI-compatible Chat Completions** (OpenRouter, DeepSeek, Mistral, Ollama, LM Studio), and **Anthropic Messages API (Claude)**.
  - Configurable **Reasoning Effort** (`none` / `low` / `medium` / `high`), secret-free config export/import, and automatic `settings.json` hot-reload.
- **Native Windows OS Primitives:** Multi-monitor window management (`activate_window`), Win32/UWP app discovery (`launch_app`), clipboard (text/images/files), audio/radio/media control (`system_device`), HTTP fetcher (`fetch_url`), PowerShell (`shell`), background web search (`web_search`), UI Automation, and mouse/keyboard input.
- **Voice & Security:** Offline **Whisper** (CUDA GPU / CPU) + optional cloud STT (Inworld or OpenAI-compatible `/audio/transcriptions`), Windows **DPAPI (`CurrentUser`)** encryption for all credentials under `%LOCALAPPDATA%\AERIS\`, local secret masking, and session/daily/monthly spending caps.

## Build from Source

**Requirements:** Windows 10 (19041+) or Windows 11 (`x64`), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and optionally Python 3.11+ (`faster-whisper` / `sherpa-onnx`) for offline speech.

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Run unit tests (1,000+ offline tests, $0 cloud cost)
dotnet test tests/Aeris.Tests/Aeris.Tests.csproj -c Release

# Build
dotnet build src/Aeris/Aeris.csproj -c Release

# Publish standalone single-file Aeris.exe (win-x64)
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o artifacts/release/AERIS
```

### Project Layout

```text
AERIS/
├── src/
│   ├── Aeris/              # WPF app: Living Drop, Settings UI, NativeAgent loop, Windows UIA/Input/Capture, speech
│   ├── Aeris.Cloud/        # Model adapters (Responses, Chat Completions, Anthropic), ChatGPT OAuth PKCE, billing
│   └── Aeris.Core/         # Core policies: speech routing, privacy masking, approvals, screen geometry
├── tests/
│   ├── Aeris.Tests/        # Fast cross-platform unit tests
│   └── Aeris.WindowsTests/ # WPF UI, settings, and Windows OS integration tests
├── tools/                  # Dev, local speech setup, and release packaging scripts
└── docs/                   # Quick-start guide and visual assets
```

## License

Released under the [MIT License](LICENSE).
