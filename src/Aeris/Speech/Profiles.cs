using System.Security.Cryptography;
using System.Text.Json;
using Aeris.Core;

namespace Aeris.Speech;

internal sealed class Profiles(string directory)
{
    readonly string root = Path.Combine(directory, "voices");
    readonly Dictionary<Guid, Voice> available = [];
    static readonly byte[] Purpose = "AERIS.speaker.v1"u8.ToArray();
    internal IReadOnlyDictionary<Guid, Voice> Available => available;
    internal int Unreadable { get; private set; }

    internal void Load()
    {
        foreach (var old in available.Values) Clear(old);
        available.Clear();
        Unreadable = 0;
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*.voice"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
            try
            {
                var data = ProtectedData.Unprotect(File.ReadAllBytes(file), Purpose, DataProtectionScope.CurrentUser);
                try
                {
                    var voice = JsonSerializer.Deserialize<Voice>(data) ?? throw new JsonException();
                    if (voice.Center is not { Length: Speakers.Dimension }) throw new JsonException();
                    available[id] = voice with { Center = Speakers.Unit(voice.Center) };
                }
                finally { CryptographicOperations.ZeroMemory(data); }
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or ArgumentException)
            {
                Unreadable++;
            }
        }
    }

    string FileFor(Guid id) => Path.Combine(root, $"{id:N}.voice");
    internal Guid Save(string name, float[][] samples, byte[][]? audio = null, Guid? replace = null,
        string[]? phrases = null)
    {
        var id = replace ?? Guid.NewGuid();
        if (replace.HasValue && !available.ContainsKey(id)) throw new ArgumentException("Голос удалён.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 60) throw new ArgumentException("Введите имя профиля.");
        PhraseSample? At(int i) => phrases != null && i < phrases.Length && i < samples.Length
            ? new(Commands.Normalize(phrases[i]), Speakers.Unit(samples[i])) : null;
        var controls = new Dictionary<LocalCommand, PhraseSample>();
        if (At(5) is { } listen) controls.Add(LocalCommand.Listen, listen);
        if (At(7) is { } pause) controls.Add(LocalCommand.Pause, pause);
        if (At(8) is { } quiet) controls.Add(LocalCommand.Silence, quiet);
        var voice = new Voice(name.Trim(), Speakers.Profile(samples.Take(3)), audio,
            samples.Length > 3 ? Speakers.Unit(samples[3]) : null, samples.Length > 4 ? Speakers.Unit(samples[4]) : null,
            controls.Count > 0 ? controls : null, At(6));
        var data = JsonSerializer.SerializeToUtf8Bytes(voice);
        try
        {
            var protectedData = ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);
            LocalFile.Save(FileFor(id), protectedData);
            if (available.TryGetValue(id, out var old)) Clear(old);
            available[id] = voice;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
        return id;
    }

    internal void Delete(Guid id)
    {
        File.Delete(FileFor(id));
        if (available.Remove(id, out var old)) Clear(old);
    }

    static void Clear(Voice old)
    {
        Array.Clear(old.Center);
        if (old.Stop != null) Array.Clear(old.Stop);
        if (old.End != null) Array.Clear(old.End);
        if (old.Examples != null) foreach (var clip in old.Examples) Array.Clear(clip);
        if (old.Controls != null) foreach (var phrase in old.Controls.Values) Array.Clear(phrase.Vector);
        if (old.Confirmation != null) Array.Clear(old.Confirmation.Vector);
    }
}
