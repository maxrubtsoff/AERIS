using System.Text.RegularExpressions;

namespace Aeris.Core;

// An owner-selected endpoint or a one-use proposal. The only substitution
// allowed is one escaped query value at the end of a public HTTPS template.
public sealed record WebSearch(string General = "", string Images = "")
{
    public const string Placeholder = "{query}";

    public void Validate()
    {
        foreach (var template in new[] { General, Images })
            if (template != "" && !ValidTemplate(template))
                throw new FormatException("Укажите поисковый HTTPS-адрес с одним параметром вида ?q={query} или очистите поле.");
    }

    public static bool ValidTemplate(string template)
    {
        if (string.IsNullOrEmpty(template) || template.Length > 240) return false;
        int split = template.IndexOf('?');
        if (split <= 0 || !PageLink.Valid(template[..split])) return false;
        var pairs = template[(split + 1)..].Split('&');
        // One optional public mode selector, never an address, number or data payload.
        if (pairs.Length > 2 || pairs.Length == 2 &&
            (!Regex.IsMatch(pairs[0], @"^[a-zA-Z_-]{1,16}=[a-zA-Z_-]{1,16}\z") ||
             Privacy.SensitiveField(pairs[0]) || pairs[0].Split('=')[0] == pairs[1].Split('=')[0])) return false;
        return Regex.IsMatch(pairs[^1], @"^[a-zA-Z0-9_-]{1,32}=\{query\}\z") &&
            !Privacy.SensitiveField(pairs[^1].Split('=')[0]);
    }

    public static Uri? Address(string template, string query)
    {
        if (!ValidTemplate(template) || string.IsNullOrWhiteSpace(query) || query.Length > 360 ||
            query.Any(char.IsControl) || Privacy.Clean(query) != query || query.Contains(Privacy.Hidden)) return null;
        return new(template.Replace(Placeholder, Uri.EscapeDataString(query)));
    }

    // Browser toolbars can omit the scheme and www prefix. A service can
    // canonicalize its own mode flags. Confirm only host, query and page title,
    // never claim a particular result or mode from this observation.
    public static bool Displayed(Uri requested, string location, string title)
    {
        if (!Uri.TryCreate(location.Contains("://") ? location : "https://" + location,
                UriKind.Absolute, out var actual) || actual.Scheme != "https" || actual.UserInfo.Length != 0 ||
            actual.Port != requested.Port || actual.IdnHost != requested.IdnHost &&
            requested.IdnHost != "www." + actual.IdnHost) return false;
        var query = requested.Query.TrimStart('?').Split('&')[^1];
        var parts = query.Split('=', 2);
        if (parts.Length != 2 || parts[1].Length == 0) return false;
        var expected = Uri.UnescapeDataString(parts[1]);
        var matching = actual.Query.TrimStart('?').Split('&').Where(s => s.StartsWith(parts[0] + "=", StringComparison.Ordinal)).ToArray();
        return matching.Length == 1 && Uri.UnescapeDataString(matching[0].Split('=', 2)[1].Replace('+', ' ')) == expected &&
            ScreenQuote.Contains(title, expected);
    }

    public static bool Verified(Uri requested, Uri? actual)
    {
        if (actual == null || !actual.IsAbsoluteUri || actual.Scheme != "https" || actual.UserInfo.Length != 0 ||
            actual.IdnHost != requested.IdnHost || actual.Port != requested.Port) return false;
        var pairs = actual.Query.TrimStart('?').Split('&');
        foreach (var pair in requested.Query.TrimStart('?').Split('&'))
        {
            if (!pair.Contains('=')) return false;
            string key = pair[..(pair.IndexOf('=') + 1)];
            var values = pairs.Where(s => s.StartsWith(key, StringComparison.Ordinal)).Take(2).ToArray();
            if (values.Length != 1 || Uri.UnescapeDataString(values[0].Replace('+', ' ')) !=
                Uri.UnescapeDataString(pair.Replace('+', ' '))) return false;
        }
        return true;
    }
}
