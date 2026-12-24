namespace Aeris.Core;

// A logical task can outlive a speech turn, a provider response and an input
// permit. Only non-authorizing facts are carried across revisions.
public readonly record struct WorkSummary(int Revision, int Verified, int Unresolved);

public sealed class WorkState
{
    readonly record struct Target(Surface Surface, string Identity);
    readonly Dictionary<Target, long> pending = [];
    Target? lastApplied;
    string? lastState;
    readonly Lock sync = new();
    int revision = 1, verified;
    long sequence;

    internal WorkState() { }

    public WorkSummary Summary
    {
        get { lock (sync) return new(revision, verified, pending.Count); }
    }

    internal int Revise()
    {
        lock (sync) return ++revision;
    }

    public bool JustApplied(Surface surface, string identity, string? currentState = null)
    {
        lock (sync)
        {
            if (lastApplied != new Target(surface, identity.Trim().ToUpperInvariant())) return false;
            return currentState == null || lastState == null || lastState == currentState;
        }
    }

    // Record before crossing the OS boundary. If the caller is interrupted,
    // a timeout or cancellation cannot be interpreted as "no effect".
    internal long? Start(int owner, Surface surface, string identity)
    {
        lock (sync)
        {
            if (owner != revision || string.IsNullOrWhiteSpace(identity)) return null;
            var target = new Target(surface, identity.Trim().ToUpperInvariant());
            if (!pending.TryAdd(target, ++sequence)) return null;
            return sequence;
        }
    }

    // A late observation may settle only its own attempt. It cannot grant a
    // permit, change the current goal or clear a newer attempt on the target.
    public bool Settle(long attempt, bool confirmed, string? state = null)
    {
        lock (sync)
        {
            if (attempt <= 0) return false;
            var match = pending.FirstOrDefault(pair => pair.Value == attempt);
            if (match.Value != attempt || !pending.Remove(match.Key)) return false;
            if (confirmed)
            {
                verified++;
                lastApplied = match.Key;
                lastState = state;
            }
            return true;
        }
    }
}
