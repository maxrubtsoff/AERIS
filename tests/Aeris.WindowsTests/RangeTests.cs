using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    const string RangeDocument = Prefix + Piece + Suffix;
    const string SecondQuote = "Мне нужно выделение второго «алый баркас».";

    static Reply PickRange(string target, string value, int? number = null, string? quote = null, bool confirm = false,
        bool complete = true)
    {
        var row = new Dictionary<string, object>
        {
            ["action"] = "range", ["target"] = target, ["value"] = value, ["complete"] = complete,
            ["risk"] = "low", ["confirm"] = confirm, ["reversible"] = true, ["others"] = false,
            ["reason"] = "Положение каретки в поле"
        };
        if (number.HasValue) row.Add("amount", number.Value);
        if (quote != null) row.Add("reference", quote);
        return PlanReply(row);
    }

    static async Task NativePosition(int start, int end)
    {
        int n = JournalLines().Length;
        PostMessageW(handle, 0x8070, 9, 0);
        await Until(() => JournalLines().Length > n, "position query");
        Assert(Last == $"position {start} {end}", $"native expected {start}..{end}, got {Last}");
    }

    static async Task PositionSeries(Func<int, int, Task> check)
    {
        int Raw(int normal) => RangeDocument[..normal].ReplaceLineEndings("\r\n").Length;
        async Task Move(string words, Reply step, int from, int to)
        {
            string result = await WidgetRequest(words, q =>
            {
                CheckFragmentRequest(q, "");
                Assert(q.Available.Split(' ').Contains("range"), "text movement unavailable");
                return step;
            });
            Assert(result.StartsWith("Проверено"), "position " + words + " " + result);
            await check(Raw(from), Raw(to));
        }

        int start = Prefix.Length, end = start + Piece.Length;
        await Move(SecondQuote, PickRange("quote", "select", 2, Piece), start, end);
        await Move("Каретку к концу выделения", PickRange("selection", "end"), end, end);
        await Move("Мне нужна вся текущая строка", PickRange("line", "select"), start, RangeDocument.Length);
        await Move("Хочу печатать в начале поля", PickRange("document", "start"), 0, 0);
        int middle = Prefix.IndexOf("Строка", StringComparison.Ordinal);
        await Move("Вторая строка целиком", PickRange("line", "select", 2), middle, start - 1);
        await Move("Курсор сразу за «🏖️»", PickRange("quote", "end", quote: "🏖️"), start - 1, start - 1);
        await Move("Четвёртое слово", PickRange("word", "select", 4), middle, middle + "Строка".Length);
        await Move("Всё поле целиком", PickRange("document", "select"), 0, RangeDocument.Length);
        await Move("В конец текста", PickRange("document", "end"), RangeDocument.Length, RangeDocument.Length);
    }

    static async Task PositionInDraft()
    {
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "own text editor");
        var draft = host.Drafts.Single();
        draft.Discard = true;
        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        draft.Editor.Focus();
        string raw = RangeDocument.ReplaceLineEndings("\r\n");
        draft.Editor.Text = raw;
        draft.Editor.Select(0, 0);
        int edits = 0;
        draft.Editor.TextChanged += (_, _) => edits++;
        await PositionSeries((from, to) =>
        {
            Assert(draft.Editor.SelectionStart == from && draft.Editor.SelectionLength == to - from &&
                draft.Editor.SelectedText == raw[from..to] && draft.Editor.Text == raw && edits == 0,
                $"draft expected {from}..{to}, got {draft.Editor.SelectionStart}, {draft.Editor.SelectionLength} units");
            return Task.CompletedTask;
        });
        draft.Close();
    }

    static async Task RefusePosition()
    {
        await FragmentScene(operation: 7);
        int moves = events.Count(e => e.Event == "range-move");
        int start = Prefix.IndexOf(Piece, StringComparison.Ordinal);
        async Task Denied(string goal, Reply step)
        {
            string result = await WidgetRequest(goal, _ => step);
            Assert(!result.StartsWith("Проверено"), "overreach " + result);
            await NativePosition(start, start);
        }
        await Denied("Выдели «алый баркас».", PickRange("quote", "select", quote: Piece));
        await Denied("Пусть будет выделен заголовок", PickRange("quote", "select", quote: "Строка"));
        await Denied("Сотое слово", PickRange("word", "select", 100));
        await Denied("Только объясни, как выделить строку.", PickRange("line", "select"));
        await Denied("Не трогай поле", PickRange("document", "select"));
        await Denied("Курсор в конец", PickRange("document", "end", 5));

        await WidgetRequest(SecondQuote, _ => PickRange("quote", "select", 2, Piece, true), false);
        await NativePosition(start, start);
        await WidgetRequest(SecondQuote, _ => PickRange("quote", "select", 2, Piece, true), true, () => MarkFragment(1));
        await NativePosition(start, start + Piece.Length);
        await WidgetRequest(SecondQuote, _ => PickRange("quote", "select", 2, Piece, true), true, () => MarkFragment(4));
        await NativePosition(start, start + Piece.Length);
        foreach (var mode in new[] { 2, 3, 4, 5 })
        {
            await FragmentScene(mode);
            var result = await WidgetRequest("Курсор в начало документа", q =>
            {
                CheckFragmentRequest(q, "");
                return PickRange("document", "start");
            });
            Assert(!result.StartsWith("Проверено"), "protected field " + mode + " " + result);
        }
        Assert(events.Count(e => e.Event == "range-move") == moves, "attempted a refused selection");
    }

    static async Task RangeThenRewrite()
    {
        await FragmentScene(operation: 7);
        const string goal = "Выдели «алый баркас» во второй раз и перефразируй этот фрагмент.";
        Reply Select(PromptSnapshot q)
        {
            CheckFragmentRequest(q, "");
            return PickRange("quote", "select", 2, Piece, complete: false);
        }
        using (var model = new ScriptedPlanner(Select, ReadPiece, RevisePiece))
        {
            host.Submit(goal);
            var transfer = await FragmentReview(Effect.Observe);
            Assert(model.Requests.Count == 2, "text supplied before review");
            host.Respond(transfer, true);
            await Until(() => host.Pending?.Id != transfer, "consume transfer");
            host.Respond(await FragmentReview(Effect.Replace), true);
            await Until(() => !host.Control.Running, "verified rewrite");
            Assert(Last == "buffer " + (Prefix + Replacement + Suffix).ReplaceLineEndings("|"), "wrong occurrence " + Last);
            model.Verify(3);
        }
        await UndoPiece();

        await MarkFragment(7);
        using var waiting = new ManualResetEventSlim();
        using var delay = new ScriptedPlanner(Select, q =>
        {
            Assert(waiting.Wait(5000), "model delay");
            return ReadPiece(q);
        });
        host.Submit(goal);
        await Until(() => delay.Requests.Count == 2 || !host.Control.Running, "second step");
        await MarkFragment(1);
        waiting.Set();
        var stopped = await FragmentEnd();
        Assert(stopped.Contains("изменилось") && Last == "selection 1", "selection changed before disclosure");
        delay.Verify(2);
    }

    static async Task StopBeforeSelection()
    {
        await FragmentScene(operation: 7);
        bool stopped = false;
        void OnDispatch(string stage)
        {
            if (stage != "range-move") return;
            stopped = true;
            host.Command(LocalCommand.Stop);
        }
        host.Trace += OnDispatch;
        try
        {
            await WidgetRequest(SecondQuote, _ => PickRange("quote", "select", 2, Piece));
            Assert(stopped && host.LastMessage!.StartsWith("Остановлено"), "missed selection stop");
            int start = Prefix.IndexOf(Piece, StringComparison.Ordinal);
            await NativePosition(start, start);
        }
        finally { host.Trace -= OnDispatch; }
    }

    static async Task RangeTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration], Cloud = new(),
            Transfer = new(Transfer.Warn, 150, 100), Exclusions = [] });
        host.Activate();
        for (int layout = 0; layout < 2; layout++)
        {
            host.Switch(Display.All()[layout % Display.All().Length]);
            await FragmentScene(operation: 7);
            int before = JournalLines().Length;
            var options = host.Options;
            host.Configure(options with { Tools = [Tool.Automation] });
            try { await PositionSeries(NativePosition); }
            finally { host.Configure(options); }
            Assert(JournalLines().Skip(before).All(line => line.StartsWith("position ")), "edited instead of selecting");
            await PositionInDraft();
            Console.WriteLine($"Selection and caret layout {layout} PASS");
        }
        await RefusePosition();
        await RangeThenRewrite();
        await StopBeforeSelection();
        host.Command(LocalCommand.End);
    }
}
