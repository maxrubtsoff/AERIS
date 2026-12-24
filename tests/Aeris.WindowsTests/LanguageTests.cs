using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // The test may ask Windows for the current thread language. A real request
    // to change it (even on the test process) would affect the user's system.
    sealed class TestLanguages : IKeyboardLanguages
    {
        public readonly KeyboardLanguages Reader = new();
        public bool RealRead, Reject, Ignore, Hide;
        public int Current, Reads, Delay, Pending = -1;
        public List<(nint Focus, nint Language)> Requests { get; } = [];
        public KeyboardLanguage[] Methods =
        [
            new(810, "de-DE", "Немецкий"),
            new(834, "fr-CA", "Французский"),
            new(871, "pt-BR", "Португальский")
        ];

        public KeyboardState? Read(uint thread)
        {
            Reads++;
            if (RealRead) return Reader.Read(thread);
            if (Hide) return null;
            if (Pending != -1 && Delay-- <= 0) { Current = Pending; Pending = -1; }
            return new([.. Methods], Current);
        }

        public bool Request(nint focus, nint id)
        {
            if (RealRead) throw new InvalidOperationException("Request during read-only test");
            Requests.Add((focus, id));
            if (Reject) return false;
            if (!Ignore)
            {
                Pending = Array.FindIndex(Methods, l => l.Id == id);
                Assert(Pending != -1, "invalid target language");
            }
            return true;
        }
    }

    static Func<PromptSnapshot, Reply> LanguageReply(string target, bool offered = true) => q =>
    {
        Assert(q.Available.Split(' ').Contains("language") == offered, "unexpected language tool");
        CheckFragmentRequest(q, "");
        return SingleControl("language", target, "");
    };

    static async Task LanguageReading(TestLanguages port)
    {
        await FragmentScene();
        var window = host.Workspace.Identify(handle)!;
        var focus = InputFocus.Capture(window, host.Screen);
        Assert(focus != null && focus.Handle == Fields.FocusedChild(handle), "wrong input focus");
        port.RealRead = true;
        var before = port.Read(focus!.Thread);
        Assert(before != null && before.Installed.Length > 0, "could not enumerate input methods");
        string result = await WidgetRequest("Какие языки ввода доступны?", LanguageReply("available"));
        Assert(before!.Installed.All(m => result.Contains(m.Title)) && result.Contains(before.Active.Title) &&
            port.Requests.Count == 0 && InputFocus.Capture(window, host.Screen) == focus &&
            port.Read(focus.Thread) is { } after && before.Same(after), "real layout observation " + result);
        Console.WriteLine($"Real input inventory PASS, {before.Installed.Length} layouts, no request to switch");
        port.RealRead = false;
    }

    const string LanguageGoal = "Переключи раскладку ввода";
    static async Task LanguageChanges(TestLanguages port)
    {
        await FragmentScene();
        int n = JournalLines().Length;
        var focus = Fields.FocusedChild(handle);
        port.Delay = 3;
        foreach (var (goal, tag, method) in new[]
        {
            ("Теперь мне нужен французский для набора", "fr", 1),
            ("Дальше буду печатать на португальском", "pt-BR", 2),
            ("Перейди на следующую раскладку", "next", 0),
            ("Пожалуйста, обратно на предыдущую", "previous", 2)
        })
        {
            int calls = port.Requests.Count;
            var target = port.Methods[method];
            using var provider = new ScriptedPlanner(LanguageReply(tag));
            host.Submit(goal);
            await Until(() => host.Pending != null || !host.Control.Running, "language review");
            Assert(port.Requests.Count == calls && host.Pending is { Risk: >= Risk.Significant } &&
                host.LastMessage!.Contains(target.Title) && host.LastMessage.Contains(port.Methods[port.Current].Title) &&
                host.LastMessage.Contains("Дневник") &&
                host.LastMessage.Contains("других окнах"), "no language review " + host.LastMessage);
            await RespondAndWait(host.Pending!.Id);
            var outcome = await FragmentEnd();
            Assert(outcome.StartsWith("Проверено") && outcome.Contains(target.Title) &&
                port.Requests.Count == calls + 1 && port.Requests.Last() == (focus, target.Id) && port.Current == method,
                "language verification " + outcome);
            provider.Verify(1);
        }
        int count = port.Requests.Count;
        var already = await WidgetRequest("Раскладку для португальского, пожалуйста", LanguageReply("pt"));
        var actual = await WidgetRequest("Какой язык ввода активен?", LanguageReply("current"));
        Assert(already.StartsWith("Уже") && actual.Contains("pt-BR") && port.Requests.Count == count &&
            Fields.FocusedChild(handle) == focus && JournalLines().Length == n, "unexpected change");
        Console.WriteLine("Language switches PASS");
    }

    static async Task LanguageLimits()
    {
        await FragmentScene();
        var port = new TestLanguages();
        host.SimulatedLanguages = port;
        var settings = host.Options;
        Assert(await WidgetRequest("Проверь язык ввода", LanguageReply("next")) == Desktop.NoTools, "read switched");
        Assert((await WidgetRequest(LanguageGoal, LanguageReply("xx"))).Contains("Уточните"), "unknown locale");
        port.Methods = [.. port.Methods, new(910, "fr-FR", "Французский")];
        Assert((await WidgetRequest(LanguageGoal, LanguageReply("fr"))).Contains("несколько"), "ambiguous locale");
        port.Hide = true;
        Assert((await WidgetRequest(LanguageGoal, LanguageReply("next"))).Contains("Не удалось"), "no reading");
        host.Configure(settings with { Tools = [Tool.Automation, Tool.Input] });
        Assert(await WidgetRequest(LanguageGoal, LanguageReply("next", false)) == Desktop.NoTools, "denied integration");
        host.Configure(settings);
        host.SimulatedLanguages = null;
        Assert(await WidgetRequest(LanguageGoal, LanguageReply("next", false)) == Desktop.NoTools, "real port in test");
        Assert(port.Requests.Count == 0, "unexpected switch");

        foreach (var reason in new[] { "decline", "stop", "focus", "title", "manual", "order", "exclude", "late" })
        {
            await FragmentScene();
            host.SimulatedLanguages = port = new();
            using var provider = new ScriptedPlanner(LanguageReply("next"));
            host.Submit(LanguageGoal);
            await Until(() => host.Pending != null || !host.Control.Running, "language change");
            var id = host.Pending!.Id;
            if (reason == "stop") host.Command(LocalCommand.Stop);
            if (reason == "focus") await MarkFragment(8);
            if (reason == "title") await MarkFragment(4);
            if (reason == "manual") port.Current = 2;
            if (reason == "order") Array.Reverse(port.Methods, 1, 2);
            if (reason == "exclude") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
            void Change(string tag) { if (tag == "language-check") port.Current = 1; }
            if (reason == "late") host.Trace += Change;
            try
            {
                await RespondAndWait(id, reason != "decline");
                Assert(!(await FragmentEnd()).StartsWith("Проверено") && port.Requests.Count == 0, "stale " + reason);
            }
            finally
            {
                host.Trace -= Change;
                host.Protection.End();
            }
            provider.Verify(1);
        }

        foreach (bool ignore in new[] { true, false })
        {
            host.SimulatedLanguages = port = new() { Ignore = ignore, Reject = !ignore };
            var outcome = await WidgetRequest(LanguageGoal, LanguageReply("previous"), true);
            Assert(port.Current == 0 && port.Requests.Count == 1 && (ignore ? outcome == Report.Unknown.Text :
                outcome.Contains("Не удалось запросить")), "false success " + outcome);
        }
        await FragmentScene();
        host.SimulatedLanguages = port = new() { Delay = 100 };
        using (var provider = new ScriptedPlanner(LanguageReply("next")))
        {
            host.Submit(LanguageGoal);
            await Until(() => host.Pending != null, "pending language request");
            await RespondAndWait(host.Pending!.Id);
            await Until(() => port.Requests.Count == 1, "dispatched language request");
            await MarkFragment(8);
            Assert(await FragmentEnd() == Report.Unknown.Text && port.Requests.Count == 1, "stale after request");
            provider.Verify(1);
        }
        await FragmentScene();
        host.SimulatedLanguages = port = new();
        using (var release = new ManualResetEventSlim())
        using (var provider = new ScriptedPlanner(q =>
        {
            Assert(release.Wait(TimeSpan.FromSeconds(4)), "delayed language provider");
            return LanguageReply("next")(q);
        }))
        {
            host.Submit(LanguageGoal);
            await Until(() => provider.Requests.Count == 1, "requested language response");
            await MarkFragment(8);
            release.Set();
            Assert(await FragmentEnd() == Desktop.Changed && port.Requests.Count == 0 && port.Reads == 0,
                "new focus after provider");
            provider.Verify(1);
        }
        Console.WriteLine("Language limits PASS");
    }

    static async Task LanguageTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Warn, 150, 100), Exclusions = [] });
        host.Activate();
        try
        {
            for (int layout = 0; layout < 2; layout++)
            {
                host.Switch(Display.All()[layout % Display.All().Length]);
                var port = new TestLanguages();
                host.SimulatedLanguages = port;
                var options = host.Options;
                if (layout == 0) host.Configure(options with { Tools = [Tool.Integration] });
                try
                {
                    await LanguageReading(port);
                    await LanguageChanges(port);
                }
                finally { if (layout == 0) host.Configure(options); }
            }
            await LanguageLimits();
        }
        finally
        {
            host.SimulatedLanguages = null;
            host.Command(LocalCommand.End);
        }
    }
}
