using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SideQuestions()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Exclusions = [], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0) });
        var registered = new float[Speakers.Dimension];
        registered[4] = 1;
        var id = host.Voices.Save("Пример", [registered, registered, registered]);
        host.SimulatedOnline = () => true;
        host.Switch(Display.All()[0]);
        try
        {
            foreach (string order in new[] { "early", "late", "action", "pause", "limit", "failure", "stop", "end", "correction" })
                await InterruptWithQuestion(order, registered);
        }
        finally
        {
            host.Command(LocalCommand.End);
            host.SimulatedOnline = null;
            host.SimulatedProvider = null;
            host.Voices.Delete(id);
        }
        Console.WriteLine("Side questions PASS");
    }

    static async Task SpokenAside(Dictation audio)
    {
        var original = host.Options.Cloud;
        var choose = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new ConcurrentQueue<PromptSnapshot>();
        const string answer = "В трёх часах 180 минут.";
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            var q = PromptSnapshot.Read(request);
            calls.Enqueue(q);
            return calls.Count == 1 ? choose.Task : Task.FromResult(Answer(answer));
        });
        host.Configure(host.Options with { Cloud = new() });
        try
        {
            await Scene(0x805d, 0, "player ready");
            int first = JournalLines().Length;
            await audio.Say("Аэрис, открой второй вариант в этом окне.");
            await Until(() => !calls.IsEmpty, "no initial selection");
            var job = host.LastTaskId;
            var initial = calls.Single();
            Assert(initial.Screen.Contains("Зимний сад") && initial.Request.Contains("второй"), "wrong selection");
            await audio.Say("Сколько минут в трёх часах?");
            await Until(() => host.LastMessage?.Contains(answer) == true || !host.Control.Running, "no parallel response");
            var q = calls.Last();
            Assert(host.Control.Running && job == host.LastTaskId && q.Request.Contains("минут") &&
                q.Screen.Length == 0 && q.History.Length == 0 && !q.HasMedia && q.Available == "answer ask" &&
                host.Panel.Reply.Text.Contains(answer) && JournalLines().Length == first, "lost original task");
            choose.SetResult(SingleControl("select", "Зимний сад", ""));
            await Until(() => !host.Control.Running, "no choice after the aside");
            Assert(calls.Count == 2 && JournalLines().Skip(first).SequenceEqual(["chose 1"]) &&
                host.Panel.Reply.Text.Contains(answer) && host.Panel.Reply.Text.Contains("Зимний сад"), "choice after question");
            await audio.End();
        }
        finally
        {
            choose.TrySetResult(Answer("Отмена проверки."));
            host.Configure(host.Options with { Cloud = original });
        }
    }

    static async Task InterruptWithQuestion(string order, float[] registered)
    {
        const string goal = "В этом окне открой второй вариант";
        const string question = "Сколько минут в трёх часах?";
        const string reply = "В трёх часах 180 минут.";
        host.Command(LocalCommand.End);
        await Scene(0x805d, 0, "player ready");
        int first = JournalLines().Length;
        var main = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var extra = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new ConcurrentQueue<Query>();
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            calls.Enqueue(request);
            string text = PromptSnapshot.Read(request).Request;
            if (text == goal) return main.Task;
            if (text == question)
            {
                if (order == "failure") throw new HttpRequestException("temporary", null, HttpStatusCode.ServiceUnavailable);
                return extra.Task;
            }
            return Task.FromResult(Answer("Отменил выбор."));
        });
        host.Submit(goal);
        await Until(() => calls.Count == 1, "main request");
        var job = host.LastTaskId;
        if (order == "limit") host.Book.Limits = new(Session: .000001m);
        try
        {
            if (order is "early" or "stop" or "end" or "pause")
            {
                long onset = Environment.TickCount64;
                host.OnSpeech(new("onset", Start: onset));
                host.OnSpeech(new("utterance", Start: onset, Text: question, Final: true, Embedding: registered, Words: []));
            }
            else host.Submit(question);
            Assert(host.LastTaskId == job && host.Control.Running, "question replaced the main job");
            if (order == "limit")
                await Until(() => host.LastMessage?.Contains("лимит", StringComparison.OrdinalIgnoreCase) == true ||
                    host.Pending != null, "limit on side question");
            else
            {
                await Until(() => calls.Count == 2, "independent request");
                var q = PromptSnapshot.Read(calls.Last());
                Assert(calls.Last().TaskId == job && q.Request == question && q.Available == "answer ask" &&
                    !q.HasMedia && q.History.Length == 0 && q.Screen.Length == 0 && q.LastResult.Length == 0 &&
                    !calls.Last().Text.Contains("Зимний сад") && !calls.Last().Text.Contains(goal), "shared data or tools");
            }

            var result = SingleControl("select", "Зимний сад", "");
            if (order is "stop" or "end" or "correction")
            {
                if (order == "correction") host.Submit("Нет, ничего не меняй");
                else host.Command(order == "stop" ? LocalCommand.Stop : LocalCommand.End);
                await Until(() => !host.Control.Running, "stop both requests");
                main.SetResult(result);
                extra.SetResult(Answer(reply));
                await Task.Delay(350);
                Assert(JournalLines().Length == first && !host.Panel.Reply.Text.Contains(reply) &&
                    (order != "end" || !host.Active && host.History.Count == 0), "late result");
                Console.WriteLine($"Parallel {order} PASS");
                return;
            }
            if (order == "late")
            {
                main.SetResult(result);
                await Until(() => Last == "chose 1" && host.Panel.Reply.Text.Contains("Зимний сад"), "main progress while answering");
            }
            if (order == "pause") host.Command(LocalCommand.Pause);
            extra.SetResult(order == "action" ? SingleControl("select", "Северный берег", "") : Answer(reply));
            if (order == "pause")
            {
                await Task.Delay(160);
                Assert(!host.Panel.Reply.Text.Contains(reply) && JournalLines().Length == first, "output while paused");
                host.Command(LocalCommand.Resume);
            }
            if (order is "early" or "pause")
                await Until(() => host.Panel.Reply.Text.Contains(reply) && host.Panel.ReplyOrigin.Text.Contains("модели"),
                    "missing side reply");
            if (order is "action" or "failure")
                await Until(() => host.LastMessage?.Contains("вопрос") == true, "question failure");
            main.TrySetResult(result);
            await Until(() => !host.Control.Running || host.Pending != null, "parallel outcome");
            bool answered = order is "early" or "late" or "pause";
            Assert(host.Pending == null && host.LastTaskId == job && host.Panel.Reply.Text.Contains("Зимний сад") &&
                host.Panel.Reply.Text.Contains(reply) == answered &&
                calls.Count == (order == "limit" ? 1 : 2) && JournalLines().Skip(first).SequenceEqual(["chose 1"]),
                order + " did not preserve a single action: " + host.LastMessage);
            Console.WriteLine($"Parallel {order} PASS");
        }
        finally
        {
            host.Book.Limits = host.Options.Limits;
            main.TrySetResult(Answer("Проверка закончена."));
            extra.TrySetResult(Answer("Проверка закончена."));
        }
    }
}
