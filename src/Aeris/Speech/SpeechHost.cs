using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;
using Aeris.Core;

namespace Aeris.Speech;

internal sealed record SpeechEvent(string Event, string? Source = null, string? Kind = null, string? Id = null,
    string? Device = null, string? Text = null, float[]? Embedding = null, byte[]? Audio = null,
    long Start = 0, bool Final = false, SpokenWord[]? Words = null, bool Paused = false, int Position = 0,
    string? Voice = null, long VoicedAt = 0, long Through = 0, double Level = 0, byte[]? Pcm = null)
{
    [System.Text.Json.Serialization.JsonIgnore] internal Guid? BillingId { get; init; }
}

internal sealed class SpeechHost(Action<SpeechEvent> receive, string? entryPoint = null) : IDisposable
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    Process? worker;
    Channel<string>? channel;
    int generation;
    bool closed, streaming;
    string? startup;
    internal int StartupTimeoutMs { get; init; } = 25000;
    readonly HashSet<string> expected = [];

    internal Func<SpeechEvent, IDisposable?>? BeforeDispatch { private get; set; }

    void Deliver(int id, SpeechEvent value)
    {
        var notice = value.Event is "onset" or "gap" ? BeforeDispatch?.Invoke(value) : null;
        _ = ui.InvokeAsync(() =>
        {
            using (notice)
            {
                if (closed || id != generation)
                {
                    if (value.Pcm != null) Array.Clear(value.Pcm);
                    return;
                }
                if (value.Event == "applied")
                {
                    if (value.Id != null) expected.Remove(value.Id);
                    return;
                }
                if (value.Event == "error" || value.Event == "listening" &&
                    (value.Id == null || value.Id == startup)) startup = null;
                if (value.Event is "capturing" or "listening") streaming = true;
                try { receive(value); }
                finally { if (value.Pcm != null) Array.Clear(value.Pcm); }
            }
        }, DispatcherPriority.Send);
    }

    void Fault(int id, string reason)
    {
        if (closed || id != generation) return;
        // A pipe that lost a control message cannot be trusted to stop the microphone or output.
        // Retire this generation before releasing the process, including any queued callbacks.
        generation++;
        startup = null;
        streaming = false;
        expected.Clear();
        channel?.Writer.TryComplete();
        channel = null;
        if (worker is { } child)
        {
            try { if (!child.HasExited) child.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) when (child.HasExited) { }
            child.Dispose();
            worker = null;
        }
        Deliver(generation, new("error", "process", reason));
    }

    async Task RequireAck(int id, string request)
    {
        await Task.Delay(1500);
        if (expected.Contains(request)) Fault(id, "timeout");
    }

    void Start()
    {
        var script = entryPoint ?? Path.Combine(AppContext.BaseDirectory, "Speech", "worker.py");
        var child = worker = PythonProcess.Start(script);
        var queue = channel = Channel.CreateBounded<string>(32);
        var id = ++generation;
        streaming = false;
        expected.Clear();
        _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var line in queue.Reader.ReadAllAsync())
                {
                    await child.StandardInput.WriteLineAsync(line);
                    await child.StandardInput.FlushAsync();
                }
                child.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                _ = ui.InvokeAsync(() => Fault(id, "write"), DispatcherPriority.Send);
            }
        });
        _ = Task.Run(async () =>
        {
            string reason = "closed";
            try
            {
                while (await child.StandardOutput.ReadLineAsync() is { } line)
                {
                    if (line.Length > 4_000_000 ||
                        JsonSerializer.Deserialize<SpeechEvent>(line, Json) is not { Event.Length: > 0 } value)
                        throw new JsonException();
                    Deliver(id, value);
                }
            }
            catch (JsonException) { reason = "protocol"; }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
            finally
            {
                queue.Writer.TryComplete();
                _ = ui.InvokeAsync(() => Fault(id, reason), DispatcherPriority.Send);
            }
        });
    }

    internal void Post(object message, bool start = false)
    {
        if (closed) return;
        try
        {
            if (worker == null || worker.HasExited)
            {
                if (!start) return;
                worker?.Dispose();
                worker = null;
                Start();
            }
            if (channel?.Writer.TryWrite(JsonSerializer.Serialize(message, Json)) != true)
                Fault(generation, "queue");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Fault(generation, "start");
        }
    }

    internal void Listen(VoiceSettings settings, string name, bool enabled, string? stop = null, bool omni = false,
        bool stream = false, string? language = "ru", string? shortPrompt = null)
    {
        if (!enabled || !settings.Microphone) { Command("off"); return; }
        var id = startup = Guid.NewGuid().ToString("N");
        Post(new { op = "listen", id, mode = settings.Recognizer, name, stop, omni, stream, vocabulary = settings.Vocabulary, language, shortPrompt }, true);
        _ = RequireDecoder(generation, id);
    }

    async Task RequireDecoder(int owner, string id)
    {
        await Task.Delay(StartupTimeoutMs);
        // Receiving microphone samples does not guarantee a running decoder.
        if (startup == id) Fault(owner, "decoder-timeout");
    }

    internal void Enroll(string id, bool retain, bool brief) => Post(new { op = "enroll", id, retain, brief }, true);
    internal void Command(string op)
    {
        if (op is "off" or "exit") startup = null;
        if (!closed && worker != null && streaming && op is "off" or "clear")
        {
            string request = Guid.NewGuid().ToString("N");
            expected.Add(request);
            _ = RequireAck(generation, request);
            Post(new { op, request });
        }
        else Post(new { op });
    }
    public void Dispose()
    {
        if (closed) return;
        Command("exit");
        closed = true;
        expected.Clear();
        channel?.Writer.TryComplete();
        if (worker != null)
        {
            if (!worker.WaitForExit(2000)) worker.Kill(true);
            worker.Dispose();
        }
    }
}
