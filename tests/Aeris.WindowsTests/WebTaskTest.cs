using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Aeris.Cloud;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    sealed class ForecastProvider(StreamWriter samples)
    {
        readonly DirectionForecast forecast = new();
        readonly List<double> timings = [];
        int largest, total;
        public int Calls { get; private set; }
        public int LayoutRequests { get; private set; }
        public string Screen { get; private set; } = "";

        public Task<Reply> Decide(Query query, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var prompt = PromptSnapshot.Read(query);
            var sw = Stopwatch.StartNew();
            Calls++;
            Screen = prompt.Screen;
            Reply reply;
            try
            {
                if (Calls == 1 && prompt.Available == "ask visit")
                {
                    Assert(prompt.Screen == "" && prompt.History == "" && !prompt.Request.Contains(WebTaskPage.Host),
                        "link or context revealed before navigation");
                    reply = PlanReply(ActionRow("visit", "requested"));
                }
                else if (total == 0 && prompt.Available.Contains("layout"))
                {
                    LayoutRequests++;
                    Console.WriteLine("Request layout " + LayoutRequests + " · " + prompt.LastResult);
                    reply = PlanReply(ActionRow("layout", ""));
                }
                else if (Screen.Contains("You win!"))
                    reply = PlanReply(ActionRow("check", "You win!"));
                else if (Screen.Contains("Game over!"))
                    reply = PlanReply(ActionRow("ask", "", "Партия проиграна. Начать другую?"));
                else
                {
                    Assert(prompt.Available.Contains("arrow") && query.Image == null, "no arrow tool");
                    var move = forecast.Choose(Screen);
                    if (total == 0) Assert(move.Total is 4 or 6 or 8, "wrong initial board");
                    else Assert(move.Total - total is 2 or 4, "unexpected change between requests");
                    total = move.Total;
                    if (move.Largest > largest || Calls % 50 == 0)
                    {
                        largest = move.Largest;
                        Console.WriteLine($"Decision {Calls} · max {largest} · sum {total} · {move.Direction}");
                    }
                    reply = PlanReply(ActionRow("arrow", move.Direction, "series"));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Forecast error " + ex.Message);
                reply = PlanReply(ActionRow("ask", "", "Нет проверенного хода."));
            }
            timings.Add(sw.Elapsed.TotalMilliseconds);
            // Same observation and reply on both sides. Only a pinned, isolated
            // external test site is captured, never conversations from the product.
            string actual = query.Instructions == null ? query.Text : query.Instructions + "\n" + query.Text;
            var baseline = Plan.Agent(prompt.Request, prompt.History, prompt.Screen, prompt.LastResult, "",
                [ActionKind.Answer, ActionKind.Ask, ActionKind.Look, ActionKind.Check, ActionKind.Arrow], default, 0, 0, null, "");
            var full = prompt.Available == "ask check arrow" ? baseline.Instructions + "\n" + baseline.Data : actual;
            samples.WriteLine(JsonSerializer.Serialize(new { full, actual, reply = reply.Text }));
            return Task.FromResult(reply);
        }

        public void Summary() => TimingSummary("simulated decision", timings);
    }

    static void TimingSummary(string label, List<double> samples)
    {
        if (samples.Count == 0) return;
        var ordered = samples.Order().ToArray();
        Console.WriteLine($"{label} (n={samples.Count}, ms) " +
            $"median {ordered[(samples.Count - 1) / 2]:F2}, p95 {ordered[(int)Math.Ceiling(samples.Count * .95) - 1]:F2}, " +
            $"max {ordered[^1]:F2}");
    }

    static async Task WebTask(bool fromLink)
    {
        var browser = await OpenWebTask(fromLink);
        string samplePath = Path.Combine(Output, $"web-requests-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl.gz");
        using var samples = new StreamWriter(new GZipStream(File.Create(samplePath), CompressionLevel.Fastest));
        var model = new ForecastProvider(samples);
        int reviews = fromLink ? 2 : 1;
        host.SimulatedProvider = new MeteredClient(host.Book, model.Decide);
        host.SimulatedOnline = () => true;
        host.Activate();
        var elapsed = Stopwatch.StartNew();
        var effects = new List<double>();
        var interval = new List<double>();
        int consents = 0, sent = 0;
        double pressedAt = 0;
        void Observe(string message)
        {
            double now = elapsed.Elapsed.TotalMilliseconds;
            if (message == "consent") consents++;
            if (message == "arrow-pressed")
            {
                if (sent > 0) interval.Add(now - pressedAt);
                pressedAt = now;
                sent++;
                if (sent < 4 || sent % 25 == 0)
                    Console.WriteLine($"Move {sent}, elapsed {now / 1000:F2} s");
            }
            if (message == "arrow-observed") effects.Add(now - pressedAt);
            if (message == "arrow-unchanged") Console.WriteLine("Unchanged after " + sent);
        }
        host.Trace += Observe;
        try
        {
            host.Submit("Реши игру 2048 в браузере до победы" + (fromLink ? " на " + WebTaskPage.AbsoluteUri : "."));
            if (fromLink)
            {
                await Until(() => host.Pending != null || !host.Control.Running, "visit approval", 15000);
                Assert(host.Pending is { Risk: Risk.High } && host.LastMessage!.Contains(WebTaskPage.AbsoluteUri),
                    "unbound address " + host.LastMessage);
                var previous = host.Pending!.Id;
                host.Respond(previous, true);
                await Until(() => host.Pending?.Id != previous, "navigation approval consumed");
            }
            await Until(() => host.Pending != null || !host.Control.Running, "first direction", 15000);
            Assert(host.Pending != null && host.LastMessage!.Contains("← ↑ → ↓") && host.LastMessage.Contains("play.test"),
                "missing navigation consent " + host.LastMessage + "\n" + model.Screen);
            host.Respond(host.Pending!.Id, true);
            long lastProgress = Environment.TickCount64;
            while (host.Control.Running)
            {
                int count = sent;
                await Task.Delay(150);
                if (sent != count) lastProgress = Environment.TickCount64;
                if (consents > reviews || Environment.TickCount64 > lastProgress + 30000)
                {
                    Console.WriteLine("Unexpected interruption " + host.LastMessage);
                    host.Command(LocalCommand.Stop);
                    break;
                }
            }
        }
        finally
        {
            elapsed.Stop();
            host.Trace -= Observe;
            Console.WriteLine($"{sent} presses, {consents} reviews, {model.Calls} mock requests, {elapsed.Elapsed.TotalSeconds:F2} s");
            Console.WriteLine(host.LastMessage + "\n" + model.Screen);
            TimingSummary("presses", interval);
            TimingSummary("postcondition", effects);
            model.Summary();
            Console.WriteLine("Prompt samples " + samplePath);
        }
        var page = browser.Current!;
        var window = host.Workspace.Identify(browser.Handle)!;
        Assert(page.Web.Source == WebTaskPage && browser.Count == reviews, "unexpected final document");
        using var buffer = new MemoryStream();
        await page.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, buffer);
        var png = buffer.ToArray();
        var file = Path.Combine(Output, $"web-result-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png");
        File.WriteAllBytes(file, png);
        var text = await RawOcr(png);
        var independent = await Task.Run(() => Inspection.Read(window, host.Screen, default));
        bool visible = independent.Elements.Any(e => e.Kind == "Text" && e.Label == "You win!");
        Console.WriteLine($"Evidence {file}, UIA win {visible}, OCR {text}");
        Assert(sent > 0 && sent == effects.Count && consents == reviews &&
            model.Calls == sent + model.LayoutRequests + reviews, "step mismatch");
        Assert(host.LastMessage!.Contains("«You win!»") && visible, "no verified victory");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Browser task PASS: won using {sent} real arrows, simulated planner, {elapsed.Elapsed.TotalSeconds:F2} s");
    }
}
