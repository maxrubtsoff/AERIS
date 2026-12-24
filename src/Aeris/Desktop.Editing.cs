using Aeris.Core;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    readonly Edits edits = new();
    internal List<Draft> Drafts { get; } = [];

    async Task<Report> NewDraft(Job job, string text)
    {
        const string app = "aerisnotes";
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
        if (!Protection.Allows(new(app, "new"))) return new(Excluded);
        var display = Screen;
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        if (!Control.Valid(permit) || display != Screen) return new(Changed);
        var draft = new Draft(text);
        var area = display.Work;
        draft.Left = area.Center.X / display.Scale - draft.Width / 2;
        draft.Top = area.Center.Y / display.Scale - draft.Height / 2;
        Drafts.Add(draft);
        draft.Show();
        var h = draft.Hwnd();
        var window = new AppWindow(h, Environment.ProcessId, new(app, $"{Environment.ProcessId}.{h:x}"));
        Workspace.Documents[h] = window;
        draft.Closed += (_, _) => { Workspace.Documents.TryRemove(h, out _); Drafts.Remove(draft); };
        int width = Math.Min((int)(draft.Width * display.Scale), area.Width - 40);
        int height = Math.Min((int)(draft.Height * display.Scale), area.Height - 40);
        Native.SetWindowPos(h, 0, area.Center.X - width / 2, area.Center.Y - height / 2, width, height, 0);
        draft.Activate();
        draft.Editor.Focus();
        Trace?.Invoke("draft");
        if (!Workspace.Visible(window) || FieldState.Lines(draft.Editor.Text) != FieldState.Lines(text)) return Report.Unknown;
        target = h;
        return Report.Confirmed("Проверено. Создал черновик. Для записи на диск используйте «Сохранить как…».")
            with { Destination = window };
    }

    async Task<Report> Edit(Job job, EditRequest edit, Consequence? forecast = null, AppWindow? bound = null)
    {
        if (edit.Kind == EditKind.Create) return await NewDraft(job, edit.Value);
        var window = bound ?? FindWindow(edit.App);
        if (window == null && edit.App != null) return new(WindowUnclear, true);
        if (window == null || !Workspace.Visible(window)) return new(Excluded, true);
        bool read = edit.Kind == EditKind.Read;
        var mode = Options.Mode(window.Surface.App);
        var display = Screen;
        bool background = Native.GetForegroundWindow() != window.Handle;
        bool independent = background && mode != Access.ForegroundOnly && (read || mode == Access.Background);
        var pass = independent ? await Control.WaitAsync(job, true) : await Foreground(job, window);
        if (pass == null) return new(Changed, true);
        bool Live(Permit p) => Control.Valid(p) && Workspace.Visible(window) && Screen == display &&
            (Native.GetForegroundWindow() == window.Handle) != independent;
        Task<FieldState[]> Probe() => Read(job, () => Fields.Read(window, Workspace, display, edit.Label, job.Cancellation));
        if (!Live(pass.Value)) return new(Changed, true);
        var fields = await Probe();
        if (!Live(pass.Value)) return new(Changed, true);
        if (fields.Length != 1) return new(fields.Length == 0 ? "Не нашёл доступного текстового поля." :
            "В окне несколько полей. Какое изменить?", true);
        var field = fields[0];
        Trace?.Invoke(independent ? "background-read" : "field-read");
        if (read) return new(field.Value.Length == 0 ? "Поле пустое." : field.Value, true);
        if (field.ReadOnly) return new("Поле доступно только для чтения.", true);
        if (independent && field.Tool != Tool.Integration)
        {
            if (await Foreground(job, window) == null) return new(Changed, true);
            return await Edit(job, edit, forecast, window);
        }
        string? text = edit.Kind == EditKind.Restore ? edits.Restore(window.Surface, field.Key, field.Value) : edit.Apply(field.Value);
        if (text == null) return new(edit.Kind == EditKind.Restore ?
            "Исходная правка этого сеанса отсутствует или документ уже изменён. Сохраняю текущий текст." :
            "Не нашёл указанный абзац. Какой текст нужно изменить?", true);
        text = FieldState.Lines(text);
        if (field.Value == text) return Report.Already("Уже выполнено. Текст совпадает.");
        if (!Unrestricted && (Privacy.Clean(text) != text || text.Contains(Privacy.Hidden))) return new("Поле содержит защищённые данные.", true);
        var step = EditOperation(window, field, text, forecast, edit.Kind);
        var review = Unrestricted ? new Decision(Risk.Low, false, "Прямое исполнение.") : RiskPolicy.Review(step);
        Review? group = null;
        if (!Unrestricted && review.RequiresConsent)
        {
            group = Review.Groups(job, [step]).Single();
            if (!await Ask(job, group, "Изменить текст?")) return Report.Cancelled;
        }
        pass = await Control.WaitAsync(job, independent, Waiting);
        if (!Live(pass.Value) || !Workspace.Allows(window, true, field.Tool)) return new(Changed, true);
        var again = await Probe();
        if (again.Length != 1 || field.Key != again[0].Key || !Live(pass.Value)) return new(Changed, true);
        var current = again[0];
        if (current.Value == text) return Report.Already("Уже выполнено. Текст совпадает.");
        if (!Unrestricted && (!field.Same(current) || group != null && !group.Consume(job, EditOperation(window, current, text, forecast, edit.Kind))))
            return new("Содержимое изменилось вручную. Правку не применил.", true);
        Trace?.Invoke(independent ? "background-write" : "field-write");
        await Read(job, () => Fields.Write(window, Workspace, current, text, () => Live(pass.Value)));
        job.Cancellation.ThrowIfCancellationRequested();
        if (!Workspace.Visible(window) || !Workspace.Allows(window, false, field.Tool)) return Report.Unknown;
        // Autocomplete can resize the edit or change its accessible caption.
        // Re-read by runtime identity, never re-dispatch the write.
        for (int i = 0; ; i++)
        {
            var after = await Read(job, () => Fields.Read(window, Workspace, display, "", job.Cancellation,
                identity: field.Key));
            job.Cancellation.ThrowIfCancellationRequested();
            if (!Live(pass.Value)) return Report.Unknown;
            if (after is [var observed] && observed.Key == field.Key && observed.Value == text) break;
            if (i == 3) return Report.Unknown;
            await Task.Delay(60 << i, job.Cancellation);
        }
        if (edit.Kind == EditKind.Restore) edits.Reverted(window.Surface, field.Key);
        else edits.Remember(new(window.Surface, field.Key, field.Value, text));
        Trace?.Invoke("verified");
        return Report.Confirmed("Проверено. " + (edit.Kind == EditKind.Restore ? "Прежний текст восстановлен." : "Текст изменён.")) with
        {
            Recheck = async token =>
            {
                if (!Live(pass.Value) || Workspace.Identify(window.Handle) != window) return false;
                var actual = await Read(job, () => Fields.Read(window, Workspace, display, "", token, identity: field.Key));
                return Live(pass.Value) && actual is [var match] && match.Key == field.Key && match.Value == text;
            }
        };
    }

    static Operation EditOperation(AppWindow window, FieldState field, string text, Consequence? forecast, EditKind kind = EditKind.Paragraph)
    {
        string title = Privacy.Clean(Native.Title(window.Handle));
        var effect = field.Value.Length == 0 || kind == EditKind.Write && forecast is { LowRiskEstimate: true }
            ? Effect.Write : Effect.Replace;
        return new(window.Surface, effect, field.Key,
            $"{field.Tool}|{field.Bounds}|{field.NativeId}", $"{title} — {field.Label}",
            field.Value.Length == 0 ? $"Ввести «{text}»" : $"Было «{field.Value}»\nСтанет «{text}»", title, forecast);
    }
}
