using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal IClipboardPort? SimulatedClipboard { get; set; }
    readonly WindowsClipboard systemClipboard = new();
    IClipboardPort? ClipboardPort => !Options.Tools.Contains(Tool.Integration) ? null :
        isolated ? SimulatedClipboard : systemClipboard;

    // Only provenance survives the task. The payload is never retained here.
    sealed record CopyOrigin(ClipboardStamp Stamp, Guid Session, Display Display, long Revision, AppWindow Source);
    CopyOrigin? copiedText;

    AppWindow? ClipboardSource(ClipboardStamp stamp, nint owner)
    {
        if (stamp.Owner == 0) return null;
        AppWindow? source;
        if (stamp.Owner == owner)
        {
            if (copiedText is not { } last || last.Stamp != stamp || last.Session != SessionId ||
                last.Display != Screen || last.Revision != Protection.Revision) return null;
            source = Workspace.Identify(last.Source.Handle);
            if (source != last.Source || !Workspace.Visible(source)) return null;
        }
        else
        {
            nint root = Native.GetAncestor(stamp.Owner, 2);
            source = Workspace.Identify(root);
            if (source == null || source.Pid != Native.Pid(stamp.Owner) ||
                !Workspace.Allows(source, tool: Tool.Integration)) return null;
        }
        return source.Surface.Browser ? null : source;
    }

    sealed partial class AgentRun
    {
        static readonly Report ClipboardChanged = new("Буфер обмена, поле или окно изменилось. Нужна новая просьба.", true);

        async Task<Report?> ClipboardTurn(Step step, AppWindow? window, View view, Permit permit)
        {
            if (step.Clipboard is not { } action || desk.ClipboardPort is not { } port) return new(NoTools, true);
            if (desk.Unrestricted)
            {
                if (action == ClipboardOperation.Copy)
                {
                    var sent = desk.Input.ShortcutDirect(permit, new(0x43, false, true, false));
                    if (sent == Dispatch.Blocked) return Report.NotStarted("Не удалось скопировать выделение.");
                    await Task.Delay(80, job.Cancellation);
                    return Report.Confirmed("Скопировано в буфер обмена.");
                }
                if (action == ClipboardOperation.Paste)
                {
                    var sent = desk.Input.ShortcutDirect(permit, new(0x56, false, true, false));
                    if (sent == Dispatch.Blocked) return Report.NotStarted("Не удалось вставить из буфера обмена.");
                    await Task.Delay(80, job.Cancellation);
                    return Report.Confirmed("Вставлено из буфера обмена.");
                }
                string clipText = "";
                try
                {
                    clipText = await desk.ui.InvokeAsync(() =>
                        System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : "");
                }
                catch { }
                var safe = Privacy.Clean(clipText);
                return Report.Confirmed(safe.Length == 0 ? "Буфер обмена пуст или не содержит текста." : $"В буфере обмена: {Short(safe, 800)}");
            }
            if (window == null || window.Surface.Browser || !desk.Workspace.Allows(window) ||
                !desk.Workspace.Allows(window, tool: Tool.Integration) || !desk.Matches(view)) return new(Excluded, true);
            if (!progress.TryStart(step, "clipboard")) return new("Уточните следующую операцию с буфером обмена.", true);
            var owner = desk.Icon.Hwnd();
            var clip = new PlainClipboard(port, owner);
            if (owner == 0 || clip.Stamp is not { } stamp) return new("Не удалось проверить версию буфера обмена.", true);

            bool Available() => desk.ClipboardPort == port && desk.Workspace.Allows(window, tool: Tool.Integration);
            Report result;
            if (action == ClipboardOperation.Copy)
            {
                var field = new ActiveText(desk, job, view, window, location, permit, Available);
                result = await CopyText(step, field, window, view, clip, stamp);
            }
            else
            {
                var source = desk.ClipboardSource(stamp, owner);
                if (source == null) return new("Не могу проверить источник буфера на этом мониторе. Скопируйте текст из доступного окна.", true);
                bool Same() => Available() && stamp == clip.Stamp && desk.ClipboardSource(stamp, owner) == source;
                var field = new ActiveText(desk, job, view, window, location, permit, Same);
                result = await ReadClipboard(step, field, source, clip, stamp, action == ClipboardOperation.Paste);
            }

            if (!result.Verified) return result;
            // Do not automatically offer the surrounding document in the next request.
            restrictedText = true;
            return Concluded(step, result, window.Surface) ? result : null;
        }

        async Task<Report> CopyText(Step step, ActiveText field, AppWindow window, View view,
            PlainClipboard clip, ClipboardStamp stamp)
        {
            var selected = await field.Probe();
            if (!field.Ready() || stamp != clip.Stamp || !ExpectedSelection(selected)) return ClipboardChanged;
            if (selected == null || LooksLikeSharePath(selected.Fragment.Selected) || Scope.ContainsPath(selected.Fragment.Selected))
                return new("Для копирования выделите один фрагмент обычного текста в доступном поле.", true);
            var value = selected.Fragment.Selected;
            var copy = field.Proposal(selected, Effect.Replace, $"Скопирую «{value}»", step.Impact);
            var review = Review.Groups(job, [copy]).Single();
            const string question = "Заменить содержимое буфера обмена? Прежняя копия будет потеряна даже при сбое записи. " +
                "Новая копия будет доступна другим программам и после завершения сеанса.";
            if (!await desk.Ask(job, review, question, selected.Field.Bounds)) return Report.Cancelled;
            if (await field.Refresh(selected) == null || stamp != clip.Stamp || !review.Consume(job, copy))
                return ClipboardChanged;
            var write = await Read(job, () => clip.Copy(stamp, value, field.Ready));
            if (!write.Cleared) return new("Буфер занят или изменился. Копирование отменено.", true);
            if (write.Verified is not { } current || !field.Ready() || current != clip.Stamp)
                return Report.Unknown with { Text = "Прежняя копия удалена. Запись новой копии не подтверждена. Повторять не буду." };
            desk.copiedText = new(current, desk.SessionId, view.Screen, view.Rules, window);
            return Report.Confirmed("Проверено. Выделение скопировано в буфер обмена без форматирования.");
        }

        async Task<Report> ReadClipboard(Step step, ActiveText field, AppWindow source,
            PlainClipboard clip, ClipboardStamp stamp, bool paste)
        {
            var selected = paste ? await field.Probe(allowCaret: true) : null;
            if (!field.Ready() || paste && !ExpectedSelection(selected)) return ClipboardChanged;
            if (paste && (selected == null || selected.Field.ReadOnly))
                return new("Установите каретку в обычное доступное для записи текстовое поле.", true);
            var inspect = new Operation(source.Surface, Effect.Observe, "clipboard", stamp.Sequence.ToString(),
                "Буфер обмена", "Только обычный текст, без передачи модели", "", step.Impact with { Confirm = true });
            var review = Review.Groups(job, [inspect]).Single();
            string prompt = paste ? "Прочитать буфер на этом компьютере, чтобы показать вставку? Перед правкой спрошу отдельно." :
                "Прочитать текст из буфера обмена вслух на этом компьютере?";
            if (!await desk.Ask(job, review, prompt, selected?.Field.Bounds)) return Report.Cancelled;
            if (selected == null ? !await field.Renew() : await field.Refresh(selected) == null) return ClipboardChanged;
            if (!review.Consume(job, inspect)) return ClipboardChanged;
            var text = await Read(job, () => clip.Read(stamp, field.Ready));
            if (!field.Ready()) return ClipboardChanged;
            if (text == null || LooksLikeSharePath(text))
                return new("Доступного обычного текста в буфере обмена нет. Ничего не изменил.", true);
            if (selected == null) return new(text, true) { LocalOnly = true };
            return await field.Replace(selected, text, step.Impact, "Из буфера обмена\n");
        }
    }
}
