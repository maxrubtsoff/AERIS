using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.ModelLab;

static class StreamCheck
{
    static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("stream check failed");
    }

    sealed class Recognizer(Task<string> final) : ITranscriber
    {
        internal Action<string> Interim { get; private set; } = null!;
        public Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop) =>
            throw new InvalidOperationException();
        public Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop,
            Action<string> preview)
        {
            Interim = preview;
            return final;
        }
    }

    internal static async Task<int> Run()
    {
        foreach (var mode in Enum.GetValues<InterfaceMode>())
        {
            bool direct = mode != InterfaceMode.Pixels, tree = mode == InterfaceMode.Tree;
            var data = new Dictionary<string, object> { ["action"] = direct ? "fill" : "type", ["text"] = "тест } \"{" };
            if (direct) data["id"] = 1;
            if (!tree) data["points"] = Array.Empty<int>();
            string plan = JsonSerializer.Serialize(new { moves = new[] { data, data } });
            for (int i = 0; i <= plan.Length; i++)
            {
                var parser = new StreamPlan(mode, false);
                _ = parser.Schema();
                var a = parser.Append(plan[..i]);
                var b = parser.Append(plan[i..]);
                var moves = parser.Finish();
                Check((a == null) != (b == null) && moves.Length == 2 && (a ?? b) == moves[0]);
            }
        }

        static string Event(string delta) => "data: " + JsonSerializer.Serialize(new
        {
            id = "test", model = "test", provider = "test",
            choices = new[] { new { index = 0, delta = new { content = delta } } }
        }) + "\n\n";
        const string tail = """
            data: {"id":"test","model":"test","choices":[{"index":0,"finish_reason":"stop"}],"usage":{}}

            data: [DONE]

            """;
        const string first = """{"moves":[{"action":"select","text":"","id":7}""";
        foreach (var (body, count, complete) in new[]
        {
            (Event(first) + Event(""",{"action":"check","text":"","id":9}]}""") + tail, 1, true),
            (Event(first) + Event(",") + tail, 1, false),
            (Event(first[..^1]) + tail, 0, false),
            (Event("""{"moves":[{"action":"done","text":"","id":0}]}""") + tail, 0, true),
            (Event("""{"moves":[{"action":"click","text":"","id":0}]}""") + tail, 0, false),
            (Event(first), 1, false)
        })
        {
            var parser = new StreamPlan(InterfaceMode.Tree, false);
            _ = parser.Schema();
            int started = 0;
            var stream = new Comparison.StreamReply(parser, _ => started++);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(body));
            try { await stream.Read(input, "test", Stopwatch.StartNew(), default); }
            catch (InvalidDataException) when (!body.Contains("[DONE]")) { }
            Check(started == count && (stream.Moves != null) == complete);
        }

        foreach (bool local in new[] { false, true })
        foreach (bool changed in new[] { false, true })
        {
            var final = new TaskCompletionSource<string>();
            var clock = new SpeechTurn.CaptureTime();
            var source = new Recognizer(final.Task);
            var gate = new SpeechTurn(source, Guid.NewGuid(), Guid.NewGuid(),
                AsyncEnumerable.Empty<byte[]>(), default, clock: clock);
            var pending = gate.Ready(default);
            source.Interim("начало");
            if (local) clock.Local!("другая версия");
            Check(!pending.IsCompleted);
            clock.Pause!(true);
            Check(!pending.IsCompleted);
            if (local) clock.Local!("начало");
            else source.Interim("начало и продолжение");
            var draft = await pending.WaitAsync(TimeSpan.FromSeconds(1));
            Check(draft == (local ? "начало" : "начало и продолжение"));
            Check(!gate.Final.IsCompleted);
            final.SetResult(changed ? "другая" : draft + ".");
            await gate.Final;
            Check(SpeechTurn.Equivalent(draft, gate.Confirmed) != changed);
        }
        Check(!SpeechTurn.Equivalent("1.2", "12"));
        Check(!SpeechTurn.Equivalent("первое", "первое и второе"));
        Console.WriteLine("stream checks passed");
        return 0;
    }
}
