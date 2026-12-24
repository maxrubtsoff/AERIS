using Aeris.Core;
using Aeris.Web;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // One approval can cover navigation by the four unmodified direction keys
    // on a single page for one task. It never authorizes other input or a URL.
    sealed class PageNavigation(Desktop desk, Job job, string goal)
    {
        sealed record Binding(AppWindow Tab, string Source, Box Area, long Screen, long Rules);
        Binding? approved;
        string? observed;
        string[] initial = [];
        internal int Sent { get; private set; }
        internal string Last { get; private set; } = "";

        static string Symbol(Direction key) => key switch
        {
            Direction.Left => "←", Direction.Right => "→", Direction.Up => "↑", Direction.Down => "↓",
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

        Binding Identity(Viewport page) => new(page.Window, page.Address.AbsoluteUri, page.Bounds,
            desk.screenRevision, desk.Protection.Revision);

        bool Allowed(View view) => view.Page is { Plain: true } page && desk.Matches(view) &&
            desk.CanReadPage(page.Window) && desk.Workspace.Allows(page.Window, true, Tool.Input);

        Operation Operation(View view, Step step, string key, bool series)
        {
            var window = view.Page!.Window;
            string keys = series ? "← ↑ → ↓ по одной до завершения поручения" : key + " один раз";
            string text = $"Страница {window.Surface.Site}. Только текущая вкладка.\nПоручение\n{goal}\n" +
                $"Клавиши {keys}. Без сочетаний.\nСтраница сама обрабатывает нажатия. «Стоп» прервёт управление.";
            return new(window.Surface, Effect.Press, window.Surface.Tab!, view.State,
                "Управление стрелками", text, view.Text, step.Impact);
        }

        internal async Task<Report?> Press(Step step, View view)
        {
            if (!Allowed(view) || PageKeys.Parse(step.Target) is not { } direction)
                return new("Для стрелок нужны активная страница, доступ к ней и разрешение на ввод.", true);
            var original = view.Page!;
            var target = Identity(original);
            string key = Symbol(direction);
            if (Sent > 0 && step.Value != "series") return new("Для завершения сверим результат на странице.", true);
            bool series = step.Value == "series" && step.Impact.LowRiskEstimate &&
                !RiskPolicy.MayChangeData(view.Text);
            bool reuse = series && approved == target && observed == view.State;
            if (!reuse)
            {
                approved = null;
                var operation = Operation(view, step, key, series);
                var review = Review.Groups(job, [operation]).Single();
                if (!await desk.Ask(job, review, series ? "Разрешить управление стрелками до результата?" :
                    $"Нажать {key} один раз?")) return Report.Cancelled;
                if (!review.Consume(job, operation)) return new(Changed, true);
            }
            var pass = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            if (!Allowed(view) || target != Identity(original)) return new(Changed, true);
            var browser = desk.Browsers.FirstOrDefault(b => b.Handle == original.Window.Handle);
            if (browser?.Current is not { } tab || tab.Id != original.Window.Surface.Tab) throw new PageUnavailable();
            if (!reuse && !tab.Web.IsKeyboardFocusWithin)
            {
                tab.Web.Focus();
                await Task.Delay(32, job.Cancellation);
            }
            var live = await desk.ExaminePage(job, original.Window);
            var child = Fields.FocusedChild(original.Window.Handle);
            if (live.State != view.State || live.Page == null || target != Identity(live.Page) || !Allowed(live))
                return new(Changed, true);
            if (!live.Page.Focused || child == 0) return new("Выберите содержимое вкладки. Стрелка не нажата.", true);
            if (Sent == 0) initial = live.Lines.Select(x => x.Text).ToArray();
            if (series) approved = target;
            desk.Trace?.Invoke("arrow-ready");
            if (!Allowed(live) || browser.Current != tab || !browser.Ready || target != Identity(live.Page))
                return new(Changed, true);
            if (!desk.Input.Arrow(pass, original.Window.Handle, child, direction)) return Report.Unknown;
            Sent++;
            desk.Trace?.Invoke("arrow-pressed");
            var next = await ObserveChange(live, target, pass);
            if (next == null) return Report.Unknown;
            observed = next.State;
            var status = StatusEvidence.Confirm(step.Expect, live.Lines.Select(x => x.Text), next.Lines.Select(x => x.Text));
            if (step.Value == "once")
            {
                if (step.Expect.Length > 0 && status == null || next.State == live.State) return Report.Unknown;
                return Report.Confirmed(status != null ? $"Проверено. На странице «{status}»." :
                    $"Нажал {key}. Видимое содержимое страницы изменилось.");
            }
            Last = $"Нажатий в этом поручении {Sent}. Последняя стрелка {key}. " + (next.State == live.State
                ? "Видимых изменений нет. Не повторяй это направление в текущем состоянии."
                : "Содержимое изменилось. Проверь достижение цели по новой схеме.");
            desk.Trace?.Invoke(next.State == live.State ? "arrow-unchanged" : "arrow-observed");
            return null;
        }

        async Task<View?> ObserveChange(View before, Binding target, Permit pass)
        {
            var until = Environment.TickCount64 + 750;
            string? last = null;
            while (true)
            {
                await Task.Delay(32, job.Cancellation);
                if (!desk.Control.Valid(pass))
                {
                    approved = null;
                    pass = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                    last = null;
                    until = Environment.TickCount64 + 750;
                }
                if (!Allowed(before)) return null;
                var next = await desk.ExaminePage(job, target.Tab);
                if (!desk.Control.Valid(pass)) continue;
                if (next.Page is not { Focused: true } page || target != Identity(page) || !Allowed(next)) return null;
                if (next.State == last && (last != before.State || Environment.TickCount64 >= until)) return next;
                if (Environment.TickCount64 > until + 3000) return null;
                last = next.State;
            }
        }

        internal Report Finish(Step step, View view)
        {
            if (!Allowed(view) || observed != view.State) return new(Changed, true);
            string? proof = StatusEvidence.Confirm(step.Target, initial, view.Lines.Select(l => l.Text));
            return proof == null ? new("Новое подтверждение цели на странице не найдено.", true)
                : Report.Confirmed($"На странице появилось «{proof}». Нажатий стрелок — {Sent}.", proof);
        }
    }
}
