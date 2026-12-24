using Aeris.Cloud;
using Aeris.Core;

namespace Aeris;

internal sealed partial class Desktop
{
    internal Guid SessionId { get; private set; }
    internal Guid? LastTaskId { get; private set; }
    internal Guid? PreviousTaskId { get; private set; }
    internal Spending Book => book.Value;
    readonly Lazy<Spending> book;
    readonly bool isolated;
    internal bool Isolated => isolated;
    DateTimeOffset? started;
    Task flush = Task.CompletedTask;
    volatile bool statsError;

    void AccountTime()
    {
        bool working = !closed && Active && (Control.Running || VideoRunning) && !Control.Paused && Pending == null;
        var now = DateTimeOffset.Now;
        if (started is { } before && SessionId != Guid.Empty && before < now)
        {
            Guid session = SessionId;
            flush = flush.ContinueWith(_ =>
            {
                try { Book.Activity(session, before, now); }
                catch { statsError = true; }
            }, TaskScheduler.Default);
        }
        started = working ? now : null;
    }

    internal Task<Statement> StatementAsync(Period period)
    {
        AccountTime();
        var session = SessionId;
        var job = LastTaskId;
        var wait = flush;
        return Task.Run(async () =>
        {
            await wait.ConfigureAwait(false);
            if (statsError) throw new InvalidDataException();
            return Book.Read(period, session, job);
        });
    }

    internal static string Total(Statement report)
    {
        if (report.Requests == 0) return AppLocale.T("Запросов не было.", "No requests yet.");
        string text = report.Estimate == 0 && report.Held > 0
            ? AppLocale.T("Стоимость неизвестна.", "Cost unknown.")
            : AppLocale.T($"По оценке {report.Estimate:0.#########} USD.", $"Estimated {report.Estimate:0.#########} USD.");
        if (report.Held > 0)
            text += AppLocale.T($" Дополнительно в резерве {report.Held:0.#########} USD.", $" Additionally held: {report.Held:0.#########} USD.");
        return text + AppLocale.T($" Запросов — {report.Requests}.", $" Requests: {report.Requests}.");
    }

    internal static string SpokenTotal(Statement report)
    {
        if (report.Requests == 0) return "Запросов не было.";
        static string Unit(decimal n, string one, string two, string many) => n % 100 is >= 11 and <= 14
            ? many : (n % 10) switch { 1 => one, >= 2 and <= 4 => two, _ => many };
        static string Money(decimal n)
        {
            if (n is > 0 and < .01m) return "меньше одного цента";
            decimal cents = decimal.Round(n * 100, MidpointRounding.AwayFromZero);
            decimal dollars = decimal.Floor(cents / 100);
            cents %= 100;
            string whole = dollars == 0 ? "" : $"{dollars:0} {Unit(dollars, "доллар", "доллара", "долларов")}";
            string change = cents == 0 ? "" : $"{cents:0} {Unit(cents, "цент", "цента", "центов")}";
            return (whole + " " + change).Trim();
        }
        var text = report.Estimate == 0 ? "Стоимость пока неизвестна." : $"По оценке, {Money(report.Estimate)}.";
        if (report.Held > 0) text += $" За запросы без полной статистики в резерве {Money(report.Held)}.";
        return text + $" Запросов — {report.Requests}.";
    }

    int budgetRevision;
    async Task BudgetStatus()
    {
        var version = ++budgetRevision;
        var session = SessionId;
        var limits = Options.Limits;
        string status = "";
        if (Active && !closed && limits != new SpendingLimits())
        {
            try
            {
                status = await Task.Run(() =>
                {
                    List<string> reached = [];
                    foreach (var (period, limit, label) in new[] {
                        (Period.Session, limits.Session, AppLocale.T("сеанс", "session")),
                        (Period.Day, limits.Day, AppLocale.T("день", "day")),
                        (Period.Month, limits.Month, AppLocale.T("месяц", "month")) })
                    {
                        if (limit == null) continue;
                        var totals = Book.Read(period, session);
                        if (totals.Estimate + totals.Held >= limit) reached.Add(label);
                    }
                    return reached.Count == 0 ? "" : AppLocale.T(
                        $"Исчерпан лимит на {string.Join(", ", reached)} с учётом резервов. Новые запросы потребуют согласия.",
                        $"Spending limit reached for {string.Join(", ", reached)} (including held). New requests require approval.");
                });
            }
            catch { status = AppLocale.T("Не удалось проверить лимиты расходов.", "Failed to check spending limits."); }
        }
        if (closed || session != SessionId || version != budgetRevision) return;
        Panel.BudgetStatus.Text = status;
        Panel.BudgetStatus.Visibility = status.Length > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    async Task<Report> CostReport(Period period)
    {
        try { return new Report(Total(await StatementAsync(period))) { LocalOnly = true }; }
        catch { return new(AppLocale.T("Не удалось проверить журнал расходов.", "Failed to read spending log.")); }
    }

    internal Func<CancellationToken, Task<IReadOnlyList<Balance>>>? SimulatedBalance { get; set; }
    internal async Task<string> BalanceAsync()
    {
        if (!Options.Cloud.Order.Contains(Model.Flash) || !Options.Cloud.Enabled)
            return AppLocale.T("Для запроса баланса сначала разрешите DeepSeek и сохраните настройки.", "Enable DeepSeek and save settings before checking balance.");
        if (isolated ? SimulatedBalance == null : !Credentials.Installed(Model.Flash))
            return AppLocale.T("Баланс недоступен.", "Balance unavailable.");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            return await Task.Run(async () =>
            {
                IReadOnlyList<Balance> result;
                if (isolated) result = await SimulatedBalance!(limit.Token);
                else
                {
                    using var connection = new ProviderConnection(Book, Options.Cloud.NetworkProxy());
                    result = await connection.DeepSeekBalance(limit.Token);
                }
                return result.Count == 0 ? AppLocale.T("Баланс недоступен.", "Balance unavailable.") :
                    "DeepSeek · " + string.Join(" · ", result.Select(b => $"{b.Amount} {b.Currency}"));
            });
        }
        catch { return AppLocale.T("Баланс недоступен.", "Balance unavailable."); }
    }
}
