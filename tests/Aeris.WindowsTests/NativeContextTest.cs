using System.Text;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void CheckNativeContext()
    {
        var area = new Box(0, 0, 1200, 900);
        var elements = new List<Fact>();
        for (int i = 0; i < 50; i++)
        {
            int x = i / 25 * 400, y = i % 25 * 32;
            string label = $"Открыть документ из списка {i}";
            elements.Add(new($"b{i}", "Button", label, "", new(x, y, x + 350, y + 30), true, "", null!));
            elements.Add(new($"t{i}", "Text", label, "", new(x + 2, y + 2, x + 340, y + 28), true, "", null!));
        }
        elements.Add(new("confirm", "Button", "Применить", "", new(820, 90, 950, 120), true, "", null!)
            { Overlay = "dialog", Focused = true });
        var state = new Inspection("Документы", [.. elements], "1");
        var sb = new StringBuilder();
        Desktop.NativeAgent.AppendControls(sb, state, area, compact: true);
        Assert(sb.ToString().Split('\n').Count(l => l.StartsWith('#')) == 51,
            "nested text must not duplicate button captions");
        Assert(state.Choice("#1") == elements[^1] && sb.ToString().Contains("Button[dialog] [focused]"),
            "focused dialog action must remain addressable");
        Assert(state.ShortRefOf(elements[98]) != null, "last button lost during compaction");
        var history = new List<AgentMessage>();
        int chars = 0, images = 0;
        for (int i = 0; i < 10; i++)
        {
            history.Add(AgentMessage.Tool($"c{i}", $"Клик {i}.\n\nАктивное окно: Документы\n{sb}", [1, 2, 3]));
            Desktop.NativeAgent.PruneMessages(history);
            chars += history.Sum(m => m.Text.Length);
            images += history.Count(m => m.Image != null);
        }
        Console.WriteLine($"Native UIA chars={sb.Length}, 10 requests: tool chars={chars}, images={images}");
        Assert(images == 23 && history[^1].Image != null && history[^2].Image != null,
            "prune stale screenshots with their UIA tables and preserve the two freshest");
        Assert(!Desktop.NativeAgent.PruneMessages(history), "a second cleanup must leave the prefix intact");

        var first = elements[0] with { Label = "Открыть", Checked = false, Selected = true };
        var second = elements[2] with { Label = first.Label };
        var otherText = elements[5] with { Label = first.Label };
        var hidden = first with { Label = "Скрытый", Value = Privacy.Hidden };
        var disabled = second with { Label = "Отключён", Enabled = false };
        var controls = new Inspection("Окно", [first, second, otherText, hidden, disabled], "2");
        sb.Clear();
        Desktop.NativeAgent.AppendControls(sb, controls, area, compact: true);
        Assert(controls.Choice("#1") == first && controls.Choice("#2") == second &&
            controls.Choice("#3") == otherText, "do not collapse siblings or unrelated text with the same label");
        Assert(sb.ToString().Contains("[unchecked] [selected]") &&
            !sb.ToString().Contains("Скрытый") && !sb.ToString().Contains("Отключён") &&
            controls.Choice("#4") == null, "state flags, privacy or disabled filtering regressed");

        var rows = Enumerable.Range(0, 100).Select(i => new Fact($"item{i}", "ListItem",
            $"Длинная подпись видимого элемента списка документов {i}", "", new(0, i * 8, 460, i * 8 + 8),
            true, "", null!)).ToArray();
        rows[^1] = rows[^1] with { Overlay = "menu", Kind = "MenuItem" };
        var compact = new Inspection("Список", rows, "3");
        var detailed = new Inspection("Список", rows, "4");
        sb.Clear();
        Desktop.NativeAgent.AppendControls(sb, compact, area, compact: true);
        var full = new StringBuilder();
        Desktop.NativeAgent.AppendControls(full, detailed, area, compact: false);
        Assert(compact.Choice("#1") == rows[^1] && sb.ToString().Contains("observe()"),
            "compact mode must surface late menu items and explain how to expand");
        Assert(compact.ShortRefOf(rows[^2]) == null && detailed.ShortRefOf(rows[^2]) != null &&
            full.Length > sb.Length, "explicit observation must recover omitted controls");
        Console.WriteLine($"Dense list: compact={sb.Length}, detailed={full.Length}");

        const string answer = "Прочитано на экране";
        var file = AgentMessage.Tool("file", "Изображение образца", [4]);
        var mixed = new List<AgentMessage>
        {
            file, AgentMessage.Tool("read", Desktop.NativeAgent.WithVisionAnswer("Окно\n" + full, "test", answer)),
            AgentMessage.Tool("next", full.ToString(), [5]),
            AgentMessage.Tool("last", sb.ToString(), [6]),
            AgentMessage.Tool("now", sb.ToString(), [7])
        };
        Assert(Desktop.NativeAgent.PruneMessages(mixed) && mixed[0] == file &&
            mixed[1].Text.EndsWith(answer, StringComparison.Ordinal) && mixed[1].Text.Contains("координаты устарели") &&
            mixed[1].Text.Length < 200 &&
            mixed[2].Image == null && mixed[3].Image != null && mixed[4].Image != null,
            "preserve file attachments and vision answers when trimming old observations");

        sb.Clear();
        Desktop.NativeAgent.AppendControls(sb, new Inspection("Пусто", [hidden, disabled], "5"), area, compact: true);
        var frames = Enumerable.Range(0, 4)
            .Select(i => AgentMessage.Tool($"f{i}", sb.ToString(), [(byte)i])).ToList();
        Assert(Desktop.NativeAgent.PruneMessages(frames) && frames.Count(m => m.Image != null) == 2 &&
            !Desktop.NativeAgent.PruneMessages(frames), "screens without accessible controls must age out too");
        Console.WriteLine("Native context PASS");
    }
}
