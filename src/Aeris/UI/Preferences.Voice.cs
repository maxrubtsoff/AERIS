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
        Page("Основное");
        Index("Основное", "основное голос имя микрофон аэрис анимация капля whisper установка клавиши хоткеи стоп пауза");

        Card("Голос и Капля", () =>
        {
            Field("Имя для вызова", edit.Name, v => edit.Name = v, 200);
            Toggle("Слушать микрофон", edit.Voice.Microphone,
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
            Toggle("Плавная анимация Капли", edit.Motion, v => edit.Motion = v);
        });

        Card("Локальное распознавание", () =>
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
                        ? "Whisper Turbo (GPU) готов"
                        : "Whisper Small (CPU) готов";
                    setupNote.Text = engineLabel;
                    setupNote.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                    setupNote.Visibility = Visibility.Visible;
                    installBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var wantGpu = edit.Voice.Recognizer == "cuda" || (edit.Voice.Recognizer == "auto" && state.HasNvidiaGpu);
                    setupNote.Text = $"Движок Whisper не установлен ({state.EstimatedDownloadText(wantGpu)}).";
                    setupNote.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                    setupNote.Visibility = Visibility.Visible;
                    installBtn.Visibility = Visibility.Visible;
                }
            }

            Select("Движок Whisper", ["Авто", "GPU (Whisper Turbo)", "CPU (Whisper Small)"],
                Array.IndexOf(modes, edit.Voice.Recognizer),
                i =>
                {
                    edit.Voice = edit.Voice with { Recognizer = modes[Math.Max(0, i)] };
                    RefreshSetupUi();
                });

            var statusBar = new DockPanel { Margin = new(0, 4, 0, 0) };
            installBtn = new Button
            {
                Content = "Установить Whisper…",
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
