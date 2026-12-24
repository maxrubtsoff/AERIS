using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aeris.Core;

// Keep identity separate from content. Site is a host, Tab is a stable identifier, never the page title.
public readonly record struct Surface(string App, string Window, string? Site = null, string? Tab = null, bool Browser = false)
{
    // Process.ProcessName already omits the extension. Dots inside that name identify the application.
    public static string ProcessKey(string input)
    {
        var file = Path.GetFileName(input.Trim()).ToLowerInvariant();
        return file.EndsWith(".exe", StringComparison.Ordinal) ? file[..^4] : file;
    }
}
public enum ExclusionType { Application, Window, Site, Tab }
public sealed record Exclusion(ExclusionType Type, string Value)
{
    public static string Host(string input)
    {
        if (!input.Contains("://")) input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return "";
        return u.IdnHost.ToLowerInvariant().TrimEnd('.');
    }

    public bool Matches(Surface s)
    {
        static bool Eq(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        return Type switch
        {
            ExclusionType.Application => Surface.ProcessKey(Value) == Surface.ProcessKey(s.App),
            ExclusionType.Window => Eq(Value, s.Window),
            ExclusionType.Site when s.Browser => string.IsNullOrEmpty(s.Site) || Host(s.Site) is "" ||
                Eq(Host(Value), Host(s.Site)) || Host(s.Site).EndsWith("." + Host(Value), StringComparison.OrdinalIgnoreCase),
            ExclusionType.Tab when s.Browser => string.IsNullOrEmpty(s.Tab) || Value == s.Tab,
            _ => false
        };
    }
}

public sealed class Boundaries
{
    readonly Lock sync = new();
    readonly HashSet<Exclusion> temporary = [];
    Exclusion[] permanent = [];
    long generation;
    public long Revision { get { lock (sync) return generation; } }
    public bool HasBrowserRules
    {
        get { lock (sync) return temporary.Concat(permanent).Any(r => r.Type is ExclusionType.Site or ExclusionType.Tab); }
    }

    public void SetPersistent(IEnumerable<Exclusion> rules)
    {
        lock (sync)
        {
            permanent = rules.Distinct().ToArray();
            generation++;
        }
    }

    public void Ignore(Exclusion rule)
    {
        lock (sync) if (temporary.Add(rule)) generation++;
    }

    public bool Restore(Exclusion rule)
    {
        lock (sync)
        {
            if (!temporary.Remove(rule)) return false;
            generation++;
            return true;
        }
    }

    public bool Allows(Surface value)
    {
        lock (sync) return !string.IsNullOrWhiteSpace(value.App) && !string.IsNullOrWhiteSpace(value.Window) &&
            !permanent.Any(rule => rule.Matches(value)) && !temporary.Any(rule => rule.Matches(value));
    }

    public void End()
    {
        lock (sync) { temporary.Clear(); generation++; }
    }
}

public static class Privacy
{
    public const string Hidden = "[скрыто]";
    static Regex Rule(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase |
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200));
    static readonly Regex fields = Rule(
        @"(?:(?:парол[ьяеи]|пин(?:-код)?|код[ \t]+(?:доступа|из смс|подтверждения|безопасности)|password|passwd|passphrase|" +
        @"pin(?:-код)?|токен|token|(?:api[-_ ]?|secret[-_ ]?|секретн\w* |приватн\w* )(?:key|ключ)|ключ(?: api)?|" +
        @"authorization|bearer|private key|\bkey|secret|cv[cv]2?|security code|iban|swift|бик|(?:банковск\w*|карточн\w*|плат[её]жн\w*)[ \t]+реквизит\w*|" +
        @"(?:р|к)\s*/\s*с|корр?\.?\s*сч[её]т|(?:расч[её]тный|лицевой|банковский|карточный) сч[её]т|номер карты|" +
        @"номер сч[её]та|card number|access[-_ ]?key|bank account|account number|private[-_ ]?token|client[-_ ]?secret|" +
        @"routing number|api[-_ ]?токен|секрет)\b[\t ""'»=:№-]*|реквизиты\b[\t ]*[:=№][\t ""'»=:№-]*)(?:\n[\t ]*)*[^\n]*");
    static readonly Regex opaque = Rule(@"(?:sk-|AIza|gh[pousr]_|github_pat_|AKIA|xox[baprs]-|eyJ)[\w+/=.-]{5,}|[A-Za-z0-9+/_-]{32,}={0,2}|\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]){11,30}\b|\d(?:[ \t-]?\d){12,}");
    static readonly Regex url = Rule(@"\b(?:https?|ftp)://[^\s]+[?@#][^\s]*");
    static readonly Regex invisible = Rule(@"[\p{Cf}\u00AD]");
    static readonly Regex headed = Rule(@"^\s*(?:пароль|password|ключ|key|токен|token|pin|cvc|cvv|секрет|карта|номер сч[её]та|бик)\b");

    static readonly Regex secretPrefix = Rule(@"^(?:sk-|AIza|gh[pousr]_|github_pat_|AKIA|xox[baprs]-|eyJ)");
    static readonly Regex fileExt = Rule(@"^\.(?:jpe?g|png|webp|gif|bmp|svg|ico|tiff?|avif|pdf|docx?|xlsx?|pptx?|txt|md|csv|rtf|odt|mp4|mkv|avi|mov|mp3|wav|flac|ogg|zip|rar|7z|tar|gz|html?|json|xml|ya?ml|log)\b");

    static bool IsLikelyFileOrPath(string text, Match m)
    {
        var val = m.Value;
        // Never exempt explicit secret prefixes, IBANs, or long digit/card sequences.
        if (secretPrefix.IsMatch(val) || val.All(c => char.IsAsciiDigit(c) || c is ' ' or '\t' or '-'))
            return false;
        if (val.Length >= 15 && char.IsAsciiLetterUpper(val[0]) && char.IsAsciiLetterUpper(val[1]) &&
            char.IsAsciiDigit(val[2]) && char.IsAsciiDigit(val[3]) && val.Contains(' '))
            return false;
        int end = m.Index + m.Length;
        if (end < text.Length && text[end] == '.' && fileExt.IsMatch(text[end..]))
            return true;
        if (val.Contains('/'))
        {
            var segments = val.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2 && segments.All(seg => seg.Length < 32))
                return true;
        }
        return false;
    }
    static readonly Regex invalid = Rule(@"[\x00-\x08\x0E-\x1F\x7F-\x84\x86-\x9F]");
    static readonly Regex dash = Rule(@"\p{Pd}");
    static readonly Regex mixed = Rule(@"[а-яё][a-z]|[a-z][а-яё]");

    static string Comparable(string text) => dash.Replace(text.Normalize(NormalizationForm.FormKC).ReplaceLineEndings("\n"), "-");

    // OCR may alternate alphabets inside a single label. Test both readings
    // locally, without changing the spelling of an ordinary mixed-language term.
    static bool MixedField(string value)
    {
        if (!mixed.IsMatch(value)) return false;
        const string latin = "ABCEHKMOPTXY";
        const string russian = "АВСЕНКМОРТХУ";
        string upper = value.ToUpperInvariant();
        bool Match(string from, string to)
        {
            var copy = upper.ToCharArray();
            for (int i = 0; i < copy.Length; i++)
            {
                var index = from.IndexOf(copy[i]);
                if (index >= 0) copy[i] = to[index];
            }
            return fields.IsMatch(copy);
        }
        return Match(latin, russian) || Match(russian, latin);
    }

    public static bool SensitiveField(string caption)
    {
        if (caption.Length > 250_000) return true;
        try
        {
            var name = Comparable(invisible.Replace(caption, ""));
            return invalid.IsMatch(name) || headed.IsMatch(name) || fields.IsMatch(name) || MixedField(name);
        }
        catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException) { return true; }
    }

    // All checks use the form without format controls. Preserve a joiner in
    // the returned text only inside a single compound symbol, never in words.
    static bool OnlySymbolJoiners(string source, string stripped)
    {
        const char joiner = '\u200d';
        if (!source.Contains(joiner) || source.Replace("\u200d", "") != stripped) return false;
        int offset = 0;
        while (offset < source.Length)
        {
            int length = StringInfo.GetNextTextElementLength(source.AsSpan(offset));
            for (int i = offset; i < offset + length; i++)
            {
                if (source[i] != joiner) continue;
                if (i == offset || i + 1 == offset + length || !Rune.TryGetRuneAt(source, i + 1, out var next) ||
                    Rune.GetUnicodeCategory(next) != UnicodeCategory.OtherSymbol) return false;
            }
            offset += length;
        }
        return true;
    }

    public static string Clean(string? source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        if (source.Length > 250_000) return Hidden;
        try
        {
            var original = invisible.Replace(source, "");
            var s = Comparable(original);
            if (invalid.IsMatch(s) || s.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase)) return Hidden;
            var checkedText = s;
            s = url.Replace(s, Hidden);
            s = fields.Replace(s, Hidden);
            s = opaque.Replace(s, m => IsLikelyFileOrPath(s, m) ? m.Value : Hidden);
            if (MixedField(s)) return Hidden;
            // Rechecking a transcript that already contains a mask must not expand
            // unrelated text (№, ellipses, ligatures) beyond its character budget.
            // Keep canonical masks when compatibility normalization uncovered one.
            if (checkedText != s) return s;
            if (source != original && !s.Contains(Hidden) && OnlySymbolJoiners(source, original)) return source;
            return !s.Contains(Hidden) || original.AsSpan().Count(Hidden) == s.AsSpan().Count(Hidden)
                ? original : s;
        }
        catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException) { return Hidden; }
    }

    static readonly Regex secretUrlParam = Rule(@"\b(?:https?|ftp)://[^\s]*[?&#](?:[^&\s]*?(?:token|key|secret|pass(?:word|wd)?|auth|session|cookie|jwt|sig(?:nature)?|credential)[^&\s]*=)[^\s]*");

    // For shell / web_search tool outputs: mask real passwords, keys, tokens, cards and
    // URLs carrying explicit secret query parameters, while keeping ordinary public URLs intact.
    public static string CleanPreservingUrls(string? source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        if (source.Length > 250_000) return Hidden;
        try
        {
            var original = invisible.Replace(source, "");
            var s = Comparable(original);
            if (invalid.IsMatch(s) || s.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase)) return Hidden;
            s = secretUrlParam.Replace(s, Hidden);
            s = fields.Replace(s, Hidden);
            s = opaque.Replace(s, m => IsLikelyFileOrPath(s, m) ? m.Value : Hidden);
            if (MixedField(s)) return Hidden;
            return s;
        }
        catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException) { return Hidden; }
    }

    public static string Field(string caption, string value, bool password = false) =>
        password || SensitiveField(caption) ? Hidden : Clean(value);
}
