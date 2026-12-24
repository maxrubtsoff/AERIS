using System.Security.Cryptography;
using System.Text;
using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // A literal command only. The model cannot synthesize keystrokes or supply keyboard shortcuts.
    async Task<Report> TypeAtCaret(Job job, string text)
    {
        if (!Options.Tools.Contains(Tool.Input)) return new(NoTools, true);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500 || text.Any(char.IsControl) ||
            Privacy.Clean(text) != text || text.Contains(Privacy.Hidden)) return new("Нужна короткая строка без скрытых данных.", true);
        Track();
        var window = Workspace.Identify(target);
        var display = Screen;
        var revision = Protection.Revision;
        if (window == null || !Workspace.Allows(window, true, Tool.Input)) return new(Excluded, true);
        const string empty = "Поставьте курсор в пустое однострочное поле на рабочем экране.";
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        if (Fields.FocusedEdit(window, display, true) is not { } field) return new(empty, true);
        bool Ready() => Screen == display && revision == Protection.Revision && Workspace.Allows(window, true, Tool.Input)
            && Native.GetForegroundWindow() == window.Handle && Native.Class(window.Handle) != "#32768";
        var language = text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') ? "ru-RU" : "en-US";
        async Task<Operation?> Inspect()
        {
            if (!Ready() || !Control.Valid(permit) || Fields.FocusedEdit(window, display, true) != field) return null;
            var view = await Task.Run(async () =>
            {
                using var frame = Capture.Take(display, job.Cancellation);
                if (frame == null || !frame.Contains(window.Handle) || !BlankInterior(frame, field.Box)) return null;
                var area = frame.Layers.First(l => l.Handle == window.Handle);
                return await Reading.RecognizeWindow(frame, area, job.Cancellation, language);
            }, job.Cancellation);
            if (view == null || !Ready() || !Control.Valid(permit) || Fields.FocusedEdit(window, display, true) != field) return null;
            var caption = Privacy.Clean(Native.Title(window.Handle));
            if (caption.Contains(Privacy.Hidden) || view.Text.Contains(Privacy.Hidden) ||
                view.Lines.Any(l => l.Bounds.Overlaps(field.Box))) return null;
            var nearby = view.Lines.Where(l => l.Bounds.Bottom < field.Box.Top && l.Bounds.Left < field.Box.Right &&
                l.Bounds.Right > field.Box.Left).OrderByDescending(l => l.Bounds.Bottom).FirstOrDefault();
            var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(view.Text)));
            return new(window.Surface, Effect.Write, $"{field.Handle}.{field.Box}", signature, caption,
                $"Ввести в активное поле «{text}»", nearby?.Text ?? "");
        }
        var operation = await Inspect();
        if (operation == null) return new(empty, true);
        var approval = Review.Groups(job, [operation]).Single();
        if (!await Ask(job, approval, "Набрать текст с клавиатуры?", field.Box)) return Report.Cancelled;
        permit = await Control.WaitAsync(job, waiting: Waiting);
        if (await Inspect() != operation || !approval.Consume(job, operation))
            return new("Поле или окно изменилось. Ввод отменён.", true);
        Trace?.Invoke("keyboard");
        bool AtField() => Ready() && Fields.FocusedEdit(window, display, false) == field;
        int sent = 0;
        while (sent < text.Length)
        {
            var typed = await Input.Type(permit, text[sent..], AtField, () => Fields.SameFocus(window.Handle, field.Handle));
            if (typed.Partial) return Report.Unknown;
            sent += typed.Count;
            if (sent == text.Length) break;
            if (!Control.Valid(permit))
            {
                permit = await Control.WaitAsync(job, waiting: Waiting);
                Panel.Hide();
                if (sent == 0 ? await Inspect() == operation : await MatchesPrefix(true)) continue;
            }
            return new("Ввод прерван. Проверьте уже набранную часть.", true);
        }
        permit = await Control.WaitAsync(job, waiting: Waiting);
        if (!await MatchesPrefix(false)) return Report.Unknown;
        Trace?.Invoke("verified");
        return Report.Confirmed("Проверено. Набранный текст совпадает.");

        async Task<bool> MatchesPrefix(bool resume)
        {
            // The caret can obscure the last letter in the first frame. Retry the observation only.
            foreach (var delay in new[] { 130, 430 })
            {
                await Task.Delay(delay, job.Cancellation);
                if (!AtField() || !Control.Valid(permit)) return false;
                var after = await Task.Run(async () =>
                {
                    using var frame = Capture.Take(display, job.Cancellation);
                    return frame?.Contains(window.Handle) == true ?
                        await Reading.VerifyInput(frame, field.Box, job.Cancellation, language) : null;
                }, job.Cancellation);
                if (after?.Lines.Length != 1 || after.Text != text[..sent]) continue;
                if (!AtField() || !Control.Valid(permit)) return false;
                return !resume || Fields.CaretX(field.Handle) is { } x && Math.Abs(x - after.Lines[0].Bounds.Right) < 8 * display.Scale;
            }
            return false;
        }
    }

    static bool BlankInterior(LocalFrame frame, Box box)
    {
        int pad = (int)Math.Ceiling(4 * frame.Screen.Scale);
        if (box.Width < 30 || box.Height < pad * 2 + 5 || !frame.Screen.Bounds.Covers(box)) return false;
        int offset = (box.Top - frame.Screen.Bounds.Top) * frame.Stride + (box.Left - frame.Screen.Bounds.Left) * 4;
        int color = BitConverter.ToInt32(frame.Data, offset + box.Height / 2 * frame.Stride + box.Width / 2 * 4);
        for (int y = pad; y < box.Height - pad; y++)
            for (int x = pad + 3; x < box.Width - pad; x++)
                if (BitConverter.ToInt32(frame.Data, offset + y * frame.Stride + x * 4) != color) return false;
        return true;
    }
}
