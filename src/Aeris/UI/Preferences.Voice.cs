using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aeris.Core;

namespace Aeris.UI;

public partial class Preferences
{
    TextBlock voiceStatus = null!;
    internal void ShowSpeechStatus(string status) => voiceStatus.Text = status;

    void GeneralPage()
    {
        Page("Основное");
        Index("Основное", "основное голос имя микрофон аэрис анимация капля whisper клавиши хоткеи стоп пауза");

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
            Select("Движок Whisper", ["Авто", "GPU (Whisper Turbo)", "CPU (Whisper Small)"],
                Array.IndexOf(modes, edit.Voice.Recognizer),
                i => edit.Voice = edit.Voice with { Recognizer = modes[Math.Max(0, i)] });
        });

        KeyCard();
    }
}
