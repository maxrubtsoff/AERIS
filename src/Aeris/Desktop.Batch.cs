using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    string? batchProgress;
    sealed record Row(Operation Operation, Step Plan, FieldState? Field = null, Fact? Switch = null, bool Done = false);
    sealed record FormState(Inspection Controls, FieldState[] Fields)
    {
        public IEnumerable<(string Id, string Label, string Value, bool Enabled)> Related(string except) =>
            Controls.Elements.Where(e => e.Id != except).Select(e => (e.Id, e.Label, e.Value, e.Enabled)).OrderBy(e => e.Id);
    }

    static Row Assess(AppWindow window, FormState form, Step step, Row? original = null)
    {
        var label = Commands.Normalize(step.Target);
        Row Skip(string reason) => new(new(window.Surface, Effect.Unknown, original?.Operation.Identity ?? "",
            "", step.Target, "", "", step.Impact, reason), step);
        if (label.Length == 0) return Skip("Нет подписи");
        if (step.Action == ActionKind.Write)
        {
            var fields = form.Fields.Where(f => Commands.Normalize(f.Label) == label).ToArray();
            if (fields.Length != 1) return Skip("Поле недоступно или подпись неоднозначна");
            var field = fields[0];
            if (field.ReadOnly) return Skip("Только чтение");
            if (original != null && original.Field?.Key != field.Key) return Skip("Другое поле");
            string value = FieldState.Lines(step.Value);
            var operation = EditOperation(window, field, value, step.Impact);
            return new(operation, step, field, Done: field.Value == value);
        }

        // Restrict grouped toggles to independently named check boxes. A list index or
        // a repeated button caption alone never identifies the object being changed.
        var candidates = form.Controls.Elements.Where(f => f.Kind == "CheckBox" &&
            (original == null ? Commands.Normalize(f.Label) == label : f.Id == original.Operation.Identity)).ToArray();
        if (candidates.Length != 1) return Skip("Нет однозначного флажка");
        var fact = candidates[0];
        if (!fact.Enabled || fact.Value is not ("On" or "Off")) return Skip("Элемент недоступен");
        if (fact.Label.Contains(Privacy.Hidden) || fact.Help.Contains(Privacy.Hidden)) return Skip("Скрытые данные");
        if (Commands.Normalize(fact.Label) != label &&
            !(step.Target.Contains(" • ") && fact.Label.StartsWith(step.Target.Split(" • ")[0] + " • ", StringComparison.Ordinal)))
            return Skip("Сменился объект");
        bool on = step.Action == ActionKind.On;
        var evidence = $"{fact.Label} {fact.Help}";
        string key = Commands.Normalize(evidence);
        if (new[] { "расхождени", "не совпада", "несоответств", "mismatch", "конфликт" }.Any(key.Contains))
            return Skip("Обнаружено расхождение");
        bool posting = key.StartsWith("провести ") || key.StartsWith("post ");
        if (!posting && RiskPolicy.Review(new(window.Surface, Effect.Press, fact.Id, fact.Value, fact.Label,
            "", fact.Help)).Level == Risk.High) return Skip("Нужно отдельное согласование");
        var op = new Operation(window.Surface, posting ? Effect.Post : Effect.Write, fact.Id,
            $"{fact.Value}|{fact.Help}", $"{form.Controls.Caption} — {fact.Label}", on ? "Включить" : "Выключить",
            evidence, step.Impact);
        return new(op, step, Switch: fact, Done: on == (fact.Value == "On"));
    }

    async Task<Report> GroupActions(Job job, View view, IReadOnlyList<Step> steps)
    {
        var window = view.Window!;
        bool write = steps[0].Action == ActionKind.Write;
        var checkList = write ? null : new CheckList();
        if (!Workspace.Allows(window, true)) return new(NoTools, true);
        bool Ready() => Matches(view) && Workspace.Allows(window, true);
        async Task<FormState?> Snapshot()
        {
            if (!Ready()) return null;
            var state = await Read(job, () =>
            {
                if (!Workspace.Allows(window, true)) return null;
                var form = Inspection.Read(window, view.Screen, job.Cancellation, checkList);
                return new FormState(form, write ?
                    Fields.Read(window, Workspace, view.Screen, "", job.Cancellation, form) : []);
            });
            return Ready() ? state : null;
        }
        var initial = await Snapshot();
        if (initial == null || $"{window.Handle}/{initial.Controls.Version}" != view.State)
            return new("Состав группы изменился. Уточните список.", true);
        var rows = steps.Distinct().Select(s => Assess(window, initial, s)).ToArray();
        var duplicates = rows.GroupBy(r => Commands.Normalize(r.Plan.Target)).Where(g => g.Count() > 1)
            .SelectMany(g => g).ToHashSet();
        var pending = rows.Select(r => duplicates.Contains(r) ? r with
        {
            Operation = r.Operation with { Exception = "Несколько указаний для одного объекта" }, Done = false
        } : r).ToList();
        var details = new List<string>();
        int applied = 0, already = 0;
        bool interrupted = false, updated = false;

        while (pending.Count != 0)
        {
            var again = new List<Row>();
            var operations = new Dictionary<Operation, Row>();
            foreach (var row in pending)
            {
                if (row.Done) already++;
                else if (row.Operation.Exception != null) details.Add($"{row.Plan.Target} — {row.Operation.Exception}");
                else operations.TryAdd(row.Operation, row);
            }

            var groups = Review.Groups(job, pending.Where(r => !r.Done).Select(r => r.Operation));
            foreach (var group in groups)
            {
                string description = (updated ? "Данные изменились. " : "") +
                    $"Применить изменения? В группе — {group.Items.Count}, исключений — {group.Exceptions.Count}.";
                if (!await Ask(job, group, description))
                {
                    details.AddRange(group.Items.Select(op => $"{op.Target} — отказ"));
                    continue;
                }
                FormState? before = null;
                Row? current = null, sent = null;
                bool unexpected = false;
                async Task<(Operation Live, bool Done)> ReadRow(Operation op, CancellationToken ct)
                {
                    var state = await Snapshot();
                    ct.ThrowIfCancellationRequested();
                    if (state == null) return (op with { Exception = "Нет доступа" }, false);
                    var original = operations[op];
                    current = Assess(window, state, original.Plan, original);
                    if (sent != null && before != null)
                    {
                        unexpected = before.Controls.Caption != state.Controls.Caption ||
                            !before.Related(op.Identity).SequenceEqual(state.Related(op.Identity));
                    }
                    else before = state;
                    return (current.Done ? op : current.Operation, current.Done);
                }
                async Task<Outcome> Apply(Operation op, Permit permit)
                {
                    if (current == null || current.Operation != op || !Ready() || !Control.Valid(permit))
                        return Outcome.Blocked;
                    sent = current;
                    bool allowed() => Control.Valid(permit) && Workspace.Allows(window, true) &&
                        Native.GetForegroundWindow() == window.Handle && Screen == view.Screen;
                    bool done = await Read(job, () =>
                    {
                        if (sent.Field is { } field)
                            return Fields.Write(window, Workspace, field, FieldState.Lines(sent.Plan.Value), allowed);
                        var expected = sent.Switch!;
                        if (!allowed()) return false;
                        var live = Accessible.Read(window.Handle, view.Screen, expected.Source);
                        if (live == null || live.Key != expected.Id || live.Name != expected.Label || live.Help != expected.Help ||
                            live.Checked != (expected.Value == "On") || !Workspace.At(window, live.Rect) || !allowed()) return false;
                        return Accessible.Toggle(live, Control, permit);
                    });
                    if (!done) sent = null;
                    return done ? Outcome.Applied : Outcome.Blocked;
                }
                void Verified(Operation op)
                {
                    if (sent?.Field is { } field)
                        edits.Remember(new(window.Surface, field.Key, field.Value, FieldState.Lines(sent.Plan.Value)));
                    sent = null;
                    applied++;
                    batchProgress = $"В серии подтверждено изменений — {applied} из {rows.Length}.";
                    History.Remember(Speaker.Result, $"Проверено. {op.Target} — {op.Payload}", window.Surface);
                    Trace?.Invoke("batch-verified");
                }
                var results = await new Batch(Control, Protection).RunAsync(job, group, ReadRow, Apply, Waiting, _ => unexpected, Verified);
                job.Cancellation.ThrowIfCancellationRequested();
                foreach (var result in results)
                {
                    var row = operations[result.Step];
                    if (result.Outcome == Outcome.Changed)
                    {
                        var state = await Snapshot();
                        if (!updated && state != null)
                        {
                            again.Add(Assess(window, state, row.Plan, row));
                            continue;
                        }
                        details.Add($"{row.Plan.Target} — изменено, нужно сверить вручную");
                    }
                    if (result.Outcome == Outcome.AlreadyDone) already++;
                    if (result.Outcome == Outcome.Blocked) details.Add($"{row.Plan.Target} — нет доступа");
                    if (result.Outcome is Outcome.Unknown or Outcome.Unexpected)
                    {
                        interrupted = true;
                        details.Add(result.Outcome == Outcome.Unknown ? $"{row.Plan.Target} — результат неизвестен" :
                            $"{row.Plan.Target} — изменились связанные данные");
                    }
                }
                if (interrupted)
                {
                    details.AddRange(group.Items.Skip(results.Count).Select(item => $"{item.Target} — не начинал"));
                    break;
                }
            }
            if (interrupted) break;
            updated = true;
            pending = again;
        }
        int remaining = rows.Length - applied - already;
        var message = $"{(interrupted ? "Приостановил серию." : "Проверено.")} Изменено — {applied}. " +
            $"Уже выполнено — {already}. Не выполнено — {remaining}.";
        if (details.Count != 0) message += "\n" + string.Join("\n", details);
        return new(message, true);
    }
}
