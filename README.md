<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/aeris-logo-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/aeris-logo-light.png">
    <img src="docs/assets/aeris-logo-light.png" alt="AERIS" width="420">
  </picture>
</h1>

<p align="center">
  <a href="https://github.com/maxrubtsoff/AERIS/releases/latest"><img src="https://img.shields.io/github/v/release/maxrubtsoff/AERIS?color=38BDF8&label=release" alt="Latest Release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-34D399" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white" alt="Windows 10/11 x64">
  <img src="https://img.shields.io/badge/.NET-10%20LTS-6366F1?logo=dotnet&logoColor=white" alt=".NET 10 LTS">
</p>

<p align="center">
  <b>Talk to your Windows PC. It sees every monitor and gets it done.</b><br/>
  <sub>Native voice &amp; visual desktop AI agent — works with your <b>ChatGPT subscription</b>, any API key, or local <b>Ollama</b>.</sub>
</p>

<p align="center">
  <a href="https://github.com/maxrubtsoff/AERIS/releases/latest/download/AERIS-v1.0.0-rc.2-win-x64.zip">
    <img src="https://img.shields.io/badge/Download_AERIS-Windows_x64_(Portable)-0284C7?style=for-the-badge&logo=windows&logoColor=white" alt="Download AERIS for Windows x64">
  </a>
</p>

<p align="center">
  <img src="docs/assets/aeris-hero-demo.gif" alt="AERIS in action: voice command arranges windows across the screen and adjusts system volume" width="680">
</p>

---

## What You Can Ask AERIS

| Everyday Workflow | Example Voice Command |
| :--- | :--- |
| **Smart multi-monitor layouts** | *"Put the editor on the left, browser on the right, and move the messenger to the second monitor."* |
| **Email drafts, human-approved** | *"Open my email, draft a polite reply to the latest message, and leave it as a draft so I can check and send it."* |
| **Visual on-screen guidance** | *"Show me where Export / the setting I need is in this app."* |
| **Instant system controls** | *"Lower volume to 20%, pause the video, and turn off Bluetooth."* |
| **Research + deliver** | *"Look up the current exchange rate, save the chart, and send it to my colleague on Telegram."* |

---

## How AERIS Works

<p align="center">
  <img src="docs/assets/aeris-how-it-works.png" alt="How AERIS Works: Local Voice -> Brain + Spot-Eyes -> Windows Primitives -> Privacy & Control" width="880">
</p>

- **Zero API key required with ChatGPT:** built-in **Sign in with ChatGPT (OAuth 2.0 + PKCE)** uses your existing Plus/Pro allowance directly — no external CLI tools needed.
- **Bring any model:** mix and match separate **Brain** and **Eyes** models across **OpenAI**, **Anthropic (Claude)**, **OpenRouter**, **DeepSeek**, **Mistral**, or local **Ollama / LM Studio**, with per-turn **Reasoning Effort** (`none` / `low` / `medium` / `high`).
- **Offline voice by default:** runs **Whisper** locally (NVIDIA CUDA GPU or CPU) for wake-word detection and instant `"Stop"`. Optionally pair with cloud STT (**Inworld** or any OpenAI-compatible `/audio/transcriptions` endpoint).
- **Private & safe:** credentials are encrypted locally via **Windows DPAPI (`CurrentUser`)**, sensitive apps/windows/websites can be excluded from capture, and **`Ctrl+Alt+F9`** halts any action immediately.

---

## Meet the Drop

AERIS lives as a lightweight **60 FPS floating orb** pinned above your apps — hover for one-click microphone mute, right-click for quick controls, or speak your wake word anytime.

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="AERIS Living Drop states: Sleep, Listen, Hearing, Working, Held, and Error" width="580">
</p>

---

## Quick Start

1. Download **`AERIS-v1.0.0-rc.2-win-x64.zip`** from [**Releases**](https://github.com/maxrubtsoff/AERIS/releases/latest) and extract it anywhere.
2. Run **`Aeris.exe`**. On first launch, AERIS notifies you and offers one-click automatic setup of the local **Whisper** speech engine (`~950 MB` for CPU or `~2.6 GB` with NVIDIA GPU acceleration — no manual Python installation needed).
3. Right-click the Drop → **Settings → Models & Network** → click **Sign in with ChatGPT** *(or add your API key / local Ollama server)* and click **Save**.
4. Click the Drop (or say the wake word) and give your first command.

---

## Build from Source

**Requirements:** Windows 10 (19041+) or Windows 11 (`x64`) and [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Run offline unit tests (1,000+ tests, $0 cloud cost)
dotnet test tests/Aeris.Tests/Aeris.Tests.csproj -c Release

# Build
dotnet build src/Aeris/Aeris.csproj -c Release

# Publish standalone single-file Aeris.exe (win-x64)
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o artifacts/release/AERIS
```

### Repository Structure

```text
AERIS/
├── src/
│   ├── Aeris/              # WPF app: Living Drop, NativeAgent loop, Windows UIA/Input/Capture, Whisper setup & speech
│   ├── Aeris.Cloud/        # Thin HTTP adapters (Responses, Chat Completions, Anthropic), ChatGPT OAuth PKCE, billing
│   └── Aeris.Core/         # Core policies: speech routing, privacy masking, approvals, screen geometry
├── tests/
│   ├── Aeris.Tests/        # Fast offline unit tests
│   └── Aeris.WindowsTests/ # WPF UI, settings, and Windows OS integration tests
├── tools/                  # Dev, local speech preparation, and release packaging scripts
└── docs/                   # Startup guide and visual assets
```

## License

Released under the [MIT License](LICENSE).
