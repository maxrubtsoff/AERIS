using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Gestures()
    {
        var before = Native.Cursor();
        var person = new float[Speakers.Dimension];
        person[2] = 1;
        var id = host.Voices.Save("Учебный", [person, person, person]);
        try
        {
            host.Activate();
            var screens = Display.All();
            foreach (var screen in screens.Append(screens[0]))
            {
                bool cancel = screen == screens[0] && Last == "delivered";
                host.Switch(screen);
                host.Panel.Hide();
                Native.SetWindowPos(handle, 0, screen.Work.Center.X - 350, screen.Work.Center.Y - 200, 0, 0, 5);
                await FocusFixture();
                PostMessageW(handle, 0x8053, 0, 0);
                await Until(() => Last == "ready to drag", "show board");
                await Task.Delay(180);
                var app = host.Workspace.Identify(handle)!;
                var state = await Task.Run(() => Inspection.Read(app, screen, default));
                var source = state.Elements.First(e => e.Label == "Посылка").Rect.Center;
                var end = state.Elements.First(e => e.Label == "Склад").Rect.Center;
                var start = await Point("это", source);
                var dest = await Point("сюда", end);
                await Point("в сторону", new((source.X + end.X) / 2, end.Y + 50));
                host.OnSpeech(new("utterance", Text: "Перетащи вот это сюда", Embedding: person,
                    Start: start.Start - 40, Final: true, Words: [start, dest]));
                await Until(() => host.Pending != null || !host.Control.Running, "drag confirmation");
                Assert(host.Pending != null && host.LastMessage!.Contains("Посылка") && host.LastMessage.Contains("Склад"),
                    "missing gesture: " + host.LastMessage);
                host.Respond(host.Pending!.Id, true);
                if (cancel)
                {
                    await Until(() => host.Input.Held && Last == "drag start", "button held");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var shortcut = host.Options.Shortcuts[LocalCommand.Stop];
                    Assert(shortcut.Modifiers == 3, "stop modifiers");
                    Keys(0x11, 0x12, (ushort)shortcut.Key);
                    await Until(() => !host.Input.Held && !host.Control.Running, "held stop", 500);
                    Console.WriteLine($"Held mouse released after {clock.Elapsed.TotalMilliseconds:F2} ms including hotkey");
                    await Until(() => Last == "released", "physical release");
                    await Task.Delay(420);
                    Assert(Last == "released" && Native.GetAsyncKeyState(1) >= 0, "button stuck or delivered after cancellation");
                }
                else
                {
                    await Until(() => host.Input.Held && Last == "drag start", "button held during noise");
                    long noise = Environment.TickCount64;
                    host.OnSpeech(new("onset", Start: noise));
                    host.Command(LocalCommand.Grant);
                    await Until(() => !host.Control.Running, "dragging");
                    host.OnSpeech(new("noise", Start: noise));
                    Assert(Last == "delivered" && !host.Input.Held && host.LastMessage!.Contains("Проверено"),
                        "drag: " + host.LastMessage + " " + Last);
                    Console.WriteLine($"Drag PASS {screen.Scale}: {source} → {end}");
                }
            }
            foreach (var screen in screens) await SpokenPoints(screen, person);
        }
        finally
        {
            host.Command(LocalCommand.End);
            host.Voices.Delete(id);
            if (Native.TopAt(Native.Cursor()) == handle) SetCursorPos(before.X, before.Y);
        }
    }

    static async Task<SpokenWord> Point(string word, Pixel at)
    {
        var screen = host.Screen;
        var app = host.Workspace.Identify(handle)!;
        Assert(Native.TopAt(at) == handle && SetCursorPos(at.X, at.Y), "isolated point");
        await Task.Delay(95);
        long t = Environment.TickCount64;
        await Task.Delay(85);
        var sample = host.Observer.Memory.At(t, screen.Handle);
        Assert(sample?.Source == app.Surface && sample?.X == at.X && sample?.Y == at.Y, "saved on wrong display");
        return new(word, t - 40, t + 40);
    }

    static async Task SpokenPoints(Display screen, float[] voice)
    {
        host.Switch(screen);
        await Scene(0x8053, 0, "ready to drag");
        var app = host.Workspace.Identify(handle)!;
        async Task<Pixel> Center(string label)
        {
            var state = await Task.Run(() => Inspection.Read(app, screen, default));
            return state.Elements.Single(e => e.Label == label).Rect.Center;
        }
        async Task Request(string goal, params SpokenWord[] words)
        {
            host.OnSpeech(new("utterance", Text: goal, Start: words[0].Start - 45, Final: true, Embedding: voice, Words: words));
            await Until(() => host.Pending != null || !host.Control.Running, "pointing " + goal);
        }
        static void Validate(PromptSnapshot q)
        {
            Assert(q.Screen == "" && q.Available.Contains("gesture(identify,press,drag)") &&
                !q.Request.Contains("Pixel") && !q.Request.Contains("Посылка"), "unnecessary screen or pointer context");
        }
        const string goal = "Этой голубой карточке место на полке.";
        var from = await Center("Посылка");
        var to = await Center("Склад");
        var away = new Pixel((from.X + to.X) / 2, to.Y + 50);
        using var provider = new ScriptedPlanner(
            q => { Assert(!q.Available.Contains("gesture"), "typed gesture"); return PlanReply(ActionRow("gesture", "карточке", "press")); },
            q => { Validate(q); return PlanReply(ActionRow("gesture", "плашка", "identify")); },
            q => { Validate(q); return PlanReply(ActionRow("gesture", "карточке", "press")); },
            q => { Validate(q); return PlanReply(new { action = "gesture", target = "карточке", reference = "полке",
                value = "drag", risk = "low", confirm = false, reversible = true, others = false, reason = "Перенос" }); },
            q => { Validate(q); return PlanReply(ActionRow("gesture", "варианту", "press")); },
            q => { Validate(q); return PlanReply(ActionRow("gesture", "область", "press")); });
        host.Submit(goal);
        await Until(() => !host.Control.Running || host.Pending != null, "typed without pointer");
        Assert(host.LastMessage == Desktop.NoTools && host.Pending == null, "accepted untimed gesture");
        host.Panel.Hide();
        var item = await Point("Плашка?", from);
        await Point("дальше", away);
        await Request("Как называется голубая плашка?", item);
        Assert(host.LastMessage!.Contains("Посылка") && host.Pending == null, "history " + host.LastMessage);
        host.Panel.Hide();
        await Request("Что написано на карточке?", await Point("карточке?", from));
        Assert(Last == "ready to drag" && host.Pending == null && host.LastMessage!.Contains("Уточните"), "press instead of read");
        host.Panel.Hide();
        var first = await Point("карточке", from);
        var second = await Point("полке.", to);
        await Point("после", away);
        await Request(goal, first, second);
        Assert(host.Pending != null && host.LastMessage!.Contains("Посылка") && host.LastMessage.Contains("Склад"),
            "indirect drag " + host.LastMessage);
        host.Respond(host.Pending!.Id, true);
        await Until(() => !host.Control.Running, "indirect drag");
        Assert(host.LastMessage!.Contains("Проверено") && Last == "delivered", "drag " + host.LastMessage);

        await Scene(0x8053, 1, "ready to drag");
        await Task.Delay(250);
        first = await Point("это", await Center("Посылка"));
        second = await Point("сюда", await Center("Склад"));
        await Request("Перенеси вот это сюда.", first, second);
        Assert(host.Pending != null && host.LastMessage!.Contains("Посылка"), "copy review " + host.LastMessage);
        int start = events.Count;
        host.Respond(host.Pending!.Id, true);
        await Until(() => !host.Control.Running, "copy check");
        Assert(Last == "copied" && !host.LastMessage!.Contains("Проверено") &&
            events.Skip(start).Count(e => e.Event == "drag") == 1 && !events.Skip(start).Any(e => e.Event == "verified"),
            "copy passed as move " + host.LastMessage);

        foreach (bool move in new[] { true, false })
        {
            await Scene(0x8061, 0, "decision 0");
            await Task.Delay(250);
            var button = await Center("ОК");
            var click = await Point(move ? "варианту." : "область.", button);
            await Request(move ? "Щёлкни по этому варианту." : "Задействуй эту область.", click);
            Assert(host.Pending != null && host.LastMessage!.Contains("ОК"), "press requires approval " + host.LastMessage);
            if (move)
            {
                Native.GetWindowRect(handle, out var rect);
                Assert(Native.SetWindowPos(handle, 0, rect.Left + 70, rect.Top, 0, 0, 5), "shift before consent");
            }
            var review = host.Pending!.Id;
            host.Respond(review, true);
            await Until(() => !host.Control.Running || host.Pending is { } next && next.Id != review, "button checked");
            Assert(host.Pending == null && (move ? Last == "decision 0" && host.LastMessage!.Contains("изменил") :
                Last == "applied filter"), "pointed button " + Last + " " + host.LastMessage);
        }
        provider.Verify(6);
        Console.WriteLine($"Word binding PASS {screen.Scale}: typed refused, identify, no substituted click, drag, copy rejected, stale and approved press");
    }
}
