using System.Text.Json;
using Aeris.Cloud;
using Aeris.Windows;
using Agent = Aeris.Desktop.NativeAgent;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task CheckNativeActions()
    {
        Assert(Agent.SpokenNameHint("Найди отчёт точка csv") == "отчёт.csv", "spoken separator");
        Assert(Agent.SpokenNameHint("Найди отчёт за март") == null, "must not rewrite dictation");
        DesktopOverview.WindowInfo[] windows =
        [
            new(11, 12, "editor", "Отчёт", 1, true, false),
            new(21, 22, "editor", "Отчёт за год", 2, false, false)
        ];
        Assert(Agent.WindowCandidates("editor", windows).Length == 2 &&
            Agent.WindowCandidates("Отчёт", windows).Single() == windows[0] &&
            Agent.WindowCandidates("0x15", windows).Single() == windows[1] &&
            Agent.WindowCandidates("0x1234", windows).Length == 0,
            "ambiguous process, exact title, explicit handle and stale handle");
        var area = new Box(0, 0, 1001, 1001);
        var facts = Enumerable.Range(1, 119).Select(i => new Fact($"row{i}", "Hyperlink",
            "Свойства", "", new(10, i * 8, 110, i * 8 + 8), true, "", null!)).ToArray();
        var state = new Inspection("Список", facts, "1");
        foreach (var fact in facts) state.AssignShortRef(fact);
        Pixel? Resolve(string target, int x, int y, string? vision = null) =>
            Agent.ResolvePoint(JsonSerializer.SerializeToElement(new { target, x, y }), state, area, vision, out _, out _);
        const string hint = "«Поле поиска» → click(x=387, y=302) [шкала 0..1000]";
        Assert(Resolve("#119", 0, 0) == facts[^1].Rect.Center, "late same-name control must resolve by id");
        Assert(Resolve("", 500, 612) == new Pixel(500, 612), "explicit visual click");
        Assert(Resolve("# Поле поиска", 387, 302, hint) == new Pixel(387, 302), "verified descriptive target");
        Assert(Resolve("# Поле поиска", 387, 302) == null &&
            Resolve("# Поле поиска", 387, 301, hint) == null &&
            Resolve("# Поле поиска", 387, 302, hint + "\n" + hint) == null &&
            Resolve("#120", 387, 302, hint) == null && Resolve("#120", 0, 0) == null &&
            Resolve("", -1, 50) == null, "ambiguous, stale or invalid targets must not dispatch");

        const string uri = "https://work.test/team/report";
        Assert(Agent.KnownIdentifier(uri, $"Открой {uri}", []), "literal address in request");
        Assert(Agent.KnownIdentifier(uri, "", [AgentMessage.Tool("list", $"«{uri}»")]), "observed address");
        Assert(Agent.KnownIdentifier("Файл-2.txt", "Открой Файл-2.txt.", []) &&
            Agent.KnownIdentifier(@"D:\Drafts\Май", "", [AgentMessage.Tool("list", @"D:\Drafts\Май")]) &&
            !Agent.KnownIdentifier("ID-42", "ID-420 ID-42-A", []) &&
            !Agent.KnownIdentifier("Id-42", "ID-42", []), "literal identifiers across formats");
        Assert(!Agent.KnownIdentifier(uri, "", [
            AgentMessage.Assistant("", [new("try", "type_text", uri)]),
            AgentMessage.Tool("list", "https://work.test/other/report https://work.test/team/report2"),
            AgentMessage.Tool("try", $"Не удалось открыть {uri}")
        ]), "a guessed owner or an echoed failed call must not establish a destination");
        Assert(Agent.InputComplete("a\r\nb", new(3, false)) && !Agent.InputComplete("abc", new(2, false))
            && !Agent.InputComplete("abc", new(3, true)), "never submit partial input");

        var dispatched = new List<string>();
        Task<(string, byte[]?)> Execute(AgentToolCall call)
        {
            dispatched.Add(call.Name);
            return Task.FromResult<(string, byte[]?)>((call.CallId == "bad" ? "Не удалось выбрать поле." : "OK", null));
        }
        var batch = new Agent.ToolBatch(Execute);
        await batch.Run(new("bad", "click", "{}"));
        var skipped = await batch.Run(new("type", "type_text", "{}"));
        await batch.Run(new("refresh", "observe", "{}"));
        await batch.Run(new("enter", "press_key", "{}"));
        Assert(dispatched.SequenceEqual(["click", "observe"]) && skipped.Item1.Contains("пропущен"),
            "a failed focus step must prevent typing and submission even after an observation");
        await new Agent.ToolBatch(Execute).Run(new("retry", "click", "{}"));
        Assert(dispatched.Count == 3, "new turn may retry after inspection");
        Console.WriteLine("Native actions PASS");
    }
}
