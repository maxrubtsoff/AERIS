using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ReorderedCells()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0), Exclusions = [] });
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            foreach (var mode in new[] { "stable", "translated", "question", "action", "consent", "moving" })
                await ReorderedCells(mode);
        }
    }

    static async Task ReorderedCells(string mode)
    {
        await Scene(0x8078, 0, "grid shown");
        int trace = events.Count, offset = JournalLines().Length;
        using var release = new ManualResetEventSlim();
        bool ask = mode == "question", review = mode == "consent", moving = mode == "moving";
        bool translated = mode == "translated", change = mode is not ("stable" or "translated");
        using var second = new ManualResetEventSlim();
        const string goal = "В этом окне открой образец Янтарь по коду из таблицы.";
        const string proof = "Открыт образец Янтарь";
        Reply Pick(PromptSnapshot q, string number)
        {
            string row = q.Screen.Split('\n').Single(l => l.Contains("Янтарь"));
            Assert(row.Contains("Код " + number), $"wrong current association {row}");
            if (ask) return Answer("Код " + number);
            return PlanReply(new { action = "click", target = "Открыть " + number, expect = proof,
                complete = true, risk = "low", confirm = true, reversible = true, others = false,
                reason = "Просмотр выбранного образца" });
        }
        Reply Initial(PromptSnapshot q)
        {
            if ((change || translated) && !review) Assert(release.Wait(5000), "model wait");
            return Pick(q, "713");
        }
        Reply Fresh(PromptSnapshot q)
        {
            Assert(!q.History.Contains("Код 713"), "old inference retained");
            if (moving) Assert(second.Wait(5000), "second model wait");
            return Pick(q, "862");
        }

        using var provider = change ? new ScriptedPlanner(Initial, Fresh) : new ScriptedPlanner(Initial);
        async Task Swap()
        {
            var n = JournalLines().Length;
            PostMessageW(handle, 0x8079, 0, 0);
            await Until(() => JournalLines().Length > n && Last == "grid swapped", "grid swap");
        }
        async Task Approve(string number)
        {
            await Until(() => host.Pending != null || !host.Control.Running, "approval for " + number);
            Assert(host.Pending?.Items.Single().Target.Contains(number) == true, "stale proposal " + host.LastMessage);
            Guid pending = host.Pending!.Id;
            host.Respond(pending, true);
            await Until(() => host.Pending?.Id != pending, "review closed");
        }
        try
        {
            host.Submit(ask ? "Какой код у образца Янтарь в этом окне?" : goal);
            if (translated)
            {
                await Until(() => provider.Requests.Count == 1, "read before moving the window");
                Assert(Native.GetWindowRect(handle, out var r), "missing initial bounds");
                Native.SetWindowPos(handle, 0, r.Left + 27, r.Top + 35, 0, 0, 5);
                await Until(() => Native.GetWindowRect(handle, out var moved) && moved.Left != r.Left, "translation");
                release.Set();
            }
            if (change)
            {
                await Until(() => provider.Requests.Count == 1 && (!review || host.Pending != null), "first read");
                await Swap();
                release.Set();
                if (review) await Approve("713");
                if (moving)
                {
                    await Until(() => provider.Requests.Count == 2 || !host.Control.Running || host.Pending != null,
                        "second read");
                    await Swap();
                    second.Set();
                }
            }
            if (!ask && !moving) await Approve(change ? "862" : "713");
            await Until(() => !host.Control.Running || host.Pending != null, "layout result");
            Assert(host.Pending == null, "unexpected approval " + host.LastMessage);
            string[] results = [.. JournalLines().Skip(offset).Where(l => l.StartsWith("sample "))];
            Console.WriteLine($"Reordered rows {host.Screen.Scale} {mode} · requests {provider.Requests.Count} · {host.LastMessage} · {string.Join(", ", results)}");
            if (ask) Assert(host.LastMessage == "Код 862", "reported stale table cell");
            if (moving) Assert(!events.Skip(trace).Any(e => e.Event == "task-verified"), "unstable grid verified");
            if (ask || moving) Assert(results.Length == 0, "unexpected action");
            else Assert(results.SequenceEqual([change ? "sample 862 Янтарь" : "sample 713 Янтарь"]) &&
                events.Skip(trace).Count(e => e.Event == "task-verified") == 1, "wrong sample or unverified action");
            provider.Verify(change ? 2 : 1);
            Console.WriteLine("Reordered rows PASS " + mode);
        }
        finally
        {
            release.Set();
            second.Set();
            host.Command(LocalCommand.End);
        }
    }
}
