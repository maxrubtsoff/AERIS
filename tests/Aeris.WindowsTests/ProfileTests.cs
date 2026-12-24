using System.Text;
using Aeris.Speech;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void CheckProfiles()
    {
        string directory = Path.Combine(Output, $"profiles-{Guid.NewGuid():N}");
        var store = new Profiles(directory);
        var a = new float[Speakers.Dimension]; a[1] = 1;
        var b = new float[Speakers.Dimension]; b[2] = 1;
        var c = new float[Speakers.Dimension]; c[3] = 1;
        byte[] phrase = Encoding.UTF8.GetBytes("SYNTHETIC_PHRASE_431");
        var one = store.Save("Participant1", [a, a, a]);
        var prompts = Speakers.EnrollmentPhrases("Алиса", Commands.Defaults(), new(Standard: "Действуй"));
        var two = store.Save("Participant2", prompts.Select(_ => b).ToArray(), [phrase], phrases: prompts);
        Assert(Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length == 2, "stray audio");
        foreach (var item in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            string bytes = Encoding.UTF8.GetString(File.ReadAllBytes(item));
            Assert(!bytes.Contains("Participant") && !bytes.Contains("SYNTHETIC_PHRASE"), "plaintext biometrics");
        }
        store = new Profiles(directory);
        store.Load();
        Assert(store.Available.Count == 2 && store.Available[one].Examples == null &&
            store.Available[two].Examples![0].SequenceEqual(phrase), "DPAPI profiles");
        Assert(Speakers.Identify(store.Available, a, true)?.Id == one, "first");
        Assert(Speakers.Identify(store.Available, b, true)?.Id == two, "second");
        var original = store.Available[two];
        Assert(original.Controls?.Count == 3 && original.Confirmation?.Phrase == "действуй" &&
            Speakers.RecognizesPhrase([original], b, "Действуй", null), "lost templates");
        store.Save("New", [c, c, c], replace: two);
        Assert(original.Center.All(v => v == 0) && original.Confirmation!.Vector.All(v => v == 0) &&
            original.Controls!.Values.All(sample => sample.Vector.All(v => v == 0)) &&
            original.Examples!.Single().All(v => v == 0), "obsolete profile in memory");
        store.Load();
        Assert(Speakers.Identify(store.Available, b, false) == null && store.Available[two] is
            { Examples: null, Confirmation: null, Controls: null }, "overwritten speaker");
        Assert(Speakers.Identify(store.Available, c, true)?.Id == two, "replacement");
        store.Delete(two);
        store.Load();
        Assert(Speakers.Identify(store.Available, c, true) == null && store.Available.Count == 1, "deleted speaker");
        store.Delete(one);
        Assert(Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length == 0, "residual files");
        Console.WriteLine("DPAPI profiles PASS");
        var file = new OptionsFile(directory);
        file.Save(new Options { Name = "Восток" });
        string settings = Path.Combine(directory, "settings.json");
        using (var locked = File.OpenRead(settings))
        {
            bool denied = false;
            try { file.Save(new Options { Name = "Запад" }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { denied = true; }
            Assert(denied && file.Load().Name == "Восток" && !Directory.EnumerateFiles(directory, "*.new").Any(),
                "failed replacement changed settings");
        }
        using (var temporary = File.OpenRead(settings))
        {
            var release = Task.Run(async () => { await Task.Delay(45); temporary.Dispose(); });
            file.Save(new Options { Name = "Север" });
            release.GetAwaiter().GetResult();
        }
        Assert(file.Load().Name == "Север" && !Directory.EnumerateFiles(directory, "*.new").Any(), "retry");
        Console.WriteLine("Settings PASS: blocked and delayed atomic replacement");
    }
}
