using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    const string Piece = "алый баркас";
    const string Replacement = " багровый\nпарусник ";
    const string Prefix = "WESTBOUND алый баркас\nСтрока 🏖️\n";
    const string Suffix = " EASTBOUND";
    const string FragmentGoal = "В этом окне перефразируй выделенный текст.";

    static async Task MarkFragment(int operation)
    {
        int n = JournalLines().Length;
        PostMessageW(handle, 0x8070, operation, 0);
        await Until(() => JournalLines().Skip(n).Contains("selection " + operation), "select range");
    }

    static async Task FragmentScene(int mode = 0, int operation = 0)
    {
        await Scene(0x806f, mode, "editor " + mode);
        await MarkFragment(operation);
    }

    static void CheckFragmentRequest(PromptSnapshot q, string expected)
    {
        string data = q.Screen + q.Available + q.History + q.LastResult + q.Request;
        Assert(!q.HasMedia && q.Screen == expected && !data.Contains("EASTBOUND") && !data.Contains("WESTBOUND") &&
            !data.Contains("LOCKVALUE"), "excessive data in request " + q);
    }

    static Reply ReadPiece(PromptSnapshot q)
    {
        CheckFragmentRequest(q, "");
        Assert(q.Available.Split(' ').Contains("fragment") && !q.Available.Contains("revise"), "unexpected tools");
        if (q.Request.StartsWith("Здесь") || q.Request == "В этом окне улучши стиль.")
            Assert(q.LastResult.Contains("есть выделение"), "selection fact unavailable");
        return PlanReply(ActionRow("fragment", ""));
    }

    static Reply Revision(string value = Replacement) => PlanReply(new { action = "revise", target = "fragment",
        value, complete = true, risk = "low", confirm = false, reversible = true, others = false, reason = "Правка" });

    static Reply RevisePiece(PromptSnapshot q)
    {
        CheckFragmentRequest(q, Piece);
        Assert(q.Available.Split(' ').Order().SequenceEqual(["answer", "ask", "revise"]) &&
            q.History == "" && q.LastResult == "", "revision scope " + q.Available);
        return Revision();
    }

    static async Task<Guid> FragmentReview(Effect effect)
    {
        await Until(() => host.Pending != null || !host.Control.Running, "fragment review");
        Console.WriteLine("Review " + host.LastMessage);
        Assert(host.Pending is { Items.Count: 1 } review && review.Items[0].Effect == effect &&
            review.Risk >= (effect == Effect.Observe ? Risk.Significant : Risk.High) &&
            (host.LastMessage ?? "").Contains(Piece) && !host.LastMessage!.Contains("WESTBOUND") &&
            !host.LastMessage.Contains("EASTBOUND"), "wrong review " + effect + " " + host.LastMessage);
        return host.Pending!.Id;
    }

    static async Task<string> FragmentEnd()
    {
        await Until(() => !host.Control.Running || host.Pending != null, "fragment finish");
        Assert(host.Pending == null, "unexpected review " + host.LastMessage);
        Console.WriteLine("Result " + host.LastMessage);
        return host.LastMessage ?? "";
    }

    static async Task<string> FragmentChange(string goal, bool native, bool grant = true, Func<Task>? intervene = null)
    {
        using var model = new ScriptedPlanner(ReadPiece, RevisePiece);
        host.Submit(goal);
        var transfer = await FragmentReview(Effect.Observe);
        Assert(model.Requests.Count == 1, "premature disclosure");
        host.Respond(transfer, true);
        await Until(() => host.Pending?.Id != transfer, "consume transfer");
        var write = await FragmentReview(Effect.Replace);
        Assert(host.LastMessage!.Contains(Replacement) && host.LastMessage.Contains("целиком") != native, "method");
        host.Respond(transfer, true);
        Assert(host.Pending?.Id == write, "reused grant");
        if (intervene != null) await intervene();
        host.Respond(write, grant);
        await Until(() => host.Pending?.Id != write, "consume write");
        string result = await FragmentEnd();
        model.Verify(2);
        return result;
    }

    static async Task UndoPiece()
    {
        host.Submit("Верни прежний текст");
        await Until(() => host.Pending != null || !host.Control.Running, "undo review");
        Assert(host.Pending?.Risk == Risk.High, "missing undo review " + host.LastMessage);
        host.Respond(host.Pending!.Id, true);
        await Until(() => !host.Control.Running, "undo complete");
        Assert(host.LastMessage!.Contains("восстановлен"), "undo unavailable " + host.LastMessage);
    }

    static async Task CheckCaret(nint handle, string contents, int position, Tool method)
    {
        var app = host.Workspace.Identify(handle)!;
        var target = await Task.Run(() => Fields.Selected(app, host.Workspace, host.Screen, default, allowCaret: true));
        Assert(target != null && target.Field.Tool == method && target.Fragment.Document == contents &&
            target.Fragment.Selected.Length == 0 && target.Fragment.Start == position, "caret " + method);
        Assert(await Task.Run(() => Fields.Selected(app, host.Workspace, host.Screen, default)) == null,
            "caret mistaken for a selection");
    }

    static async Task ReviseNative(int layout)
    {
        await FragmentScene(operation: 2);
        await CheckCaret(handle, Prefix + Piece + Suffix, Prefix.Length, Tool.Integration);
        await MarkFragment(0);
        int n = JournalLines().Length;
        string result = await FragmentChange(layout == 0 ? "Здесь перефразируй это." : "Вырази мысль в две строки.", true);
        string before = "buffer " + (Prefix + Piece + Suffix).ReplaceLineEndings("|");
        string after = "buffer " + (Prefix + Replacement + Suffix).ReplaceLineEndings("|");
        var lines = JournalLines().Skip(n).ToArray();
        string removed = "buffer " + (Prefix + Suffix).ReplaceLineEndings("|");
        Assert(result.StartsWith("Проверено") && lines.Count(l => l == "EM_REPLACESEL") == 1 &&
            lines.Last() == after && lines.Count(l => l == after) == 1 &&
            lines.Where(l => l.StartsWith("buffer ")).All(l => l == removed || l == after), "native range " + Last);
        if (layout == 0) await UndoPiece();
        else await MarkFragment(6);
        Assert(JournalLines().Skip(n).Last(l => l.StartsWith("buffer ")) == before, "native undo " + Last);
    }

    static async Task ReviseDraft()
    {
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "own text editor");
        var draft = host.Drafts.Single();
        draft.Discard = true;
        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        draft.Editor.Focus();
        await CheckCaret(draft.Hwnd(), "", 0, Tool.Automation);
        draft.Editor.Text = (Prefix + Piece + Suffix).ReplaceLineEndings("\r\n");
        draft.Editor.Select(draft.Editor.Text.LastIndexOf(Piece, StringComparison.Ordinal), 0);
        await CheckCaret(draft.Hwnd(), Prefix + Piece + Suffix, Prefix.Length, Tool.Automation);
        draft.Editor.Select(draft.Editor.Text.LastIndexOf(Piece, StringComparison.Ordinal), Piece.Length);
        Assert(draft.Editor.SelectedText == Piece, "draft selection");
        string result = await FragmentChange("В этом окне улучши стиль.", false);
        Assert(result.StartsWith("Проверено") && FieldState.Lines(draft.Editor.Text) == Prefix + Replacement + Suffix,
            "WPF selection " + result);
        await UndoPiece();
        Assert(FieldState.Lines(draft.Editor.Text) == Prefix + Piece + Suffix, "WPF undo");
        draft.Close();
    }

    static async Task FragmentReadTests()
    {
        await FragmentScene();
        string local = await WidgetRequest("Прочитай выделенное.", q =>
        {
            ReadPiece(q);
            return SingleControl("fragment", "", "");
        });
        Assert(local == Piece && !host.History.ForModel("баркас").Contains(Piece), "local selection leaked");
        using (var read = new ScriptedPlanner(ReadPiece, q =>
        {
            CheckFragmentRequest(q, Piece);
            Assert(q.Available == "answer ask", "write tool available in reading task");
            return Answer("Парусное судно.");
        }))
        {
            host.Submit("Объясни значение выделенного выражения в этом окне.");
            var id = await FragmentReview(Effect.Observe);
            host.Respond(id, true);
            await Until(() => !host.Control.Running, "read-only fragment");
            Assert(host.LastMessage == "Парусное судно.", "selection answer");
            read.Verify(2);
        }

        foreach (var (mode, op) in new[] { (0, 2), (2, 0), (3, 0), (4, 0), (5, 0) })
        {
            await FragmentScene(mode, op);
            string result = await WidgetRequest(FragmentGoal, ReadPiece);
            Assert(result.Contains("Выделите"), "missing selection, password, file field or secret " + result);
        }
        foreach (var (mode, goal) in new[] { (1, FragmentGoal), (0, "Покажи смысл фрагмента.") })
        {
            await FragmentScene(mode);
            using var read = new ScriptedPlanner(ReadPiece, q =>
            {
                CheckFragmentRequest(q, Piece);
                Assert(q.Available == "answer ask", "read-only field is mutable");
                return Revision();
            });
            host.Submit(goal);
            var id = await FragmentReview(Effect.Observe);
            host.Respond(id, true);
            await Until(() => host.Pending?.Id != id, "consume read");
            Assert((await FragmentEnd()).Contains("не разрешён"), "provider overreach");
            read.Verify(2);
        }
        await FragmentScene();
        foreach (var (request, goal) in new[] { ("look", FragmentGoal), ("read", FragmentGoal),
                     ("look", "Здесь исправь текст."), ("read", "Исправь текст.") })
        {
            var refusal = await WidgetRequest(goal, q =>
            {
                CheckFragmentRequest(q, "");
                return PlanReply(ActionRow(request, ""));
            }, false);
            Assert(refusal == Report.Cancelled.Text, "broadened view without consent");
        }
        foreach (var (goal, batch) in new[] { (FragmentGoal, false), ("Здесь исправь текст.", true) })
        {
            var overreach = await WidgetRequest(goal, q =>
            {
                CheckFragmentRequest(q, "");
                Assert(!q.Available.Split(' ').Contains("write"), "entire field offered to revision");
                var write = ActionRow("write", "Мои заметки", "Всё");
                return batch ? PlanReply(write, ActionRow("write", "Заголовок", "Имя")) : PlanReply(write);
            });
            Assert(overreach == Desktop.NoTools, "write proposed for selection " + overreach);
        }
        var without = await WidgetRequest("Без экрана сформулируй главную мысль.", q =>
        {
            CheckFragmentRequest(q, "");
            Assert(!q.Available.Split(' ').Contains("fragment"), "forbidden selection offered");
            return PlanReply(ActionRow("fragment", ""));
        });
        Assert(without == Desktop.NoTools, "no-view ignored");
        Console.WriteLine("Selection read scope PASS");
    }

    static async Task FragmentInterruptions()
    {
        foreach (string change in new[] { "decline", "stop", "move", "edit", "title", "exclude" })
        {
            await FragmentScene();
            int n = JournalLines().Length;
            using var model = new ScriptedPlanner(ReadPiece);
            host.Submit(FragmentGoal);
            var id = await FragmentReview(Effect.Observe);
            if (change == "stop") host.Command(LocalCommand.Stop);
            if (change == "exclude") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
            if (change == "move") await MarkFragment(1);
            if (change == "edit") await MarkFragment(3);
            if (change == "title") await MarkFragment(4);
            host.Respond(id, change != "decline");
            await Until(() => !host.Control.Running, "stale transfer");
            host.Respond(id, true);
            host.Protection.End();
            model.Verify(1);
            Assert(!JournalLines().Skip(n).Contains("EM_REPLACESEL"), "stale transfer " + change);
        }

        foreach (int change in new[] { 0, 1, 2, 3, 4, 5 })
        {
            await FragmentScene();
            int n = JournalLines().Length;
            string result = await FragmentChange(FragmentGoal, true, change != 0,
                change != 0 ? () => MarkFragment(change) : null);
            Assert(!JournalLines().Skip(n).Contains("EM_REPLACESEL") &&
                (change == 0 ? result == Report.Cancelled.Text : result.Contains("изменилось")), "stale write " + change);
        }
        await FragmentScene();
        using (var model = new ScriptedPlanner(ReadPiece, RevisePiece))
        {
            host.Submit(FragmentGoal);
            var first = await FragmentReview(Effect.Observe);
            host.Respond(first, true);
            await Until(() => host.Pending?.Id != first, "first transfer");
            var second = await FragmentReview(Effect.Replace);
            host.Command(LocalCommand.Stop);
            host.Respond(second, true);
            await Until(() => !host.Control.Running, "stop");
            model.Verify(2);
            Assert(Last == "selection 0", "write after stop");
        }

        using (var wait = new ManualResetEventSlim())
        using (var model = new ScriptedPlanner(ReadPiece, q =>
        {
            Assert(wait.Wait(TimeSpan.FromSeconds(4)), "mock delay");
            return RevisePiece(q);
        }))
        {
            host.Submit(FragmentGoal);
            var transfer = await FragmentReview(Effect.Observe);
            host.Respond(transfer, true);
            await Until(() => model.Requests.Count == 2, "response delay");
            await MarkFragment(1);
            wait.Set();
            Assert((await FragmentEnd()).Contains("изменилось") && Last == "selection 1", "acted on stale reply");
            model.Verify(2);
        }
        Console.WriteLine("Selection interruptions PASS");
    }

    static async Task FragmentTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration], Cloud = new(),
            Transfer = new(Transfer.Warn, 150, 100), Exclusions = [] });
        host.Activate();
        for (int layout = 0; layout < 2; layout++)
        {
            host.Switch(Display.All()[layout % Display.All().Length]);
            await ReviseNative(layout);
            await ReviseDraft();
            Console.WriteLine($"Selection layout {layout} PASS");
        }
        await FragmentReadTests();
        await FragmentInterruptions();
        host.Command(LocalCommand.End);
    }
}
