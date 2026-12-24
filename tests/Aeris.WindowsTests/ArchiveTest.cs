using System.Security.Cryptography;
using Aeris.Recording;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void ArchiveTest()
    {
        string root = Path.Combine(Output, $"archive-{Guid.NewGuid():N}");
        var defaults = new RecordingOptions();
        Assert(!defaults.Enabled && !defaults.SystemAudio && !defaults.Microphone && defaults.Encrypt, "recording defaults");
        var folder = Path.Combine(root, "Записи");
        var options = defaults with { Folder = folder, Enabled = true, After = Retention.Archive };
        var archive = new Archive(root, options);
        var page = Reading.Project([new WordLine("Утро • 24 500", new Box(18, 30, 440, 66))], new Box(0, 0, 480, 160), 512);
        byte[] signalA = Enumerable.Repeat((byte)42, 6400).ToArray();
        byte[] signalB = Enumerable.Repeat((byte)83, 6400).ToArray();
        var legacy = new Archive(root, defaults);
        Assert(!Directory.Exists(legacy.Folder) && legacy.Items().Count == 0, "inactive archive created");

        foreach (bool encrypted in new[] { true, false })
        foreach (bool mic in new[] { false, true })
        foreach (bool system in new[] { false, true })
        {
            var a = new Archive(root, options with { Encrypt = encrypted, Microphone = mic, SystemAudio = system });
            using var w = a.Start();
            w.Write(Track.Video, 30, page.Bytes);
            if (mic) w.Write(Track.Microphone, 0, signalA);
            if (system) w.Write(Track.System, 1, signalB);
            if (!mic)
            {
                bool blocked = false;
                try { w.Write(Track.Microphone, 3, signalA); }
                catch (InvalidDataException) { blocked = true; }
                Assert(blocked, "unexpected mic packet accepted");
            }
            w.Write(Track.Video, 230, page.Bytes);
            var file = a.Decide(w.Finish(420), null)!;
            byte[] movie = File.ReadAllBytes(file.Path);
            Assert((movie.AsSpan().IndexOf(page.Bytes) < 0) == encrypted, "frame protection");
            if (encrypted)
            {
                Assert(movie.AsSpan().IndexOf(signalA) < 0 && movie.AsSpan().IndexOf(signalB) < 0, "plaintext audio");
            }
            using (var player = new ClipReader(file))
            {
                var frames = player.Timeline;
                Assert(player.Duration == 420 && frames.Count(f => f.Track == Track.Video) == 2, "index");
                Assert(frames.Any(f => f.Track == Track.Microphone) == mic &&
                    frames.Any(f => f.Track == Track.System) == system, "tracks");
                foreach (var f in frames)
                {
                    var bytes = player.Read(f);
                    Assert(bytes.SequenceEqual(f.Track switch
                    {
                        Track.Microphone => signalA,
                        Track.System => signalB,
                        _ => page.Bytes
                    }), "signal");
                }
                if (encrypted)
                {
                    var packet = frames.First();
                    var cipher = movie.AsSpan((int)packet.Offset + 13, packet.Size).ToArray();
                    bool refused = false;
                    try { ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser); }
                    catch (CryptographicException) { refused = true; }
                    Assert(refused, "wrong DPAPI context accepted");
                }
            }
            using (var audio = new ClipAudio(file))
            {
                byte[] sample = new byte[320];
                audio.Microphone = true;
                audio.SystemAudio = false;
                audio.Seek(75);
                Assert(audio.Read(sample) == sample.Length && sample.All(v => v == (mic ? 42 : 0)), "mic after seek");
                audio.Microphone = false;
                audio.SystemAudio = true;
                audio.Seek(82);
                Assert(audio.Read(sample) == sample.Length && sample.All(v => v == (system ? 83 : 0)), "system after seek");
                audio.Seek(310);
                Assert(audio.Read(sample) == sample.Length && sample.All(v => v == 0), "silence between packets");
                audio.Seek(420);
                Assert(audio.Read(sample) == 0, "end of audio");
            }
            Assert(a.Delete(file) && !File.Exists(file.Path), "delete movie");
        }
        var keepMe = Path.Combine(folder, $"AERIS-{Guid.NewGuid():N}.aerclip");
        File.WriteAllText(keepMe, "control");
        var sentinel = Path.Combine(folder, "note.txt");
        File.WriteAllText(sentinel, "unrelated");
        var unrelated = Path.ChangeExtension(keepMe, ".partial");
        File.WriteAllText(unrelated, "partial");

        Clip? Build(Archive destination, int minutes, bool? keep, int bytes = 0)
        {
            using var writer = destination.Start(DateTimeOffset.UtcNow.AddMinutes(-minutes));
            writer.Write(Track.Video, 0, bytes == 0 ? page.Bytes : new byte[bytes]);
            return destination.Decide(writer.Finish(300), keep);
        }

        Assert(Build(new(root, options with { After = Retention.Delete }), 1, true) == null, "automatic delete");
        var ask = new Archive(root, options with { After = Retention.Ask });
        Assert(Build(ask, 1, false) == null && ask.Items().Count == 0, "save refused");
        var first = Build(ask, 4, true)!;
        var second = Build(archive, 2, null)!;
        Assert(archive.Items().SequenceEqual([second, first]), "archive order");
        Assert(archive.Delete(second) && archive.Items().Single() == first, "targeted deletion");
        var replacement = Build(archive, 1, null)!;
        File.WriteAllText(replacement.Path, "unrelated replacement");
        Assert(!archive.Delete(replacement), "removed unrelated replacement");
        var capped = new Archive(root, options with { MaxMiB = 1, Days = 1 });
        Assert(Build(capped, 1500, null) == null && archive.Items().Single() == first, "expired clips");
        var middle = Build(capped, 3, null, 460000)!;
        var last = Build(capped, 2, null, 620000)!;
        Assert(capped.Items().Single() == last && !File.Exists(middle.Path) && !File.Exists(first.Path), "quota");
        using (var abandoned = archive.Start())
        {
            abandoned.Write(Track.Video, 0, page.Bytes);
            archive.DiscardUnfinished();
            abandoned.Write(Track.Video, 20, page.Bytes);
        }
        archive.DiscardUnfinished();
        archive.Clear();
        Assert(Directory.GetFiles(folder).Length == 4 && File.ReadAllText(keepMe) == "control" &&
            File.ReadAllText(sentinel) == "unrelated" && File.ReadAllText(unrelated) == "partial" &&
            File.ReadAllText(replacement.Path) == "unrelated replacement", "foreign file loss");
        Console.WriteLine("Archive PASS: 8 track/encryption combinations, DPAPI, automatic deletion, both choices, age, size and 4 controls");
    }
}
