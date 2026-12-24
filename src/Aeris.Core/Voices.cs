namespace Aeris.Core;

public sealed record VoiceSettings(bool Microphone = true, string Recognizer = "auto",
    bool Retain = false, string Vocabulary = "", string Language = AppLocale.Auto)
{
    public const int VocabularyLimit = 240;

    public void ValidateLanguage()
    {
        if (!AppLocale.IsValidSpeechSetting(Language))
            throw new FormatException(AppLocale.T(
                "Выберите доступный язык распознавания речи.",
                "Select a valid speech recognition language."));
    }

    public void ValidateVocabulary()
    {
        if (Vocabulary == "") return;
        if (Vocabulary == null || Vocabulary.Length > VocabularyLimit || Privacy.Clean(Vocabulary) != Vocabulary ||
            Vocabulary.Split(',', StringSplitOptions.TrimEntries).Any(w =>
                w.Length is 0 or > 48 || !char.IsLetterOrDigit(w[0]) ||
                w.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '.' or '_'))))
            throw new FormatException(AppLocale.T(
                "Введите отдельные слова через запятую. Не добавляйте фразы и секретные данные.",
                "Enter single words separated by commas. Do not include phrases or secrets."));
    }
}

public sealed record PhraseSample(string Phrase, float[] Vector);
public sealed record Voice(string Name, float[] Center, byte[][]? Examples, float[]? Stop = null, float[]? End = null,
    Dictionary<LocalCommand, PhraseSample>? Controls = null, PhraseSample? Confirmation = null);
public sealed record SpokenWord(string Text, long Start, long End);
public sealed record Utterance(string Text, long Start, SpokenWord[] Words, float[] Embedding, bool Final);
public sealed record VoiceMatch(Guid Id, float Similarity);

public static class Speakers
{
    public const int Dimension = 256;
    public const float Minimum = .52f;
    public const float ConsentMinimum = .56f;
    const float EndMinimum = .50f;
    public static string[] EnrollmentPhrases(string name, IReadOnlyDictionary<LocalCommand, string> commands, ConsentOptions consent, string? language = null)
    {
        var lang = AppLocale.ResolveUi(language ?? AppLocale.Current);
        return lang == AppLocale.English
            ? [$"{name}, wait a moment.", "Show the second row of the table.", "Open the list of documents.",
                commands[LocalCommand.Stop] + ".", commands[LocalCommand.End] + ".",
                commands[LocalCommand.Listen] + ".", consent.Standard + ".",
                commands[LocalCommand.Pause] + ".", commands[LocalCommand.Silence] + "."]
            : [$"{name}, подожди немного.", "Покажи вторую строку таблицы.", "Открой список документов.",
                commands[LocalCommand.Stop] + ".", commands[LocalCommand.End] + ".",
                commands[LocalCommand.Listen] + ".", consent.Standard + ".",
                commands[LocalCommand.Pause] + ".", commands[LocalCommand.Silence] + "."];
    }

    public static float[] Unit(float[] source)
    {
        if (source.Length != Dimension || source.Any(v => !float.IsFinite(v)))
            throw new ArgumentException(AppLocale.T("Повреждён вектор голоса.", "Voice vector is corrupted."));
        double length = Math.Sqrt(source.Sum(x => (double)x * x));
        if (length < 1e-8) throw new ArgumentException(AppLocale.T("Образец слишком тихий.", "Sample is too quiet."));
        return source.Select(x => (float)(x / length)).ToArray();
    }

    public static float[] Profile(IEnumerable<float[]> recordings)
    {
        var normalized = recordings.Select(Unit).ToArray();
        if (normalized.Length < 3) throw new ArgumentException(AppLocale.T("Нужны три фразы.", "Three phrases are required."));
        var center = Unit(Enumerable.Range(0, Dimension).Select(i => normalized.Average(x => x[i])).ToArray());
        if (normalized.Any(v => Cosine(v, center) < .68))
            throw new ArgumentException(AppLocale.T(
                "Образцы слишком различаются. Запишите фразы ещё раз в тихом месте.",
                "Samples differ too much. Record the phrases again in a quiet place."));
        return center;
    }

    public static float Cosine(float[] a, float[] b)
    {
        if (a.Length != Dimension || b.Length != Dimension) throw new ArgumentException(AppLocale.T("Неверная размерность.", "Invalid vector dimension."));
        float product = 0;
        for (int i = 0; i < Dimension; i++) product += a[i] * b[i];
        return product;
    }

    public static VoiceMatch? Identify(IEnumerable<KeyValuePair<Guid, Voice>> profiles, float[] embedding, bool consent)
    {
        if (embedding.Length != Dimension) return null;
        float[] unit;
        try { unit = Unit(embedding); }
        catch (ArgumentException) { return null; }
        var best = profiles.Select(x => new VoiceMatch(x.Key, Cosine(x.Value.Center, unit)))
            .MaxBy(x => x.Similarity);
        return best?.Similarity >= (consent ? ConsentMinimum : Minimum) ? best : null;
    }

    // A close match to the same short phrase must also match the speaker's general profile.
    // Templates never count as a general identification or transfer between uses.
    public static bool RecognizesPhrase(IEnumerable<Voice> voices, float[] vector, string text, LocalCommand? control)
    {
        if (control is not (null or LocalCommand.Listen or LocalCommand.Pause or LocalCommand.Silence)) return false;
        string normalized = Commands.Normalize(text);
        if (normalized.Length == 0 || vector.Length != Dimension) return false;
        try
        {
            var sample = Unit(vector);
            return voices.Any(profile => (control.HasValue ? profile.Controls?.GetValueOrDefault(control.Value)
                : profile.Confirmation) is { Vector: { Length: Dimension } } stored &&
                stored.Phrase == normalized && Cosine(profile.Center, sample) > .35f &&
                Cosine(Unit(stored.Vector), sample) >= .70f);
        }
        catch (ArgumentException) { return false; }
    }

    public static bool RecognizesStop(IEnumerable<Voice> voices, float[] vector, LocalCommand command)
    {
        if (command is not (LocalCommand.End or LocalCommand.Stop) || vector.Length != Dimension) return false;
        try
        {
            var sample = Unit(vector);
            return voices.Any(profile => (command == LocalCommand.End ? profile.End : profile.Stop)
                is { Length: Dimension } stored && Cosine(Unit(stored), sample) >=
                    (command == LocalCommand.End ? EndMinimum : Minimum));
        }
        catch (ArgumentException) { return false; }
    }
}

public enum SpeechIntent { Ignore, Activate, Control, Consent, Task, Prepare }

public sealed record SpeechTurn(SpeechIntent Intent, string Body = "", LocalCommand? Control = null);

public static class SpeechPolicy
{
    public static SpeechTurn Route(string text, bool verified, bool final, bool active, bool muted, bool pending,
        string name, IReadOnlyDictionary<LocalCommand, string> commands)
    {
        if (!verified) return new(SpeechIntent.Ignore);
        bool named = Commands.Addressed(name, text, out var body);
        if (!active && !named) return new(SpeechIntent.Ignore);
        var normalized = Commands.Normalize(body);
        if (normalized.Length == 0) return new(named && final ? SpeechIntent.Activate : SpeechIntent.Ignore);
        foreach (var (cmd, value) in commands)
        {
            if (Commands.Normalize(value) != normalized) continue;
            if (cmd == LocalCommand.Stop || final) return new(SpeechIntent.Control, body, cmd);
            return new(SpeechIntent.Ignore);
        }
        if (muted) return new(SpeechIntent.Ignore);
        if (pending) return new(final ? SpeechIntent.Consent : SpeechIntent.Ignore, text);
        if (!final) return new(SpeechIntent.Prepare, body);
        return new(SpeechIntent.Task, body);
    }
}
