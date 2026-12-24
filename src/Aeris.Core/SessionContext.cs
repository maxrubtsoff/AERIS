using System.Text;
using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum ContextEventKind { User, Correction, Action, Assistant, WindowChange, Note }

public sealed record ContextEntry(ContextEventKind Kind, string Text, Surface? Source, long Time);

// Live working context for the active session (R04, R15, R38).
// Cleared completely on End ("Отбой") and filtered whenever exclusions change.
public sealed class SessionContext(Boundaries boundaries)
{
    const int MaxEntries = 12;
    const int MaxCorrections = 4;
    const int MaxNotes = 6;

    readonly Lock sync = new();
    readonly List<ContextEntry> entries = [];
    readonly List<ContextEntry> notes = [];
    readonly List<string> corrections = [];
    string activeGoal = "";
    string status = "idle";
    Surface? currentWindow;
    Surface? lastTargetSource;
    string currentCaption = "";
    string lastTarget = "";

    public string ActiveGoal { get { lock (sync) return activeGoal; } }
    public string Status { get { lock (sync) return status; } }
    public Surface? CurrentWindow { get { lock (sync) return currentWindow is { } s && boundaries.Allows(s) ? s : null; } }
    public int EntryCount { get { lock (sync) return entries.Count; } }

    // Stop cancels the job but keeps the session open. An explicit correction can
    // therefore arrive as the first revision of the next job.
    public bool IsCorrection(string text)
    {
        lock (sync)
            return activeGoal.Length > 0 && Regex.IsMatch(text,
                @"^\s*(?:поправка\b|я имею в виду\b|(?:нет[, ]+)?не\s+[^!?\r\n]{1,120}?[ ,]+а\s+\S)",
                RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    }

    bool Allowed(Surface? source) => source is not { } s || boundaries.Allows(s);

    static string Trim(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    public void RecordUser(string text, bool isCorrection = false, Surface? source = null, long? time = null)
    {
        if (!Allowed(source)) return;
        var safe = Privacy.Clean(text).Trim();
        if (safe.Length == 0 || safe.Contains(Privacy.Hidden)) return;
        lock (sync)
        {
            if (!Allowed(source)) return;
            if (isCorrection && activeGoal.Length > 0)
            {
                corrections.Add(Trim(safe, 240));
                if (corrections.Count > MaxCorrections) corrections.RemoveAt(0);
            }
            else
            {
                activeGoal = Trim(safe, 320);
                corrections.Clear();
            }
            status = "active";
            AddLocked(new(isCorrection ? ContextEventKind.Correction : ContextEventKind.User,
                Trim(safe, 280), source, time ?? Environment.TickCount64));
        }
    }

    public void RecordAction(string action, string target, string outcome, Surface? source = null, long? time = null, string note = "")
    {
        if (!Allowed(source)) return;
        var safeTarget = Privacy.Clean(target).Trim();
        var safeOutcome = Privacy.Clean(outcome).Trim();
        if (safeTarget.Contains(Privacy.Hidden) || safeOutcome.Contains(Privacy.Hidden)) return;
        var safeNote = string.IsNullOrWhiteSpace(note) ? "" : Privacy.Clean(note).Trim();
        if (safeNote.Contains(Privacy.Hidden)) safeNote = "";
        var line = string.IsNullOrEmpty(safeTarget)
            ? $"{action}: {Trim(safeOutcome, 160)}"
            : $"{action} [{Trim(safeTarget, 80)}]: {Trim(safeOutcome, 160)}";
        if (safeNote.Length > 0) line += $" (Заметка: {Trim(safeNote, 180)})";
        lock (sync)
        {
            if (!Allowed(source)) return;
            if (source.HasValue) currentWindow = source;
            if (safeTarget.Length > 0)
            {
                lastTarget = Trim(safeTarget, 80);
                lastTargetSource = source;
            }
            AddLocked(new(ContextEventKind.Action, Trim(line, 360), source, time ?? Environment.TickCount64));
        }
    }

    public void RecordAssistant(string text, string newStatus = "done", Surface? source = null, long? time = null)
    {
        if (!Allowed(source)) return;
        var safe = Privacy.Clean(text).Trim();
        if (safe.Length == 0 || safe.Contains(Privacy.Hidden)) return;
        lock (sync)
        {
            if (!Allowed(source)) return;
            status = newStatus;
            AddLocked(new(ContextEventKind.Assistant, Trim(safe, 240), source, time ?? Environment.TickCount64));
        }
    }

    public void RecordNote(string text, Surface? source = null, long? time = null)
    {
        if (!Allowed(source)) return;
        var safe = Privacy.Clean(text).Trim();
        if (safe.Length == 0 || safe.Contains(Privacy.Hidden)) return;
        lock (sync)
        {
            if (!Allowed(source)) return;
            notes.Add(new(ContextEventKind.Note, Trim(safe, 260), source, time ?? Environment.TickCount64));
            if (notes.Count > MaxNotes) notes.RemoveAt(0);
        }
    }

    public void RecordWindow(Surface source, string caption, long? time = null)
    {
        if (!boundaries.Allows(source)) return;
        var safeCaption = Privacy.Clean(caption).Trim();
        if (safeCaption.Contains(Privacy.Hidden)) safeCaption = "";
        lock (sync)
        {
            if (!boundaries.Allows(source)) return;
            bool changed = currentWindow != source || !string.Equals(currentCaption, safeCaption, StringComparison.Ordinal);
            currentWindow = source;
            currentCaption = Trim(safeCaption, 140);
            if (!changed) return;
            var label = string.IsNullOrEmpty(currentCaption) ? source.App : $"{source.App} · {currentCaption}";
            AddLocked(new(ContextEventKind.WindowChange, label, source, time ?? Environment.TickCount64));
        }
    }

    void AddLocked(ContextEntry entry)
    {
        entries.Add(entry);
        if (entries.Count > MaxEntries) entries.RemoveAt(0);
    }

    public void ForgetExcluded()
    {
        lock (sync)
        {
            entries.RemoveAll(e => !Allowed(e.Source));
            notes.RemoveAll(e => !Allowed(e.Source));
            if (currentWindow is { } w && !boundaries.Allows(w))
            {
                currentWindow = null;
                currentCaption = "";
            }
            if (!Allowed(lastTargetSource))
            {
                lastTarget = "";
                lastTargetSource = null;
            }
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            entries.Clear();
            notes.Clear();
            corrections.Clear();
            activeGoal = "";
            status = "idle";
            currentWindow = null;
            lastTargetSource = null;
            currentCaption = "";
            lastTarget = "";
        }
    }

    public string ForPrompt(IEnumerable<string>? recentScreenEvents = null, int maxChars = 2000)
    {
        var sb = new StringBuilder();
        lock (sync)
        {
            if (currentWindow is { } w && boundaries.Allows(w))
            {
                sb.Append("Окно: ").Append(w.App);
                if (w.Browser) sb.Append(" (браузер)");
                if (currentCaption.Length > 0) sb.Append(" · ").Append(currentCaption);
                sb.AppendLine();
            }
            if (activeGoal.Length > 0)
            {
                sb.Append("Цель (").Append(status).Append("): ").AppendLine(activeGoal);
                if (corrections.Count > 0)
                    sb.Append("Поправки: ").AppendLine(string.Join(" | ", corrections));
            }
            if (lastTarget.Length > 0 && Allowed(lastTargetSource))
                sb.Append("Аргументы прошлого действия: ").AppendLine(lastTarget);
            var activeNotes = notes.Where(n => Allowed(n.Source)).ToArray();
            if (activeNotes.Length > 0)
            {
                sb.AppendLine("Заметки сеанса:");
                foreach (var n in activeNotes)
                    sb.Append("- ").AppendLine(n.Text);
            }
            var allowed = entries.Where(e => Allowed(e.Source)).TakeLast(10).ToArray();
            if (allowed.Length > 0)
            {
                sb.AppendLine("Недавние шаги:");
                // Fit the newest entries first, then render in chronological order.
                var lines = new Stack<string>();
                int remaining = maxChars - sb.Length - 350;
                foreach (var e in allowed.Reverse())
                {
                    var tag = e.Kind switch
                    {
                        ContextEventKind.User => "Пользователь",
                        ContextEventKind.Correction => "Поправка",
                        ContextEventKind.Action => "Действие",
                        ContextEventKind.Assistant => "Ответ",
                        _ => "Окно"
                    };
                    var line = $"- {tag}: {e.Text}\n";
                    if (line.Length > remaining) break;
                    lines.Push(line);
                    remaining -= line.Length;
                }
                foreach (var line in lines) sb.Append(line);
            }
        }
        if (recentScreenEvents != null)
        {
            var events = recentScreenEvents.Where(e => !string.IsNullOrWhiteSpace(e) && !e.Contains(Privacy.Hidden)).Take(5).ToArray();
            if (events.Length > 0 && sb.Length < maxChars - 80)
            {
                sb.AppendLine("События экрана (30с):");
                foreach (var ev in events)
                {
                    var line = "- " + Trim(Privacy.Clean(ev), 140) + "\n";
                    if (sb.Length + line.Length > maxChars) break;
                    sb.Append(line);
                }
            }
        }
        var result = Privacy.Clean(sb.ToString()).Trim();
        return result.Length <= maxChars ? result : result[..maxChars] + "…";
    }
}
