namespace Aeris.Core;

public enum Transfer { Explicit, Automatic, Warn }
public enum Access { ForegroundOnly, ReadOnlyInBackground, Background }
public enum Tool { Integration, Automation, Input }
public enum WaitReason { Ready, Paused, Moving, Pointer, Yield, Countdown, NeedPermission, Listening, PhysicalInput }
public sealed record Handoff(Transfer Mode = Transfer.Automatic, int QuietMs = 0, int WarningMs = 0)
{
    internal bool Immediate => Mode == Transfer.Automatic && QuietMs == 0;
}
public readonly record struct Availability(WaitReason State, int RemainingMs = 0);
public readonly record struct Permit(Job Owner, long Revision, bool Independent);
public sealed class Job
{
    internal CancellationTokenSource Source { get; } = new();
    internal volatile bool Reviewed;
    public CancellationToken Cancellation => Source.Token;
    // The logical task groups spending. A permit or review always belongs
    // to the current Job object, never just this public identifier.
    public Guid Id { get; }
    public WorkState Work { get; }
    public int Revision { get; }

    internal Job(Guid? taskId, WorkState? previous = null)
    {
        Id = taskId ?? Guid.NewGuid();
        Work = previous ?? new();
        Revision = previous?.Revise() ?? 1;
    }
}

public static class Tools
{
    public static bool Allows(Access mode, bool foreground, bool modifies, Tool tool) =>
        foreground || (tool != Tool.Input && mode != Access.ForegroundOnly && (!modifies || mode == Access.Background));

    public static Tool? Select(IReadOnlySet<Tool> allowed, IReadOnlySet<Tool> available,
        Access mode, bool foreground, bool modifies) =>
        Enum.GetValues<Tool>().Cast<Tool?>().FirstOrDefault(t => t is { } tool && allowed.Contains(tool)
            && available.Contains(tool) && Allows(mode, foreground, modifies, tool));
}

// Only the final, bounded input packet may run under sync. No UI, COM, disk or network waits.
public sealed class Control(Func<long>? time = null)
{
    readonly Lock sync = new();
    readonly Func<long> now = time ?? (() => Environment.TickCount64);
    Job? current, interruptedBySpeech;
    bool paused, moving, yielded, blocked, recognizing, pointerOnly, physicalInput;
    long lastInput, revision, globalRevision, lastInterruption;
    int queuedSpeech;
    public Handoff Settings { get; set; } = new();
    public event Action? Release;
    public Job? Current { get { lock (sync) return current; } }
    public bool Running => Current != null;
    public bool Paused { get { lock (sync) return paused; } }
    public bool Reviewed { get { lock (sync) return current is { Reviewed: true }; } }

    public Job Begin(Guid? taskId = null)
    {
        lock (sync)
        {
            Invalidate();
            paused = false;
            physicalInput = false;
            yielded = blocked;
            pointerOnly = false;
            return current = new Job(taskId);
        }
    }

    // Continue only the task that was still active when this utterance arrived.
    // The logical id is for accounting, never a substitute for a fresh permit.
    public Job BeginTurn(Guid? activeId, Guid? taskId = null)
    {
        lock (sync)
        {
            if (taskId != null || current == null || current.Id != activeId) return Begin(taskId);
            var prior = current;
            bool held = paused, manual = yielded;
            Invalidate();
            paused = held;
            yielded = manual || blocked;
            return current = new Job(prior.Id, prior.Work);
        }
    }

    public long? StartAttempt(Permit permit, Surface surface, string identity)
    {
        lock (sync)
        {
            if (!Valid(permit)) return null;
            return current!.Work.Start(current.Revision, surface, identity);
        }
    }

    public void Stop() { lock (sync) Invalidate(); }
    public bool End(Job job)
    {
        lock (sync)
        {
            if (job != current) return false;
            Invalidate();
            return true;
        }
    }

    void Invalidate()
    {
        Job? old = current;
        interruptedBySpeech = current = null;
        paused = false;
        Interrupt(true);
        if (old != null) _ = old.Source.CancelAsync();
    }

    void Interrupt(bool all, bool motion = false)
    {
        revision++;
        if (!motion) lastInterruption = revision;
        if (all) globalRevision++;
        Release?.Invoke();
    }

    public void Pause()
    {
        lock (sync)
        {
            if (current == null) return;
            paused = true;
            Interrupt(true);
        }
    }

    public void Continue() { lock (sync) paused = false; }

    // A microphone notification can race input before the UI dispatcher sees
    // it. Hold new input until the dispatcher accepts or discards this event.
    // Do not release an existing drag on an unverified acoustic event.
    public IDisposable? QueueSpeech(Func<bool> holdingInput)
    {
        lock (sync)
        {
            if (holdingInput()) return null;
            queuedSpeech++;
            return new SpeechNotice(this);
        }
    }

    sealed class SpeechNotice(Control owner) : IDisposable
    {
        bool delivered;
        public void Dispose()
        {
            lock (owner.sync)
            {
                if (delivered) return;
                delivered = true;
                owner.queuedSpeech--;
            }
        }
    }

    // At onset the previous foreground task must not send another click while
    // the speaker may be stopping or correcting it. Preserve independent reads
    // and preparation for the new utterance. Approval can also be withdrawn.
    public void Recognizing(bool active)
    {
        lock (sync)
        {
            if (active && current != null && interruptedBySpeech != current) Interrupt(current.Reviewed);
            interruptedBySpeech = active ? current : null;
            recognizing = active;
        }
    }

    public void Moving(bool active)
    {
        lock (sync)
        {
            moving = active;
            Interrupt(true);
        }
    }

    public void HumanInput(bool pointerMotion = false, bool pressed = false, Func<bool>? holdingInput = null)
    {
        lock (sync)
        {
            physicalInput = pressed;
            // A hover alone has no ownership of input. During a drag, however,
            // revoke the packet and release our button under the same lock.
            if (pointerMotion && Settings.Immediate && !pressed && holdingInput?.Invoke() != true) return;
            lastInput = now();
            if (current == null) return;
            // Motion revokes the packet immediately. It must not downgrade an
            // existing takeover, explicit hold or foreground transition.
            pointerOnly = pointerMotion && (!yielded || pointerOnly);
            yielded = true;
            Interrupt(false, motion: pointerOnly);
        }
    }

    // Only the observation can survive motion. Input always needs the newly issued permit.
    public bool OnlyMotionSince(Permit previous, Permit next)
    {
        lock (sync) return !previous.Independent && !next.Independent && previous.Owner == next.Owner &&
            previous.Revision >= lastInterruption && previous.Revision < next.Revision && Valid(next);
    }

    public void TransferNow()
    {
        lock (sync)
        {
            if (!blocked && !yielded) return;
            blocked = yielded = false;
            lastInterruption = ++revision;
        }
    }

    public void ReturnFromDialog()
    {
        lock (sync)
        {
            if (!blocked && Settings.Mode != Transfer.Explicit) yielded = false;
            lastInterruption = ++revision;
        }
    }

    public void KeepControl()
    {
        lock (sync)
        {
            pointerOnly = false;
            blocked = yielded = true;
            Interrupt(false);
        }
    }

    public void NeedForeground(Job job)
    {
        lock (sync)
        {
            if (current != job || Settings.Immediate) return;
            pointerOnly = false;
            if (yielded) return;
            yielded = true;
            lastInput = now();
            Interrupt(false);
        }
    }

    Availability Check(bool independent)
    {
        if (paused) return new(WaitReason.Paused);
        if (moving) return new(WaitReason.Moving);
        if (queuedSpeech > 0 && (!independent || current is { Reviewed: true })) return new(WaitReason.Listening);
        if (recognizing && current != null && (current.Reviewed || !independent && interruptedBySpeech == current))
            return new(WaitReason.Listening);
        var setting = Settings;
        if (!independent && setting.Immediate && physicalInput && now() - lastInput < 1500)
            return new(WaitReason.PhysicalInput);
        if (independent || !yielded) return new(WaitReason.Ready);
        if (blocked || setting.Mode == Transfer.Explicit) return new(WaitReason.NeedPermission);
        var quiet = lastInput + setting.QuietMs - now();
        if (pointerOnly)
        {
            // A hover is short-lived. The executor still re-reads the live
            // target and checks the permit immediately before input.
            var settle = lastInput + Math.Min(setting.QuietMs, 250) - now();
            return settle > 0 ? new(WaitReason.Pointer, (int)settle) : new(WaitReason.Ready);
        }
        if (quiet > 0) return new(WaitReason.Yield, (int)quiet);
        if (setting.Mode == Transfer.Warn && quiet + setting.WarningMs > 0)
            return new(WaitReason.Countdown, (int)(quiet + setting.WarningMs));
        return new(WaitReason.Ready);
    }

    public Availability State(bool independent = false) { lock (sync) return Check(independent); }

    public async ValueTask<Permit> WaitAsync(Job job, bool independent = false, Action<Availability>? waiting = null,
        Func<bool>? pointerMoved = null)
    {
        while (true)
        {
            bool moved = !independent && pointerMoved?.Invoke() == true;
            Availability state;
            lock (sync)
            {
                if (current != job) throw new OperationCanceledException(job.Cancellation);
                // Recheck pointer movement even on the last tick of an automatic handoff.
                // An explicit grant already cleared yielded and must not start a second timer.
                if (moved && yielded && !blocked && !Settings.Immediate && Settings.Mode != Transfer.Explicit)
                {
                    lastInput = now();
                    Interrupt(false);
                }
                state = Check(independent);
                if (state.State == WaitReason.Ready)
                {
                    if (!independent) yielded = false;
                    return new(job, independent ? globalRevision : revision, independent);
                }
            }
            waiting?.Invoke(state);
            await Task.Delay(Math.Clamp(state.RemainingMs, 20, 75), job.Cancellation).ConfigureAwait(false);
        }
    }

    public bool Valid(Permit permit)
    {
        lock (sync)
            return current == permit.Owner && current != null
                && permit.Revision == (permit.Independent ? globalRevision : revision)
                && Check(permit.Independent).State == WaitReason.Ready;
    }

    public bool Commit(Permit permit, Action input)
    {
        lock (sync)
        {
            if (!Valid(permit)) return false;
            input();
            return true;
        }
    }
}
