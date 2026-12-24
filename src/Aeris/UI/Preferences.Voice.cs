using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aeris.Core;
using Aeris.Speech;

namespace Aeris.UI;

public partial class Preferences
{
    TextBlock voiceStatus = null!;
    internal void ShowSpeechStatus(string status) => voiceStatus.Text = status;

    void GeneralPage()
    {
        var pageName = AppLocale.T("Основное", "General");
        Page(pageName);
        Index(pageName, "основное язык локализация голос имя микрофон аэрис анимация капля whisper установка клавиши хоткеи стоп пауза general language locale voice wake mic aeris drop animation install hotkey stop pause");

        Card(AppLocale.T("Голос и Капля", "Voice & Drop"), () =>
        {
            var uiCodes = new[] { AppLocale.Auto, AppLocale.Russian, AppLocale.English };
            var sysIso = AppLocale.DetectSystemLanguage().ToUpperInvariant();
            var uiLabels = new[]
            {
                AppLocale.T($"Авто (система · {sysIso})", $"Auto (System · {sysIso})"),
                "Русский",
                "English"
            };
            var wakeBox = Field(AppLocale.T("Имя для вызова", "Wake name"), edit.Name, v => edit.Name = v, 200);
            var uiLangCombo = Select(AppLocale.T("Язык интерфейса", "Interface language"), uiLabels,
                Math.Max(0, Array.IndexOf(uiCodes, AppLocale.NormalizeUiSetting(edit.Language))),
                i =>
                {
                    var selected = uiCodes[Math.Clamp(i, 0, uiCodes.Length - 1)];
                    bool changed = selected != edit.Language;
                    edit.Language = selected;
                    if (changed) edit.ApplyLanguageDefaults(selected);
                });
            uiLangCombo.SelectionChanged += (_, _) =>
            {
                var selected = uiCodes[Math.Clamp(uiLangCombo.SelectedIndex, 0, uiCodes.Length - 1)];
                var resolved = AppLocale.ResolveUi(selected);
                var currentName = wakeBox.Text.Trim();
                if (string.Equals(currentName, "Аэрис", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(currentName, "Aeris", StringComparison.OrdinalIgnoreCase))
                    wakeBox.Text = AppLocale.DefaultWakeName(resolved);
            };
            Toggle(AppLocale.T("Слушать микрофон", "Listen to microphone"), edit.Voice.Microphone,
                value => edit.Voice = edit.Voice with { Microphone = value });
            voiceStatus = new TextBlock
            {
                Text = desktop.SpeechStatus,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153)),
                Margin = new(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            };
            content.Children.Add(voiceStatus);
            Toggle(AppLocale.T("Плавная анимация Капли", "Smooth Drop animation"), edit.Motion, v => edit.Motion = v);
        });

        Card(AppLocale.T("Локальное распознавание", "Local Speech Recognition"), () =>
        {
            var modes = new[] { "auto", "cuda", "cpu" };
            TextBlock? setupNote = null;
            Button? installBtn = null;

            void RefreshSetupUi()
            {
                if (setupNote == null || installBtn == null) return;
                if (desktop.Isolated)
                {
                    setupNote.Visibility = Visibility.Collapsed;
                    installBtn.Visibility = Visibility.Collapsed;
                    return;
                }
                var state = SpeechSetup.Inspect(edit.Voice.Recognizer);
                if (state.Ready)
                {
                    var engineLabel = state.HasWhisperTurbo && edit.Voice.Recognizer != "cpu"
                        ? AppLocale.T("Whisper Turbo (GPU) готов", "Whisper Turbo (GPU) ready")
                        : AppLocale.T("Whisper Small (CPU) готов", "Whisper Small (CPU) ready");
                    setupNote.Text = engineLabel;
                    setupNote.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                    setupNote.Visibility = Visibility.Visible;
                    installBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var wantGpu = edit.Voice.Recognizer == "cuda" || (edit.Voice.Recognizer == "auto" && state.HasNvidiaGpu);
                    setupNote.Text = AppLocale.T(
                        $"Движок Whisper не установлен ({state.EstimatedDownloadText(wantGpu)}).",
                        $"Whisper engine is not installed ({state.EstimatedDownloadText(wantGpu)}).");
                    setupNote.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                    setupNote.Visibility = Visibility.Visible;
                    installBtn.Visibility = Visibility.Visible;
                }
            }

            Select(AppLocale.T("Движок Whisper", "Whisper engine"),
                [AppLocale.T("Авто", "Auto"), "GPU (Whisper Turbo)", "CPU (Whisper Small)"],
                Array.IndexOf(modes, edit.Voice.Recognizer),
                i =>
                {
                    edit.Voice = edit.Voice with { Recognizer = modes[Math.Max(0, i)] };
                    RefreshSetupUi();
                });

            var speechCodes = new List<string> { AppLocale.Auto, AppLocale.Detect, AppLocale.Russian, AppLocale.English };
            var sysSpeech = AppLocale.DetectSystemLanguage().ToUpperInvariant();
            var speechLabels = new List<string>
            {
                AppLocale.T($"Авто (система · {sysSpeech})", $"Auto (System · {sysSpeech})"),
                AppLocale.T("Автоопределение по речи", "Auto-detect spoken language"),
                "Русский (ru)",
                "English (en)"
            };
            var savedSpeechLang = AppLocale.NormalizeSpeechSetting(edit.Voice.Language);
            if (!speechCodes.Contains(savedSpeechLang))
            {
                speechCodes.Add(savedSpeechLang);
                speechLabels.Add(savedSpeechLang.ToUpperInvariant());
            }
            Select(AppLocale.T("Язык Whisper", "Whisper language"), [.. speechLabels],
                Math.Max(0, speechCodes.IndexOf(savedSpeechLang)),
                i => edit.Voice = edit.Voice with { Language = speechCodes[Math.Clamp(i, 0, speechCodes.Count - 1)] });

            var statusBar = new DockPanel { Margin = new(0, 4, 0, 0) };
            installBtn = new Button
            {
                Content = AppLocale.T("Установить Whisper…", "Install Whisper…"),
                Padding = new(14, 6, 14, 6),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(installBtn, Dock.Right);
            installBtn.Click += (_, _) =>
            {
                if (desktop.EnsureSpeechReady(this, edit.Voice.Recognizer))
                {
                    RefreshSetupUi();
                    desktop.Listen();
                }
            };
            setupNote = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new(0, 0, 10, 0)
            };
            statusBar.Children.Add(installBtn);
            statusBar.Children.Add(setupNote);
            content.Children.Add(statusBar);
            RefreshSetupUi();
        });

        KeyCard();
    }
}
