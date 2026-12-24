using System.Text;
using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum Speaker { User, Assistant, Correction, Observation, Result }
public sealed record Turn(Speaker Role, string Text, Surface? Source, long Time);

// Session only. Search suggestions can rank existing turns, never supply new text.
public sealed class Conversation(Boundaries boundaries)
{
    readonly List<Turn> turns = [];
    readonly Dictionary<string, List<int>> occurrences = new(StringComparer.Ordinal);
    readonly Lock sync = new();
    public int Count { get { lock (sync) return turns.Count; } }

    public void Remember(Speaker role, string text, Surface? source = null, long? time = null)
    {
        if (source.HasValue && !boundaries.Allows(source.Value)) return;
        var safe = Privacy.Clean(text);
        if (string.IsNullOrWhiteSpace(safe)) return;
        var terms = Terms(safe);
        lock (sync)
        {
            if (source is { } current && !boundaries.Allows(current)) return;
            Index(turns.Count, terms);
            turns.Add(new(role, safe, source, time ?? Environment.TickCount64));
        }
    }

    void Index(int position, HashSet<string> terms)
    {
        foreach (var term in terms)
        {
            if (!occurrences.TryGetValue(term, out var ids)) occurrences.Add(term, ids = []);
            ids.Add(position);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            turns.Clear();
            turns.TrimExcess();
            occurrences.Clear();
            occurrences.TrimExcess();
        }
    }

    bool Allowed(Turn turn) => turn.Source is not { } s || boundaries.Allows(s);
    public void ForgetExcluded()
    {
        lock (sync)
        {
            if (turns.RemoveAll(t => !Allowed(t)) == 0) return;
            occurrences.Clear();
            for (int i = 0; i < turns.Count; i++) Index(i, Terms(turns[i].Text));
        }
    }

    static readonly string[] ruEndings =
    [
        "иями", "ьями", "ами", "ями", "ого", "его", "ому", "ему", "ыми", "ими",
        "ией", "ьей", "иям", "иях", "ьям", "ьях", "ать", "ять", "еть", "ить",
        "ешь", "ишь", "ете", "ите", "ает", "яет", "ует", "оет",
        "ов", "ев", "ей", "ой", "ий", "ый", "ая", "яя", "ое", "ее", "ые", "ие",
        "ую", "юю", "ом", "ем", "ам", "ям", "ах", "ях", "ию", "ью", "ия", "ья",
        "ии", "ьи", "ым", "им", "ют", "ят", "ат", "ут", "ет", "ит", "ою", "ею",
        "ся", "сь", "а", "я", "о", "е", "у", "ю", "ы", "и", "ь"
    ];

    static readonly HashSet<string> stopWords = new(StringComparer.Ordinal)
    {
        "как", "что", "про", "это", "мне", "для", "или", "при", "без", "над", "под",
        "его", "нее", "них", "тот", "эта", "эти", "был", "была", "было", "были",
        "the", "and", "for", "that", "this", "with", "from", "what", "how"
    };

    static bool IsCyrillic(string word) => word.Length > 0 && word[0] is >= 'а' and <= 'я';

    internal static string Stem(string word)
    {
        if (word.Length == 0 || word.Any(char.IsDigit)) return word;
        string stem = word;
        if (IsCyrillic(word))
        {
            foreach (var ending in ruEndings)
            {
                if (word.Length - ending.Length >= 3 && word.EndsWith(ending, StringComparison.Ordinal))
                {
                    stem = word[..^ending.Length];
                    break;
                }
            }
        }
        else if (word.Length > 3 && word[0] is >= 'a' and <= 'z')
        {
            if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal)) stem = word[..^3] + "y";
            else if (word.Length > 5 && word.EndsWith("ing", StringComparison.Ordinal)) stem = word[..^3];
            else if (word.Length > 4 && word.EndsWith("ed", StringComparison.Ordinal)) stem = word[..^2];
            else if (word.Length > 4 && (word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal) ||
                word.EndsWith("xes", StringComparison.Ordinal) || word.EndsWith("zes", StringComparison.Ordinal) || word.EndsWith("ses", StringComparison.Ordinal)))
                stem = word[..^2];
            else if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) &&
                !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal))
                stem = word[..^1];
        }
        return stem switch
        {
            _ when stem.StartsWith("контракт", StringComparison.Ordinal) || stem.StartsWith("договор", StringComparison.Ordinal) || stem == "contract" => "договор",
            _ when stem.StartsWith("накладн", StringComparison.Ordinal) || stem.StartsWith("счет", StringComparison.Ordinal) || stem == "invoice" => "счет",
            _ when stem.StartsWith("документ", StringComparison.Ordinal) || stem.StartsWith("файл", StringComparison.Ordinal) || stem == "file" => "файл",
            _ when stem.StartsWith("письм", StringComparison.Ordinal) || stem.StartsWith("почт", StringComparison.Ordinal) || stem == "email" => "письм",
            _ when stem.StartsWith("уведомлен", StringComparison.Ordinal) || stem.StartsWith("оповещен", StringComparison.Ordinal) || stem == "notification" => "уведомлен",
            _ when stem.StartsWith("долг", StringComparison.Ordinal) || stem.StartsWith("задолжен", StringComparison.Ordinal) || stem.StartsWith("недоплат", StringComparison.Ordinal) => "долг",
            _ => stem
        };
    }

    public static HashSet<string> Terms(string body) => Commands.Normalize(body)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(w => (w.Length > 2 || w.Any(char.IsDigit)) && !stopWords.Contains(w))
        .Select(Stem)
        .ToHashSet(StringComparer.Ordinal);

    // Called with sync held. Rank only the matching entries and recheck exclusions at retrieval.
    IEnumerable<Turn> Search(HashSet<string> words, bool onlyUser)
    {
        var numbers = words.Where(w => w.Any(char.IsDigit)).ToArray();
        var scores = new Dictionary<int, int>();
        foreach (var word in words)
            if (occurrences.TryGetValue(word, out var ids))
                foreach (int id in ids) scores[id] = scores.GetValueOrDefault(id) + 1;
        var ordered = scores.OrderByDescending(x => x.Value).ThenByDescending(x => x.Key);
        return ordered.Select(x => turns[x.Key])
            .Where(t => (!onlyUser || t.Role is Speaker.User or Speaker.Correction) && Allowed(t) &&
                (numbers.Length == 0 || Terms(t.Text).IsSupersetOf(numbers)));
    }

    public Turn? Recall(string query, bool onlyUser = false)
    {
        lock (sync) return Search(Terms(query), onlyUser).FirstOrDefault();
    }

    static readonly Regex wordsInText = new(@"[\p{L}\p{Nd}]+", RegexOptions.NonBacktracking);

    // Keep the speaker and opening, the best matching passage, and any final qualification.
    // Work on previously filtered text only. Truncated edges must not split UTF-16 pairs.
    internal static string Excerpt(string text, HashSet<string> wanted, int limit)
    {
        if (text.Length <= limit) return text;
        if (limit < 8) return "…";
        int SafeStart(int n) => n > 0 && n < text.Length && char.IsLowSurrogate(text[n]) ? n + 1 : n;
        int SafeEnd(int n) => n > 0 && n < text.Length && char.IsHighSurrogate(text[n - 1]) ? n - 1 : n;
        var head = SafeEnd(limit / 4);
        var tail = SafeStart(text.Length - limit / 4);
        int length = limit - limit / 4 * 2 - 6;
        int best = 0, start = head;
        if (wanted.Count != 0 && length >= 60)
        {
            var active = new Queue<(int at, string term, int weight)>();
            var frequency = new Dictionary<string, int>(StringComparer.Ordinal);
            int score = 0;
            foreach (var m in wordsInText.EnumerateMatches(text))
            {
                if (m.Index + m.Length <= head) continue;
                if (m.Index >= tail) break;
                var raw = text.Substring(m.Index, m.Length).ToLowerInvariant().Replace('ё', 'е');
                var term = Stem(raw);
                if (!wanted.Contains(term)) continue;
                int weight = term.Any(char.IsDigit) ? 4 : 2;
                while (active.TryPeek(out var oldest) && m.Index + m.Length - oldest.at > length * 3 / 4)
                {
                    active.Dequeue();
                    if (--frequency[oldest.term] == 0) score -= oldest.weight;
                }
                active.Enqueue((m.Index, term, weight));
                if ((frequency[term] = frequency.GetValueOrDefault(term) + 1) == 1) score += weight;
                if (score <= best) continue;
                best = score;
                start = Math.Clamp((active.Peek().at + m.Index + m.Length - length) / 2, head, tail - length);
            }
        }
        if (start == head) return text[..SafeEnd(limit - limit / 4 - 3)] + " … " + text[tail..];
        return text[..head] + " … " + text[SafeStart(start)..SafeEnd(start + length)] + " … " + text[tail..];
    }

    public string? UserReference(string query)
    {
        var words = Terms(query);
        Turn? turn;
        lock (sync) turn = Search(words, true).FirstOrDefault();
        if (turn == null) return null;
        var terms = Terms(turn.Text);
        if (words.Any(w => w.Any(char.IsDigit) && !terms.Contains(w))) return null;
        if (!words.Any(terms.Contains)) return null;
        return Excerpt(turn.Text, words, 620);
    }

    // Resolve references before disclosing any screen-derived observations.
    public string RecentRequests(bool includesCurrent = true)
    {
        lock (sync) return string.Join("\n", turns.Where(t => Allowed(t) &&
            t.Role is Speaker.User or Speaker.Correction).SkipLast(includesCurrent ? 1 : 0).TakeLast(6)
            .Select(t => Excerpt(t.Text, [], 700)));
    }

    public const int ModelBudget = 6000;

    static long Size(IEnumerable<Turn> records) =>
        records.Sum(t => (long)t.Text.Length + t.Role.ToString().Length + 4);

    // Begin warming the local index before the first summary. A short
    // conversation is already passed intact and needs no additional work.
    public (Turn[] Records, bool Summarize) ForSearch()
    {
        lock (sync)
        {
            if (turns.Count < 2 || Size(turns) <= ModelBudget / 2) return ([], false);
            var records = turns.Where(Allowed).ToArray();
            long size = Size(records);
            return size > ModelBudget / 2 ? (records, size > ModelBudget) : ([], false);
        }
    }

    public string ForModel(string query, int maxChars = ModelBudget, IReadOnlyList<Turn>? related = null)
    {
        if (maxChars < 256) throw new ArgumentOutOfRangeException(nameof(maxChars));
        static string Line(Turn t) => $"{t.Role} | {t.Text}\n";
        Turn[] all, references;
        HashSet<string> words;
        lock (sync)
        {
            all = turns.Where(Allowed).ToArray();
            if (Size(all) <= maxChars)
                return string.Concat(all.Select(Line));
            words = Terms(query);
            references = Search(words, false).Take(3).ToArray();
        }

        var selected = new HashSet<Turn>(ReferenceEqualityComparer.Instance);
        var lines = new List<(Turn turn, string text)>();
        int space = maxChars - 28;
        void Keep(Turn? turn, int cap)
        {
            if (turn == null || space <= 20 || !selected.Add(turn)) return;
            var line = Line(turn);
            var n = Math.Min(space, cap);
            if (line.Length > n) line = Excerpt(line[..^1], words, n - 1) + "\n";
            if (line.Length <= n) { lines.Add((turn, line)); space -= line.Length; }
        }
        Keep(all.LastOrDefault(t => t.Role is Speaker.User or Speaker.Correction), maxChars / 4);
        Keep(all.LastOrDefault(t => t.Role == Speaker.Correction), maxChars / 6);
        Keep(all.LastOrDefault(t => t.Role == Speaker.Result), maxChars / 6);
        if (related is { Count: > 0 })
        {
            // Reserve room for exact matches. Recheck identity after an
            // asynchronous search, including exclusions and session resets.
            Keep(references.FirstOrDefault(), maxChars / 5);
            var current = all.ToHashSet(ReferenceEqualityComparer.Instance);
            var numbers = words.Where(w => w.Any(char.IsDigit)).ToArray();
            foreach (var turn in related.Take(3))
                if (current.Contains(turn) && (numbers.Length == 0 || Terms(turn.Text).IsSupersetOf(numbers)))
                    Keep(turn, maxChars / 8);
        }
        foreach (var t in references) Keep(t, maxChars / 5);
        // Extract the significant part of early stages, then fill the balance with recent dialogue.
        foreach (var t in all.Where(t => t.Role is Speaker.User or Speaker.Result).Take(3)) Keep(t, 96);
        foreach (var t in all.Reverse()) Keep(t, maxChars / 5);
        var byTurn = new Dictionary<Turn, string>(ReferenceEqualityComparer.Instance);
        foreach (var (turn, text) in lines) byTurn[turn] = text;
        var result = new StringBuilder("Выдержки в порядке беседы\n");
        foreach (var t in all) if (byTurn.TryGetValue(t, out var line)) result.Append(line);
        return Privacy.Clean(result.ToString());
    }
}
