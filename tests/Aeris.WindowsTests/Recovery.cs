using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Recovery()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0), Exclusions = [] });
        await ResultRechecks();
        await RepeatSatisfied(scale: false);
        await RepeatSatisfied(scale: true);
        await CompareChoices();
        foreach (string test in new[] { "normal", "replacement", "pause", "takeover", "delayed", "stop", "excluded" })
            await ReadAfterClick(test);
        foreach (string mode in new[] { "loop", "batch", "return", "changed", "human", "changed-by-hand" }) await ReversibleCycle(mode);
        foreach (string mode in new[] { "absolute", "relative", "spaced", "role", "reverse", "other", "manual" }) await RepeatedControl(mode);
        foreach (var fault in new[] { "invalid", "selected", "unapplied", "remainder", "wrong", "role", "role-mismatch", "role-suffix", "write", "old", "second-error", "stop", "changed", "repeat" })
            await FinalInspection(fault);
        foreach (var timing in new[] { "response", "offline", "excluded" }) await ViewChangedWindow(timing);
        await ViewChangedContents();
        await VisibleOperations();
        await VisibleWidgetOperations();
        foreach (bool changed in new[] { false, true }) await CheckWidgetProof(changed);
        foreach (var decision in new[] { "refuse-view", "refuse-action", "approve" }) await MissingInLimitedView(decision);
        foreach (var proof in new[] { "current", "prior", "button", "unnamed", "rendered", "old-line", "control-line",
            "different", "hidden-input", "without-complete" })
            await CheckEffect(proof);
        foreach (bool fresh in new[] { true, false }) await UnchangedAfterInput(fresh);
        foreach (var fault in new[] { "missing", "method", "unsupported", "cycle", "uncertain", "batch", "denied", "sequence" })
            await RetryControl(fault);
        foreach (bool initiallyVisible in new[] { false, true }) await ChangedIndependentTarget(initiallyVisible);
    }

    // Only the last decision is broken. All variants must keep the original
    // action count and recheck the same window before accepting any proof.
    static async Task FinalInspection(string fault)
    {
        bool partial = fault is "selected" or "unapplied" or "remainder";
        bool status = fault is "invalid" or "second-error" or "write" or "old" or "stop" or "changed";
        using var release = new ManualResetEventSlim();
        await Scene(0x8069, 0, "laboratory 0");
        var code = JournalLines()[^2].Split(' ')[1];
        string button = "Preview " + code, message = "Preview ready · " + code;
        string? selected = null;
        int offset = JournalLines().Length, trace = events.Count;
        Reply Choose(PromptSnapshot q)
        {
            if (status) return SingleControl("click", button, "");
            selected = q.Choices.First(c => c.Action == "select").Target;
            return PlanReply(ActionRow("select", selected));
        }
        Reply Error(PromptSnapshot q)
        {
            if (status) return SingleControl("check", message, "неверный параметр проверки");
            Assert(q.Verified.Any(v => v.Target == selected), "missing verified selection");
            if (fault is "repeat" or "wrong" or "role" or "role-mismatch" or "role-suffix") return PlanReply(ActionRow("select", selected!));
            if (fault == "remainder") return PlanReply(ActionRow("select", selected!), ActionRow("click", button));
            if (fault == "unapplied") return PlanReply(new
            {
                action = "click", target = button, independent = true, risk = "low", confirm = false,
                reversible = true, others = false, reason = "Просмотр"
            });
            return new("{}", null);
        }
        Reply LastCheck(PromptSnapshot q)
        {
            Assert(q.Available == "check ask" && !q.HasMedia && q.History.Length == 0 &&
                q.Choices.All(c => c.Action == "check"), "wider access on verification retry");
            if (!status) Assert(q.Choices.Any(c => c.Target == selected), "no current selection");
            if (fault == "changed") Assert(release.Wait(5000), "model delay");
            return fault switch
            {
                "second-error" => new("{}", null),
                "write" => SingleControl("click", "View " + code, ""),
                "old" or "wrong" => SingleControl("check", "Session " + code, ""),
                "role" => PlanReply(ActionRow("check", "ListItem " + selected)),
                "role-mismatch" => SingleControl("check", "Button " + selected, ""),
                "role-suffix" => SingleControl("check", "ListItem " + selected + "0", ""),
                _ => SingleControl("check", status ? message : selected!, "")
            };
        }
        using var provider = fault switch
        {
            "stop" or "selected" or "unapplied" or "remainder" => new ScriptedPlanner(Choose, Error),
            _ => new ScriptedPlanner(Choose, Error, LastCheck)
        };
        void Stop(string key)
        {
            if (fault == "stop" && key == "final-inspection") host.Command(LocalCommand.Stop);
        }
        host.Trace += Stop;
        try
        {
            host.Submit(fault is "unapplied" or "remainder" ? "В этом окне выбери диапазон, затем открой просмотр." :
                status ? "В этом окне открой предварительный просмотр." :
                "В этом окне выбери любой доступный диапазон.");
            await Until(() => !host.Control.Running || host.Pending != null, "selection before final proof");
            var initial = host.Pending;
            if (initial != null) host.Respond(initial.Id, true);
            if (fault == "changed")
            {
                await Until(() => provider.Requests.Count == 3, "pending final inspection");
                PostMessageW(handle, 0x806a, 0, 0);
                await Until(() => Last == "new caption", "document changed during final check");
                release.Set();
            }
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending != initial, "terminal read only");
            Assert(host.Pending == null, "second actionable request");
        }
        finally { release.Set(); host.Trace -= Stop; }
        var eventsSince = events.Skip(trace).ToArray();
        Assert(eventsSince.Count(e => e.Event == "final-inspection") == (partial ? 0 : 1), "wrong final inspection count");
        if (partial) Assert(host.LastMessage?.Contains("Итог не подтверждён") == true, "missing partial report");
        provider.Verify(partial || fault == "stop" ? 2 : 3);
        var expected = new List<string> { status ? $"preview {code}" : "band " + selected };
        if (fault == "changed") expected.Add("new caption");
        Assert(JournalLines().Skip(offset).SequenceEqual(expected), "input during final inspection");
        if (fault == "changed") Assert(host.LastMessage?.Contains("Итог не подтверждён") == true, "inaccurate change report: " + host.LastMessage);
        bool valid = fault is "invalid" or "repeat" or "role";
        Assert(eventsSince.Any(e => e.Event == "task-verified") == valid, "false or missing proof: " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Final inspection {fault} PASS");
    }

    static async Task ViewChangedWindow(string timing)
    {
        host.Activate();
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "other foreground");
        var draft = host.Drafts.Single();
        draft.Editor.Text = "PRIVATEELM";
        draft.Editor.Select(0, 0);
        await Scene(0x8071, 745, "itinerary 745");
        bool excluded = timing == "excluded", online = timing != "offline";
        if (excluded) host.Protection.Ignore(new(ExclusionType.Application, "Invoices"));
        int first = JournalLines().Length, trace = events.Count;
        using var release = new ManualResetEventSlim();
        using var provider = new ScriptedPlanner(q =>
        {
            Assert(q.Screen.Contains("Участок 1") != excluded && q.Choices.Length == 0, "wrong initial observation");
            Assert(release.Wait(5000), "model delay");
            return Answer("Участок 1.");
        }, q => Answer("Второй запрос."));
        try
        {
            host.SimulatedOnline = () => online;
            host.Submit("Здесь что сейчас видно в этом окне?");
            if (online) await Until(() => provider.Requests.Count == 1, "first window observation");
            else await Until(() => events.Skip(trace).Any(e => e.Event == "offline"), "waiting offline");
            await FocusOwned(draft.Hwnd(), Environment.ProcessId);
            release.Set();
            online = true;
            await Until(() => !host.Control.Running, "late decision in another window");
            Assert(!provider.Requests.Any(q => q.Screen.Contains("PRIVATEELM") || q.History.Contains("PRIVATEELM")),
                "stale decision disclosed the newly focused document");
            Assert(provider.Requests.Count == (timing == "offline" ? 0 : 1) && Native.GetForegroundWindow() == draft.Hwnd() &&
                JournalLines().Length == first && !host.LastMessage!.Contains("Участок 1"),
                "unexpected observation of unrelated window " + host.LastMessage);
            Console.WriteLine($"Foreign window not disclosed after {timing} PASS");
        }
        finally
        {
            release.Set();
            host.Command(LocalCommand.End);
            draft.Discard = true;
            draft.Close();
        }
    }

    static async Task ChangedIndependentTarget(bool initiallyVisible)
    {
        await Scene(0x8071, 909, "itinerary 909");
        int first = JournalLines().Length;
        using var provider = new ScriptedPlanner(q =>
        {
            var choices = q.Choices.Where(c => c.Action == "click").ToArray();
            return PlanReply(ActionRow("click", choices[0].Target),
                IndependentPress(initiallyVisible ? choices[1].Target : "Открыть пустое окно"));
        });
        host.Submit("В этом окне открой два варианта по очереди.");
        await Until(() => host.Pending != null || !host.Control.Running, "independent preview preflight");
        Assert((host.Pending != null) == initiallyVisible, "missing preflight for second preview");
        var firstReview = host.Pending?.Id;
        if (firstReview is { } id) host.Respond(id, true);
        await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != firstReview,
            "independent preview recheck");
        provider.Verify(1);
        Assert(!host.Control.Running && JournalLines().Length == first + (initiallyVisible ? 1 : 0),
            "changed or invisible second target offered " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Independent preview invalidated, previously visible {initiallyVisible} PASS");
    }

    static async Task RetryControl(string fault)
    {
        await Scene(0x8069, 0, "laboratory 0");
        var code = JournalLines()[^2].Split(' ')[1];
        string target = $"Preview {code}", other = $"View {code}", status = $"Preview ready · {code}";
        int first = JournalLines().Length, trace = events.Count;
        Reply Propose(PromptSnapshot q)
        {
            Assert(q.Choices.Any(c => c.Action == "click" && c.Target == target), "no live preview control");
            var suffix = ActionRow("click", other);
            return fault switch
            {
                "method" => PlanReply(ActionRow("select", target), suffix),
                "unsupported" => PlanReply(new { action = "control", target, value = "expand", complete = false,
                    risk = "low", confirm = false, reversible = true, others = false, reason = "Открытие" }),
                "missing" or "cycle" => PlanReply(ActionRow("click", "Unavailable"), suffix),
                "sequence" => PlanReply(ActionRow("click", target), suffix),
                _ => PlanReply(ActionRow("click", target))
            };
        }
        Reply Revise(PromptSnapshot q)
        {
            bool blocked = fault is "uncertain" or "batch" or "sequence";
            Assert(q.Choices.Any(c => c.Action == "click" && c.Target == target) != blocked &&
                q.Choices.Any(c => c.Action == "click" && c.Target == other), "misleading recovery choices " + fault);
            if (fault == "uncertain") return SingleControl("select", target.ToUpperInvariant(), "");
            if (fault == "batch") return PlanReply(ActionRow("on", other), ActionRow("on", target));
            if (fault == "sequence") return SingleControl("check", status, "");
            Assert(q.LastResult.Contains("Ввода не было") && q.Screen.Contains(target), "missing failure context");
            return fault == "cycle" ? SingleControl("click", "Imagined", "") :
                SingleControl("click", target, "Preview ready");
        }
        using var provider = fault == "denied" ? new ScriptedPlanner(Propose) : new ScriptedPlanner(Propose, Revise);
        host.Submit("В этом окне открой предварительный просмотр.");
        await Until(() => host.Pending != null || !host.Control.Running, "recovery " + fault);
        bool ask = fault is "denied" or "uncertain" or "batch" or "sequence";
        Assert((host.Pending != null) == ask, "unexpected approval " + fault + " " + host.LastMessage);
        if (host.Pending != null) host.Respond(host.Pending.Id, fault != "denied");
        await Until(() => !host.Control.Running, "after recovery " + fault);
        provider.Verify(fault == "denied" ? 1 : 2);
        var log = JournalLines().Skip(first);
        bool applied = fault is not ("cycle" or "denied");
        bool verified = fault is "method" or "missing" or "unsupported" or "sequence";
        Assert(applied ? log.SequenceEqual([$"preview {code}"]) : !log.Any(), "extra input " + fault);
        Assert(events.Skip(trace).Count(e => e.Event == "dispatch") == (applied ? 1 : 0), "repeated dispatch");
        Assert(events.Skip(trace).Any(e => e.Event == "task-verified") == verified, "unverified final report " + fault);
        if (verified) Assert(host.LastMessage!.Contains(status), "no current result");
        if (fault == "cycle") Assert(host.LastMessage!.Contains("Уточните"), "silent loop");
        if (fault == "uncertain") Assert(host.LastMessage!.Contains("Снова предложен"), "changed tool bypass");
        if (fault == "batch") Assert(host.LastMessage!.Contains("неподтверждённым"), "batch bypass");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Recovery {fault} PASS");
    }

    static async Task CheckEffect(string proof)
    {
        await Scene(0x8069, 0, "laboratory 0");
        var code = JournalLines()[^2].Split(' ')[1];
        string current = $"Preview ready · {code}", prior = $"Session {code}", button = $"Preview {code}";
        int first = JournalLines().Length, trace = events.Count;
        using var provider = new ScriptedPlanner(q =>
        {
            Assert(q.Screen.Contains(prior) && !q.Screen.Contains(current) && q.Changes.Length == 0, "incorrect baseline");
            return SingleControl("click", button, "");
        }, q =>
        {
            Assert(q.Screen.Contains(prior) && q.Screen.Contains(current), "missing after-state");
            Assert(q.Changes.SequenceEqual([current]), "old or missing change evidence");
            Assert(q.Available.Split(' ').Order().SequenceEqual(["ask", "check"]) &&
                q.History.Length == 0 && q.Choices.All(c => c.Action == "check"), "write offered after terminal action");
            if (proof == "different") return SingleControl("click", "View " + code, "");
            if (proof == "hidden-input") return PlanReply(ActionRow("check", current), ActionRow("click", "View " + code));
            if (proof == "without-complete") return PlanReply(ActionRow("check", current));
            string[] hints = proof == "unnamed" ? [] : [current];
            Assert(q.Choices.Where(c => c.Action == "check").Select(c => c.Target).SequenceEqual(hints),
                "non-status, existing or unrequested text offered as proof");
            string Rendered(string text) => q.Screen.Split('\n').Single(line => line.EndsWith(" " + text));
            return SingleControl("check", proof switch
            {
                "prior" => prior, "button" => button, "old-line" => Rendered(prior),
                "rendered" => Rendered(current), "control-line" => Rendered(button), _ => current
            }, "");
        });
        host.Submit("В этом окне открой предварительный просмотр и проверь " +
            (proof == "unnamed" ? "результат." : $"отметку «{current}»."));
        await Until(() => !host.Control.Running || host.Pending != null, "preview review");
        if (host.Pending != null) host.Respond(host.Pending.Id, true);
        await Until(() => !host.Control.Running, "current status required");
        provider.Verify(2);
        Assert(JournalLines().Skip(first).SequenceEqual([$"preview {code}"]), "unexpected input before check");
        bool fresh = proof is "current" or "unnamed" or "rendered" or "without-complete";
        Assert(events.Skip(trace).Any(e => e.Event == "task-verified") == fresh &&
            host.LastMessage!.Contains(fresh ? current : "не подтверждён"), "invalid result " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Check evidence {proof} PASS");
    }

    static async Task UnchangedAfterInput(bool fresh)
    {
        await Scene(0x8069, 0, "laboratory 0");
        var code = JournalLines()[^2].Split(' ')[1];
        int offset = JournalLines().Length, trace = events.Count;
        using var provider = new ScriptedPlanner(
            _ => PlanReply(ActionRow("click", "Preview " + code)),
            q =>
            {
                Assert(q.Changes.SequenceEqual(["Preview ready · " + code]) && q.Available.Split(' ').Contains("click"),
                    "missing progress or restricted continuation");
                string line = q.Screen.Split('\n').Single(l => l.Contains("(выбрано)"));
                return SingleControl("select", line["ListItem ".Length..line.IndexOf("(выбрано)")].Trim(), "");
            },
            q =>
            {
                Assert(!q.Available.Contains("click") && q.LastResult.Contains("не подтверждено"), "lost pending result");
                return SingleControl("check", fresh ? "Preview ready · " + code : "Session " + code, "");
            });
        host.Submit("В этом окне открой предварительный просмотр и оставь выбранную строку.");
        await Until(() => !host.Control.Running || host.Pending != null, "preview before no-op");
        if (host.Pending != null) host.Respond(host.Pending.Id, true);
        await Until(() => !host.Control.Running, "no-op after input");
        provider.Verify(3);
        Assert(JournalLines().Skip(offset).SequenceEqual(["preview " + code]) &&
            events.Skip(trace).Any(e => e.Event == "task-verified") == fresh, "unrelated result or extra input");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Pending action kept through unchanged control, fresh {fresh} PASS");
    }

    static async Task VisibleOperations()
    {
        await Scene(0x8071, 847, "itinerary 847");
        int first = JournalLines().Length;
        using var provider = new ScriptedPlanner(q =>
        {
            var buttons = q.Screen.Split('\n').Where(l => l.StartsWith("Button ")).Select(l => l[7..]).Order();
            Assert(q.Choices.Length == 3 && q.Choices.All(c => c.Action == "click") &&
                buttons.SequenceEqual(q.Choices.Select(c => c.Target).Order()), "incorrect click targets");
            return Answer("Три видимые кнопки.");
        });
        host.Submit("В этом окне открой подходящий вариант.");
        await Until(() => !host.Control.Running, "inspect offered operations");
        provider.Verify(1);
        Assert(JournalLines().Length == first, "a hint dispatched an action");
        host.Command(LocalCommand.End);
        Console.WriteLine("Exact UIA bindings for visible client controls PASS");
    }

    static async Task VisibleWidgetOperations()
    {
        await Scene(0x806b, 0, "instruments 0");
        var code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        int first = JournalLines().Length;
        using var provider = new ScriptedPlanner(q =>
        {
            var options = q.Choices;
            var scale = options.Where(c => c.Action == "control" && c.Target == "Offset " + code);
            Assert(scale.Select(c => c.Value).Order().SequenceEqual(["decrease", "increase", "percent", "set"]),
                "missing range actions");
            Assert(options.Any(c => c.Action == "control" && c.Target == "Album " + code && c.Value == "expand"),
                "no branch action");
            Assert(options.Any(c => c.Action == "select" && c.Target == "Stage " + code && c.Value == "") &&
                options.Any(c => c.Action == "select" && c.Target == "Quick " + code) &&
                !options.Any(c => c.Action == "select" && (c.Target == "Album " + code ||
                    c.Target == "Studio " + code || c.Target == "Full " + code)), "wrong selection actions");
            return PlanReply(new { action = "control", target = "Unavailable", value = "expand",
                risk = "low", confirm = false, reversible = true, others = false, reason = "Проверка" });
        }, q =>
        {
            Assert(q.LastResult.Contains("Ввода не было"), "missing control did not trigger a new observation");
            return Adjust("Album", "expand")(q);
        });
        host.Submit("В этом окне раскрой каталог.");
        await Until(() => !host.Control.Running || host.Pending != null, "widget recovery");
        if (host.Pending is { } review)
        {
            Assert(review.Items is [{ Effect: Effect.Open, Surface.App: "invoices" } item] &&
                item.Target.EndsWith("Album " + code), "unexpected request after retry");
            host.Respond(review.Id, true);
            await Until(() => !host.Control.Running, "confirmed expansion");
        }
        provider.Verify(2);
        Assert(JournalLines().Skip(first).SequenceEqual(["expand Album " + code]), "unexpected adjustment");
        host.Command(LocalCommand.End);
        Console.WriteLine("Live widget operations and recovery PASS");
    }

    static async Task CheckWidgetProof(bool changed)
    {
        await Scene(0x806b, 0, "instruments 0");
        var code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        string label = "Offset " + code;
        int first = JournalLines().Length, trace = events.Count;
        using var provider = new ScriptedPlanner(q =>
        {
            Assert(q.Verified.Length == 0, "stale proof from another job");
            return PlanReply(new { action = "control", target = label, value = "increase", amount = 5,
                complete = false, risk = "low", confirm = false, reversible = true, others = false, reason = "Настройка" });
        }, q =>
        {
            if (changed) Assert(q.Verified.Length == 0 && q.Screen.Contains("сейчас -8"), "manual change not reflected");
            else Assert(q.Verified is [{ Action: "control", Value: "increase", Amount: 5 } step] &&
                step.Target == label && q.Screen.Contains("сейчас -5"), "missing current proof");
            return SingleControl("check", label, "");
        });
        void Adjusted(string key)
        {
            if (changed && key == "verified") PostMessageW(handle, 0x806c, 0, 0);
        }
        host.Trace += Adjusted;
        try
        {
            host.Submit("В этом окне подними значение ползунка на пять единиц и проверь результат.");
            await Until(() => !host.Control.Running || host.Pending != null, "slider permission");
            Assert(host.Pending is { Items: [{ Effect: Effect.Write } item] } && item.Target.EndsWith(label),
                "wrong scale " + host.LastMessage);
            host.Respond(host.Pending!.Id, true);
            await Until(() => !host.Control.Running, "slider proof");
        }
        finally { host.Trace -= Adjusted; }
        provider.Verify(2);
        string[] expected = changed ? ["scale -5", "scale -8"] : ["scale -5"];
        Assert(JournalLines().Skip(first).SequenceEqual(expected) &&
            events.Skip(trace).Any(e => e.Event == "task-verified") != changed, "claim after change");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Verified controls, manual change {changed} PASS");
    }

    static async Task MissingInLimitedView(string decision)
    {
        await Scene(0x806b, 1, "instruments 1");
        string code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        string label = "Stage " + code;
        int offset = JournalLines().Length, trace = events.Count;
        bool read = decision != "refuse-view", change = decision == "approve";
        List<Func<PromptSnapshot, Reply>> replies = [q =>
        {
            Assert(q.Screen.Length == 0 && q.Choices.Length == 0 && q.History.Length == 0, "disclosed before approval");
            return PlanReply(new { action = "control", target = "missing", value = "expand", complete = false,
                risk = "low", confirm = false, reversible = true, others = false, reason = "Искомый элемент" });
        }];
        if (read) replies.Add(q =>
        {
            Assert(q.Screen.Contains(label) && q.Choices.Any(c => c.Action == "select" && c.Target == label)
                && q.History.Length == 0 && !q.Available.Contains("write"), "view grant bounds");
            return PlanReply(new { action = "select", target = label, complete = false,
                risk = "low", confirm = false, reversible = true, others = false, reason = "Выбор вкладки" });
        });
        if (change) replies.Add(q =>
        {
            Assert(q.Verified is [{ Action: "select" } item] && item.Target == label, "missing proof for tab");
            return SingleControl("check", label, "");
        });
        using var provider = new ScriptedPlanner([.. replies]);
        host.Submit("В этом окне выбери вкладку сцены и выдели её.");
        await Until(() => !host.Control.Running || host.Pending != null, "view request");
        Assert(host.Pending is { Items: [{ Effect: Effect.Observe, Surface.App: "invoices" }] } &&
            provider.Requests.Count == 1 && JournalLines().Length == offset, "unsafe view " + host.LastMessage);
        var id = host.Pending!.Id;
        host.Respond(id, read);
        if (read)
        {
            await Until(() => !host.Control.Running || host.Pending is { } p && p.Id != id, "selection request");
            Assert(host.Pending is { Items: [{ Effect: Effect.Select } item] } && item.Target.EndsWith(label) &&
                JournalLines().Length == offset && provider.Requests.Count == 2, "unsafe selection " + host.LastMessage);
            host.Respond(host.Pending!.Id, change);
        }
        await Until(() => !host.Control.Running, "limited view recovery end");
        provider.Verify(replies.Count);
        Assert(JournalLines().Skip(offset).SequenceEqual(change ? ["tab 1"] : Array.Empty<string>()) &&
            events.Skip(trace).Any(e => e.Event == "task-verified") == change, "incorrect result after " + decision);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Recovery with limited view {decision} PASS");
    }

    static async Task ViewChangedContents()
    {
        await Scene(0x8071, 746, "itinerary 746");
        int first = JournalLines().Length;
        using var release = new ManualResetEventSlim();
        using var provider = new ScriptedPlanner(q =>
        {
            Assert(q.Screen.Contains("Участок 1"), "missing timetable");
            Assert(q.Screen.Split('\n').Count(l => l.StartsWith("Button ")) == 3 &&
                !q.Screen.Contains("MenuBar "), "system chrome offered as application controls");
            Assert(release.Wait(5000), "model delay");
            return Answer("Старое расписание.");
        }, q =>
        {
            Assert(q.Screen.Contains("Участок 1") && !q.History.Contains("Старое расписание"), "stale history");
            return Answer("Свежее расписание.");
        });
        host.Submit("Что сейчас в этом окне?");
        await Until(() => provider.Requests.Count == 1, "initial view");
        PostMessageW(handle, 0x8072, 0, 0);
        await Until(() => JournalLines().Skip(first).Contains("timetable changed"), "synthetic scene change");
        release.Set();
        await Until(() => !host.Control.Running, "recovery on the same window");
        provider.Verify(2);
        Assert(provider.Requests[0].Screen != provider.Requests[1].Screen &&
            host.LastMessage == "Свежее расписание." && JournalLines().Length == first + 1,
            "no fresh decision after change " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine("Fresh read in the original window PASS");
    }
}
