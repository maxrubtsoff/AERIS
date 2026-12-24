using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aeris.Windows;
using Aeris.Core;

namespace Aeris.UI;

public partial class Marker : Window
{
    internal Marker()
    {
        InitializeComponent();
        ApplyLocalization();
        SourceInitialized += (_, _) => this.Overlay(true);
    }

    internal void ApplyLocalization() => Title = AppLocale.T("AERIS • Подсказка", "AERIS • Hint");

    // Let the marker participate in the next frame before reading the live
    // control tree. A suspended compositor must not stall the UI thread.
    internal async Task NextFrame(CancellationToken cancellation)
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(object? sender, EventArgs e) => frame.TrySetResult();
        CompositionTarget.Rendering += OnFrame;
        try { await Task.WhenAny(frame.Task, Task.Delay(125, cancellation)); }
        finally { CompositionTarget.Rendering -= OnFrame; }
        cancellation.ThrowIfCancellationRequested();
    }

    AnnotationStyle style = AnnotationStyle.Marker;
    (Box Box, Display Screen, string Note)? active;
    internal bool Editable => active != null;
    internal long Revision { get; private set; }

    internal void Clear()
    {
        active = null;
        if (IsVisible) Hide();
    }

    internal void ResetStyle() => style = AnnotationStyle.Marker;

    internal bool Edit(AnnotationEdit edit, Display screen)
    {
        if (active is not { } target || target.Screen != screen) return false;
        if (edit.Action == AnnotationAction.Hide) Hide();
        else
        {
            style = style.Apply(edit);
            Point(target.Box, screen, edit.Caption ?? target.Note, false);
        }
        return true;
    }

    internal void Point(Box box, Display screen, string note, bool click)
    {
        Revision++;
        if (!screen.Bounds.Covers(box)) { Clear(); return; }
        // Click previews are always tied to the live target, never to a user-adjusted label.
        active = click ? null : (box, screen, note);
        var ink = click ? AnnotationStyle.Marker : style;
        Prompt.ApplyInk(Note, Card, ink);
        Outline.Opacity = Nib.Opacity = ink.Opacity / 100d;
        Nib.Fill = Oval.Stroke = Ring.BorderBrush = Note.Foreground;
        bool oval = ink.Shape == "oval", underline = ink.Shape == "underline";
        Oval.Visibility = OvalHalo.Visibility = oval ? Visibility.Visible : Visibility.Collapsed;
        Ring.Visibility = Halo.Visibility = oval ? Visibility.Collapsed : Visibility.Visible;
        Ring.BorderThickness = underline ? new(0, 0, 0, 3) : new(2.7);
        Halo.BorderThickness = underline ? new(0, 0, 0, 5) : new(5);
        Ring.CornerRadius = Halo.CornerRadius = new(underline ? 0 : 10);
        Nib.Visibility = underline ? Visibility.Collapsed : Visibility.Visible;
        var scale = screen.Scale;
        int Px(double n) => (int)Math.Ceiling(n * scale);
        var bounds = screen.Bounds;
        int pad = Px(4);
        var ring = new Box(box.Left - pad, box.Top - pad, box.Right + pad, box.Bottom + pad).Clip(bounds);
        Outline.Width = ring.Width / scale;
        Outline.Height = ring.Height / scale;
        var start = new Pixel(ring.Left, ring.Top);
        int right = ring.Right + Px(28), bottom = ring.Bottom + Px(29);

        Note.Text = note;
        Card.Visibility = note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (note.Length != 0)
        {
            var work = screen.Work;
            Card.MaxWidth = Math.Min(ink.Width, work.Width / scale);
            Card.MaxHeight = work.Height * .5 / scale;
            Card.Measure(new(Card.MaxWidth, Card.MaxHeight));
            int width = Px(Card.DesiredSize.Width), height = Px(Card.DesiredSize.Height);
            int top = ring.Bottom + Px(6);
            if (top + height > work.Bottom) top = ring.Top - height - Px(6);
            var position = ink.Place(work, width, height, new(ring.Left, top), scale);
            // Bound the transparent window by the union of the target and its movable caption.
            start = new(Math.Min(start.X, position.X), Math.Min(start.Y, position.Y));
            right = Math.Max(right, position.X + width);
            bottom = Math.Max(bottom, position.Y + height);
            Canvas.SetLeft(Card, (position.X - start.X) / scale);
            Canvas.SetTop(Card, (position.Y - start.Y) / scale);
        }
        var x = (ring.Left - start.X) / scale;
        var y = (ring.Top - start.Y) / scale;
        Canvas.SetLeft(Outline, x);
        Canvas.SetTop(Outline, y);
        Canvas.SetLeft(Nib, x + (click ? Outline.Width / 2 : Outline.Width - 2));
        Canvas.SetTop(Nib, y + (click ? Outline.Height / 2 : Outline.Height - 3));
        Width = (Math.Min(bounds.Right, right) - start.X) / scale;
        Height = (Math.Min(bounds.Bottom, bottom) - start.Y) / scale;
        if (!IsVisible) Show();
        this.PlaceOverlay(start);
    }
}
