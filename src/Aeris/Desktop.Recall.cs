using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    async Task<Report> ReturnToWindow(Job job, (string Topic, Surface[] Windows) reference)
    {
        const string missing = "В этом сеансе не нашёл такого документа на рабочем экране.";
        var display = Screen;
        var revision = Protection.Revision;
        if (reference.Windows.Length > 1) return new("Нашёл эту ссылку в нескольких окнах. Какое открыть?", true);
        if (reference.Windows is not [var source] || !Protection.Allows(source)) return new(missing, true);
        var pass = await Control.WaitAsync(job, waiting: Waiting);
        if (!Control.Valid(pass) || revision != Protection.Revision || Screen != display) return new(Changed, true);
        Track();
        var window = Workspace.Identify(target);
        if (window?.Surface != source)
        {
            if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
            window = Workspace.Applications().SingleOrDefault(w => w.Surface == source);
            if (window == null) return new("Видел этот документ в сеансе. Его прежнее окно сейчас недоступно.", true);
            if (await Foreground(job, window) is not { } current) return new(Changed, true);
            pass = current;
        }
        if (!Control.Valid(pass) || display != Screen || revision != Protection.Revision ||
            !Workspace.Visible(window) || Native.GetForegroundWindow() != window.Handle) return new(Changed, true);
        var view = await Examine(job, window, false);
        if (view.Window != window || !Matches(view) || !Control.Valid(pass)) return new(Changed, true);
        if (!VisualMemory.ContainsTopic(reference.Topic, view.Text))
            return new("Нашёл прежнее окно, но сейчас в нём другой текст. Какой документ нужен?", true);
        Trace?.Invoke("recalled");
        return Report.Confirmed($"Проверено. Вернулся к окну «{Short(Privacy.Clean(Native.Title(window.Handle)), 180)}».");
    }
}
