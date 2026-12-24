using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal Boundaries Protection { get; } = new();
    internal Conversation History { get; }
    internal SessionContext Session { get; }
    internal SessionIndex? SearchIndex { get; set; }
    internal Workspace Workspace { get; }
    internal Input Input { get; }
    (Job Owner, string Text, DirectRequest? Direct)? spokenRequest;
    sealed class RequestBlocked(string reason) : Exception(reason);
    internal Review? Pending { get; private set; }
    string? question;
    TaskCompletionSource<bool?>? decision;
    long askedAt;
    string? lastMessage;
    internal string? LastMessage => Pending == null ? lastMessage : lastMessage + "\n\n" + Panel.ConsentHint.Text;

    internal async Task<bool> Ask(Job job, Review review, string description, Box? mark = null)
    {
        var original = Screen;
        while (true)
        {
            bool? answer = await AskHere(job, review, description, mark);
            if (answer.HasValue) return answer.Value;
            // A file, a pair of gesture coordinates or a batch is bound to the reviewed screen.
            // No pending button or voice response can authorize it while the user is elsewhere.
            await WaitForScreen(job, original);
            if (!review.Redisplay(job)) return false;
            mark = null;
        }
    }

    async Task WaitForScreen(Job job, Display original)
    {
        while (true)
        {
            await Control.WaitAsync(job, independent: true);
            if (Screen == original && !moving) return;
            const string back = "Сохранил поручение. Для продолжения верните «Каплю» на исходный монитор.";
            if (!moving && (!Panel.IsVisible || LastMessage != back)) Message(back);
            await Task.Delay(100, job.Cancellation);
        }
    }

    async Task<bool?> AskHere(Job job, Review review, string description, Box? mark = null)
    {
        job.Cancellation.ThrowIfCancellationRequested();
        if (moving) return null;
        if (review.Items.Any(item => item.Surface != new Surface("AERIS", "cost")))
        {
            if (spokenRequest is not { } current || current.Owner != job || Control.Current != job ||
                review.Exceptions.Count != 0) throw new RequestBlocked("Цель поручения изменилась или неоднозначна.");
            foreach (var item in review.Items)
                if (RequestPolicy.Blocked(current.Text, item, current.Direct) is { } reason) throw new RequestBlocked(reason);
            // R14 permits direct, bound operations and routine work. Replacing
            // a real file or other high-risk work keeps the explicit ticket.
            if (review.Items.All(item => RequestPolicy.ConsequenceOf(item) != null ||
                RiskPolicy.Review(item).Level != Risk.High))
                return review.Accept(review.Id, job);
        }
        var location = screenRevision;
        var token = review.Id;
        var completion = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        decision?.TrySetResult(false);
        decision = completion;
        Pending = review;
        VoiceTrace.Review(job);
        var summary = Summary(review);
        ClearMark();
        if (mark != null) Illustrate(mark.Value, "", false);
        Panel.Choices.Children.Clear();
        Choice("Подтвердить", () => Respond(token, true));
        Choice("Отказаться", () => Respond(token, false));
        ShowState(UI.Pose.Held);
        question = $"{description}\n{summary}";
        Message(question);
        askedAt = Environment.TickCount64;
        Trace?.Invoke("consent");
        try
        {
            var answer = await completion.Task.WaitAsync(job.Cancellation);
            if (answer == false) return false;
            if (answer == null || moving || location != screenRevision) return null;
            return review.Accept(token, job);
        }
        finally
        {
            if (decision == completion)
            {
                ClearReview();
                if (mark != null) ClearMark();
                if (!job.Cancellation.IsCancellationRequested && location == screenRevision)
                {
                    Panel.Hide();
                    ShowState();
                    Control.ReturnFromDialog();
                }
            }
        }
    }

    static string Summary(Review review)
    {
        if (review.Items.Count == 1 && review.Exceptions.Count == 0) return review.Items[0].Describe();
        var first = review.Items[0];
        int cut = first.Target.IndexOf(" — ", StringComparison.Ordinal);
        string prefix = cut < 0 ? "" : first.Target[..(cut + 3)];
        if (review.Items.Any(item => !item.Target.StartsWith(prefix, StringComparison.Ordinal))) prefix = "";
        var lines = new List<string> { first.Surface.App + (prefix.Length == 0 ? "" : " · " + prefix[..^3]) };
        if (review.Exceptions.Count > 0)
        {
            lines.Add("Пропускаю");
            lines.AddRange(review.Exceptions.Select(e => $"{e.Target} — {e.Exception ?? "противоречие"}"));
        }
        lines.Add("На согласование");
        lines.AddRange(review.Items.Select(item => $"{item.Target[prefix.Length..]} · {item.Payload}"));
        return string.Join("\n", lines);
    }

    internal void Respond(Guid id, bool yes)
    {
        if (Pending?.Id == id && Pending.Pending && !Control.Paused && !moving)
            decision?.TrySetResult(yes);
    }

    internal bool VoiceConsent(string phrase, bool verified, bool final, long startedAt)
    {
        if (Pending is not { Pending: true } || Control.Paused || moving || !verified || !final || startedAt <= askedAt || Muted)
            return false;
        if (Options.Consent.Matches(phrase, verified, final, Pending.Risk, Options.Name))
        {
            // A newer utterance may already be correcting this one. Never buffer a positive answer.
            if (startedAt < listeningSince) return false;
            Respond(Pending.Id, true);
            return true;
        }
        Commands.Addressed(Options.Name, phrase, out var body);
        if (ConsentOptions.Declined(body))
        {
            Respond(Pending.Id, false);
            return true;
        }
        return false;
    }

    internal void Revoke()
    {
        decision?.TrySetResult(false);
        ClearReview();
    }

    void ClearReview()
    {
        Pending = null;
        decision = null;
        question = null;
        Panel.Choices.Children.Clear();
        Panel.Choices.IsEnabled = true;
        Panel.ConsentHint.Text = Panel.ReviewHeading.Text = "";
        Panel.ConsentHint.Visibility = Panel.ReviewHeading.Visibility = System.Windows.Visibility.Collapsed;
    }

    void ShowReview()
    {
        if (Pending is not { } review) return;
        string title = review.Risk == Risk.High ? "Высокий риск" : "Требуется согласие";
        if (review.Items.Count > 1 || review.Exceptions.Count > 0) title += $"  ·  К выполнению {review.Items.Count}";
        if (review.Exceptions.Count > 0) title += $"  ·  Пропуск {review.Exceptions.Count}";
        Panel.ReviewHeading.Text = title;
        Panel.Choices.IsEnabled = !Control.Paused;
        Panel.ConsentHint.Text = Control.Paused ? "Для ответа сначала продолжите поручение." :
            Muted || !Options.Voice.Microphone || Voices.Available.Count == 0 ? "Подтвердите кнопкой или откажитесь." :
            Options.Consent.VoiceHint(review.Risk, Options.Name, Options.Commands);
        Panel.ConsentHint.Visibility = Panel.ReviewHeading.Visibility = System.Windows.Visibility.Visible;
    }

    void ForgetContent()
    {
        edits.Clear();
        copiedText = null;
        deliveries.Clear();
        ClearAttachments();
        videoNote = null;
        SearchIndex?.Dispose();
        SearchIndex = null;
        History.Clear();
        Session.Clear();
        VoiceTrace.Clear();
        spokenRequest = null;
        annotationRevision++;
        textStyle = new();
        notificationPosition = null;
        Marker.ResetStyle();
        resultCard = null;
        lastMessage = null;
        ClearMark();
        SetOrigin("");
        Panel.Reply.Text = "";
    }

    internal void ChangeRules(Action change)
    {
        ForgetRead();
        Control.Stop();
        Observer.Stop(true);
        Revoke();
        discardThrough = Environment.TickCount64;
        inputGeneration++;
        hearing = false;
        Speech.Command("clear");
        change();
        Protection.SetPersistent(Options.Exclusions);
        History.ForgetExcluded();
        Session.ForgetExcluded();
        // Old answers, including a paused spoken prompt, may refer to a now protected window.
        ForgetContent();
        if (Active) Observer.Start();
    }

    Report ApplyExclusion(ExclusionType type, bool remove, bool persist)
    {
        Track();
        var window = FileWindow is { IsVisible: true } panel && Native.GetForegroundWindow() == panel.Hwnd() ?
            new AppWindow(panel.Hwnd(), Environment.ProcessId, new(panel.ApplicationId, $"{Environment.ProcessId}.{panel.Hwnd():x}")) :
            Workspace.Identify(target);
        if (window == null || !Accessible.OnDisplay(window.Handle, Screen))
        {
            return new("Выберите окно на рабочем экране.");
        }
        var s = window.Surface;
        var value = type switch
        {
            ExclusionType.Application => s.App,
            ExclusionType.Window => s.Window,
            ExclusionType.Tab => s.Tab,
            _ => s.Site
        };
        if (string.IsNullOrEmpty(value))
        {
            return new("Не могу надёжно определить вкладку. Можно исключить окно целиком.");
        }
        var rule = new Exclusion(type, value);
        ChangeRules(() =>
        {
            if (remove) Protection.Restore(rule);
            else if (persist)
            {
                if (!Options.Exclusions.Contains(rule))
                    Options = Options with { Exclusions = [.. Options.Exclusions, rule] };
            }
            else Protection.Ignore(rule);
        });
        ShowState();
        if (persist)
        {
            try { file.Save(Options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Message("Сайт исключён. Не удалось сохранить правило на диске. Повторите сохранение перед выходом из AERIS.");
                return Report.Cancelled;
            }
        }
        Message(remove ? "Снял временное ограничение. Постоянные правила сохранены." :
            persist ? "Правило сохранено." : "Исключено до конца сеанса.");
        return Report.Cancelled; // ChangeRules already ended the job and displayed the result.
    }
}
