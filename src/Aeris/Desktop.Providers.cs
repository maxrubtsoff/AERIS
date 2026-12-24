using System.Net.NetworkInformation;
using Aeris.Cloud;
using Aeris.Core;

namespace Aeris;

internal sealed partial class Desktop
{
    internal IModelClient? SimulatedProvider { get; set; }
    internal Func<bool>? SimulatedOnline { get; set; }
    internal Func<Model, bool>? SimulatedReachable { get; set; }
    internal event Action<Model>? ProviderChanged;
    internal bool Connected => isolated ? SimulatedOnline?.Invoke() ?? true : NetworkInterface.GetIsNetworkAvailable();

    bool watchingNetwork;

    void WatchNetwork(bool active)
    {
        if (active == watchingNetwork) return;
        watchingNetwork = active;
        if (!isolated)
        {
            if (active) NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
            else NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        }
        NetworkStatus(active);
    }

    void NetworkChanged(object? sender, NetworkAvailabilityEventArgs e) => ui.InvokeAsync(() =>
    {
        if (closed || !watchingNetwork || !Active) return;
        NetworkStatus(true);
    });

    void NetworkStatus(bool announce = false)
    {
        bool missing = watchingNetwork && !Connected;
        Panel.NetworkStatus.Visibility = missing ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (missing && announce && !moving && !Panel.IsVisible)
        {
            Panel.Show();
            Align();
        }
    }

    ProviderConnection? provider;
    Route<PlannerRef>? route;
    Route<PlannerRef>? fastRoute;
    bool PlannerOnline => Connected || Options.Cloud.HasLocal;
    bool VisionAvailable => Options.Cloud.Order.Any(key =>
    {
        var profile = Options.Cloud.Profile(key);
        return profile?.Vision != false && (profile?.Local == true || Connected) && (isolated || Installed(key));
    });
    bool Installed(PlannerRef key) => Credentials.Installed(key.Kind, Options.Cloud.Profile(key));
    bool HasProvider => Options.Cloud.Enabled && (isolated ? SimulatedProvider != null : Options.Cloud.Order.Any(Installed));
    static string NoProvider => AppLocale.T(
        "Для такого поручения нужна доступная модель. Проверьте раздел «Модели» и ключ API.",
        "An available AI model is required. Check Settings → Models & Network and your API key or ChatGPT login.");
    sealed class Declined : Exception;
    sealed class StaleView : Exception;

    void ForgetRoute()
    {
        route = null;
        fastRoute = null;
        Panel.ProviderStatus.Text = "";
        Panel.ProviderStatus.Visibility = System.Windows.Visibility.Collapsed;
    }

    void Disconnect()
    {
        ForgetRoute();
        provider?.Dispose();
        provider = null;
    }

    async Task<IModelClient> CloudClient(CancellationToken token)
    {
        if (isolated) return SimulatedProvider ?? throw new FileNotFoundException();
        Spending payments;
        try { payments = await Task.Run(() => Book, token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new AccountingException(AppLocale.T("Не удалось открыть журнал расходов.", "Failed to open spending log."), ex); }
        token.ThrowIfCancellationRequested();
        return provider ??= new ProviderConnection(payments, Options.Cloud.NetworkProxy());
    }

    async Task PreparePlanner()
    {
        var cloud = Options.Cloud;
        var session = SessionId;
        if (isolated || !cloud.Enabled || !Connected || cloud.Primary.Kind == Model.Custom || !Installed(cloud.Primary)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if (await CloudClient(timeout.Token) is ProviderConnection connection &&
                Active && !closed && SessionId == session && cloud == Options.Cloud)
                await connection.Warm(cloud.Primary.Kind, timeout.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Trace?.Invoke("warm-unavailable"); }
    }

    async Task<Reply> PayAndSend(Job job, Query request, Func<bool> allowed, CancellationToken token, bool offerLimit = true)
    {
        if (!ui.CheckAccess())
            return await ui.InvokeAsync(() => PayAndSend(job, request, allowed, token, offerLimit)).Task.Unwrap().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!isolated && !Credentials.Installed(request.Model, request.Profile)) throw new FileNotFoundException();
        var client = await CloudClient(token);
        async Task<Reply> SendOnce()
        {
            await Control.WaitAsync(job, true);
            token.ThrowIfCancellationRequested();
            if (!allowed()) throw new StaleView();
            using var until = CancellationTokenSource.CreateLinkedTokenSource(token);
            until.CancelAfter(TimeSpan.FromSeconds(request.Agent != null ? 75 : 35));
            if (offerLimit) VoiceTrace.Planning(job, request.ModelId, answered: false);
            // SQLite, DPAPI, transport and parsing all stay off the dispatcher.
            try { return await Task.Run(() => client.AskAsync(request, until.Token), until.Token).WaitAsync(until.Token); }
            finally { if (Active && SessionId == request.Session) _ = BudgetStatus(); }
        }
        try { return await SendOnce(); }
        catch (LimitException limit) when (offerLimit)
        {
            await Control.WaitAsync(job, true);
            if (!allowed()) throw new StaleView();
            var step = new Operation(new("AERIS", "cost"), Effect.Write, request.TaskId.ToString(),
                Guid.NewGuid().ToString(), AppLocale.T($"Один запрос к {request.ModelId}", $"One request to {request.ModelId}"),
                AppLocale.T($"Оценка до отправки {limit.Requested:0.#########} USD.", $"Pre-request estimate: {limit.Requested:0.#########} USD."), "");
            var consent = Review.Groups(job, [step]).Single();
            if (!await Ask(job, consent, limit.Message + AppLocale.T(" Разрешить один запрос сверх лимита?", " Allow one request over the limit?")) ||
                !consent.Consume(job, step)) throw new Declined();
            token.ThrowIfCancellationRequested();
            if (!allowed()) throw new StaleView();
            Book.PermitOnce(request);
            return await SendOnce();
        }
    }

    // After an early action has been offered, a failed stream is no longer a
    // retryable provider failure. A fallback would be planning from old state.
    sealed class InterruptedPlan : Exception;

    string? lastDecisionError;

    async Task<Plan?> Decision(Job job, PlanInput prompt, IReadOnlyList<PlanTool> tools,
        byte[]? image, Func<bool> valid, bool offerLimit = true, Action<Plan>? first = null, ActionTiming? timing = null)
    {
        lastDecisionError = null;
        var cloud = Options.Cloud;
        var order = cloud.Order.ToArray();
        var session = SessionId;
        if (!PlannerOnline) throw new OfflineException(true);
        route ??= new Route<PlannerRef>(order, Timeout.InfiniteTimeSpan);
        var selected = await route.AskAsync(async (model, ct) =>
            {
                var profile = cloud.Profile(model);
                if (!Connected && profile?.Local != true) throw new HttpRequestException();
                // Text-only fallbacks see the same goal and UIA evidence. No
                // pixel tools are offered or accepted on a route without vision.
                bool visual = image != null && profile?.Vision != false;
                var offered = visual ? tools : tools.Where(t => t.Action is not
                    (ActionKind.Tap or ActionKind.Highlight or ActionKind.Stroke or ActionKind.Drag or ActionKind.Wheel)).ToArray();
                var data = offered.Count == tools.Count ? prompt.Data : Plan.WithTools(prompt.Data, offered);
                bool schema = model.Kind.SupportsSchema(profile);
                bool stream = first != null && schema;
                var prefix = new PlanPrefix(schema, prompt.Compact, Unrestricted);
                bool closed = false, published = false;
                void Observe(string chunk)
                {
                    lock (prefix)
                    {
                        if (timing != null && timing.FirstTokenMs == null && chunk.Length > 0)
                            timing.FirstTokenMs = Clocks.Clock.NowMs();
                        if (closed || ct.IsCancellationRequested || published ||
                            prefix.Append(chunk) is not { Steps: [var step] } proposal ||
                            step.Path != null && !visual || !Plan.CanStartEarly(step, offered, Unrestricted)) return;
                        published = true;
                        if (timing != null)
                        {
                            timing.StepReadyMs = Clocks.Clock.NowMs();
                            timing.EarlyStart = true;
                        }
                        first!(proposal);
                    }
                }
                try
                {
                    var responseSchema = schema ? Plan.ResponseSchema(offered, bounded: profile == OpenRouter.Qwen4,
                        compact: prompt.Compact) : (System.Text.Json.JsonElement?)null;
                    var request = new Query(session, job.Id, model.Kind, data, 1800, visual ? image : null, Structured: true)
                    {
                        Profile = profile, Instructions = prompt.Instructions, TextDelta = stream ? Observe : null,
                        OnHeaders = timing == null ? null : () => timing.HeadersMs ??= Clocks.Clock.NowMs(),
                        ResponseSchema = responseSchema
                    };
                    if (timing != null)
                    {
                        timing.RequestMs = Clocks.Clock.NowMs();
                        timing.PromptBytes = System.Text.Encoding.UTF8.GetByteCount(data) +
                            (prompt.Instructions == null ? 0 : System.Text.Encoding.UTF8.GetByteCount(prompt.Instructions));
                        timing.SchemaBytes = responseSchema is { } rs ? System.Text.Encoding.UTF8.GetByteCount(rs.GetRawText()) : 0;
                    }
                    var reply = await PayAndSend(job, request, valid, ct, offerLimit);
                    if (timing != null)
                    {
                        var doneMs = Clocks.Clock.NowMs();
                        timing.FirstTokenMs ??= doneMs;
                        timing.StepReadyMs ??= doneMs;
                        timing.OutputChars = reply.Text.Length;
                    }
                    lock (prefix)
                    {
                        closed = true;
                        if (published)
                        {
                            var parsed = Plan.Parse(reply.Text, schema, prompt.Compact, Unrestricted)
                                ?? (prompt.Compact ? Plan.ParseSeriesPrefix(reply.Text, schema, true, Unrestricted) : null);
                            if (parsed == null)
                            {
                                Trace?.Invoke("interrupted-parse");
                                throw new InterruptedPlan();
                            }
                            if (!prefix.Matches(reply.Text))
                            {
                                Trace?.Invoke("interrupted-prefix-mismatch");
                                throw new InterruptedPlan();
                            }
                        }
                    }
                    return reply;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not InterruptedPlan)
                {
                    lock (prefix)
                    {
                        closed = true;
                        if (published && !ct.IsCancellationRequested && ex is not AccountingException)
                        {
                            Trace?.Invoke($"interrupted-transport:{ex.GetType().Name}:{ex.Message}");
                            throw new InterruptedPlan();
                        }
                    }
                    throw;
                }
            },
            (previous, next) => ui.InvokeAsync(() =>
            {
                if (closed || job.Cancellation.IsCancellationRequested || !Active || SessionId != session) return;
                ProviderChanged?.Invoke(next.Kind);
                string message = next == order[0]
                    ? AppLocale.T($"Снова работаю с {cloud.Label(next)}.", $"Back to {cloud.Label(next)}.")
                    : AppLocale.T($"{cloud.Label(previous)} недоступна. Перехожу на {cloud.Label(next)}.", $"{cloud.Label(previous)} is unavailable. Switching to {cloud.Label(next)}.");
                Panel.ProviderStatus.Text = next == order[0]
                    ? AppLocale.T($"Снова на основной модели · {cloud.Label(next)}", $"Back to primary model · {cloud.Label(next)}")
                    : AppLocale.T($"Резервная модель · {cloud.Label(next)}", $"Fallback model · {cloud.Label(next)}");
                Panel.ProviderStatus.Visibility = System.Windows.Visibility.Visible;
                Message(message);
                Trace?.Invoke("provider");
            }), job.Cancellation);
        job.Cancellation.ThrowIfCancellationRequested();
        NetworkStatus();
        if (offerLimit) VoiceTrace.Planning(job, cloud.Label(selected.Model), answered: true);
        bool selectedSchema = selected.Model.Kind.SupportsSchema(cloud.Profile(selected.Model));
        var plan = Plan.Parse(selected.Reply.Text, out var parseError, selectedSchema, prompt.Compact, Unrestricted);
        if (plan == null && prompt.Compact)
        {
            plan = Plan.ParseSeriesPrefix(selected.Reply.Text, selectedSchema, true, Unrestricted);
            if (plan != null) Trace?.Invoke("plan-tail-trimmed");
        }
        if (plan == null) lastDecisionError = parseError ?? "parse-failed";
        if (cloud.Profile(selected.Model)?.Vision == false && plan?.Steps.Any(s => s.Path != null) == true)
        {
            lastDecisionError = "vision-unavailable";
            return null;
        }
        return plan;
    }

    async Task Reconnect(Job job, bool transient, bool receipt = false, bool requireRecovery = false,
        OfflineException? failure = null)
    {
        var cloud = Options.Cloud;
        string providerName = cloud.Order.Count() == 1 && cloud.Profile(cloud.Primary) == OpenRouter.Qwen4
            ? "OpenRouter" : AppLocale.T("Сервис модели", "Model service");
        string reason = failure?.Describe(providerName) ?? AppLocale.T("Разрешённые модели недоступны.", "No allowed models are available.");
        string message = receipt
            ? AppLocale.T(
                "Нет связи. Команда отправки уже передана. Дождусь сети и проверю квитанцию. Повторять отправку не буду.",
                "Connection lost. The send action was already submitted. Waiting for connection to check confirmation without retrying.")
            : PlannerOnline
                ? reason + AppLocale.T(" Сохранил ход работы.", " Progress saved.") +
                  (transient ? "" : AppLocale.T(" Когда доступ восстановится, нажмите «Проверить связь».", " Click \"Check connection\" once access is restored."))
                : AppLocale.T("Нет связи. Сохраню ход работы и дождусь сети.", "Offline. Progress saved; waiting for connection.");
        if (transient && requireRecovery)
            message += AppLocale.T(" После повторного сбоя дождусь восстановления доступа или вашей команды.", " After a repeated failure, waiting for access to recover or your input.");
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Control.WaitAsync(job, true);
        job.Cancellation.ThrowIfCancellationRequested();
        ShowState(UI.Pose.Held);
        NetworkStatus();
        Message(message);
        Panel.Choices.Children.Clear();
        Choice(receipt
            ? AppLocale.T("Проверить квитанцию сейчас", "Check confirmation now")
            : AppLocale.T("Проверить связь", "Check connection"), () => resume.TrySetResult());
        Trace?.Invoke(receipt ? "await-receipt" : "offline");
        if (!transient) await resume.Task.WaitAsync(job.Cancellation);
        bool observedDown = receipt ? !Connected : !PlannerOnline;
        while (!resume.Task.IsCompleted)
        {
            var delay = Task.Delay(isolated ? 100 : 3500, job.Cancellation);
            if (await Task.WhenAny(resume.Task, delay) == resume.Task) break;
            await delay;
            await Control.WaitAsync(job, true);
            bool reachable = receipt ? Connected : PlannerOnline && await CheckRoute(job.Cancellation);
            if (!reachable) observedDown = true;
            // After a second consecutive failure require a down -> up transition.
            // A permanently reachable landing page must never trigger a paid retry loop.
            else if (!requireRecovery || observedDown) break;
        }
        await Control.WaitAsync(job, true);
        job.Cancellation.ThrowIfCancellationRequested();
        Panel.Choices.Children.Clear();
        NetworkStatus();
        Message(receipt
            ? AppLocale.T("Проверяю квитанцию в исходном окне.", "Checking confirmation in the original window.")
            : AppLocale.T("Проверяю состояние задачи перед продолжением.", "Checking task state before continuing."));
        Trace?.Invoke("reconnect");
    }

    bool webSearchAllowed = true;

    internal PlannerRef? ResolveEyesRef()
    {
        if (isolated) return null;
        var cloud = Options.Cloud;
        if (cloud.Eyes is { } explicitEyes)
        {
            if (explicitEyes == cloud.Primary) return null;
            return Installed(explicitEyes) ? explicitEyes : null;
        }
        // Backwards-compatible hybrid default when Primary=Terra and Eyes not explicitly configured.
        if (cloud.Primary.Kind == Model.Terra && Installed(new PlannerRef(Model.LunaFast)))
            return new PlannerRef(Model.Terra);
        // Text-only primary with an installed vision fallback -> automatic Spot-Eyes.
        if (cloud.Profile(cloud.Primary)?.Vision == false)
        {
            var firstVision = cloud.Order.Skip(1).FirstOrDefault(m => Installed(m) && cloud.Profile(m)?.Vision != false);
            if (firstVision != default) return firstVision;
            var terra = new PlannerRef(Model.Terra);
            if (Installed(terra)) return terra;
        }
        return null;
    }

    internal bool UseSpotEyes => ResolveEyesRef() != null;

    internal async Task<(Reply Reply, string ModelLabel)> AgentTurnAsync(Job job, string instructions, AgentTurn turn, Func<bool> valid,
        bool hasAnyImage = false, string? previousResponseId = null, string? previousModelLabel = null,
        IReadOnlyList<AgentMessage>? deltaMessages = null, Action<AgentToolCall>? onToolCall = null)
    {
        var cloud = Options.Cloud;
        var order = cloud.Order.ToArray();
        var session = SessionId;
        if (!PlannerOnline) throw new OfflineException(true);

        // Legacy auto-fast brain when Primary=Terra with no explicit Eyes override;
        // when user explicitly picks Primary (Brain) + Eyes, Brain ALWAYS respects Primary.
        bool legacyHybrid = cloud.Eyes == null && !isolated && cloud.Primary.Kind == Model.Terra &&
            Installed(new PlannerRef(Model.LunaFast));
        bool useFastText = legacyHybrid;
        Route<PlannerRef> activeRoute;
        if (useFastText)
        {
            PlannerRef[] fastOrder = [new(Model.LunaFast), .. order];
            activeRoute = fastRoute ??= new Route<PlannerRef>(fastOrder, Timeout.InfiniteTimeSpan);
        }
        else
        {
            activeRoute = route ??= new Route<PlannerRef>(order, Timeout.InfiniteTimeSpan);
        }

        async Task<Routed<PlannerRef>> Send(bool allowWebSearch, bool allowChain) =>
            await activeRoute.AskAsync(async (model, ct) =>
            {
                var profile = cloud.Profile(model);
                if (!Connected && profile?.Local != true) throw new HttpRequestException();
                bool isResponses = profile?.Api == ModelApi.Responses ||
                    profile == null && model.Kind is Model.Luna or Model.LunaFast or Model.Terra;
                bool canStore = isResponses && model.Kind != Model.Custom && profile?.UseChatGptOAuth != true;
                bool visual = profile?.Vision != false;
                bool useChain = allowChain && canStore && !string.IsNullOrEmpty(previousResponseId) &&
                    deltaMessages is { Count: > 0 } &&
                    string.Equals(previousModelLabel, cloud.Label(model), StringComparison.Ordinal);
                var rawMessages = useChain ? deltaMessages! : turn.Messages;
                var messages = visual ? rawMessages : rawMessages.Select(m => m.Image == null ? m : m with { Image = null }).ToArray();
                var effective = turn with
                {
                    Messages = messages,
                    WebSearch = allowWebSearch && turn.WebSearch && canStore,
                    Stateful = canStore,
                    PreviousResponseId = useChain ? previousResponseId : null
                };
                var request = new Query(session, job.Id, model.Kind, "", 4096)
                {
                    Profile = profile,
                    Instructions = instructions,
                    Agent = effective,
                    OnToolCall = onToolCall
                };
                return await PayAndSend(job, request, valid, ct, offerLimit: true);
            },
            useFastText ? null : (previous, next) => ui.InvokeAsync(() =>
            {
                if (closed || job.Cancellation.IsCancellationRequested || !Active || SessionId != session) return;
                ProviderChanged?.Invoke(next.Kind);
                string message = next == order[0]
                    ? AppLocale.T($"Снова работаю с {cloud.Label(next)}.", $"Back to {cloud.Label(next)}.")
                    : AppLocale.T($"{cloud.Label(previous)} недоступна. Перехожу на {cloud.Label(next)}.", $"{cloud.Label(previous)} is unavailable. Switching to {cloud.Label(next)}.");
                Panel.ProviderStatus.Text = next == order[0]
                    ? AppLocale.T($"Снова на основной модели · {cloud.Label(next)}", $"Back to primary model · {cloud.Label(next)}")
                    : AppLocale.T($"Резервная модель · {cloud.Label(next)}", $"Fallback model · {cloud.Label(next)}");
                Panel.ProviderStatus.Visibility = System.Windows.Visibility.Visible;
                Message(message);
                Trace?.Invoke("provider");
            }), job.Cancellation);

        try
        {
            var selected = await Send(webSearchAllowed, allowChain: true);
            job.Cancellation.ThrowIfCancellationRequested();
            NetworkStatus();
            var label = cloud.Label(selected.Model);
            VoiceTrace.Planning(job, label, answered: true);
            return (selected.Reply, label);
        }
        catch (OfflineException ex) when (ex.Status == System.Net.HttpStatusCode.BadRequest && !string.IsNullOrEmpty(previousResponseId))
        {
            // Fallback cleanly to full stateless history if previous_response_id expired or was rejected.
            var selected = await Send(webSearchAllowed, allowChain: false);
            job.Cancellation.ThrowIfCancellationRequested();
            NetworkStatus();
            var label = cloud.Label(selected.Model);
            VoiceTrace.Planning(job, label, answered: true);
            return (selected.Reply, label);
        }
        catch (OfflineException ex) when (webSearchAllowed && turn.WebSearch && ex.Status == System.Net.HttpStatusCode.BadRequest)
        {
            webSearchAllowed = false;
            var selected = await Send(false, allowChain: false);
            job.Cancellation.ThrowIfCancellationRequested();
            NetworkStatus();
            var label = cloud.Label(selected.Model);
            VoiceTrace.Planning(job, label, answered: true);
            return (selected.Reply, label);
        }
    }

    internal async Task<string> WebSearchAsync(Job job, string query, Func<bool> valid)
    {
        if (!webSearchAllowed) return "Фоновый веб-поиск недоступен на текущем провайдере.";
        var turn = new AgentTurn(
            [AgentMessage.User(query)],
            [],
            WebSearch: true,
            ReasoningEffort: "none");
        var (reply, _) = await AgentTurnAsync(job,
            AppLocale.T(
                "Найди точную актуальную информацию в интернете по запросу и ответь кратко, структурно и по фактам на языке запроса (чистый текст, без длинных ссылок).",
                "Find accurate, up-to-date information on the web for the query and reply concisely with plain text facts in the query's language (no long URLs)."),
            turn, valid);
        return string.IsNullOrWhiteSpace(reply.Text) ? "По запросу ничего не найдено." : reply.Text.Trim();
    }

    const string SpotVisionInstructions = """
        Ты модуль визуального анализа изображений и экрана Windows. Тебе передаётся одно изображение и конкретный вопрос.
        Отвечай кратко, точно и строго по фактам на русском языке:
        - Все координаты указывай строго в нормированной шкале 0..1000 относительно переданного изображения (x слева направо 0..1000, y сверху вниз 0..1000). НИКОГДА не пиши координаты в пикселях.
        - Для каждого найденного элемента, кнопки, поля ввода или объекта обязательно давай готовую точку центра для клика в формате: «Название» -> click(x=618, y=461) [шкала 0..1000]. При необходимости можешь добавить область (x1,y1)-(x2,y2).
        - Если передан список UI-элементов #N и нужный элемент есть в нём — укажи его номер #N и готовый центр click(x=..., y=...).
        - Если просят проверить результат или содержимое изображения — честно опиши, что реально видно на кадре, включая ошибки, обрезания, наложения или несоответствие запросу.
        - Не додумывай детали, которых не видно на изображении.
        """;

    internal async Task<(string Text, string ModelLabel, Usage? Usage)> VisionAnalyzeAsync(
        Job job, string question, string? uiContext, byte[] image, Func<bool> valid)
    {
        var cloud = Options.Cloud;
        var session = SessionId;
        if (!PlannerOnline) throw new OfflineException(true);

        var candidates = new List<PlannerRef>();
        if (ResolveEyesRef() is { } preferredEyes && Installed(preferredEyes))
            candidates.Add(preferredEyes);
        var terraRef = new PlannerRef(Model.Terra);
        if (!candidates.Contains(terraRef) && Installed(terraRef)) candidates.Add(terraRef);
        foreach (var m in cloud.Order)
        {
            if (!candidates.Contains(m) && Installed(m) && cloud.Profile(m)?.Vision != false)
                candidates.Add(m);
        }
        if (candidates.Count == 0)
            return ("Нет доступной модели со зрением для визуального анализа.", "none", null);

        var prompt = string.IsNullOrWhiteSpace(uiContext)
            ? $"Вопрос по изображению: {question}"
            : $"Вопрос по экрану: {question}\n\nКонтекст активного окна и UI-элементов:\n{uiContext}";
        var visionRoute = new Route<PlannerRef>([.. candidates], Timeout.InfiniteTimeSpan);
        var selected = await visionRoute.AskAsync(async (model, ct) =>
        {
            var profile = cloud.Profile(model);
            if (!Connected && profile?.Local != true) throw new HttpRequestException();
            var visionTurn = new AgentTurn(
                [AgentMessage.User(prompt, image)],
                [],
                WebSearch: false,
                ReasoningEffort: "none",
                Stateful: false);
            var request = new Query(session, job.Id, model.Kind, "", 900)
            {
                Profile = profile,
                Instructions = SpotVisionInstructions,
                Agent = visionTurn
            };
            return await PayAndSend(job, request, valid, ct, offerLimit: true);
        }, null, job.Cancellation);
        job.Cancellation.ThrowIfCancellationRequested();
        NetworkStatus();
        var label = cloud.Label(selected.Model);
        var text = string.IsNullOrWhiteSpace(selected.Reply.Text)
            ? "Визуальный анализ не вернул описания."
            : selected.Reply.Text.Trim();
        return (text, label, selected.Reply.Usage);
    }

    async Task<bool> CheckRoute(CancellationToken token)
    {
        // Availability only. No inference, prompt, key or prior context is sent here.
        if (isolated) return Options.Cloud.Order.Any(m => SimulatedReachable?.Invoke(m.Kind) ?? true);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        foreach (var m in Options.Cloud.Order.Where(Installed))
        {
            try
            {
                var profile = Options.Cloud.Profile(m);
                if (!Connected && profile?.Local != true) continue;
                if (await ProviderConnection.Reachable(m.Kind, limit.Token, profile, Options.Cloud.NetworkProxy())) return true;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidDataException) { }
        }
        return false;
    }
}
