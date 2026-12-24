<p align="center">
  <img src="docs/assets/aeris-icon.png" alt="AERIS" width="96" height="96" />
</p>

<h1 align="center">AERIS</h1>

<p align="center">
  <strong>Универсальный голосовой и визуальный десктоп-агент для Windows 10/11</strong><br />
  Управляет приложениями, окнами, файлами, браузером и системой на всех мониторах.<br />
  Поддерживает подписку ChatGPT (OAuth 2.0 + PKCE), OpenAI, OpenRouter, Anthropic, DeepSeek и локальные серверы (Ollama / LM Studio).
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>Русский</strong> · <a href="https://github.com/maxrubtsoff/AERIS/releases/latest">Скачать релиз</a>
</p>

<p align="center">
  <img src="docs/assets/drop-states.gif" alt="Живая Капля AERIS — Idle, Listening, Speaking, Working, Muted" width="820" />
</p>

---

## Возможности

- **Живая «Капля» (60 FPS, Liquid Glass Iris):** плавающий виджет поверх окон с мягкой пружинной физикой, быстрым отключением микрофона в один клик, кнопкой аварийной остановки и компактным меню с иконками.
- **Архитектура Spot-Eyes (разделение «Мозга» и «Глаз»):**
  - **Мозг** быстро понимает голосовую команду, выбирает и комбинирует системные инструменты Windows и ведёт диалог.
  - **Глаза** подключаются точечно только тогда, когда нужно рассмотреть пиксели экрана, найти координаты нестандартных элементов или проверить изображение.
- **Универсальные системные примитивы Windows (без зашитых сценариев):**
  - Управление окнами на всех мониторах (`activate_window`: активация, сворачивание, разворачивание, snap, перенос между мониторами).
  - Нативный запуск установленных приложений (`launch_app`: Win32, UWP/Store, App Paths).
  - Буфер обмена (`clipboard`: текст, изображения, файлы), системные устройства (`system_device`: громкость, микрофон, Wi-Fi, Bluetooth, медиа-клавиши), быстрый HTTP-фетчер (`fetch_url`), PowerShell (`shell`), фоновый веб-поиск (`web_search`) и GUI-ввод (UI Automation + мышь/клавиатура).
- **Открытый конструктор моделей и подписка ChatGPT:**
  - Вход через **подписку ChatGPT (Sign in with ChatGPT · OAuth 2.0 + PKCE)** с автоматической загрузкой моделей тарифа, авто-обновлением токенов и хранением в зашифрованном Windows DPAPI.
  - Поддержка любых провайдеров: **OpenAI Responses API**, **Chat Completions** (OpenRouter, DeepSeek, Mistral, Ollama, LM Studio), **Anthropic Messages API (Claude)**.
  - Настраиваемый уровень размышлений (`none` / `low` / `medium` / `high`).
  - Безопасный экспорт и импорт конфигурации (без ключей и паролей) и автоматический подхват изменений `settings.json` без перезапуска.
- **Локальная активация, приватность и контроль расходов:**
  - Локальное распознавание речи (**Whisper** на GPU CUDA или CPU) + опциональный облачный STT (Inworld / OpenAI-совместимый `/audio/transcriptions`).
  - Мгновенная локальная остановка (`Ctrl+Alt+F9`, кнопка **Стоп** или слово «Стоп»).
  - Список исключений для окон, приложений и сайтов, локальная маскировка секретов, шифрование ключей и прокси через Windows DPAPI, учёт и лимиты расходов.

## Интерфейс

| Основное | Модели и сеть |
| :---: | :---: |
| ![Основное](docs/assets/settings-general.png) | ![Модели и сеть](docs/assets/settings-models.png) |

## Требования

- **ОС:** Windows 10 (19041+) или Windows 11 (`x64`)
- **Сборка:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Локальный голос (опционально):** Python 3.11+ с `faster-whisper` / `sherpa-onnx` (настраивается скриптами в `tools/`)

## Быстрый старт

- **Готовая сборка:** скачайте архив из раздела [Releases](https://github.com/maxrubtsoff/AERIS/releases/latest), распакуйте и запустите `Aeris.exe`.
- **Из исходников:**

```powershell
git clone https://github.com/maxrubtsoff/AERIS.git
cd AERIS

# Сборка и запуск юнит-тестов
dotnet test tests/Aeris.Tests/Aeris.Tests.csproj -c Release

# Сборка приложения
dotnet build src/Aeris/Aeris.csproj -c Release

# Сборка автономного единого Aeris.exe (win-x64)
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o artifacts/release/AERIS
```

После запуска:
1. Нажмите правой кнопкой мыши по **Капле** → **Настройки** → **Модели и сеть**.
2. Нажмите **«Войти через ChatGPT»** (чтобы использовать лимит вашей подписки Plus/Pro) **или** запишите API-ключ провайдера / добавьте своё подключение (OpenRouter, Anthropic, DeepSeek, Ollama).
3. Выберите модели для ролей **«Мозг»** и **«Глаза»**, уровень **«Размышления»** (по умолчанию `Лёгкий (low)`) и нажмите **«Сохранить»**.
4. Скажите имя активации (по умолчанию **«Аэрис»**, настраивается в разделе **«Основное»**) или кликните по Капле и отдайте поручение.

## Архитектура проекта

```text
AERIS/
├── src/
│   ├── Aeris/            # WPF-приложение: Капля, Настройки, цикл NativeAgent, Windows UIA/Input/Capture, речь
│   ├── Aeris.Cloud/      # Адаптеры моделей (Responses, Chat Completions, Anthropic), ChatGPT OAuth PKCE, биллинг
│   └── Aeris.Core/       # Ядро политик: маршрутизация речи, защита данных, подтверждения, геометрия экрана
├── tests/
│   ├── Aeris.Tests/      # Быстрые кроссплатформенные юнит-тесты (1000+ тестов, без облачных вызовов)
│   └── Aeris.WindowsTests/ # Интеграционные тесты WPF UI, настроек и системных примитивов Windows
├── tools/                # Скрипты разработки, подготовки локального STT и сборки релизов
└── docs/                 # Руководство первого запуска и графические материалы
```

## Безопасность и данные

- Все API-ключи, OAuth-токены ChatGPT и пароли прокси шифруются средствами Windows **DPAPI (`CurrentUser`)** и хранятся локально в `%LOCALAPPDATA%\AERIS\`.
- При экспорте настроек ключи, токены и учётные данные прокси никогда не попадают в файл.
- Логи, артефакты сборок и пользовательские настройки полностью исключены из Git.

## Лицензия

Проект распространяется под лицензией [MIT](LICENSE).
