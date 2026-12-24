using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.UI;

public partial class Prompt : Window
{
    bool interactive;
    internal Prompt()
    {
        InitializeComponent();
        ApplyLocalization();
        SourceInitialized += (_, _) => this.Overlay(true);
        // Only explicit buttons (enrolment, recovery, verification) may take a mouse click.
        Surface.LayoutUpdated += (_, _) =>
        {
            if (!IsVisible) return;
            bool buttons = FirstVoice.IsVisible || Choices.Children.Count != 0;
            if (interactive == buttons) return;
            interactive = buttons;
            this.PassClicks(!interactive);
        };
        Closing += (_, e) => { if (!Exiting) { e.Cancel = true; Hide(); } };
    }

    internal void ApplyLocalization()
    {
        Title = AppLocale.T("AERIS • Надпись", "AERIS • Overlay");
        NetworkStatus.Text = AppLocale.T("Нет сети. Доступны локальные действия.", "Offline. Local actions remain available.");
        FirstVoice.Content = AppLocale.T("Добавить голос", "Add voice");
    }

    internal void Present(AnnotationStyle style, Display screen)
    {
        var width = screen.Work.Width / screen.Scale;
        var height = screen.Work.Height / screen.Scale;
        Surface.MaxWidth = Math.Clamp(style.Width, 100, Math.Max(100, width - 32));
        Scroll.MaxHeight = Math.Max(64, height * .60);
        ApplyInk(Reply, Ink, style);
    }

    internal static void ApplyInk(TextBlock text, FrameworkElement container, AnnotationStyle style)
    {
        var ink = (Color)ColorConverter.ConvertFromString(style.Color);
        var contrast = ink.R * .2126 + ink.G * .7152 + ink.B * .0722 > 140 ? Colors.Black : Colors.White;
        text.Foreground = new SolidColorBrush(ink);
        text.FontSize = style.Size;
        text.FontWeight = style.Bold ? FontWeights.Bold : FontWeights.SemiBold;
        text.TextAlignment = style.Align switch
        {
            "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left
        };
        container.Opacity = style.Opacity / 100d;
        text.Effect = new DropShadowEffect { Color = contrast, ShadowDepth = 0, BlurRadius = 3, Opacity = 1 };
        container.Effect = new DropShadowEffect { Color = contrast, ShadowDepth = 0, BlurRadius = 7, Opacity = .94 };
    }

    internal bool Exiting { get; set; }
}
