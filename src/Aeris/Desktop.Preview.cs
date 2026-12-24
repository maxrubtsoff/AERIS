using Aeris.Cloud;
using Aeris.Core;

namespace Aeris;

internal sealed partial class Desktop
{
    // One metered, text-only decision per utterance. This code cannot dispatch input,
    // disclose a window, grant access, or authorize a direct operation.
    sealed record Preview(Guid Id, Guid Session, CloudSettings Route, PlanInput Prompt,
        CancellationTokenSource Stop, Task<Plan?> Result)
    {
        public void Retire(bool cancel)
        {
            if (cancel) Stop.Cancel();
            // A superseded response can only finish its accounting. It cannot
            // dispatch, and a replacement need not wait for the receipt.
            _ = Result.ContinueWith(_ => Stop.Dispose(), TaskScheduler.Default);
        }
    }

    sealed record NativePreview(Guid Id, Guid Session, CloudSettings Route, string Goal, string InitialText,
        CancellationTokenSource Stop, Task<(Reply Reply, string ModelLabel)?> Result)
    {
        public void Retire(bool cancel)
        {
            if (cancel) Stop.Cancel();
            _ = Result.ContinueWith(_ => Stop.Dispose(), TaskScheduler.Default);
        }
    }

    Preview? preview;
    NativePreview? nativePreview;

    void DropPreview()
    {
        if (preview is { } old)
        {
            preview = null;
            old.Retire(cancel: true);
        }
        if (nativePreview is { } oldNative)
        {
            nativePreview = null;
            oldNative.Retire(cancel: true);
        }
    }

    void ConsiderPreview(AudioTurn turn)
    {
        if (turn.Result is { IsCompleted: true }) return;
        if (!isolated && Unrestricted && turn.RemotePreview is { Length: >= 4 and <= 12000 } liveRemote)
        {
            ConsiderNativePreview(turn, liveRemote);
            return;
        }
        if (turn.LocalPreview is not { } body || turn.RemotePreview is not { } remote) return;
        // Independent recognizers agreeing on an enrolled speaker's words
        // can start the text-only pass before the first pause. Reuse below
        // still requires equality of the complete prompt after the final.
        if (!(turn.Paused && turn.FreshRemote) && !SameWords(body, remote)) return;
        var owner = Control.Current;
        if (turn.Proposed || turn.NewTask != (owner == null) || owner != null && owner.Id != turn.Job ||
            !Active || !hearing || closed || Muted ||
            moving || Control.Reviewed || Control.Paused || Pending != null || !HasProvider || !PlannerOnline ||
            turn.Start != listeningSince || turn.Start <= interrupts.StoppedThrough || turn.Start <= discardThrough ||
            remote.Length is < 3 or > 12000 || Privacy.Clean(remote) != remote || HideLocalPaths(remote) != remote ||
            remote.Contains(Privacy.Hidden)) return;
        var cloud = Options.Cloud;
        // Direct first turn starts with View|Control|Tools instead of blind TaskAccess.None,
        // so an InitialAgentTools preview cannot be reused in live sessions and would only waste tokens/latency.
        if (!isolated) return;
        if (!isolated && !Installed(cloud.Primary)) return;
        if (!Connected && cloud.Profile(cloud.Primary)?.Local != true) return;
        var work = owner?.Work.Summary ?? default;
        if (work.Unresolved != 0) return;
        turn.Proposed = true;
        var tools = InitialAgentTools(ObservationWindow(), owner != null && interruptible?.Owner == owner);
        var prompt = Plan.Agent(remote, HideLocalPaths(History.RecentRequests(includesCurrent: false)), "", "",
            AnnotationTargets, tools, work with { Revision = work.Revision + 1 }, 0, 0, null, "");
        DropPreview();
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        preview = new(turn.Job, SessionId, cloud, prompt, stop, Prepare());
        Trace?.Invoke("plan-preview");

        async Task<Plan?> Prepare()
        {
            var session = SessionId;
            var ct = stop.Token;
            try
            {
                var client = await CloudClient(ct);
                if (ct.IsCancellationRequested || closed || !Active || session != SessionId ||
                    Options.Cloud != cloud || transcription != turn) return null;
                var profile = cloud.Primary;
                bool schema = profile.Kind.SupportsSchema(cloud.Profile(profile));
                var request = new Query(session, turn.Job, profile.Kind, prompt.Data, 1800, Structured: true)
                {
                    Profile = cloud.Profile(profile), Instructions = prompt.Instructions,
                    ResponseSchema = schema ? Plan.ResponseSchema(tools, bounded: cloud.Profile(profile) == OpenRouter.Qwen4) : null
                };
                var response = await Task.Run(() => client.AskAsync(request, ct), ct).WaitAsync(ct);
                return Plan.Parse(response.Text, schema, prompt.Compact) is { Steps: [{ Action: ActionKind.Read or ActionKind.Search or ActionKind.Answer or ActionKind.Clock or ActionKind.Cost, Direct: null }] } plan
                    ? plan : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
            finally { if (Active && SessionId == session) _ = BudgetStatus(); }
        }
    }

    static bool SameWords(string a, string b) =>
        a.Trim().TrimEnd('.', '!', '?') == b.Trim().TrimEnd('.', '!', '?');

    async Task<Plan?> ConsumePreview(Job job, PlanInput prompt)
    {
        if (preview is not { } prior || prior.Id != job.Id) return null;
        preview = null;
        if (prior.Session != SessionId || prior.Route != Options.Cloud || !PlanInput.EquivalentForPreview(prompt, prior.Prompt))
        {
            prior.Retire(cancel: prior.Session != SessionId || prior.Route != Options.Cloud);
            Trace?.Invoke("plan-preview-discarded");
            return null;
        }
        using var lifetime = prior.Stop;
        using var cancel = job.Cancellation.Register(lifetime.Cancel);
        var plan = await prior.Result.WaitAsync(job.Cancellation);
        if (plan != null) Trace?.Invoke("plan-preview-reused");
        return plan;
    }

    void ConsiderNativePreview(AudioTurn turn, string remote)
    {
        if (turn.Proposed || !turn.Paused || !turn.NewTask || Control.Running ||
            !Active || !hearing || closed || Muted || moving || Control.Reviewed || Control.Paused ||
            Pending != null || !HasProvider || !PlannerOnline ||
            turn.Start != listeningSince || turn.Start <= interrupts.StoppedThrough || turn.Start <= discardThrough)
            return;
        var cleaned = Privacy.Clean(remote);
        if (cleaned.Length < 4 || cleaned != remote || cleaned.Contains(Privacy.Hidden)) return;
        var normalized = Commands.Normalize(cleaned);
        foreach (var (_, name) in Options.Commands)
            if (normalized == Commands.Normalize(name)) return;
        var cloud = Options.Cloud;
        var fastRef = cloud.Primary.Kind == Model.Terra && Installed(new PlannerRef(Model.LunaFast))
            ? new PlannerRef(Model.LunaFast) : cloud.Primary;
        if (!Installed(fastRef)) return;
        if (!Connected && cloud.Profile(fastRef)?.Local != true) return;

        turn.Proposed = true;
        DropPreview();
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var session = SessionId;
        var initialText = NativeAgent.BuildInitialContextTextSync(this, cleaned);
        nativePreview = new(turn.Job, session, cloud, cleaned, initialText, stop, PrepareNative());
        Trace?.Invoke("native-preview");

        async Task<(Reply Reply, string ModelLabel)?> PrepareNative()
        {
            var ct = stop.Token;
            try
            {
                var client = await CloudClient(ct);
                if (ct.IsCancellationRequested || closed || !Active || session != SessionId ||
                    Options.Cloud != cloud || transcription != turn) return null;
                var profile = cloud.Profile(fastRef);
                var agentTurn = new AgentTurn(
                    [AgentMessage.User(initialText)],
                    NativeAgent.ToolDefs,
                    WebSearch: false,
                    ReasoningEffort: "none",
                    Stateful: profile == null && fastRef.Kind is Model.Luna or Model.LunaFast or Model.Terra);
                var request = new Query(session, turn.Job, fastRef.Kind, "", 4096)
                {
                    Profile = profile,
                    Instructions = NativeAgent.SystemInstructions,
                    Agent = agentTurn
                };
                var reply = await Task.Run(() => client.AskAsync(request, ct), ct).WaitAsync(ct);
                return (reply, cloud.Label(fastRef));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
            finally { if (Active && SessionId == session) _ = BudgetStatus(); }
        }
    }

    internal async Task<(string InitialText, Reply Reply, string ModelLabel)?> ConsumeNativePreview(Job job, string goal)
    {
        if (nativePreview is not { } prior || prior.Id != job.Id) return null;
        nativePreview = null;
        if (prior.Session != SessionId || prior.Route != Options.Cloud ||
            !string.Equals(prior.Goal.Trim(), goal.Trim(), StringComparison.Ordinal))
        {
            prior.Retire(cancel: true);
            Trace?.Invoke("native-preview-discarded");
            return null;
        }
        using var lifetime = prior.Stop;
        using var cancel = job.Cancellation.Register(lifetime.Cancel);
        var res = await prior.Result.WaitAsync(job.Cancellation);
        if (res is not { } hit) return null;
        Trace?.Invoke("native-preview-reused");
        return (prior.InitialText, hit.Reply, hit.ModelLabel);
    }
}
