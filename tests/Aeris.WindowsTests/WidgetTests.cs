using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task WidgetTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Cloud = new(), Transfer = new(Transfer.Warn, 150, 100),
            Exclusions = [] });
        host.Activate();
        for (int layout = 0; layout < 2; layout++)
        {
            host.Switch(Display.All()[layout % Display.All().Length]);
            await Scene(0x806b, layout, $"instruments {layout}");
            string code = JournalLines().Last(l => l.StartsWith("code "))[5..];
            await SelectWidgets(code);
            await BranchAndFocus(code);
            await ScaleWidgets("Offset", "scale", false);
            Console.WriteLine($"Controls PASS, layout {layout}");
        }
        await Scene(0x806b, 2, "instruments 2");
        var first = JournalLines().Length;
        var refused = await WidgetRequest("В этом окне выбери жёлтый.", q =>
        {
            Assert(q.Screen.Split("(выбрано)").Length == 3, "missing original selection " + q.Screen);
            return Execute("select", WidgetLabel(q, "Yellow"))(q);
        });
        Assert(refused.Contains("выделение") && first == JournalLines().Length, "lost previous selection " + refused);
        await Scene(0x806b, 3, "instruments 3");
        first = JournalLines().Length;
        var same = await WidgetRequest("Здесь открой вкладку Paper.", q =>
            Execute("select", WidgetLabel(q, "Paper"))(q));
        Assert((same.Contains("Уже выбран") || same.Contains("выделение")) && first == JournalLines().Length,
            "inconsistent tab input " + same);
        Console.WriteLine("Multiple selection and current page left intact");
        var blocked = await WidgetRequest("Здесь поставь половину шкалы.", q =>
        {
            Assert(q.Screen.Contains("шкала неизвестна") && !q.Screen.Contains("от -30"), "native range leak " + q.Screen);
            return Adjust("Marker", "percent", 50)(q);
        });
        Assert(blocked.Contains("недоступен") && first == JournalLines().Length, "integration disabled " + blocked);
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration] });
        await ScaleWidgets("Marker", "marker", true);
        await InterruptWidgets();
        host.Command(LocalCommand.End);
    }

    static string WidgetLabel(PromptSnapshot q, string prefix)
    {
        var match = Regex.Match(q.Screen, Regex.Escape(prefix) + @" [A-Z]\d{3}\b");
        Assert(match.Success, "missing visible label " + prefix + " in " + q.Screen);
        return match.Value;
    }

    static async Task<string> WidgetRequest(string request, Func<PromptSnapshot, Reply> proposed, bool? approval = null,
        Func<Task>? beforeApproval = null)
    {
        using var model = new ScriptedPlanner(proposed);
        host.Submit(request);
        await Until(() => host.Pending != null || !host.Control.Running, "widget request");
        if (approval != null)
        {
            Assert(host.Pending is { Risk: >= Risk.Significant }, "expected confirmation " + host.LastMessage);
            var id = host.Pending!.Id;
            if (beforeApproval != null) await beforeApproval();
            host.Respond(id, approval.Value);
        }
        else Assert(host.Pending == null, "unexpected confirmation " + host.LastMessage);
        await Until(() => !host.Control.Running, "widget finish");
        model.Verify(1);
        return host.LastMessage ?? "";
    }

    static Func<PromptSnapshot, Reply> Adjust(string label, string action, double? amount = null) => q =>
    {
        Assert(q.Available.Split(' ').Contains("control"), "control unavailable");
        var step = new Dictionary<string, object>
        {
            ["action"] = "control", ["value"] = action, ["target"] = WidgetLabel(q, label),
            ["risk"] = "low", ["confirm"] = false, ["reversible"] = true, ["others"] = false,
            ["reason"] = "Изменение видимого элемента", ["complete"] = true
        };
        if (amount.HasValue) step["amount"] = amount.Value;
        return PlanReply(step);
    };

    static async Task InterruptWidgets()
    {
        await Scene(0x806b, 0, "instruments 0");
        var first = JournalLines().Length;
        foreach (bool stop in new[] { true, false })
        {
            using var model = new ScriptedPlanner(Adjust("Offset", "set", 0));
            host.Submit("В этом окне поставь ноль.");
            await Until(() => host.Pending != null || !host.Control.Running, "slider confirmation");
            Assert(host.Pending != null && host.LastMessage!.Contains("Было -10, станет 0."), "incomplete proposal");
            var id = host.Pending!.Id;
            if (stop) host.Command(LocalCommand.Stop);
            else host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
            host.Respond(id, true);
            await Until(() => !host.Control.Running, "widget interruption");
            host.Respond(id, true);
            host.Protection.End();
            model.Verify(1);
        }
        Assert(JournalLines().Length == first, "changed after stop or exclusion");
        Console.WriteLine("Widget stop and exclusion PASS");
    }

    static async Task BranchAndFocus(string code)
    {
        var first = JournalLines().Length;
        var expanded = await WidgetRequest("Открой ветвь с альбомом в этом окне.", Adjust("Album", "expand"));
        Assert(Last == "expand Album " + code && expanded.Contains("раскрыт"), "opening " + expanded + " " + Last);
        var node = await WidgetRequest("В этом окне выбери южную часть.", q =>
            Execute("select", WidgetLabel(q, "South"))(q));
        Assert(Last == "node South " + code && node.Contains("South " + code), "selected " + node + " " + Last);
        var closed = await WidgetRequest("Здесь верни дерево в свёрнутый вид.", Adjust("Album", "collapse"));
        Assert(JournalLines().Skip(first).Contains("collapse Album " + code) && closed.Contains("свёрнут"),
            "closing " + closed + " " + Last);
        int dispatched = events.Count(e => e.Event == "dispatch");
        var focus = await WidgetRequest("В этом окне поставь курсор в заголовок.", Adjust("Title", "focus"));
        Assert(Last == "focus " + code && focus.Contains("Фокус на"), "focus " + focus + " " + Last);
        Assert(events.Count(e => e.Event == "dispatch") == dispatched + 1, "repeated focus request");
        var active = Fields.FocusedChild(handle);
        Assert(active != 0 && Native.Class(active).Contains(".EDIT.", StringComparison.OrdinalIgnoreCase),
            "window did not focus the text field");
        var changes = JournalLines().Skip(first).ToArray();
        foreach (var verb in new[] { "expand", "collapse", "node South" })
            Assert(changes.Count(c => c.StartsWith(verb)) == 1, "wrong event count " + verb);
    }

    static async Task ScaleWidgets(string label, string log, bool native)
    {
        var first = JournalLines().Length;
        var rejected = await WidgetRequest("Здесь поставь девятьсот.", q =>
        {
            Assert(q.Screen.Contains("от -30 до 50, сейчас -10"), "wrong scale " + q.Screen);
            return Adjust(label, "set", 900)(q);
        });
        Assert(rejected.Contains("значение шкалы"), "out of range " + rejected);
        await WidgetRequest("В этом окне поставь на три четверти шкалы.", Adjust(label, "percent", 75), false);
        Assert(JournalLines().Length == first, "changed before consent");
        var moved = await WidgetRequest("В этом окне поставь на три четверти шкалы.", Adjust(label, "percent", 75), true);
        Assert(Last == log + " 30" && moved.Contains("30"), "wrong range " + moved + " " + Last);
        var unchanged = await WidgetRequest("Здесь поставь тридцать.", Adjust(label, "set", 30));
        Assert(unchanged.Contains("Уже выполнено"), "repeat " + unchanged);
        var lower = await WidgetRequest("Здесь оставь на пять делений меньше.", Adjust(label, "decrease", 5), true);
        Assert(Last == log + " 25" && lower.Contains("25"), "relative " + lower + " " + Last);
        var add = await WidgetRequest("Измени на шаг вверх в этом окне.", Adjust(label, "increase"), true);
        Assert(Last == log + " 26" && add.Contains("26"), "increment " + add + " " + Last);
        var denied = await WidgetRequest("Сколько здесь сейчас делений?", Adjust(label, "increase"));
        Assert(denied.Contains("рамки просьбы"), "read only " + denied);
        Assert(JournalLines().Skip(first).SequenceEqual([log + " 30", log + " 25", log + " 26"]),
            "wrong journal " + string.Join(", ", JournalLines().Skip(first)));
        if (native)
        {
            var fractional = await WidgetRequest("Здесь поставь полтора.", Adjust(label, "set", 1.5));
            Assert(fractional.Contains("значение шкалы") && Last == "marker 26", "rounded native scale");
            return;
        }
        var changed = await WidgetRequest("В этом окне поставь ноль.", Adjust(label, "set", 0), true, async () =>
        {
            PostMessageW(handle, 0x806c, 0, 0);
            await Until(() => Last == "scale -8", "human changed position");
        });
        Assert(changed == Desktop.Changed && Last == "scale -8", "stale state " + changed + " " + Last);
    }

    static async Task SelectWidgets(string code)
    {
        static Func<PromptSnapshot, Reply> Select(string prefix) => q =>
            Execute("select", WidgetLabel(q, prefix))(q);

        var first = JournalLines().Length;
        var tab = await WidgetRequest("В этом окне открой вторую вкладку.", Select("Stage"));
        Assert(Last == "tab 1" && tab.Contains("Stage " + code), "tab " + tab + " • " + Last);
        var same = await WidgetRequest("Здесь выбери Stage.", Select("Stage"));
        Assert(same.Contains("Уже выбран"), "repeat " + same);
        await WidgetRequest("Здесь поставь самый быстрый режим.", Select("Quick"), false);
        Assert(JournalLines().Length == first + 1, "unexpected input after refusal");
        var mode = await WidgetRequest("Здесь поставь самый быстрый режим.", Select("Quick"), true);
        Assert(Last == "quick True" && mode.Contains("Quick " + code), "option " + mode + " • " + Last);
        var denied = await WidgetRequest("Проверь, какой режим выбран в этом окне.", Select("Full"));
        Assert(denied.Contains("рамки просьбы"), "changed while reading " + denied);
        Assert(JournalLines().Skip(first).SequenceEqual(["tab 1", "quick True"]), "wrong selection or duplicate");
    }
}
