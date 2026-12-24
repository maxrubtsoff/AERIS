using System.Diagnostics;
using System.Diagnostics.Tracing;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // One HTTP request at a time. Never log URLs, headers or authentication.
    sealed class Wire : EventListener
    {
        internal readonly AsyncLocal<Stopwatch?> Clock = new();
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Clock?.Value is not { } watch) return;
            if (e.EventName is "RequestStart" or "ConnectionEstablished" or "RequestHeadersStart" or
                "RequestContentStop" or "ResponseHeadersStart" or "ResponseHeadersStop")
                Console.WriteLine($"http {watch.ElapsedMilliseconds} {e.EventName} " +
                    (e.EventName == "RequestContentStop" ? e.Payload?[0] : ""));
        }
    }

    sealed class SplitClient(string mode, ProviderConnection provider, Wire wire, Func<bool> owned) : IModelClient
    {
        internal Queue<Reply> Script = new();
        internal Func<Reply, string, Reply>? Bind;
        internal byte[]? Image;
        internal Reply? Retry;
        internal bool Dispatched;
        int calls;
        public async Task<Reply> AskAsync(Query query, CancellationToken token)
        {
            Assert(owned() && query.Model == Model.Terra && ++calls <= 24, "trial boundary");
            if (mode == "live") return await Measure(query, token);
            var snapshot = PromptSnapshot.Read(query);
            Console.WriteLine($"call {calls} available={snapshot.Available} history={snapshot.History?.Length}");
            if (mode == "probe" && query.Image != null && Image == null) Image = query.Image.ToArray();
            if (snapshot.Available?.Split(' ').Contains("read") == true)
                return PlanReply(new { action = "read", target = "act", observation = "both", complete = false,
                    risk = "low", confirm = false, reversible = true, others = false, reason = "Осмотр" });
            if (Retry != null && !Dispatched && snapshot.Available != "highlight ask")
            {
                var retry = Retry;
                Retry = null;
                return retry;
            }
            if (Script.TryDequeue(out var reply))
            {
                if (Bind != null) reply = Bind(reply, snapshot.Screen);
                Dispatched = false;
                Retry = snapshot.Available == "highlight ask" ? null : reply;
                Console.WriteLine("oracle " + reply.Text);
                return reply;
            }
            return PlanReply(ActionRow("ask", "", "Завершить проверку?"));
        }

        internal async Task<Reply> Measure(Query q, CancellationToken token)
        {
            Assert(mode != "oracle" && owned() && q.Model == Model.Terra, "unexpected call");
            var watch = Stopwatch.StartNew();
            int first = 0;
            wire.Clock.Value = watch;
            Console.WriteLine($"send image={q.Image?.Length ?? 0} text={q.Text.Length} rules={q.Instructions?.Length ?? 0} schema={q.SchemaBytes}");
            try
            {
                var reply = await provider.AskAsync(q with
                {
                    Session = ContextPlanner.Series,
                    TextDelta = mode == "live" && q.TextDelta == null ? null : chunk =>
                    {
                        if (Interlocked.Exchange(ref first, 1) == 0) Console.WriteLine($"delta {watch.ElapsedMilliseconds}");
                        q.TextDelta?.Invoke(chunk);
                    }
                }, token);
                Console.WriteLine($"reply {watch.ElapsedMilliseconds} in={reply.Usage?.Input} cached={reply.Usage?.Cached} out={reply.Usage?.Output} {reply.Text}");
                return reply;
            }
            finally { wire.Clock.Value = null; }
        }
    }

    static async Task SplitTrial(string app, string mode, bool small = false)
    {
        var root = Directory.CreateDirectory(Path.Combine(Output, "terra-context")).FullName;
        var file = new OptionsFile(root);
        // Strict Stage 5 budget: at most $0.50 total above the pre-session ledger baseline ($0.38878580).
        const decimal cap = .38878580m + .50000000m;
        file.Save(new Options { Cloud = new(true, Model.Terra), Limits = new(Session: cap, Month: cap),
            Vision = small ? new(MaxPixels: 768) : new(),
            Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) } });
        if (app == "paint") await FillTrial(root, file, mode);
        else await Booking(root, file, mode);
    }

    static async Task Exercise(string mode, Func<bool> owned, string[] tasks, Reply[][] scripts, Action<string> trace,
        Func<Reply, string, Reply>? bind = null, bool compareSizes = false)
    {
        var proxy = new OptionsFile(OptionsFile.Home).Load().Cloud.NetworkProxy();
        using var provider = new ProviderConnection(host.Book, proxy);
        using var wire = new Wire();
        var client = new SplitClient(mode, provider, wire, owned) { Bind = bind };
        host.SimulatedProvider = client;
        var timer = new Stopwatch();
        host.Trace += step =>
        {
            if (step is "dispatch" or "field-write") client.Dispatched = true;
            trace(step);
            Console.WriteLine($"+{timer.ElapsedMilliseconds} {step}");
        };
        var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
        Console.WriteLine($"before {bill.Requests} {bill.Estimate} held {bill.Held} proxy={proxy != null}");
        Assert(mode == "oracle" || bill.Estimate >= .28153645m, "missing original ledger");
        for (int i = 0; i < tasks.Length; i++)
        {
            Assert(host.Pending == null, "pending approval, stopping trial");
            Assert(owned(), "lost fixture");
            client.Image = null;
            if (mode != "live") { client.Script = new(scripts[i]); client.Retry = null; }
            timer.Restart();
            Console.WriteLine("task " + tasks[i]);
            host.Submit(tasks[i]);
            await Until(() => !host.Control.Running || host.Pending != null, "turn", 180000);
            Console.WriteLine("Result " + host.LastMessage);
            await Task.Delay(400);
            if (mode == "probe")
            {
                var image = client.Image ?? throw new InvalidOperationException("missing observation");
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await client.Measure(new(ContextPlanner.Series, Guid.NewGuid(), Model.Terra,
                    tasks[i] + " Кратко перечисли конкретные действия по кадру, укажи координаты целей от 0 до 1000.", 350, image), timeout.Token);
                if (compareSizes && i == 0)
                {
                    using var stream = new MemoryStream(image);
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.DecodePixelWidth = 640;
                    bitmap.EndInit();
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var small = new MemoryStream();
                    png.Save(small);
                    var half = small.ToArray();
                    foreach (var sample in new byte[]?[] { null, half, image, image, half, null })
                        await client.Measure(new(ContextPlanner.Series, Guid.NewGuid(), Model.Terra,
                            "Ответь одним словом ОК.", 64, sample), timeout.Token);
                }
            }
        }
    }
}
