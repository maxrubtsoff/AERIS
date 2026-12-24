using System.Globalization;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    static readonly Report SelectionChanged = new("Состояние окна, поля или источника изменилось. Поле не изменил.", true);

    // Keep the original window and selection across consent, but acquire a
    // fresh permit and UI Automation objects after each interruption.
    sealed class ActiveText(Desktop desk, Job job, View view, AppWindow window, long screen, Permit permit,
        Func<bool>? stillValid = null)
    {
        readonly ViewPermission source = new(window, view.Screen, view.Rules);

        bool Current() => !desk.moving && desk.screenRevision == screen && desk.Matches(view) &&
            source.Current(desk) && desk.Workspace.Allows(window);

        internal bool Ready() => desk.Control.Valid(permit) && Current() && (stillValid?.Invoke() ?? true);

        internal Task<FieldSelection?> Probe(bool allowCaret = false) => Read(job, () => Ready()
            ? Fields.Selected(window, desk.Workspace, view.Screen, job.Cancellation, allowCaret) : null);

        internal async Task<bool> Renew()
        {
            permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            return Ready();
        }

        internal async Task<FieldSelection?> Refresh(FieldSelection selected)
        {
            if (!await Renew()) return null;
            var fresh = await Probe(selected.Fragment.Selected.Length == 0);
            return fresh != null && Ready() && selected.Same(fresh) ? fresh : null;
        }

        internal Operation Proposal(FieldSelection selected, Effect effect, string summary, Consequence impact)
        {
            var field = selected.Field;
            var fragment = selected.Fragment;
            string signature = $"{field.Tool}|{field.Bounds}|{field.NativeId}|{fragment.Start}:{fragment.End}";
            string name = desk.HideLocalPaths($"{selected.Caption} — {field.Label}");
            return new(window.Surface, effect, field.Key, signature, name, summary, selected.Caption, impact);
        }

        internal static string Caret(TextFragment range)
        {
            var before = range.Document[..range.Start];
            int column = StringInfo.ParseCombiningCharacters(before[(before.LastIndexOf('\n') + 1)..]).Length;
            return $"Строка {before.Count(c => c == '\n') + 1}, позиция {column + 1}";
        }

        internal async Task<Report> Replace(FieldSelection selected, string value, Consequence impact, string from = "")
        {
            var field = selected.Field;
            var fragment = selected.Fragment;
            var expected = fragment.Replace(value);
            if (expected == null || expected.ReplaceLineEndings("\r\n").Length > TextFragment.MaxDocument ||
                LooksLikeSharePath(value) || field.ReadOnly || !desk.Workspace.Allows(window, true, field.Tool))
                return new("Не удалось безопасно подготовить новый текст. Правку не применил.", true);
            if (expected == field.Value) return Report.Already("Текст выделения уже совпадает.");

            bool insert = fragment.Selected.Length == 0;
            string method = insert ? "Вставить текст на месте каретки?" : "Заменить выделение?";
            if (field.Tool != Tool.Integration)
                method += " Запишу поле целиком, сохранив текст по краям.";
            string summary = insert ? $"{Caret(fragment)}\nВставлю «{value}»" :
                $"Было «{fragment.Selected}»\nСтанет «{value}»";
            var edit = Proposal(selected, Effect.Replace, from + summary, impact);
            var review = Review.Groups(job, [edit]).Single();
            if (!Ready()) return SelectionChanged;
            if (!await desk.Ask(job, review, method, field.Bounds)) return Report.Cancelled;
            if (await Refresh(selected) is not { } latest || !desk.Workspace.Allows(window, true, field.Tool) ||
                !review.Consume(job, edit)) return SelectionChanged;

            desk.Trace?.Invoke("fragment-write");
            if (!await Read(job, () => Fields.ReplaceSelection(window, desk.Workspace, latest, value, expected, Ready))
                || !Current() || !desk.Workspace.Allows(window, false, field.Tool)) return Report.Unknown;
            var after = await Read(job, () => Fields.Read(window, desk.Workspace, view.Screen, field.Label, job.Cancellation));
            if (!Current() || after.SingleOrDefault(f => f.Key == field.Key) is not { } result ||
                !result.Same(field with { Value = expected })) return Report.Unknown;
            desk.edits.Remember(new(window.Surface, field.Key, field.Value, expected));
            desk.Trace?.Invoke("verified");
            return Report.Confirmed(insert ? "Проверено. Вставил текст на месте каретки, остальной текст совпадает." :
                "Проверено. Заменил только выделение, остальной текст совпадает.");
        }
    }
}
