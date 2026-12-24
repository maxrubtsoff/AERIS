using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        bool CanCompareSources => !acted && preparedSelection == null && dialog == null &&
            desk.Options.Tools.Contains(Tool.Integration) && desk.Options.Tools.Contains(Tool.Automation);

        static readonly Report SourcesChanged =
            new("Не удалось сверить источники. Проверьте доступ, активную вкладку и видимые подписи.", true);

        static readonly Report TooManySources =
            new("Слишком много данных для одной сверки. Как сузить выбор?", true);

        static bool Fits(SourceNote[] notes) => notes.Sum(n => (long)n.Text.Length) <= 12000;

        async Task<Report> CompareSources(Step request, ListedWindow? active, View view, Permit permit)
        {
            if (!CanCompareSources || active == null || !SourceCatalog.CanObserve(request) ||
                !desk.Control.Valid(permit) || !desk.Matches(view) || location != desk.screenRevision ||
                SourceCatalog.Open(desk, active) is not { } catalog) return SourcesChanged;
            if (catalog.Entries.Length < 2)
                return new("Для сопоставления нужны хотя бы два доступных окна или вкладки. Какие открыть?", true);

            bool Unchanged() => location == desk.screenRevision && catalog.Unchanged(desk);
            bool Choosing() => desk.Control.Valid(permit) && Unchanged();
            var options = catalog.Entries.Select(s => s.Offer(false)).ToArray();
            if (!Fits(options)) return TooManySources;
            PlanTool[] tools = [PlanTool.Source(options.Select(o => o.Id)), ActionKind.Ask];
            var selection = await SourceDecision(options, tools, Choosing);
            if (!Choosing()) return SourcesChanged;
            if (selection?.Steps is [{ Action: ActionKind.Ask } ask])
                return Report.Narrate(ask) with { LocalOnly = true };
            if (selection == null || catalog.Choose(selection) is not { } chosen)
                return new("Какие из доступных окон или вкладок нужно сопоставить?", true);

            var operation = catalog.Proposal(chosen, desk.HideLocalPaths(goal));
            var review = Review.Groups(job, [operation]).Single();
            if (!await desk.Ask(job, review, "Прочитать эти источники и передать модели их подписи?"))
                return Report.Cancelled;
            permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            if (!Unchanged() || !review.Consume(job, catalog.Proposal(chosen, desk.HideLocalPaths(goal)))) return SourcesChanged;
            var reader = new SourceReader(desk, job, catalog, chosen, permit);
            return await CompareReadings(reader, chosen);
        }

        // The end of a read-only survey cannot switch to an actionable plan.
        // Revisit even a page whose URL is unchanged: labels may update in place.
        async Task<Report> CompareReadings(SourceReader reader, ReadSource[] sources)
        {
            var notes = await reader.Collect();
            if (notes == null) return SourcesChanged;
            bool refreshed = false, recovering = false;
            while (true)
            {
                if (!Fits(notes)) return TooManySources;
                var measures = SourceMeasures.Read(notes);
                PlanTool[] tools = measures == null ? [ActionKind.Answer, ActionKind.Ask] :
                    [ActionKind.Calculate, ActionKind.Answer, ActionKind.Ask];
                Plan? answer;
                try { answer = await SourceDecision(notes, tools, reader.Current); }
                catch (OfflineException unavailable)
                {
                    await desk.Reconnect(job, unavailable.Temporary, requireRecovery: recovering, failure: unavailable);
                    recovering = true;
                    notes = await reader.Collect();
                    if (notes == null) return SourcesChanged;
                    continue;
                }
                if (!reader.Current()) return SourcesChanged;
                if (answer?.Steps is not [{ Target.Length: 0 } step] || !tools.Any(t => t.Action == step.Action))
                    return new("Не удалось получить ответ по выбранным данным. Что нужно сопоставить?", true);
                var actual = await reader.Collect();
                if (actual == null) return SourcesChanged;
                if (actual.SequenceEqual(notes))
                {
                    desk.Trace?.Invoke("sources-checked");
                    var legend = string.Join("\n", sources.Select(s => $"{s.Id} · {s.Label}"));
                    Report result;
                    if (measures != null && step.Calculation is { } operation)
                    {
                        desk.Trace?.Invoke("sources-calculated");
                        result = Report.Calculated(measures.Describe(operation));
                    }
                    else result = Report.Narrate(step);
                    return result with
                    {
                        LocalOnly = true, Legend = legend,
                        ReadingScope = $"сверено источников — {sources.Length}"
                    };
                }
                if (refreshed) return new("Данные меняются во время сверки. Когда повторить сравнение?", true);
                desk.Trace?.Invoke("sources-refreshed");
                refreshed = true;
                notes = actual;
            }
        }

        async Task<Plan?> SourceDecision(SourceNote[] notes, PlanTool[] tools, Func<bool> current)
        {
            if (!current()) return null;
            var prompt = Plan.ToolResult(goal, tools, PlanTopic.Sources, sources: notes);
            try { return await Decide(prompt, tools, current); }
            catch (StaleView) { return null; }
        }
    }
}
