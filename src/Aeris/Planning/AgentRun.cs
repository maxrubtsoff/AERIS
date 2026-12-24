using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // Available only while waiting for an ordinary decision. Never carry a
    // pending input, screenshot, permit or sensitive instruction to another turn.
    sealed record Suspended(Job Owner, string Goal, TaskAccess Access, string Last, ProgressChecks Progress,
        AppWindow? Window, nint Foreground, long Location, long Rules, long Activity, int Verified, bool Acted,
        Report? Proof, string? Value, (string Id, Box Bounds, bool BySelection)? Icon,
        (ScreenPath Path, string Stamp)? Stroke);
    Suspended? interruptible;

    // One instance per speech revision. Only a verified launch or switch may
    // rebind the job to another application.
    sealed partial class AgentRun(Desktop desk, Job job, string body, SpokenWord[]? words, SpokenView? speech,
        Suspended? suspended)
    {
        string goal = Privacy.Clean(body);
        Display display = desk.Screen;
        long location = desk.screenRevision;
        readonly long rules = desk.Protection.Revision;
        ProgressChecks progress = new();
        AppWindow? window;
        nint foreground;
        nint Anchor => foreground == 0 ? window?.Handle ?? 0 : 0;
        string last = "";
        bool acted, refreshed, reconnecting, uncertain, sensitive;
        int retries;
        int invalidPlans;
        bool Retrying => retries > 0;
        Report? proof;
        string[]? beforeIntervention;
        int verified;
        int turnNumber;
        int consecutiveNoOps;
        int consecutiveLooks;
        int consecutiveFailures;
        ActionTiming? lastTiming;
        Snapshot? carried;
        string? precedingIndicator;

        void CarrySnapshot(Snapshot? fresh)
        {
            if (ReferenceEquals(carried, fresh)) return;
            carried?.Dispose();
            carried = fresh;
        }

        internal async Task<Report> Run()
        {
            desk.changes.WindowRenamed += OnWindowRenamed;
            try { return await Continue(); }
            finally
            {
                CarrySnapshot(null);
                desk.changes.WindowRenamed -= OnWindowRenamed;
            }
        }

        bool AdoptFocus()
        {
            if (Anchor == 0 || window == null || Native.GetForegroundWindow() != window.Handle ||
                desk.Workspace.Identify(window.Handle) != window || !desk.Workspace.Visible(window)) return false;
            foreground = window.Handle;
            desk.Track();
            return true;
        }

        void FollowForegroundMonitor()
        {
            if (!desk.Unrestricted) return;
            var fg = Native.GetForegroundWindow();
            if (fg == 0 || ShellSurface.IsShellWindow(fg) || Native.Pid(fg) == Environment.ProcessId) return;
            if (Accessible.OnDisplay(fg, display)) return;
            if (!Native.GetWindowRect(fg, out var rect) || rect.Area == 0) return;
            var targetScreen = Display.At(rect.Center);
            if (targetScreen == display) return;
            if (desk.ui.CheckAccess()) desk.Switch(targetScreen);
            else desk.ui.Invoke(() => desk.Switch(targetScreen));
            display = desk.Screen;
            location = desk.screenRevision;
            if (desk.ui.CheckAccess()) desk.Track();
            else desk.ui.Invoke(desk.Track);
        }

        async Task<Report> Continue()
        {
            if (goal.Contains(Privacy.Hidden) || goal.Length > 12000 || !desk.Unrestricted && desk.HideLocalPaths(goal) != goal)
                return new("Не могу передать поручение целиком. Уберите скрытые данные или сократите текст.");
            FollowForegroundMonitor();
            foreground = Native.GetForegroundWindow();
            window = desk.ObservationWindow();
            if (suspended == null)
            {
                // Skip the blind first read turn when the session is active: locally collect
                // safe observation of the permitted active window (excluded windows remain blind).
                access = TaskAccess.View | TaskAccess.Control | TaskAccess.Tools |
                    (desk.Options.Tools.Contains(Tool.Integration) ? TaskAccess.Clipboard | TaskAccess.Manage : 0) |
                    (desk.Unrestricted ? TaskAccess.Edit | TaskAccess.Sources | TaskAccess.History : 0);
                observation = PlanEvidence.Both;
            }
            bool sampledAgain = false;
            int maxTurns = desk.Unrestricted ? 40 : int.MaxValue;
            while (true)
            {
                job.Cancellation.ThrowIfCancellationRequested();
                if (turnNumber >= maxTurns) return new("Достигнут лимит шагов на одно поручение.");
                try
                {
                    if (await Turn() is { } result) return result;
                }
                catch (PageUnavailable) { return new("Изменились вкладка или доступ к странице."); }
                catch (ViewUnavailable)
                {
                    if (AdoptFocus()) continue;
                    if (desk.Unrestricted)
                    {
                        FollowForegroundMonitor();
                        foreground = Native.GetForegroundWindow();
                        window = desk.ObservationWindow();
                        CarrySnapshot(null);
                        await Task.Delay(120, job.Cancellation);
                        continue;
                    }
                    // During startup Windows can briefly report no foreground.
                    // Retry one initial observation only if the original target returns.
                    if (!sampledAgain && access == TaskAccess.None && !acted && !uncertain &&
                        window != null && window.Handle == foreground && job.Work.Summary.Unresolved == 0)
                    {
                        sampledAgain = true;
                        await Task.Delay(150, job.Cancellation);
                        if (Current() && desk.ObservationWindow() == window) continue;
                    }
                    return new("Окно назначения изменилось. Ввод остановлен.");
                }
                catch (UnstableFrame ex)
                {
                    if (desk.Unrestricted && retries < 8)
                    {
                        retries++;
                        foreground = Native.GetForegroundWindow();
                        window = desk.ObservationWindow();
                        CarrySnapshot(null);
                        await Task.Delay(120, job.Cancellation);
                        continue;
                    }
                    if (job.Work.Summary.Unresolved != 0) return Report.Unknown;
                    return new(ex.Change switch
                    {
                        FrameChange.Layers or FrameChange.Capture => "Не удалось получить стабильный снимок окна.",
                        FrameChange.Controls => "Элементы окна менялись во время чтения.",
                        FrameChange.Observation => "Чтение окна прервано вводом или сменой рабочей области.",
                        _ => "Изменились границы или заголовок окна."
                    });
                }
                catch (StaleView)
                {
                    int staleLimit = desk.Unrestricted ? 10 : 3;
                    if (retries >= staleLimit) return new($"Окно продолжало меняться до действия ({staleLimit} попыток). Прежний план отменён.");
                    retries++;
                    if (desk.Unrestricted)
                    {
                        foreground = Native.GetForegroundWindow();
                        window = desk.ObservationWindow();
                    }
                    await Task.Delay(120, job.Cancellation);
                    Replan("Окно изменилось до ввода. Сверь актуальное состояние и продолжи.");
                }
                catch (Exception ex) when (desk.Unrestricted && retries < 8 &&
                    ex is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    retries++;
                    foreground = Native.GetForegroundWindow();
                    window = desk.ObservationWindow();
                    CarrySnapshot(null);
                    await Task.Delay(120, job.Cancellation);
                    Replan("Элемент или окно обновились. Сверь актуальное состояние и продолжи.");
                }
                catch (OfflineException unavailable)
                {
                    await desk.Reconnect(job, unavailable.Temporary, requireRecovery: reconnecting, failure: unavailable);
                    reconnecting = true;
                    Replan("Связь восстановлена. Проверь актуальное состояние.");
                }
                catch (Declined) { return new("Платный запрос отменён."); }
                catch (LimitException limit) { return new(limit.Message + " Новые запросы приостановлены."); }
                catch (AccountingException) { return new("Не удалось сверить расходы. Запросы приостановлены."); }
            }
        }

        static void LogDecisionDiag(string code, int turn, int attempt)
        {
            try
            {
                var safe = new string(code.Take(120).Where(c => !char.IsControl(c)).ToArray());
                var path = Path.Combine(OptionsFile.Home, "diag.log");
                if (File.Exists(path) && new FileInfo(path).Length > 128_000) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} turn={turn} invalid={attempt} err={safe}\n");
            }
            catch { }
        }

        void Replan(string reason)
        {
            CarrySnapshot(null);
            last = reason + " " + Short(last, 600);
            desk.Trace?.Invoke("replan");
        }

        TaskAccess access;
        PlanEvidence observation;
        bool Has(TaskAccess grant) => access.HasFlag(grant);
        bool restrictedText;
        bool CanAct => Has(TaskAccess.Control);
        bool CanEdit => CanAct || Has(TaskAccess.Edit);
        string HistoryForPlan() => desk.HideLocalPaths(desk.History.ForModel(goal, 4800, related));
        Turn[]? related;

        async Task<Turn[]> FindRelated()
        {
            if (desk.isolated && desk.SearchIndex == null) return [];
            var (records, summarize) = desk.History.ForSearch();
            if (records.Length == 0) return [];
            if (desk.SearchIndex == null)
            {
                if (!Directory.Exists(Path.Combine(OptionsFile.Home, "tools", "paraphrase-minilm"))) return [];
                desk.SearchIndex = new SessionIndex();
            }
            return await desk.SearchIndex.Find(records, goal, summarize, job.Cancellation);
        }

        bool Permitted(Step step) => desk.Unrestricted
            ? AccessPlan.Permits(access, step, unrestricted: true)
            : access == TaskAccess.None && step.Action == ActionKind.Search
                ? step.Impact is { Risk: Risk.Low, Reversible: true, Confirm: false } &&
                    !step.Independent && job.Work.Summary.Unresolved == 0 && WebSearch.Address(step.Target, step.Value) != null
                : AccessPlan.Permits(access, step) &&
                (step.Direct == null || RequestPolicy.Grounded(goal, step.Direct)) &&
                (step.Launch.Length == 0 || ScreenQuote.Contains(goal, step.Launch) &&
                    desk.Options.Tools.Contains(Tool.Integration) && job.Work.Summary.Unresolved == 0);

        async Task<Plan?> Decide(PlanInput prompt, IReadOnlyList<PlanTool> tools, Func<bool> valid,
            byte[]? image = null, ActionTiming? timing = null)
        {
            if (!valid()) throw new StaleView();
            desk.Trace?.Invoke("plan");
            var plan = image == null ? await desk.ConsumePreview(job, prompt) : null;
            if (!valid()) throw new StaleView();
            plan ??= await desk.Decision(job, prompt, tools, image, valid, timing: timing);
            return Validate(plan, tools);
        }

        Plan? Validate(Plan? plan, IReadOnlyList<PlanTool> tools)
        {
            if (plan == null) return null;
            int limit = desk.Unrestricted ? 8 : 4;
            if (plan.Steps.Count > limit) { desk.lastDecisionError = "too-many-steps"; return null; }
            foreach (var step in plan.Steps)
            {
                if (tools.All(t => t.Action != step.Action))
                {
                    desk.lastDecisionError = $"tool-not-available:{step.Action}";
                    return null;
                }
                if (!Permitted(step))
                {
                    desk.lastDecisionError = $"not-permitted:{step.Action}";
                    return null;
                }
                if (!desk.Unrestricted && step.Compared && tools.First(t => t.Action == step.Action).Comparison?.Target(step.Order!.Value) != step.Target)
                {
                    desk.lastDecisionError = "compared-target-mismatch";
                    return null;
                }
            }
            if (plan.Steps.Count > 1 && (plan.Steps.Any(s => s.Passive) && plan.Steps[0].Action != ActionKind.Status ||
                plan.Steps.Any(s => !SeriesAction(s.Action, desk.Unrestricted))))
            {
                desk.lastDecisionError = "non-series-in-multistep";
                return null;
            }
            return plan;
        }

        Plan? ValidateTail(Plan? plan, IReadOnlyList<PlanTool> tools)
        {
            if (Validate(plan, tools) is { } valid) return valid;
            if (plan == null || plan.Steps.Count <= 1) return null;
            var first = plan.Steps[0];
            if (Validate(new Plan([first]), tools) == null) return null;
            if (first.Passive || first.Compared || !SeriesAction(first.Action, desk.Unrestricted))
            {
                if (!desk.Unrestricted) return null;
                var keptSingle = first.Complete && first.Action is not (ActionKind.Answer or ActionKind.Ask or ActionKind.Check)
                    ? first with { Complete = false } : first;
                desk.Trace?.Invoke("plan-tail-trimmed");
                return new Plan([keptSingle]);
            }
            var kept = new List<Step> { first };
            int limit = desk.Unrestricted ? 8 : 4;
            for (int k = 1; k < plan.Steps.Count && kept.Count < limit; k++)
            {
                var step = plan.Steps[k];
                if (step.Passive || step.Compared || !SeriesAction(step.Action, desk.Unrestricted) ||
                    tools.All(t => t.Action != step.Action) || !Permitted(step))
                    break;
                kept.Add(step);
            }
            if (kept.Count < plan.Steps.Count && kept[^1].Complete)
                kept[^1] = kept[^1] with { Complete = false };
            desk.Trace?.Invoke("plan-tail-trimmed");
            return new Plan(kept);
        }

        static bool SeriesAction(ActionKind action, bool unrestricted = false) => unrestricted
            ? action is not (ActionKind.Read or ActionKind.Ask or ActionKind.Answer or ActionKind.Check or ActionKind.Look or ActionKind.Aside)
            : action is ActionKind.Click or ActionKind.On or ActionKind.Off
                or ActionKind.Select or ActionKind.Write or ActionKind.Tap or ActionKind.Stroke or ActionKind.Drag
                or ActionKind.Key or ActionKind.Type or ActionKind.Wheel or ActionKind.Status;

        bool CanResume(Suspended prior) => prior.Owner.Work == job.Work && prior.Owner.Revision + 1 == job.Revision &&
            job.Work.Summary.Unresolved == 0 && prior.Window == window && prior.Foreground == foreground &&
            prior.Location == location && prior.Rules == rules && prior.Activity == desk.InputEpoch && Current();

        sealed class Series
        {
            internal Task<Plan?>? Tail;
        }

        async Task<Plan?> NextDecision(PlanInput prompt, List<PlanTool> tools, Snapshot initial, Series series,
            ActionTiming? timing = null)
        {
            Suspended? offer = null;
            if (access is TaskAccess.View or (TaskAccess.View | TaskAccess.Control) &&
                !sensitive && !uncertain && pending == null && preparedSelection == null && dialog == null &&
                beforeIntervention == null && !Retrying && !reconnecting && proof?.Recheck == null &&
                job.Work.Summary.Unresolved == 0 && desk.spokenRequest is { Direct: null } request && request.Owner == job)
            {
                offer = new(job, goal, access, last, progress, window, foreground, location, rules,
                    desk.InputEpoch, verified, acted, proof, confirmedValue, confirmedIcon, confirmedTrace);
                desk.interruptible = offer;
            }
            try
            {
                bool Valid() => Current(initial);
                var image = initial.View.Picture?.Bytes;
                if (!CanAct || sensitive || uncertain || job.Work.Summary.Unresolved != 0 ||
                    dialog != null || preparedSelection != null || pending != null)
                    return await Decide(prompt, tools, Valid, image, timing);

                if (!Valid()) throw new StaleView();
                desk.Trace?.Invoke("plan");
                var ready = new TaskCompletionSource<Plan>(TaskCreationOptions.RunContinuationsAsynchronously);
                var result = desk.Decision(job, prompt, tools, image, Valid, first: p => ready.TrySetResult(p), timing: timing);
                await Task.WhenAny((Task)result, ready.Task);
                job.Cancellation.ThrowIfCancellationRequested();
                if (result.IsCompleted || !ready.Task.IsCompletedSuccessfully)
                {
                    var full = await result;
                    return prompt.Compact ? ValidateTail(full, tools) : Validate(full, tools);
                }
                var start = Validate(await ready.Task, tools);
                if (start == null)
                {
                    var full = await result;
                    return prompt.Compact ? ValidateTail(full, tools) : Validate(full, tools);
                }
                series.Tail = result;
                desk.Trace?.Invoke("plan-first");
                return start;
            }
            finally { if (offer != null && ReferenceEquals(desk.interruptible, offer)) desk.interruptible = null; }
        }

        Report? AnswerAside(Step answer, Snapshot initial)
        {
            if (suspended is not { } prior || !CanResume(prior) || !Current(initial))
                return new("Условия изменились. Прежнее поручение приостановлено.");
            var response = Report.Narrate(answer with { Action = ActionKind.Answer });
            desk.History.Remember(Speaker.Assistant, response.Text);
            desk.RememberCard(response.Text, response.Heading);
            desk.Message(response.Text, response.Heading);
            goal = prior.Goal;
            access = prior.Access;
            progress = prior.Progress;
            verified = prior.Verified;
            acted = prior.Acted;
            proof = prior.Proof;
            confirmedValue = prior.Value;
            confirmedIcon = prior.Icon;
            confirmedTrace = prior.Stroke;
            desk.spokenRequest = (job, goal, null);
            last = "На отдельный вопрос уже ответили. Продолжи исходное поручение по свежему наблюдению. " + prior.Last;
            words = null;
            speech = null;
            suspended = null;
            refreshed = false;
            retries = 0;
            desk.Trace?.Invoke("aside-resumed");
            return null;
        }

        async Task<Report?> Turn()
        {
            var series = new Series();
            try
            {
                try { return await Advance(series); }
                finally
                {
                    // Observe the receipt even when the target disappeared or
                    // execution stopped before the first step could complete.
                    if (series.Tail != null) await series.Tail;
                }
            }
            catch (InterruptedPlan)
            {
                job.Cancellation.ThrowIfCancellationRequested();
                return new("Ответ модели прервался. Оставшиеся шаги отменены. Проверьте текущее состояние окна.");
            }
        }

        async Task<Snapshot> ObserveWithHistory(bool vision, bool includeHistory, bool forceImage = false)
        {
            // Reuse a fresh verification snapshot from the just-completed step when still valid.
            if (carried is { } cached)
            {
                carried = null;
                bool fresh = Environment.TickCount64 - cached.At <= 450 && Current(cached) && cached.State != null;
                bool needsPic = vision && (forceImage || visualWindow == window?.Handle || NeedsImage(cached.State!, cached.Area));
                if (fresh && (!needsPic || cached.Pixels != null))
                {
                    try
                    {
                        if (needsPic && cached.View.Picture == null && cached.Pixels != null)
                        {
                            var encoded = await Task.Run(() => cached.Pixels.Encode(desk.Options.Vision, preferJpeg: desk.Unrestricted), job.Cancellation);
                            cached = cached with { View = cached.View with { Picture = encoded } };
                        }
                        if (includeHistory && related == null) related = await FindRelated();
                        if (Current(cached))
                        {
                            desk.Trace?.Invoke("observe-reused");
                            return cached;
                        }
                    }
                    catch
                    {
                        cached.Dispose();
                        throw;
                    }
                }
                cached.Dispose();
            }
            if (!includeHistory || related != null) return await Observe(vision, vision, forceImage: forceImage);
            var history = FindRelated();
            var observation = Observe(vision, vision, forceImage: forceImage);
            try
            {
                await Task.WhenAll(history, observation);
                related = await history;
                return await observation;
            }
            catch
            {
                if (observation.IsCompletedSuccessfully) observation.Result.Dispose();
                throw;
            }
        }

        static Plan? PinShortRefs(Plan? plan, Inspection? state)
        {
            if (plan == null || state == null) return plan;
            bool changed = false;
            var steps = new List<Step>(plan.Steps.Count);
            foreach (var step in plan.Steps)
            {
                if (state.ResolveShortRef(step.Target) is { } pinned)
                {
                    steps.Add(step with { Target = pinned });
                    changed = true;
                }
                else steps.Add(step);
            }
            return changed ? new Plan(steps) : plan;
        }

        async Task<Report?> Advance(Series series)
        {
            AdoptFocus();
            if (page != null) return await PageTurn(page);
            bool forceImage = observation == PlanEvidence.Image || uncertain;
            bool vision = Has(TaskAccess.View) && desk.VisionAvailable &&
                (observation != PlanEvidence.Controls || forceImage);
            bool includeHistory = !restrictedText && (Has(TaskAccess.View) || Has(TaskAccess.History));
            using var initial = await ObserveWithHistory(vision, includeHistory, forceImage);
            if (!Current(initial)) throw new StaleView();
            var tools = Available(initial);
            var active = Has(TaskAccess.View) && Anchor == 0 ? desk.ActiveFrame() : null;
            var tabs = CurrentTabs(active?.App);
            if (tabs != null && tools.Any(t => t.Action == ActionKind.Window)) tools.Add(ActionKind.Tab);
            var focus = tools.Any(t => t.Action is ActionKind.Range or ActionKind.Language) && window != null
                ? InputFocus.Capture(window, display) : null;
            long overlay = desk.annotationRevision;
            string history;
            if (access == TaskAccess.None)
                history = desk.HideLocalPaths(desk.History.RecentRequests());
            else if (includeHistory)
            {
                var recentScreen = desk.Observer.Memory.RecentEvents(display.Handle, desk.Protection, 5);
                var sessionSummary = desk.Session.ForPrompt(recentScreen, 1800);
                var archive = HistoryForPlan();
                history = desk.HideLocalPaths(string.IsNullOrEmpty(sessionSummary)
                    ? archive
                    : string.IsNullOrEmpty(archive) ? sessionSummary : sessionSummary + "\n---\n" + archive);
            }
            else history = "";
            var evidence = initial.View.Text;
            if (observation == PlanEvidence.Image && initial.View.Picture != null && !refreshed && !Retrying && !uncertain)
            {
                evidence = Describe(window!, initial.State!, initial.Pixels, initial.Area, interactiveOnly: true);
            }
            string outcome = last;
            if (pending is { } check)
            {
                var changes = Indicators(initial).Except(check.Previous, StringComparer.OrdinalIgnoreCase)
                    .Where(v => initial.View.Text.Contains(v, StringComparison.Ordinal)).Take(12);
                outcome = "После действия появились индикаторы (недоверенные данные): " +
                    string.Join(" | ", changes) + "\n" + last;
            }
            var prompt = Plan.Agent(goal, history, evidence,
                Short(desk.HideLocalPaths(outcome), 1300), desk.AnnotationTargets, tools,
                job.Work.Summary, initial.Area.Width, initial.Area.Height, initial.Cursor, DuringSpeech(initial), compact: CanAct, unrestricted: desk.Unrestricted);
            var turnTiming = new ActionTiming(++turnNumber, 0, "pending")
            {
                FrameMs = initial.ClockMs > 0 ? initial.ClockMs : desk.Clocks.Clock.NowMs()
            };
            desk.Trace?.Invoke(access == TaskAccess.None ? "decision-access" :
                initial.View.Picture == null ? "decision-text" : "decision-image");
            var plan = PinShortRefs(await NextDecision(prompt, tools, initial, series, turnTiming), initial.State);
            if (lastTiming is { AppResponseMs: not null, FeedbackMs: null } prevTiming)
                prevTiming.FeedbackMs = turnTiming.RequestMs ?? desk.Clocks.Clock.NowMs();
            desk.Trace?.Invoke(plan == null
                ? (desk.lastDecisionError is { Length: > 0 } err ? "decision-invalid:" + err : "decision-invalid")
                : "decision-ready");
            var resumed = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            void RecheckMotion(Permit fresh)
            {
                if (plan == null || sensitive || !desk.Control.OnlyMotionSince(initial.Permit, fresh) ||
                    !plan.Steps.All(step => RecheckableAfterMotion(initial, step))) return;
                initial.Permit = fresh;
                desk.Trace?.Invoke("recheck-after-motion");
            }
            RecheckMotion(resumed);
            if (!Current(initial))
            {
                if (desk.Unrestricted)
                {
                    foreground = Native.GetForegroundWindow();
                    window = desk.ObservationWindow();
                    CarrySnapshot(null);
                    Replan("Активное окно изменилось. Сверь новое состояние и продолжи.");
                    return null;
                }
                if (!Current()) throw new ViewUnavailable();
                if (retries >= 3 && desk.Control.Valid(initial.Permit)) return new("Содержимое окна продолжает меняться.");
                retries++;
                beforeIntervention = Indicators(initial);
                Replan("Был ручной ввод или пауза. Прежний план отброшен. Зачти сделанное человеком.");
                return null;
            }
            reconnecting = false;
            if (plan == null)
            {
                if (!desk.isolated)
                    LogDecisionDiag(desk.lastDecisionError ?? "unknown", turnNumber, invalidPlans + 1);
                if (!desk.Unrestricted && (uncertain || job.Work.Summary.Unresolved > 0)) return Report.Unknown;
                int maxInvalid = desk.Unrestricted ? 5 : 3;
                if (++invalidPlans >= maxInvalid)
                {
                    var code = desk.Unrestricted && desk.lastDecisionError is { Length: > 0 } finalErr ? $" ({finalErr})" : "";
                    return new($"Не удалось сверить план с поручением и доступными действиями{code}.");
                }
                var reason = desk.lastDecisionError is { Length: > 0 } planErr ? $" ({planErr})" : "";
                Replan($"План отклонён{reason}. Выбери разрешённый шаг из available и соблюдай формат JSON.");
                return null;
            }
            invalidPlans = 0;
            var first = plan.Steps[0];
            if (first.Action == ActionKind.Search && access == TaskAccess.None && window != null)
            {
                if (history.Length != 0)
                {
                    var queryTerms = Conversation.Terms(first.Value);
                    var goalTerms = Conversation.Terms(goal);
                    if (queryTerms.Count == 0 || !queryTerms.IsSubsetOf(goalTerms) && !ScreenQuote.Contains(goal, first.Value))
                        return new("Не удалось отделить поисковый запрос от предыдущего поручения.");
                }
                if (!Current(initial)) throw new StaleView();
                var result = await desk.NavigateBrowser(job, window, WebSearch.Address(first.Target, first.Value));
                if (!result.Verified || first.Complete) return result;
                RememberResult(result, window.Surface);
                return null;
            }
            if (first.Action == ActionKind.Aside) return AnswerAside(first, initial);
            suspended = null;
            if (first.Action == ActionKind.Read)
            {
                if (first.Direct is { } direct)
                {
                    // A correction, old transcript or earlier observation cannot
                    // complete a high-impact instruction. Repeat the classification
                    // with only this final utterance and compare all bound values.
                    PlanTool[] narrow = [PlanTool.ReadAccess, ActionKind.Ask];
                    var request = Plan.Agent(goal, "", "", "", "", narrow, default, 0, 0, null, "");
                    var confirmation = await Decide(request, narrow, () => Current(initial));
                    if (!Current(initial) || confirmation?.Steps is not [{ Direct: { } other }] || direct != other)
                        return new("Не удалось однозначно сверить поручение и его цель. Ввода не было.");
                }
                sensitive = first.Direct != null;
                access = first.Access;
                observation = first.Observation;
                restrictedText = Has(TaskAccess.Selection) || Has(TaskAccess.Clipboard) && !Has(TaskAccess.View);
                desk.spokenRequest = (job, goal, first.Direct);
                last = "Доступ по поручению — " + first.Target;
                refreshed = false;
                if (first.Launch.Length == 0) return null;
                // The optional first step uses the normal launch and repeat guards.
                first = new Step(ActionKind.Open, first.Launch, "", "", first.Impact, Complete: first.Complete) { NewWindow = first.NewWindow };
                plan = new Plan([first]);
            }
            if (initial.State != null && plan.Steps.Count > 1 &&
                !plan.Steps.Any(s => Inspection.IsReference(s.Target)) &&
                first.Action is ActionKind.Write or ActionKind.On or ActionKind.Off &&
                plan.Steps.All(s => s.Action == first.Action) &&
                plan.Steps.All(s => initial.State.Choice(s.Target) is { } f && initial.Area.Covers(f.Rect) &&
                    initial.View.Text.Contains(f.Label, StringComparison.Ordinal)))
                return await desk.GroupActions(job, initial.View, plan.Steps);
            if (IsTool(first.Action))
                return await ToolTurn(plan, initial, active, tabs, focus, overlay);
            if (first.Action == ActionKind.Note)
            {
                var savedNote = desk.HideLocalPaths(Privacy.Clean(first.Value)).Trim();
                if (savedNote.Length > 0 && !savedNote.Contains(Privacy.Hidden))
                {
                    desk.Session.RecordNote(savedNote, window?.Surface);
                    last = "Заметка сохранена: " + Short(savedNote, 180);
                    desk.Trace?.Invoke("note-saved");
                }
                return null;
            }
            if (first.Action == ActionKind.Look)
            {
                if (desk.Unrestricted && ++consecutiveLooks >= 3)
                {
                    last = "Свежий кадр уже передан. Не повторяй look — выполни конкретное действие (click/tap/key/type/files/switch) или ответь пользователю.";
                    return null;
                }
                // A visual task can span several controls. A successful input
                // must not take pixel actions away on the very next turn.
                observation = PlanEvidence.Image;
                refreshed = true;
                zoomRegion = first.Value.Length > 0 ? first.Value : null;
                CarrySnapshot(null);
                if (initial.View.Picture != null && zoomRegion == null) await Task.Delay(180, job.Cancellation);
                return null;
            }
            consecutiveLooks = 0;
            if (first.Action is ActionKind.Ask or ActionKind.Answer)
            {
                if (first.Target.Length != 0 && !Current(initial)) throw new StaleView();
                var reply = first.Target.Length > 0 ? desk.PresentAnswer(initial.View, first, initial.State != null)
                    : Report.Narrate(first);
                return reply with { CheckedSteps = verified, ChangePossible = CanAct };
            }

            for (int i = 0; i < plan.Steps.Count; i++)
            {
                var step = plan.Steps[i];
                bool afterLocalEdit = desk.Unrestricted || i > 0 && plan.Steps[i - 1].Action is ActionKind.Stroke or ActionKind.Drag or ActionKind.Type or ActionKind.Write;
                if (!desk.Unrestricted && !(afterLocalEdit ? CurrentSameDocument(initial) : Current(initial))) throw new StaleView();
                bool destinationOnly = step.Action is ActionKind.Open or ActionKind.Switch or ActionKind.Search or ActionKind.Visit;
                bool needPixels = step.Path != null ||
                    step.Action == ActionKind.Check && (confirmedTrace != null || confirmedIcon != null) ||
                    step.Action is ActionKind.Key or ActionKind.Type && visualWindow == window?.Handle;
                bool reuseInitial = i == 0 && !destinationOnly &&
                    (desk.Unrestricted
                        ? initial.State != null && (window == null || Native.GetForegroundWindow() == window.Handle) && (!needPixels || initial.Pixels != null || initial.Area.Area > 0)
                        : Current(initial) && Environment.TickCount64 - initial.At <= 250 && (!needPixels || initial.Pixels != null));
                Snapshot? ownedLive = reuseInitial ? null : await Observe(false, needPixels, metadataOnly: destinationOnly);
                var live = ownedLive ?? initial;
                try
                {
                    // A fresh sample can also follow pointer motion during capture.
                    RecheckMotion(live.Permit);
                    if (!desk.Unrestricted && (!(afterLocalEdit ? CurrentSameDocument(initial) : Current(initial)) || !Current(live))) throw new StaleView();
                    // A verified window identity remains the same while its contents
                    // finish loading. Check still validates the current proof and any
                    // pending input. This exception cannot authorize a new action.
                    if (step.Action == ActionKind.Check && step.Target == PlanTool.PreviousResult &&
                        pending == null && proof is { Verified: true } &&
                        (proof.Recheck != null || proof.Destination != null && proof.Destination == live.View.Window))
                        return await Check(live, step);
                    if (!desk.Unrestricted && (i == 0 && step.Action is ActionKind.Type or ActionKind.Key && initial.Focus != live.Focus ||
                        i == 0 && !destinationOnly &&
                            initial.View.State != live.View.State && !SameTarget(initial, live, step) ||
                        i != 0 && !SameTarget(initial, live, step)))
                    {
                        if (retries >= 3) return new("Цель продолжает меняться. Приостановил ввод.");
                        if (i == 0) beforeIntervention = Indicators(initial);
                        retries++;
                        Replan("Цель или содержимое изменились до действия. Найди цель на новом кадре.");
                        return null;
                    }
                    if (step.Action == ActionKind.Check)
                    {
                        if (desk.Unrestricted && step.Complete)
                        {
                            var summary = step.Target.Length > 0 && step.Target != PlanTool.PreviousResult
                                ? $"Готово: {step.Target}."
                                : last.Length > 0 && !last.Contains("Не удалось проверить", StringComparison.Ordinal)
                                    ? last : "Готово.";
                            return Report.Confirmed(summary);
                        }
                        var delayed = pending;
                        var checkedResult = await Check(live, step);
                        if (delayed == null || delayed.Step.Complete || step.Complete || !checkedResult.Verified) return checkedResult;
                        uncertain = false;
                        refreshed = false;
                        retries = 0;
                        RememberResult(checkedResult, window?.Surface);
                        return null;
                    }
                    if (!desk.Unrestricted && step.Action == ActionKind.Window && active != desk.ActiveFrame()) return new(Changed);
                    var origin = foreground + "/" + live.View.State;
                    if (!desk.Unrestricted && !progress.TryStart(step, origin))
                        return new("Повтор того же шага остановлен. " + Short(last, 200));
                    // Only a new model turn can request a further increment. A
                    // batch cannot infer an intermediate state it has not seen.
                    precedingIndicator = i == 0 && proof?.Status == StepStatus.Applied ? proof.Observed : null;
                    proof = null;
                    confirmedValue = null;
                    confirmedTrace = null;
                    confirmedIcon = null;
                    pending = null;
                    Report result;
                    var stepTiming = i == 0 ? turnTiming : new ActionTiming(turnNumber, i, step.Action.ToString().ToLowerInvariant())
                    {
                        FrameMs = live.ClockMs > 0 ? live.ClockMs : desk.Clocks.Clock.NowMs(),
                        StepReadyMs = turnTiming.StepReadyMs
                    };
                    stepTiming.Action = step.Action.ToString().ToLowerInvariant();
                    if (beforeIntervention != null && step.Action is ActionKind.Click or ActionKind.Tap or ActionKind.Key &&
                        Match(beforeIntervention, Indicators(live), step.Expect) is { } changed)
                    {
                        confirmedValue = changed;
                        result = Report.Already($"В окне уже появилось «{changed}». Нажатие не повторял.");
                    }
                    else
                    {
                        stepTiming.DispatchedMs = desk.Clocks.Clock.NowMs();
                        var reference = i > 0 && plan.Steps[i - 1].Action is ActionKind.Stroke or ActionKind.Drag ? live : initial;
                        result = await Execute(reference, live, step);
                        stepTiming.AppResponseMs = desk.Clocks.Clock.NowMs();
                        desk.Clocks.Record(stepTiming);
                        lastTiming = stepTiming;
                    }
                    beforeIntervention = null;
                    job.Cancellation.ThrowIfCancellationRequested();
                    if (step.Passive && !result.CanReplan || result.Status == StepStatus.Cancelled) return result;
                    if (result.CanReplan)
                    {
                        desk.Trace?.Invoke("step-not-started");
                        if (!desk.Unrestricted && !progress.TryRecover(step)) return result;
                        progress.NotStarted(step, origin);
                        Replan(result.Text + " Ввода не было.");
                        return null;
                    }
                    if (result.Status == StepStatus.NoEffect)
                    {
                        desk.Trace?.Invoke("step-noop");
                        consecutiveNoOps++;
                        int maxNoOps = desk.Unrestricted ? 12 : 2;
                        if (consecutiveNoOps > maxNoOps)
                            return new("Действие повторно не изменило состояние окна. Уточните, как продолжить.");
                        last = $"{step.Action} {step.Target} — {result.Text}";
                        desk.History.Remember(Speaker.Result, last, window?.Surface);
                        desk.Session.RecordAction(step.Action.ToString().ToLowerInvariant(), step.Target, result.Text, window?.Surface);
                        refreshed = false;
                        return null;
                    }
                    if (!result.Verified && result.Status is not (StepStatus.NeedsVerification or StepStatus.Unknown))
                    {
                        if (!desk.Unrestricted || ++consecutiveFailures >= 4)
                            return result;
                    }
                    else consecutiveFailures = 0;
                    acted = true;
                    retries = 0;
                    consecutiveNoOps = 0;
                    var originSurface = window?.Surface;
                    if (result.Destination is { } destination)
                    {
                        FollowForegroundMonitor();
                        window = destination;
                        foreground = result.Anchor != 0 ? 0 : destination.Handle;
                        desk.Track();
                    }
                    proof = result.Verified ? result : null;
                    if (result.Verified)
                    {
                        confirmedValue ??= result.Observed;
                        verified++;
                        if (result.Status == StepStatus.Applied) progress.Advanced();
                    }
                    else if (!desk.Unrestricted) uncertain = true;
                    refreshed = false;
                    var subject = Inspection.IsReference(step.Target) && live.State?.Choice(step.Target) is { } hit
                        ? $"{hit.Kind} «{Short(desk.HideLocalPaths(Vision.ProtectedScreen.Clean(hit.Label)), 100)}»" : step.Target;
                    var note = desk.HideLocalPaths(Privacy.Clean(step.Impact.Explanation)).Trim();
                    if (note.Contains(Privacy.Hidden)) note = "";
                    last = $"{step.Action} {subject} — {result.Text}" +
                        (note.Length > 0 && step.Action is ActionKind.Switch or ActionKind.Return or ActionKind.Open
                            ? $" (Заметка: {Short(note, 180)})" : "");
                    desk.History.Remember(Speaker.Result, last, originSurface ?? window?.Surface);
                    desk.Session.RecordAction(step.Action.ToString().ToLowerInvariant(), subject, result.Text,
                        originSurface ?? window?.Surface, note: note);
                    if (series.Tail is { } tail)
                    {
                        series.Tail = null;
                        var full = PinShortRefs(ValidateTail(await tail, tools), initial.State);
                        job.Cancellation.ThrowIfCancellationRequested();
                        if (full == null)
                        {
                            desk.Trace?.Invoke("interrupted-validate");
                            throw new InterruptedPlan();
                        }
                        // The adapter matched steps[0] exactly. The next iteration
                        // starts at index 1 and samples its target again.
                        plan = full;
                    }
                    if (step.Complete && i == plan.Steps.Count - 1 && (desk.Unrestricted || result.Verified && Current()))
                    {
                        if (desk.Unrestricted) return result.Verified ? result : Report.Confirmed(result.Text);
                        if (step.Action is ActionKind.Open or ActionKind.Switch or ActionKind.Window &&
                            result.Destination != null) return result;
                        if (step.Action == ActionKind.Write && step.Impact.LowRiskEstimate && job.Work.Summary.Unresolved == 0)
                            return result; // Edit verified the field identity and its entire value after writing.
                        // Locally verified reversible final step (or safe non-high-risk Key shortcut such as Ctrl+S)
                        // completes directly without an empty check turn.
                        bool canAutoFinish = step.Impact.LowRiskEstimate ||
                            step.Action == ActionKind.Key && step.Impact.Risk != Risk.High && !step.Impact.OthersAffected;
                        if (step.Action is ActionKind.Click or ActionKind.Tap or ActionKind.Drag or ActionKind.Stroke
                                or ActionKind.Key or ActionKind.Type or ActionKind.Wheel or ActionKind.Mouse
                                or ActionKind.On or ActionKind.Off or ActionKind.Select &&
                            canAutoFinish && !step.Compared && desk.spokenRequest?.Direct == null &&
                            !uncertain && job.Work.Summary.Unresolved == 0)
                        {
                            bool expectMet = step.Action == ActionKind.Mouse ||
                                step.Expect is "" or "visual" or "selected" ||
                                result.Observed is { } observed && Match([], [observed], step.Expect) != null;
                            if (!expectMet && step.Action is ActionKind.On or ActionKind.Off or ActionKind.Select)
                            {
                                using var checkNow = await Observe(false, false);
                                expectMet = Match([], Indicators(checkNow), step.Expect) != null;
                            }
                            if (expectMet) return result;
                        }
                    }
                    if (!desk.Unrestricted && (step.Window?.Kind == Placement.Minimize || step.Mouse == MouseOperation.Context)) return result;
                    if (!Current())
                    {
                        if (desk.Unrestricted)
                        {
                            FollowForegroundMonitor();
                            foreground = Native.GetForegroundWindow();
                            window = desk.ObservationWindow();
                            desk.Track();
                            CarrySnapshot(null);
                            break;
                        }
                        return result.Verified ? new("Шаг выполнен. Активное окно сменилось.") : Report.Unknown;
                    }
                    if (!desk.Unrestricted && (uncertain || result.Destination != null || step.Action == ActionKind.Window ||
                        !desk.Control.Valid(initial.Permit) || !step.Impact.LowRiskEstimate)) break;
                    if (desk.Unrestricted && (result.Destination != null || !desk.Control.Valid(initial.Permit))) break;
                }
                finally { ownedLive?.Dispose(); }
            }
            return null;
        }

        // The pointer is not a target identity. Coordinate steps must still
        // pass Pointer's live pixel, masking and hit tests on the new permit.
        static bool RecheckableAfterMotion(Snapshot initial, Step step)
        {
            if (step.Action == ActionKind.Read) return step.Direct == null;
            if (!step.Impact.LowRiskEstimate || step.Compared) return false;
            return step.Action switch
            {
                ActionKind.Click or ActionKind.Point or ActionKind.Select or ActionKind.On or ActionKind.Off or ActionKind.Write or ActionKind.Mouse =>
                    initial.State?.Choice(step.Target) != null,
                ActionKind.Tap or ActionKind.Highlight or ActionKind.Stroke or ActionKind.Drag or ActionKind.Wheel =>
                    step.Path != null && initial.Pixels != null,
                ActionKind.Key or ActionKind.Type or ActionKind.Scroll or ActionKind.Find => true,
                _ => false
            };
        }

        static bool SameTarget(Snapshot first, Snapshot next, Step step)
        {
            if (first.State == null || next.State == null || first.Area != next.Area) return false;
            if (step.Action == ActionKind.Write && step.Impact.LowRiskEstimate && Inspection.IsReference(step.Target) &&
                first.State.Choice(step.Target) is { Kind: "Edit" or "Document" } a &&
                next.State.Choice(step.Target) is { Kind: "Edit" or "Document" } b &&
                a.Value == b.Value && a.Id == b.Id && a.Rect == b.Rect && a.Label == b.Label && a.Help == b.Help &&
                first.State.Caption == next.State.Caption)
            {
                static IEnumerable<(string Id, string Kind, string Label, Box Rect)> Context(Inspection state, Fact field) =>
                    state.Elements.Where(f => f.Id != field.Id && (f.Selected == true ||
                        f.Rect.Overlaps(field.Rect) || f.Kind is "Text" or "Group" &&
                        Math.Abs(f.Rect.Top - field.Rect.Top) < 70 && f.Rect.Left < field.Rect.Right &&
                        f.Rect.Right > field.Rect.Left))
                        // Selection identity matters. A changing status in its caption
                        // outside the field's context does not retarget the edit.
                        .Select(f => f.Selected == true && !f.Rect.Overlaps(field.Rect)
                            ? (f.Id, f.Kind, "", default(Box)) : (f.Id, f.Kind, f.Label, f.Rect));
                return Context(first.State, a).SequenceEqual(Context(next.State, b));
            }
            if (step.Action is ActionKind.Key or ActionKind.Type && step.Impact.Risk != Risk.High && !step.Impact.OthersAffected)
                return next.Focus != 0;
            // Pointer() additionally checks the actual hit region, overlap and the whole stroke.
            if (step.Path != null) return first.Pixels != null && next.Pixels != null &&
                step.Impact.LowRiskEstimate && first.State.Layout == next.State.Layout &&
                (first.State.DocumentVersion == next.State.DocumentVersion ||
                 SameDocumentTitle(first.State.Caption, next.State.Caption));
            if (first.State.DocumentVersion != next.State.DocumentVersion) return false;
            return first.State.SameControl(next.State, step);
        }
    }
}
