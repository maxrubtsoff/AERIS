<p align="center">
  <img src="docs/assets/aeris-icon.png" alt="AERIS" width="96" height="96" />
</p>

<h1 align="center">AERIS</h1>

<p align="center">
  <strong>Скажи компьютеру, что нужно сделать — и смотри, как он сам это выполняет.</strong><br />
  Открытый голосовой и визуальный ИИ-помощник для Windows 10/11, который управляет программами, браузером, файлами и настройками на всех мониторах.<br />
  Работает прямо от твоей <strong>подписки ChatGPT</strong> — без покупки API-ключей.
</p>

<p align="center">
  <a href="https://github.com/maxrubtsoff/AERIS/releases/latest"><strong>⬇ Скачать для Windows</strong></a>
  &nbsp;·&nbsp;
  <a href="README.md">English</a>
  &nbsp;·&nbsp;
  <strong>Русский</strong>
</p>

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="Живая Капля AERIS — Idle, Listening, Speaking, Working, Muted" width="820" />
</p>

---

## Что умеет AERIS

Просто скажи задачу обычными словами — AERIS видит открытые окна, разбирается в интерфейсе и сам доводит дело до результата:

- **Умная раскладка окон на нескольких мониторах:** *«Поставь редактор слева, браузер справа, а мессенджер перенеси на второй монитор».*
- **Черновики писем и сообщений:** *«Открой почту, подготовь вежливый ответ на последнее письмо и оставь черновик — я проверю и отправлю».*
- **Визуальная подсказка на экране:** *«Покажи на экране, где в этой программе находится экспорт или нужная настройка».*
- **Управление компьютером без рук:** *«Убавь громкость до 20%, поставь видео на паузу и выключи Bluetooth».*
- **Кросс-приложения одной фразой:** *«Найди актуальный курс валют, сохрани график и отправь коллеге в Telegram».*

Никаких заученных команд и готовых скриптов — AERIS сам ориентируется в любых программах на твоём ПК.

## Почему его удобно использовать каждый день

- **Работает с твоей подпиской ChatGPT:** вход в один клик через аккаунт ChatGPT Plus/Pro — без настройки биллинга и API-ключей. А если захочешь, в любой момент можно подключить OpenAI API, Claude, DeepSeek, OpenRouter или полностью локальную Ollama / LM Studio.
- **Быстрый и экономный:** AERIS не гоняет постоянный видеопоток экрана — он смотрит на картинку только тогда, когда действительно нужно увидеть интерфейс, поэтому отвечает быстрее и тратит меньше квоты.
- **Всегда под рукой и под полным контролем:** аккуратная живая «Капля» поверх окон. Микрофон выключается в один клик прямо на ней, а любое действие мгновенно останавливается клавишей `Ctrl+Alt+F9` или словом «Стоп».
- **Приватность по умолчанию:** можно закрыть доступ к личным приложениям, окнам и сайтам. Все ключи, токены и пароли прокси шифруются локально средствами Windows.

## Старт за 30 секунд

1. Скачай **`AERIS-v1.0.0-rc.2-win-x64.zip`** из раздела [**Releases**](https://github.com/maxrubtsoff/AERIS/releases/latest) и распакуй в любую папку.
2. Запусти **`Aeris.exe`**.
3. Нажми правой кнопкой по Капле → **Настройки → Модели и сеть** → **Войти через ChatGPT** *(или добавь свой API-ключ / локальную Ollama)* и нажми **«Сохранить»**.
4. Кликни по Капле или скажи **«Аэрис»** и поставь задачу.

## Простой и понятный интерфейс

| Основное | Модели и сеть |
| :---: | :---: |
| ![Основное](docs/assets/settings-general.png) | ![Модели и сеть](docs/assets/settings-models.png) |

---

## Под капотом (для разработчиков)

- **Архитектура Spot-Eyes:** разделяет быстрый **«Мозг»** (понимание задачи и вызов системных инструментов) и точечные **«Глаза»** (визуальный анализ одного кадра и поиск координат UI).
- **Открытый конструктор моделей:**
  - Официальный **Sign in with ChatGPT (OAuth 2.0 + PKCE)** с автозагрузкой каталога моделей тарифа и автоматическим обновлением токенов.
  - Нативные адаптеры для **OpenAI Responses API**, **Chat Completions** (OpenRouter, DeepSeek, Mistral, Ollama, LM Studio) и **Anthropic Messages API (Claude)**.
  - Настройка уровня размышлений (**Reasoning Effort**: `none` / `low` / `medium` / `high`), экспорт/импорт конфигурации без секретов и автоматический подхват изменений `settings.json`.
- **Системные примитивы Windows:** управление окнами на всех мониторах (`activate_window`), нативный запуск Win32/UWP-приложений (`launch_app`), буфер обмена (текст/картинки/файлы), устройства (`system_device`: звук, микрофон, Wi-Fi, Bluetooth, медиа), HTTP-фетчер (`fetch_url`), PowerShell (`shell`), фоновый веб-поиск (`web_search`), UI Automation и ввод мышью/клавиатурой.
- **Речь и безопасность:** локальный **Whisper** (CUDA GPU / CPU) + опциональный облачный STT (Inworld или OpenAI-совместимый `/audio/transcriptions`), шифрование секретов в **Windows DPAPI (`CurrentUser`)** в `%LOCALAPPDATA%\AERIS\`, маскировка секретов и лимиты расходов на сеанс/день/месяц.

## Сборка из исходников

**Требования:** Windows 10 (19041+) или Windows 11 (`x64`), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), опционально Python 3.11+ (`faster-whisper` / `sherpa-onnx`) для локального распознавания речи.

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Запуск юнит-тестов (1000+ тестов, без облачных вызовов)
dotnet test tests/Aeris.Tests/Aeris.Tests.csproj -c Release

# Сборка
dotnet build src/Aeris/Aeris.csproj -c Release

# Сборка автономного единого Aeris.exe (win-x64)
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o artifacts/release/AERIS
```

### Структура проекта

```text
AERIS/
├── src/
│   ├── Aeris/              # WPF-приложение: Капля, Настройки, цикл NativeAgent, Windows UIA/Input/Capture, речь
│   ├── Aeris.Cloud/        # Адаптеры моделей (Responses, Chat Completions, Anthropic), ChatGPT OAuth PKCE, учёт
│   └── Aeris.Core/         # Ядро политик: маршрутизация речи, защита данных, подтверждения, геометрия экрана
├── tests/
│   ├── Aeris.Tests/        # Быстрые юнит-тесты
│   └── Aeris.WindowsTests/ # Интеграционные тесты WPF UI, настроек и системных примитивов Windows
├── tools/                  # Скрипты разработки, подготовки локального STT и сборки релизов
└── docs/                   # Памятка первого запуска и графические ассеты
```

## Лицензия

Проект распространяется под лицензией [MIT](LICENSE).
