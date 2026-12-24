using System.Text.RegularExpressions;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    Pixel? notificationPosition;
    AnnotationStyle textStyle = new();
    long annotationRevision;

    // Describe the overlay without copying its text or the underlying window into the tool.
    string AnnotationTargets =>
        "text=" + (lastMessage == null ? "empty" : Panel.IsVisible ? "visible" : "hidden") +
        ", marker=" + (!Marker.Editable ? "empty" : Marker.IsVisible ? "visible" : "hidden");

    void HideText()
    {
        if (Pending != null) return;
        annotationRevision++;
        Panel.Hide();
    }

    Report EditAnnotation(AnnotationEdit edit, long revision, long display)
    {
        // Do not overwrite a newer message, or make a review or a click preview editable.
        var edited = Report.Confirmed("") with { LocalOnly = true, EditedOverlay = true };
        if (revision != annotationRevision || display != screenRevision || !Active || moving ||
            Pending != null || Panel.Choices.Children.Count > 0)
            return Report.Cancelled with { LocalOnly = true, EditedOverlay = true };
        if (edit.Target == AnnotationTarget.Marker)
        {
            if (!Marker.Edit(edit, Screen)) return new(AppLocale.T("На этом экране уже нет пометки.", "There is no marker on this screen."));
            annotationRevision++;
        }
        else if (edit.Action == AnnotationAction.Hide) HideText();
        else
        {
            if (lastMessage == null && edit.Caption == null && CurrentCard == null)
                return new(AppLocale.T("Нет надписи для изменения.", "There is no overlay note to edit."));
            if (edit.Action == AnnotationAction.Cursor)
            {
                var cursor = Native.Cursor();
                if (!Screen.Work.Contains(cursor)) return new(AppLocale.T("Курсор находится за пределами рабочего экрана.", "The cursor is outside the active display."));
                PinText(cursor);
            }
            if (edit.Action == AnnotationAction.Reset) notificationPosition = null;
            textStyle = textStyle.Apply(edit);
            if (edit.Caption is { } caption)
            {
                string heading = AppLocale.T("Надпись AERIS", "AERIS Note");
                RememberCard(caption, heading);
                Message(caption, heading);
            }
            else if (lastMessage == null && CurrentCard is { } card) Message(card.Text, card.Heading);
            else
            {
                annotationRevision++;
                Panel.Present(textStyle, Screen);
                if (!Panel.IsVisible) Panel.Show();
            }
            Panel.UpdateLayout();
            Align();
            if (edit.Action == AnnotationAction.Next) Panel.Scroll.PageDown();
            if (edit.Action == AnnotationAction.Previous) Panel.Scroll.PageUp();
        }
        Trace?.Invoke("annotation-edited");
        return edited;
    }

    void PinText(Pixel at)
    {
        notificationPosition = at;
        textStyle = textStyle with { X = null, Y = null, Dx = 0, Dy = 0 };
        annotationRevision++;
    }

    // Keep the result separate from transient statuses and progress messages.
    // The full text, including local-only results, never enters a model request.
    sealed record Card(string Text, string Heading, long Rules, Guid Session);
    Card? resultCard;
    Card? CurrentCard => resultCard is { } card && Active && card.Session == SessionId &&
        card.Rules == Protection.Revision ? card : null;

    void RememberCard(string text, string heading = "")
    {
        if (Active && !string.IsNullOrWhiteSpace(text)) resultCard = new(text, heading, Protection.Revision, SessionId);
    }
}
