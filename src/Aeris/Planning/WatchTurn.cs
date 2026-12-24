using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        static bool CanWatch(View view) => view is { Window: not null, Controls: not null, Page: null };

        static bool? Satisfied(Fact fact, WatchedState state) => state switch
        {
            // UIA can borrow the nearest caption as the accessible name of a
            // list or an editor. That name is not a second rendered message.
            WatchedState.Visible => fact.Kind is "Text" or "StatusBar" ? true : null,
            WatchedState.Enabled => fact.Kind is "Text" or "StatusBar" ? null : fact.Enabled,
            WatchedState.Selected => fact.Selected,
            WatchedState.Checked => fact.Checked,
            WatchedState.Unchecked => !fact.Checked,
            _ => null
        };

        static (string Waiting, string Result) DescribeWatch(string label, WatchedState state) => state switch
        {
            WatchedState.Visible => ($"Жду появления надписи «{label}».", $"Вижу надпись «{label}»."),
            WatchedState.Enabled => ($"Жду, когда станет доступен элемент «{label}».", $"Элемент «{label}» доступен."),
            WatchedState.Selected => ($"Жду выбора «{label}».", $"Выбран пункт «{label}»."),
            WatchedState.Checked => ($"Жду установки флажка «{label}».", $"Флажок «{label}» установлен."),
            WatchedState.Unchecked => ($"Жду снятия флажка «{label}».", $"Флажок «{label}» снят."),
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };

        static (Fact? Ready, Report? Issue) CheckCondition(Inspection live, string label, WatchedState state)
        {
            var named = live.Elements.Where(f => !f.Protected &&
                string.Equals(f.Label, label, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (named.Length == 0) return default;
            var observations = named.Select(f => (Fact: f, Ready: Satisfied(f, state))).Where(p => p.Ready.HasValue);
            return observations.Take(2).ToArray() switch
            {
                [] => (null, new("Окно не сообщает нужное свойство этого элемента. Что проверить?", true)),
                [{ Ready: true } item] => (item.Fact, null),
                [_] => default,
                _ => (null, new("Вижу несколько элементов с такой подписью. Какой нужен?", true))
            };
        }

        // Observe locally without taking input from the user. An image change
        // wakes the UIA reader, but is never evidence that a condition is true.
        async Task<Report?> WatchTurn(Step step, View view)
        {
            if (!CanWatch(view) || view.Window is not { } window || view.Controls is not { } initial ||
                step.Watch is not { } condition)
                return new("Для наблюдения назовите точную подпись в доступном окне.", true);
            if (!progress.TryStart(step, view.State))
                return new("Это условие уже проверено. Что сделать дальше?", true);

            var generation = desk.screenRevision;
            var ct = job.Cancellation;
            var description = DescribeWatch(desk.HideLocalPaths(step.Target), condition);
            bool Allowed() => generation == desk.screenRevision && desk.Matches(view) && desk.Workspace.Allows(window) &&
                initial.Caption == Privacy.Clean(Native.Title(window.Handle));
            var unavailable = new Report("Окно или доступ изменились. Наблюдение прекращено.", true);
            if (!Allowed()) return unavailable;
            desk.Message(description.Waiting);
            desk.Trace?.Invoke("watch-start");
            string? found = null;
            long revision = -1, nextRead = 0, priorPermit = -1;
            while (true)
            {
                var permit = await desk.Control.WaitAsync(job, independent: true);
                if (!Allowed()) return unavailable;
                if (priorPermit != permit.Revision)
                {
                    priorPermit = permit.Revision;
                    revision = -1;
                    found = null;
                }
                long current = desk.Observer.Changes;
                // Some state changes do not affect the sampled pixels.
                // Recheck periodically even in a completely still window.
                if (found != null || current != revision || Environment.TickCount64 >= nextRead)
                {
                    revision = current;
                    nextRead = Environment.TickCount64 + 1000;
                    var reading = Read(job, () => Allowed() ? Inspection.Read(window, view.Screen, ct) : null);
                    desk.Trace?.Invoke("watch-reading");
                    var live = await reading;
                    ct.ThrowIfCancellationRequested();
                    if (live == null || !Allowed() || live.Caption != initial.Caption) return unavailable;
                    if (!desk.Control.Valid(permit))
                    {
                        found = null;
                        revision = -1;
                        continue;
                    }
                    desk.Trace?.Invoke("watch-read");
                    var (fact, issue) = CheckCondition(live, step.Target, condition);
                    if (issue != null) return issue;
                    if (fact != null && desk.Workspace.At(window, fact.Rect))
                    {
                        if (found == fact.Id)
                        {
                            desk.Trace?.Invoke("verified");
                            last = description.Result;
                            if (step.Complete) return Report.Confirmed(last) with { Speak = true };
                            verified++;
                            desk.History.Remember(Speaker.Result, last, window.Surface);
                            return null;
                        }
                        found = fact.Id;
                        desk.Trace?.Invoke("watch-match");
                    }
                    else found = null;
                }
                int fps = desk.Options.Vision.Fps(true);
                await Task.Delay(Math.Max(100, (1000 + fps - 1) / fps), ct);
            }
        }
    }
}
