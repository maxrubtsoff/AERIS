using Aeris.Cloud;
using Aeris.Windows;
using System.Diagnostics;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task CompareRead()
    {
        PostMessageW(handle, 0x8056, 1, 0);
        await Until(() => Last == "batch 1", "checklist");
        await FocusFixture();
        var window = host.Workspace.Identify(handle)!;
        using var process = Process.GetCurrentProcess();
        var list = new CheckList();
        async Task<Inspection> Read(CheckList? source, string mode)
        {
            var user = process.TotalProcessorTime;
            var other = fixture.TotalProcessorTime;
            var timer = Stopwatch.StartNew();
            var view = await Task.Run(() => Inspection.Read(window, host.Screen, default, source));
            double elapsed = timer.Elapsed.TotalMilliseconds;
            Console.WriteLine(FormattableString.Invariant(
                $"checklist {mode} elapsed={elapsed:F2} agent={(process.TotalProcessorTime - user).TotalMilliseconds:F2} fixture={(fixture.TotalProcessorTime - other).TotalMilliseconds:F2}"));
            return view;
        }
        var first = await Read(list, "initial");
        foreach (var n in Enumerable.Range(1, 12))
        {
            if (n == 7)
            {
                PostMessageW(handle, 0x8057, 1, 0);
                await Until(() => Last == "disturbed", "reordered");
            }
            var a = await Read(n % 2 == 0 ? null : list, n % 2 == 0 ? "full" : n == 7 ? "reset" : "update");
            var b = await Read(n % 2 == 0 ? list : null, n % 2 == 0 ? "update" : "full");
            Assert(a.Version == b.Version && a.Elements.Select(e => e.Rect).SequenceEqual(b.Elements.Select(e => e.Rect)),
                "mismatched checklist refresh");
            Assert(a.Elements.Count(e => e.Kind == "CheckBox") == (n >= 7 ? 48 : 47), "lost or extra checkboxes");
            Assert((first.Version != b.Version) == (n >= 7), "stale after reordering");
        }
        Console.WriteLine("Checklist PASS: independent full and refreshed readings");
    }

    static async Task BatchTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation, Tool.Input],
            Transfer = new(Transfer.Warn, 250, 200), Cloud = new CloudSettings() });
        var numbers = Enumerable.Range(1, 47).ToArray();
        var documents = PlanReply(numbers.Select(i => ActionRow("on",
            $"Провести D{i:00} • {i + 100}" + (i is 23 or 42 ? " • расхождение" : ""))).ToArray());
        var fields = PlanReply(ActionRow("write", "Alpha", "A"), ActionRow("write", "Beta", "B"),
            ActionRow("write", "Gamma", "C"));
        var display = Display.All()[0];
        host.Switch(display);
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
            Task.FromResult(q.Text.Contains("\"request\":\"Заполни") ? fields : documents));
        int baseline = 0;
        string[] Entries() => JournalLines().Skip(baseline).ToArray();
        int[] Posted() => Entries().Where(l => l.StartsWith("post ")).Select(l => int.Parse(l.Split(' ')[1])).ToArray();
        async Task<Review> Prepare(int mode)
        {
            host.Command(LocalCommand.End);
            baseline = JournalLines().Length;
            PostMessageW(handle, 0x8056, mode, 0);
            await Until(() => Entries().Contains("batch " + mode), "batch prepared");
            Native.SetWindowPos(handle, 0, display.Work.Center.X - 600, display.Work.Center.Y - 330, 0, 0, 5);
            await FocusFixture();
            host.Submit(mode == 0 ? "Заполни поля в окне" : "Проведи документы в этом списке");
            await Until(() => host.Pending != null || !host.Control.Running, "batch consent");
            Assert(host.Pending != null, "batch not offered: " + host.LastMessage);
            Assert(Posted().Length == 0, "started without consent");
            var review = host.Pending!;
            Assert(review.Items.Count == (mode == 0 ? 2 : 45) && review.Exceptions.Count == (mode == 0 ? 1 : 2),
                "bad group " + review.Items.Count + "/" + review.Exceptions.Count + " " + host.LastMessage);
            if (mode > 0)
            {
                Assert(review.Exceptions[0].Target.Contains("D23") && review.Exceptions[1].Target.Contains("D42"),
                    "missing exceptions");
                Assert(numbers.All(i => host.LastMessage!.Contains($"D{i:00}")), "not all names shown");
            }
            return review;
        }
        var consent = await Prepare(0);
        Assert(!host.Panel.ConsentHint.Text.Contains("«") || host.Voices.Available.Count > 0, "voice unavailable");
        var speaker = new float[Speakers.Dimension];
        speaker[1] = 1;
        Guid enrolled = host.Voices.Save("Пример", [speaker, speaker, speaker]);
        PostMessageW(handle, 0x8057, 0, 0);
        await Until(() => Last == "disturbed", "manual field");
        host.Respond(consent.Id, true);
        await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != consent.Id, "changed field");
        Assert(host.Pending?.Items.Count == 1 && host.LastMessage!.Contains("manual") && host.LastMessage.Contains("Beta"),
            "missing second review: " + host.LastMessage);
        host.Respond(host.Pending!.Id, false);
        await Until(() => !host.Control.Running, "second review");
        Assert(Entries().Contains("Alpha A") && Entries().Contains("Beta manual") && !Entries().Contains("Beta B") &&
            !Entries().Contains("Gamma C") && host.LastMessage!.Contains("Изменено — 1"), "field verification: " + host.LastMessage);
        async Task CheckPrompt(Review offer, string capture)
        {
            var panel = host.Panel;
            string phrase = host.Options.Consent.Phrase(offer.Risk, host.Options.Name);
            string refusal = $"«{host.Options.Name}, отказываюсь»";
            Render(panel, capture);
            Assert(panel.Scroll.ScrollableHeight > 0 && panel.ReviewHeading.Text.Contains("45") &&
                panel.ReviewHeading.Text.Contains("Пропуск 2") && panel.ConsentHint.Text.Contains(phrase) &&
                panel.ConsentHint.Text.Contains(refusal) && panel.ConsentHint.ActualHeight >= 40 &&
                host.Screen.Work.Covers(panel.Bounds()), "batch review not visible");
            var top = panel.ConsentHint.TranslatePoint(new(), panel).Y;
            panel.Scroll.ScrollToBottom();
            await Until(() => panel.Scroll.VerticalOffset > 0, "scroll to end of list");
            Assert(panel.ConsentHint.IsVisible && panel.ConsentHint.TranslatePoint(new(), panel).Y == top &&
                panel.Reply.Text.Contains("D47"), "confirmation moved");
            host.Command(LocalCommand.Pause);
            host.Respond(offer.Id, true);
            await Task.Delay(90);
            Assert(host.Pending?.Id == offer.Id && !panel.Choices.IsEnabled && panel.Reply.Text.Contains("D01") &&
                !panel.ConsentHint.Text.Contains(phrase) && !panel.ConsentHint.Text.Contains(refusal) &&
                Posted().Length == 0, "confirmation when paused");
            host.Command(LocalCommand.Resume);
            Assert(panel.Choices.IsEnabled && panel.ConsentHint.Text.Contains(phrase) &&
                panel.ConsentHint.Text.Contains(refusal), "review after resume");
        }
        var primary = display;
        foreach (var other in Display.All().Skip(1))
        {
            display = other;
            host.Switch(other);
            var prompt = await Prepare(1);
            await CheckPrompt(prompt, "batch-" + other.Scale);
            host.Respond(prompt.Id, false);
            await Until(() => !host.Control.Running, "decline on secondary display");
            Assert(Posted().Length == 0, "posted after decline");
        }
        display = primary;
        host.Switch(primary);
        foreach (var scenario in new[] { "decline", "normal", "changed", "stop", "side-effect", "blocked" })
        {
            var offer = await Prepare(scenario == "side-effect" ? 3 : 1);
            if (scenario == "decline") await CheckPrompt(offer, "batch");
            int count = 0;
            var watch = Stopwatch.StartNew();
            double first = 0, stop = 0;
            void Event(string name)
            {
                if (name != "batch-verified") return;
                count++;
                if (count != 1) return;
                first = watch.Elapsed.TotalMilliseconds;
                if (scenario == "changed") PostMessageW(handle, 0x8057, 1, 0);
                if (scenario == "blocked") PostMessageW(handle, 0x8057, 2, 0);
                if (scenario == "stop")
                {
                    host.Command(LocalCommand.Stop);
                    stop = watch.Elapsed.TotalMilliseconds - first;
                }
            }
            host.Trace += Event;
            var started = Environment.TickCount64;
            host.Respond(offer.Id, scenario != "decline");
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != offer.Id, "posting", 120000);
            if (scenario == "changed")
            {
                Assert(host.Pending?.Items.Count == 1 && host.LastMessage!.Contains("600"), "changed consent: " + host.LastMessage);
                host.Respond(host.Pending!.Id, false);
                await Until(() => !host.Control.Running, "skip changed");
            }
            host.Trace -= Event;
            if (scenario == "stop") await Task.Delay(250);
            var expected = numbers.Where(i => i is not (23 or 42));
            expected = scenario switch
            {
                "decline" => [], "stop" => expected.Take(1), "side-effect" => expected.Take(4),
                "blocked" or "changed" => expected.Where(i => i != 3), _ => expected
            };
            var posted = Posted();
            Console.WriteLine($"Batch {scenario} {posted.Length}/47 verified {count} in {Environment.TickCount64 - started} ms, first {first:F2} stop {stop:F2} ms");
            Assert(posted.SequenceEqual(expected) && count == posted.Length, scenario + ": " + string.Join(",", posted) + " " + host.LastMessage);
            if (scenario is not "stop")
                Assert(host.LastMessage!.Contains("Изменено — " + count) && host.LastMessage.Contains("Не выполнено — " + (47 - count)),
                    "wrong summary: " + host.LastMessage);
            if (scenario == "side-effect") Assert(host.LastMessage!.Contains("связанные данные"), "missed side effect");
            if (scenario == "stop") Assert(host.LastMessage!.Contains("1 из 47"), "no status after cancellation");
        }
        host.Voices.Delete(enrolled);
        host.Command(LocalCommand.End);
        host.SimulatedProvider = null;
        Console.WriteLine("Batch PASS: field edits, 47 checkboxes, external journal, re-sort, exceptions, interruption");
    }
}
