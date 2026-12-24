using System.Collections.Concurrent;
using Aeris.Cloud;
using Aeris.Speech;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    sealed class DeferredSpeech : ITranscriber
    {
        internal readonly ConcurrentQueue<TaskCompletionSource<string>> Pending = new();
        internal int Bytes;
        internal Action<string>? Preview;
        public Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop,
            Action<string> preview)
        {
            Preview = preview;
            return Recognize(session, task, pcm, stop);
        }
        public async Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop)
        {
            var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Enqueue(reply);
            await foreach (var chunk in pcm.WithCancellation(stop))
                Interlocked.Add(ref Bytes, chunk.Length);
            // Deliberately allow an answer to arrive after local cancellation.
            return await reply.Task;
        }
    }

    static async Task TranscriptionChecks()
    {
        var file = new OptionsFile(Path.Combine(Output, $"speech-{Guid.NewGuid():N}"));
        file.Save(new Options { Cloud = new() { Inworld = true }, Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) } });
        var speech = new DeferredSpeech();
        host = new Desktop(file, () => { }, _ => false, devices: false) { TestTranscriber = speech };
        var vector = new float[Speakers.Dimension];
        vector[1] = 1;
        ((Dictionary<Guid, Voice>)host.Voices.Available).Add(Guid.NewGuid(), new Voice("Trial", vector, null));
        host.Start();
        var finals = new List<SpeechEvent>();
        host.VoiceEvent += e =>
        {
            Assert(e.Pcm == null, "audio in diagnostics");
            if (e.Final) finals.Add(e);
        };
        long segment = Environment.TickCount64;
        void Begin(bool endpoint = true)
        {
            segment = Math.Max(segment + 1, Environment.TickCount64 + 1);
            host.OnSpeech(new("onset", Start: segment));
            host.OnSpeech(new("pcm", Start: segment, Pcm: [1, 2]));
            if (endpoint) host.OnSpeech(new("endpoint", Start: segment, Through: segment + 1));
        }
        void Finish(string words = "Который час", bool enrolled = true) =>
            host.OnSpeech(new("utterance", Start: segment, Final: true, Text: words, Embedding: enrolled ? vector : []));
        async Task<TaskCompletionSource<string>> Reply()
        {
            await Until(() => !speech.Pending.IsEmpty, "stream");
            return speech.Pending.TryDequeue(out var reply) ? reply : throw new InvalidOperationException();
        }

        Begin();
        Finish();
        Assert(!host.Active && speech.Pending.IsEmpty, "idle audio");
        host.Open();
        host.Command(LocalCommand.Mute);
        Begin();
        Finish();
        Assert(speech.Pending.IsEmpty, "muted audio");
        host.Command(LocalCommand.Listen);
        Begin();
        var late = await Reply();
        await Until(() => speech.Bytes == 2, "audio before local final");
        Finish();
        host.Command(LocalCommand.Stop);
        int before = finals.Count;
        late.SetResult("Запоздалый результат");
        await Task.Delay(100);
        Assert(finals.Count == before && !host.Control.Running, "late cloud command");

        Begin();
        var foreign = await Reply();
        Finish(enrolled: false);
        foreign.SetResult(host.Options.Commands[LocalCommand.End]);
        await Until(() => finals.Count == before + 1, "unverified final");
        Assert(host.Active && finals.Last().Source == "inworld", "unauthorized command");

        Begin();
        var missing = await Reply();
        Finish();
        missing.SetException(new IOException());
        await Until(() => finals.Count == before + 2, "local fallback");
        Assert(finals.Last().Source == null && finals.Last().Text == "Который час", "lost fallback");

        Begin();
        var slow = await Reply();
        Finish(host.Options.Commands[LocalCommand.End]);
        Assert(!host.Active, "local control waited for network");
        slow.SetResult("Поздняя команда");
        await Task.Delay(100);
        Assert(!host.Active && finals.Count == before + 3 && speech.Pending.IsEmpty, "duplicate final");
        Console.WriteLine("PASS idle, mute, PCM, cancellation, speaker check, fallback, offline end");
        host.Open();
        var trace = new List<string>();
        host.Trace += trace.Add;
        host.SimulatedOnline = () => true;
        foreach (bool revise in new[] { true, false })
        {
            const string draft = "Опиши содержимое";
            const string correction = "Лучше расскажи про облака";
            int count = 0;
            var old = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var replanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.SimulatedProvider = new MeteredClient(host.Book, async (q, ct) =>
            {
                var request = PromptSnapshot.Read(q);
                if (Interlocked.Increment(ref count) == 1)
                {
                    if (q.Image != null || request.Screen.Length != 0 || request.Request != draft)
                        throw new InvalidOperationException();
                    return await old.Task.WaitAsync(ct);
                }
                if (revise && request.Request == correction && request.CanRead) replanned.TrySetResult();
                return PlanReply(new { action = "answer", value = "Тест завершён", risk = "low",
                    confirm = false, reversible = true, others = false, reason = "Ответ" });
            });
            trace.Clear();
            Begin(endpoint: false);
            var remote = await Reply();
            host.OnSpeech(new("utterance", Start: segment, Final: false, Text: draft, Embedding: vector));
            speech.Preview!(draft);
            await Until(() => Volatile.Read(ref count) == 1, "preview request");
            Assert(!host.Control.Running && !trace.Contains("dispatch"), "input during speech");
            host.OnSpeech(new("endpoint", Start: segment, Through: segment + 1));
            Finish(draft);
            remote.SetResult(revise ? correction : draft);
            if (revise) await Until(() => replanned.Task.IsCompleted, "new request before obsolete receipt");
            old.SetResult(PlanReply(ActionRow("read", "history")));
            await Until(() => trace.Contains("end"), "voice plan");
            Assert(trace.Contains(revise ? "plan-preview-discarded" : "plan-preview-reused") &&
                count == 2 && !trace.Contains("dispatch"), "preview decision " + string.Join(" ", trace));
        }
        Console.WriteLine("PASS preview, final revision, no input, receipt drained independently");
    }
}
