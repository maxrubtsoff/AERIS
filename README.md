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

<h3 align="center">AERIS — Open-source AI Voice Assistant for Windows</h3>

<p align="center">
  Control your desktop with your voice. AERIS sees your screen, understands your requests, and operates Windows applications across multiple monitors.<br/>
  Use your <b>ChatGPT subscription</b>, connect cloud AI providers (<b>OpenAI</b>, <b>Claude</b>, <b>OpenRouter</b>, <b>DeepSeek</b>, <b>Gemini</b>, <b>Mistral</b>), or run <b>local models</b> with <b>Ollama</b> and <b>LM Studio</b>.
</p>

<p align="center">
  <a href="https://github.com/maxrubtsoff/AERIS/releases/latest">
    <img src="https://img.shields.io/badge/Download_AERIS-Windows_x64_(Portable)-0284C7?style=for-the-badge&logo=windows&logoColor=white" alt="Download AERIS for Windows x64">
  </a>
</p>

<p align="center">
  <img src="docs/assets/aeris-hero-demo.gif" alt="AERIS in action: voice command arranges windows across the screen and adjusts system volume" width="680">
</p>

---

## Why AERIS

- **Use your existing ChatGPT subscription:** built-in **Sign in with ChatGPT (OAuth 2.0 + PKCE)** works with Plus/Pro directly — no API key required.
- **Brain + Spot-Eyes architecture:** pick a fast reasoning model for planning (**Brain**) and a separate vision model (**Eyes**) invoked only when visual inspection is needed, plus configurable **Reasoning Effort** (`none` / `low` / `medium` / `high`).
- **Cloud or 100% local AI:** connect OpenAI, Anthropic (Claude), OpenRouter, DeepSeek, Google Gemini, Mistral, or local **Ollama / LM Studio** servers with automatic fallback routing.
- **Native Windows & multi-monitor control:** interacts with apps via **Windows UI Automation**, manages windows across multiple displays, controls system volume/Bluetooth, and runs PowerShell and file tools.
- **Local Whisper speech + auto language detection:** runs **Whisper** offline on NVIDIA CUDA GPU or CPU, auto-detects your Windows language on first launch (with RU/EN UI and multilingual Whisper auto-detect in Settings), and supports optional cloud STT (**Inworld** or any OpenAI-compatible `/audio/transcriptions` endpoint).
- **Floating Living Drop:** lightweight 60 FPS animated orb with one-click mic mute, visual status poses, and on-screen pointers.
- **Privacy & spending guardrails:** credentials encrypted with **Windows DPAPI (`CurrentUser`)**, exclusion rules for private apps/windows/sites/tabs, optional session/day/month USD spending caps, and an instant **`Ctrl+Alt+F9`** emergency stop.
- **Portable Windows build:** unzip and launch `Aeris.exe` — no installer or manual Python setup required.

---

## How AERIS Works

<p align="center">
  <img src="docs/assets/aeris-how-it-works.png" alt="How AERIS Works: Local Voice -> Brain + Spot-Eyes -> Windows Primitives -> Privacy & Control" width="880">
</p>

---

## Meet the Drop

AERIS lives as a lightweight **60 FPS floating orb** pinned above your apps — hover for one-click microphone mute, right-click for quick controls, or speak your wake word anytime.

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="AERIS Living Drop states: Sleep, Listen, Hearing, Working, Held, and Error" width="580">
</p>

---

## Comparison with Similar Projects

An overview based on publicly documented capabilities:

| Capability | **AERIS** | [OpenAI Skydive](https://openai.com/index/meet-skydive/) | [Freefall](https://github.com/walidboulanouar/freefall) | [localdive](https://github.com/EschatiaLabs/localdive) |
| :--- | :--- | :--- | :--- | :--- |
| **License** | MIT (Open Source) | Closed source (ChatGPT app) | MIT (Open Source) | Apache-2.0 (Open Source) |
| **Primary Focus** | Native Windows desktop automation with flexible model choice | Real-time audio/video desktop control inside ChatGPT | Multi-provider voice agent (macOS primary, Windows preview) | Fully local privacy-first agent with MCP integration |
| **Windows Integration** | Native C# / WPF (`.NET 10`), UI Automation, multi-monitor layouts, system devices, portable ZIP | Windows 10/11 & macOS desktop app | Preview Windows installer (macOS primary) | Cross-platform CLI / Scoop / npx |
| **AI Providers** | ChatGPT OAuth, OpenAI, Claude, OpenRouter, DeepSeek, Gemini, Mistral, Ollama, LM Studio | OpenAI (ChatGPT subscription) | OpenAI, Anthropic, Gemini, OpenRouter, DeepSeek, Ollama | Local models (Ollama, etc.) |
| **Model Roles** | Split **Brain + Spot-Eyes** + per-turn Reasoning Effort + fallbacks | Unified streaming model | Configurable model backends | Local vision/text models |
| **Speech Recognition** | Built-in offline **Whisper** (CUDA GPU / CPU), auto system language & multilingual detect + cloud STT | Cloud streaming audio | Cloud live audio + local fallback STT | Local voice & text |
| **Privacy & Budget Controls** | App/window/site/tab exclusions, DPAPI vault, USD spending limits, `Ctrl+Alt+F9` stop | Action confirmations & `Escape` stop | Screen-capture consent prompts | Fully offline, no cloud accounts |

---

## Quick Start

### System Requirements

- **OS:** Windows 10 (build 19041+) or Windows 11 (`x64`)
- **Audio:** Microphone for voice control *(optional — you can also click the Drop)*
- **Local Whisper:** CPU mode (`~950 MB` one-time download) or NVIDIA GPU with CUDA (`~2.6 GB`, faster & more accurate)
- **Languages:** **English** and **Russian** UI (auto-detected from your Windows display language; switchable anytime in **Settings → General**). Local Whisper automatically matches your system language or can be set to multilingual auto-detect.

### Setup Steps

1. Download the latest portable Windows archive (`AERIS-*-win-x64.zip`) from [**Releases**](https://github.com/maxrubtsoff/AERIS/releases/latest) and extract it anywhere.
2. Run **`Aeris.exe`**. On first launch, AERIS offers one-click setup of the local **Whisper** speech engine (isolated environment — no manual Python installation needed).
3. Right-click the Drop → **Settings → Models & Network** and choose how to connect a model:
   - **ChatGPT Subscription (easiest):** click **Sign in with ChatGPT** to use your Plus/Pro plan directly.
   - **Cloud API Key:** add a key for OpenAI, Anthropic (Claude), OpenRouter, DeepSeek, Gemini, or Mistral.
   - **Local Models (free & offline):** add an **Ollama** or **LM Studio** profile from the built-in templates.
4. Click **Save**, then click the Drop (or say **"Aeris"**) and try your first command.

### 3 Simple Commands to Try First

1. **Arrange windows:** *"Put the browser on the left and the editor on the right."*
2. **Control Windows devices:** *"Lower the volume to 25%."*
3. **Visual guidance:** *"Show me where the settings button is in this window."*

### More Everyday Workflows

| Workflow | Example Voice Command |
| :--- | :--- |
| **Multi-monitor layouts** | *"Move the messenger to the second monitor and maximize the browser here."* |
| **Human-approved drafts** | *"Open my email, draft a polite reply to the latest message, and leave it as a draft so I can review and send it."* |
| **System controls** | *"Lower volume to 20%, pause the video, and turn off Bluetooth."* |
| **Background research + delivery** | *"Look up the current exchange rate, save the summary to a draft, and show it to me."* |

---

## Build from Source

**Requirements:** Windows 10 (19041+) or Windows 11 (`x64`) and [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Run offline unit tests (1,060+ tests, $0 cloud cost)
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
│   └── Aeris.Core/         # Core policies: localization, speech routing, privacy masking, approvals, screen geometry
├── tests/
│   ├── Aeris.Tests/        # Fast offline unit tests
│   └── Aeris.WindowsTests/ # WPF UI, settings, and Windows OS integration tests
├── tools/                  # Dev, local speech preparation, and release packaging scripts
└── docs/                   # Startup guide and visual assets
```

## License

Released under the [MIT License](LICENSE).
