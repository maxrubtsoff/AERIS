using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aeris.Probes;

// Deterministic offline pipeline benchmark (0 USD, no network, no live desktop).
// Measures AERIS's own prompt, schema, streaming prefix, parsing, and turn-loop overhead
// across six clocks with optional simulated model latency and jitter.
internal static class PipelineBenchmark
{
    sealed record Scenario(
        string Name,
        string Goal,
        string Screen,
        PlanTool[] Tools,
        string ReplyJson,
        bool Compact,
        bool MultiStep,
        int SimulatedObsMs,
        int SimulatedAppMs);

    static double Jitter(Random rng, double baseMs, double spread) =>
        baseMs <= 0 || spread <= 0 ? baseMs : baseMs * (1.0 + (rng.NextDouble() * 2.0 - 1.0) * spread);

    static Scenario[] Scenarios()
    {
        var legacyScreen = new StringBuilder("App · Рабочее окно\n");
        var leanScreen = new StringBuilder("App · Рабочее окно\n");
        for (int i = 1; i <= 24; i++)
        {
            legacyScreen.Append(100 + i * 25).Append(",200 Button @BCDFGHJLM").Append((char)('B' + (i % 10)))
                .Append(" | Кнопка ").Append(i).AppendLine();
            leanScreen.Append(100 + i * 25).Append(",200 Button #").Append(i)
                .Append(" | Кнопка ").Append(i).AppendLine();
        }

        PlanTool[] compactTools =
        [
            ActionKind.Ask, ActionKind.Answer, ActionKind.Check, ActionKind.Look, ActionKind.Note,
            ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select, ActionKind.Write,
            ActionKind.Type, ActionKind.Key, ActionKind.Tap, ActionKind.Drag, ActionKind.Stroke,
            ActionKind.Wheel, ActionKind.Scroll, ActionKind.Open, ActionKind.Switch, ActionKind.Mouse
        ];

        string singleClickLegacy = """{"steps":[{"action":"click","target":"@BCDFGHJLMC","value":"","expect":"Готово","complete":true,"risk":"low","effect":"local","reason":"Нажать кнопку"}]}""";
        string singleClickLean = """{"steps":[{"action":"click","target":"#1","value":"","expect":"Готово","complete":true,"risk":"low","effect":"local","reason":""}]}""";
        string multiSeriesLegacy = """{"steps":[{"action":"click","target":"@BCDFGHJLMC","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":"Выбрать поле"},{"action":"type","target":"caret","value":"Привет","expect":"","complete":false,"risk":"low","effect":"local","reason":"Ввести текст"},{"action":"key","target":"enter","value":"","expect":"Готово","complete":true,"risk":"low","effect":"local","reason":"Подтвердить"}]}""";
        string multiSeriesLean = """{"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},{"action":"type","target":"caret","value":"Привет","expect":"","complete":false,"risk":"low","effect":"local","reason":""},{"action":"key","target":"enter","value":"","expect":"Готово","complete":true,"risk":"low","effect":"local","reason":""}]}""";
        string visualTap = """{"steps":[{"action":"tap","target":"#2266CC","value":"420,510","expect":"visual","complete":true,"risk":"low","effect":"local","reason":""}]}""";

        return
        [
            new("uia-click-before", "Нажми кнопку 1", legacyScreen.ToString(), compactTools, singleClickLegacy, true, false, 18, 25),
            new("uia-click-lean", "Нажми кнопку 1", leanScreen.ToString(), compactTools, singleClickLean, true, false, 18, 25),
            new("multi-before", "Введи Привет и нажми Enter", legacyScreen.ToString(), compactTools, multiSeriesLegacy, true, true, 18, 25),
            new("multi-lean", "Введи Привет и нажми Enter", leanScreen.ToString(), compactTools, multiSeriesLean, true, true, 18, 25),
            new("visual-tap-lean", "Выбери синий цвет на холсте", leanScreen.ToString(), compactTools, visualTap, true, false, 45, 35)
        ];
    }

    internal static async Task Run(string[] args)
    {
        int runs = 20;
        double ttftMs = 0;
        double chunkMs = 0;
        double jitter = 0;
        int seed = 1;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--runs") runs = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture));
            else if (args[i] == "--ttft-ms") ttftMs = Math.Max(0, double.Parse(args[++i], CultureInfo.InvariantCulture));
            else if (args[i] == "--chunk-ms") chunkMs = Math.Max(0, double.Parse(args[++i], CultureInfo.InvariantCulture));
            else if (args[i] == "--jitter") jitter = Math.Clamp(double.Parse(args[++i], CultureInfo.InvariantCulture), 0, 0.5);
            else if (args[i] == "--seed") seed = int.Parse(args[++i], CultureInfo.InvariantCulture);
        }

        Console.WriteLine($"# AERIS Offline Pipeline Benchmark (runs={runs}, ttft={ttftMs}ms, chunk={chunkMs}ms, jitter={jitter:P0}, seed={seed}, NOT a real model run)");
        Console.WriteLine(ClockSummary.TableHeader);

        var rng = new Random(seed);
        var summaries = new List<object>();

        foreach (var sc in Scenarios())
        {
            var book = new ClockBook(runs + 8);
            int promptBytes = 0, schemaBytes = 0, outputChars = sc.ReplyJson.Length;
            int earlyHits = 0;

            for (int r = 0; r < runs; r++)
            {
                var t = new ActionTiming(r + 1, 0, sc.Name);
                t.FrameMs = book.Clock.NowMs();

                // Real prompt + schema serialization overhead.
                var prompt = Plan.Agent(sc.Goal, "", sc.Screen, "", "", sc.Tools, default, 1280, 720, new Pixel(300, 300), "", compact: sc.Compact);
                var schema = Plan.ResponseSchema(sc.Tools, bounded: false, compact: sc.Compact);
                string schemaRaw = schema.GetRawText();
                promptBytes = Encoding.UTF8.GetByteCount(prompt.Instructions) + Encoding.UTF8.GetByteCount(prompt.Data);
                schemaBytes = Encoding.UTF8.GetByteCount(schemaRaw);
                t.PromptBytes = promptBytes;
                t.SchemaBytes = schemaBytes;

                // Optional simulated observation delay when ttftMs > 0 (realistic mode); 0 in pure-overhead mode.
                if (ttftMs > 0) await Task.Delay((int)Math.Round(Jitter(rng, sc.SimulatedObsMs, jitter)));

                t.RequestMs = book.Clock.NowMs();
                if (ttftMs > 0) await Task.Delay((int)Math.Round(Jitter(rng, ttftMs * 0.25, jitter)));
                t.HeadersMs = book.Clock.NowMs();
                if (ttftMs > 0) await Task.Delay((int)Math.Round(Jitter(rng, ttftMs * 0.75, jitter)));

                // Real streaming PlanPrefix parse chunk by chunk.
                var prefix = new PlanPrefix(constrained: true, compact: sc.Compact);
                Plan? early = null;
                const int chunkSize = 18;
                for (int pos = 0; pos < sc.ReplyJson.Length; pos += chunkSize)
                {
                    if (t.FirstTokenMs == null) t.FirstTokenMs = book.Clock.NowMs();
                    string chunk = sc.ReplyJson.Substring(pos, Math.Min(chunkSize, sc.ReplyJson.Length - pos));
                    if (early == null && prefix.Append(chunk) is { Steps: [var firstStep] } proposal &&
                        Plan.CanStartEarly(firstStep, sc.Tools))
                    {
                        early = proposal;
                        t.StepReadyMs = book.Clock.NowMs();
                        t.EarlyStart = true;
                        earlyHits++;
                    }
                    if (chunkMs > 0) await Task.Delay((int)Math.Round(Jitter(rng, chunkMs, jitter)));
                }

                var full = Plan.Parse(sc.ReplyJson, constrained: true, compact: sc.Compact);
                if (full == null || (early != null && !prefix.Matches(sc.ReplyJson)))
                    throw new InvalidOperationException($"Benchmark parse/prefix mismatch in {sc.Name}");
                t.StepReadyMs ??= book.Clock.NowMs();
                t.OutputChars = sc.ReplyJson.Length;
                t.DispatchedMs = book.Clock.NowMs();

                if (ttftMs > 0) await Task.Delay((int)Math.Round(Jitter(rng, sc.SimulatedAppMs, jitter)));
                t.AppResponseMs = book.Clock.NowMs();
                t.FeedbackMs = book.Clock.NowMs();

                book.Record(t);
            }

            var summary = book.Summarize();
            Console.WriteLine(summary.FormatLine(sc.Name));
            summaries.Add(new
            {
                scenario = sc.Name,
                runs,
                promptBytes,
                schemaBytes,
                outputChars,
                earlyHits,
                summary
            });
        }

        Console.WriteLine();
        foreach (dynamic item in summaries)
            Console.WriteLine($"- {item.scenario}: prompt={item.promptBytes} B, schema={item.schemaBytes} B, out={item.outputChars} chars, earlyStart={item.earlyHits}/{item.runs}");

        // Busy-screen gating simulation: 20 frames with animated banner in tile 2 + 1 real dialog event in tile 25.
        var gate = new ScreenStability(cols: 8, rows: 6, busyWindowMs: 2500);
        var surface = new Surface("Browser", "Feed");
        int forwarded = 0, suppressed = 0;
        for (int f = 0; f < 20; f++)
        {
            var tiles = Enumerable.Repeat(10UL, 48).ToArray();
            tiles[2] = (ulong)(100 + f);
            if (f == 12) tiles[25] = 9999UL;
            var d = gate.Evaluate(f * 200L, surface, tiles);
            if (d.Meaningful) forwarded++; else suppressed++;
        }
        Console.WriteLine($"- busy-screen-gate: 20 animated frames -> forwarded={forwarded}, suppressed={suppressed} ({suppressed * 100 / 20}% cut; dialog frame forwarded)");
    }
}
