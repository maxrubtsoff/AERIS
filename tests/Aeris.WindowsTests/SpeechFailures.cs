using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Aeris.Speech;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpeechFailures()
    {
        List<SpeechEvent> stream = [];
        using var cable = new SpeechHost(stream.Add, Path.GetFullPath("tests/speech/transport.py"));
        async Task<Process> Start(string op)
        {
            stream.Clear();
            cable.Post(new { op }, true);
            await Until(() => stream.Any(e => e.Event == "ready"), "no new worker");
            var child = Process.GetProcessById(int.Parse(stream.Single(e => e.Event == "ready").Id!));
            await Until(() => stream.Any(e => e.Event == "listening"), "no stream");
            return child;
        }
        async Task Failed(Process child, string reason)
        {
            var elapsed = Stopwatch.StartNew();
            await Until(() => stream.Any(e => e.Source == "process"), "no failure on " + reason, 4500);
            await Until(() => child.HasExited, "child still active after " + reason, 2000);
            var errors = stream.Where(e => e.Event == "error").ToArray();
            Assert(errors.Length == 1 && errors[0].Kind == reason, "duplicate or wrong error for " + reason);
            Console.WriteLine($"IPC {reason} PASS: worker gone in {elapsed.ElapsedMilliseconds} ms");
        }
        using (var waiting = new SpeechHost(stream.Add, Path.GetFullPath("tests/speech/transport.py")) { StartupTimeoutMs = 1800 })
        {
            waiting.Listen(new(Recognizer: "stalled"), "Тест", true);
            await Until(() => stream.Any(e => e.Event == "capturing"), "no early mic");
            using var stalled = Process.GetProcessById(int.Parse(stream.Single(e => e.Event == "ready").Id!));
            await Failed(stalled, "decoder-timeout");
        }
        using (var child = await Start("stall"))
        {
            for (int i = 0; i < 80; i++) cable.Post(new { op = "say", text = new string('a', 8192) });
            cable.Command("off");
            await Failed(child, "queue");
        }
        foreach (var command in new[] { "clear", "off" })
        {
            using var child = await Start("stall");
            cable.Command(command);
            await Failed(child, "timeout");
        }
        using (var child = await Start("recover"))
        {
            cable.Post(new { op = "broken" });
            await Failed(child, "protocol");
        }
        using var restored = await Start("recover");
        foreach (var command in new[] { "clear", "off" }) cable.Command(command);
        cable.Post(new { op = "ping" });
        await Until(() => stream.Any(e => e.Event == "pong"), "no reply after recovery");
        await Task.Delay(2300);
        Assert(!restored.HasExited && stream.All(e => e.Event != "error"), "false timeout");
        cable.Dispose();
        await Until(() => restored.HasExited, "orphan");
        Console.WriteLine("IPC recovery PASS: new child, normal acknowledgments and clean exit");

        var root = new OptionsFile(Path.Combine(Output, $"fault-{Guid.NewGuid():N}"));
        // Keep the installed assistant's emergency shortcut available during this test.
        root.Save(new Options { Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) } });
        host = new Desktop(root, () => throw new Exception("unexpected close"), _ => false,
            speech: receive => new SpeechHost(receive, Path.GetFullPath("tests/speech/transport.py")));
        stream.Clear();
        host.VoiceEvent += stream.Add;
        var vector = new float[Speakers.Dimension];
        vector[4] = 1;
        var id = host.Voices.Save("Учебный", [vector, vector, vector]);
        host.Start();
        await Until(() => stream.Any(e => e.Event == "listening"), "no initial connection");
        host.Speech.Post(new { op = "stall" });
        await Until(() => stream.Count(e => e.Event == "listening") == 2, "second failure missing");
        host.Command(LocalCommand.End);
        await Until(() => host.SpeechStatus.Contains("Сохранить"), "missing recovery instructions");
        Assert(!host.Active && !host.Control.Running && !host.Observer.Running, "fault reopened session");
        host.Settings();
        var dialog = host.PreferencesWindow!;
        dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(host.PreferencesWindow == null, "could not save isolated settings: " + dialog.Error.Text);
        await Until(() => host.SpeechStatus.Contains("включён"), "save did not restore speech");
        Assert(host.PreferencesWindow == null && stream.Count(e => e.Event == "ready") == 2 &&
            stream.Count(e => e.Event == "error") == 1 && !host.Active, "session or generation leaked");
        const string stop = "Остановись";
        var commands = new Dictionary<LocalCommand, string>(host.Options.Commands) { [LocalCommand.Stop] = stop };
        host.Configure(host.Options with { Commands = commands });
        await Until(() => stream.Any(e => e.Event == "listening" && e.Text == stop), "stale emergency phrase", 1800);
        Assert(stream.Count(e => e.Event == "ready") == 2 && !host.Active, "worker restarted the session");
        Console.WriteLine("IPC control PASS: the recognizer received the changed stop phrase");
        var start = Environment.TickCount64;
        void Final(string text, float[] sample, long offset) =>
            host.OnSpeech(new("utterance", Start: start + offset, Final: true, Text: text, Embedding: sample));
        bool primed = false;
        host.Trace += step => primed |= step == "wake-local";
        Final(host.Options.Name + " покажи окно", [], 0);
        Assert(!primed && !host.Active, "unverified named task primed the next turn");
        Final(host.Options.Name + "!", [], 1);
        Assert(primed && !host.Active && !host.Observer.Running && !host.Control.Running, "unverified wake granted access");
        Final("Покажи окно", [], 2);
        Assert(!host.Active && !host.Control.Running, "foreign command accepted");
        Final(host.Options.Commands[LocalCommand.Mute], vector, 3);
        Assert(!host.Muted, "reused wake");
        Final(host.Options.Name, [], 4);
        Final(host.Options.Commands[LocalCommand.Mute], vector, 5);
        Assert(host.Muted && !host.Observer.Running, "verified local follow-up ignored");
        host.Command(LocalCommand.End);
        start = Environment.TickCount64 + 1;
        Final(host.Options.Name, [], 1);
        Final(host.Options.Commands[LocalCommand.Mute], vector, 8000);
        Assert(!host.Muted && !host.Active, "expired wake accepted");
        Console.WriteLine("Local wake PASS: no session, one verified turn, timeout");
        stream.Clear();
        host.OnSpeech(new("error", Source: "process", Kind: "decoder-timeout"));
        host.OnSpeech(new("error", Source: "process", Kind: "decoder-timeout"));
        Assert(host.SpeechStatus.Contains("Сохранить"), "unbounded decoder restart");
        await Until(() => stream.Any(e => e.Event == "listening"), "no automatic decoder retry");
        Assert(stream.Count(e => e.Event == "listening") == 1 && !host.Active, "decoder retry reopened session");
        host.DeleteVoice(id);
        Console.WriteLine("IPC desktop PASS: Save restarted input after failure with unchanged preferences");
    }
}
