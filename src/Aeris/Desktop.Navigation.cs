using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal List<IPageReader> PageReaders { get; } = [new NativePages(), new AutomationPages()];

    async Task<Report> Navigate(Job job, Navigation query, View origin)
    {
        var window = origin.Window!;
        var display = origin.Screen;
        var rules = origin.Rules;
        if (!Workspace.Visible(window)) return new(Excluded, true);
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        bool Allowed(Tool method) => Control.Valid(permit) && Screen == display && rules == Protection.Revision &&
            Native.GetForegroundWindow() == window.Handle && Workspace.Allows(window, true, method);

        Fact? landmark = null;
        bool ambiguous = false;
        if (query.Reference is { } reference)
        {
            if (!Allowed(Tool.Automation)) return new(NoTools, true);
            if (origin.Controls?.Unique(reference) is not { } item ||
                !item.Label.Equals(reference, StringComparison.OrdinalIgnoreCase) || !Workspace.At(window, item.Rect))
                return Report.NotStarted("Для выбора области нужна одна полностью видимая подпись внутри неё.");
            landmark = item;
        }
        var anchor = landmark?.Rect;

        async Task<bool> ReferenceCurrent(Tool method, bool original)
        {
            if (landmark == null) return true;
            var live = await Read(job, () => Allowed(Tool.Automation) ? Inspection.Read(window, display, job.Cancellation) : null);
            if (!Allowed(method) || live?.Unique(landmark.Label) is not { } current) return false;
            return current.Id == landmark.Id && current.Rect == landmark.Rect && current.Label == landmark.Label &&
                (!original || live.Version == origin.Controls!.Version);
        }

        async Task<ListPage?> Probe(IPageReader? reader)
        {
            var method = reader?.Method ?? Tool.Input;
            if (!Allowed(method) || anchor != null && !Allowed(Tool.Automation)) return null;
            Trace?.Invoke("list-" + method);
            if (reader != null)
            {
                var scope = new PageScope(window, display, query, anchor, () => Allowed(method), job.Cancellation);
                var match = await Read(job, () => scope.Allowed() ? reader.Read(scope) : default);
                ambiguous = match.Ambiguous;
                return match.Page is { } page && scope.Covers(page.Bounds) ? page : null;
            }
            // Only a regular vertical step supports the wheel, over a single known list.
            if (query.Edge || query.Horizontal) return null;
            if (NativePages.Region(window, display, anchor) is not { } region ||
                Native.WindowFromPoint(region.Bounds.Center) != region.Handle) return null;
            var ocr = await Ocr(job, window, "ru-RU");
            if (ocr == null || !Allowed(method) || NativePages.Region(window, display, anchor) != region) return null;
            var rows = ocr.Lines.Where(l => region.Bounds.Covers(l.Bounds) && !l.Text.Contains(Privacy.Hidden)).ToArray();
            return rows.Length == 0 ? null : new($"visual-{region.Handle}", region.Bounds, rows, null, false, false,
                WheelTarget: region.Handle);
        }

        IPageReader? selected = null;
        ListPage? page = null;
        foreach (var reader in PageReaders)
        {
            if (!Allowed(reader.Method)) continue;
            try { page = await Probe(reader); }
            catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or TimeoutException or
                System.Runtime.InteropServices.COMException) { continue; }
            if (ambiguous)
                return Report.NotStarted("Подходят несколько областей прокрутки. Нужна уникальная видимая подпись внутри одной из них.");
            if (page == null) continue;
            selected = reader;
            break;
        }
        page ??= await Probe(null);
        if (!Control.Valid(permit)) return new(Changed, true);
        if (page == null) return new(NoTools, true);
        var tool = selected?.Method ?? Tool.Input;
        if (!await ReferenceCurrent(tool, original: true)) return Report.NotStarted(Changed);
        var visited = new HashSet<(bool, string)>();
        bool down = query.Forward, mayReverse = query.Prefix != null && !page.AtStart;
        bool Reached(ListPage current) => down ? current.AtEnd : current.AtStart;
        bool Moved(ListPage before, ListPage current) =>
            before.Moved(current, down) && (!query.Edge || Reached(current));
        while (true)
        {
            job.Cancellation.ThrowIfCancellationRequested();
            if (!Allowed(tool) || !Workspace.At(window, page.Bounds)) return new(Changed, true);
            if (query.Prefix != null)
            {
                var matches = page.Rows.Where(row => query.Matches(row.Text)).ToArray();
                if (page.Hint == SearchHint.Ambiguous || matches.Length > 1)
                    return new("Есть несколько совпадений. Какое выбрать?", true);
                if (matches.Length == 1)
                {
                    var found = matches[0];
                    var check = await Probe(selected);
                    if (check == null || !page.SameRegion(check) || !check.Rows.Contains(found) || !Allowed(tool) ||
                        !page.Bounds.Covers(found.Bounds) || !Workspace.At(window, found.Bounds)) return new(Changed, true);
                    Illustrate(found.Bounds, Short(query.Prefix, 55), false);
                    Trace?.Invoke("verified");
                    return Report.Confirmed($"Нашёл строку «{query.Prefix}».");
                }
                if (page.Hint is SearchHint.Above or SearchHint.Below) down = page.Hint == SearchHint.Below;
                else if (down && page.AtEnd && mayReverse) { down = false; mayReverse = false; }
            }
            if (page.Hint == SearchHint.Missing || Reached(page))
                return query.Prefix == null ? Report.Already(ScrollResult(query, already: true)) :
                    new($"Не нашёл строку «{query.Prefix}» в этом списке.", true);
            if (!visited.Add((down, page.Fingerprint))) return new("Список повторяется. Уточните место поиска.", true);

            var before = page;
            bool Valid() => Allowed(tool) && Workspace.At(window, before.Bounds);
            bool sent;
            Trace?.Invoke("scroll-" + tool);
            if (!Control.Valid(permit))
            {
                // The person took over between the read and the dispatch. Re-evaluate the list
                // before doing anything, including a foreground or programmatic scroll.
                permit = await Control.WaitAsync(job, waiting: Waiting);
                Panel.Hide();
                page = await Probe(selected);
                // An unchanged viewport can acquire a different label during a
                // handoff. Its old handle and position alone cannot identify it.
                if (page == null || !before.SameRegion(page) || !await ReferenceCurrent(tool, original: false))
                    return new(Changed, true);
                if (query.Prefix == null && Moved(before, page))
                    return Report.Already(Reached(page) ? ScrollResult(query, already: true) : "Уже выполнено. Область прокручена.");
                if (query.Prefix == null && page.Fingerprint != before.Fingerprint) return new(Changed, true);
                visited.Remove((down, before.Fingerprint));
                continue;
            }
            if (before.Scroll != null)
                sent = await Read(job, () => Valid() && before.Scroll(down, Valid));
            else
                sent = tool == Tool.Input && Valid() && NativePages.Region(window, display, anchor) == (before.WheelTarget, before.Bounds) &&
                    Input.Wheel(permit, window.Handle, before.WheelTarget, before.Bounds.Center, down);
            // Even a timeout can follow a successful scroll. Never try another method without fresh evidence.
            if (tool == Tool.Input)
            {
                if (!await Settled(job, window, display, before.Bounds, Valid) && Control.Valid(permit)) return Report.Unknown;
            }
            else await Task.Delay(45, job.Cancellation);
            if (!Control.Valid(permit))
            {
                permit = await Control.WaitAsync(job, waiting: Waiting);
                Panel.Hide();
                if (!await ReferenceCurrent(tool, original: false)) return Report.Unknown;
            }
            page = await Probe(selected);
            if (!Allowed(tool) || page == null || !before.SameRegion(page)) return Report.Unknown;
            if (!Moved(before, page))
            {
                if (query.Prefix != null && page.Rows.Any(r => query.Matches(r.Text))) continue;
                if (tool == Tool.Input && sent && before.Fingerprint == page.Fingerprint)
                    return new("Видимые строки не сдвинулись. Возможно, достигнута граница списка.", true);
                return Report.Unknown;
            }
            if (query.Prefix == null)
            {
                Trace?.Invoke("verified");
                return Report.Confirmed(ScrollResult(query));
            }
        }
    }

    static string ScrollResult(Navigation query, bool already = false)
    {
        string edge = (query.Horizontal, query.Forward) switch
        {
            (true, true) => "у правого края", (true, false) => "у левого края",
            (false, true) => "в конце списка", _ => "в начале списка"
        };
        if (already) return $"Уже {edge}.";
        if (query.Edge) return $"Проверено. Область просмотра {edge}.";
        string direction = query.Horizontal ? query.Forward ? "вправо" : "влево" : query.Forward ? "вниз" : "вверх";
        return $"Проверено. Прокрутил {direction}.";
    }

    // Windows may animate one wheel notch across multiple frames. Let the displayed rows
    // settle before recognizing them or delivering another notch to the control.
    async Task<bool> Settled(Job job, AppWindow window, Display display, Box area, Func<bool> valid)
    {
        ulong? last = null;
        int equal = 0;
        long start = Environment.TickCount64;
        do
        {
            await Task.Delay(55, job.Cancellation);
            if (!valid()) return false;
            var sample = await Read<ulong?>(job, () =>
            {
                using var frame = Capture.Take(display, job.Cancellation);
                return frame?.Contains(window.Handle) == true ? frame.Stamp(area) : null;
            });
            if (sample == null || !valid()) return false;
            equal = last == sample ? equal + 1 : 0;
            if (equal >= 2) return true;
            last = sample;
        } while (Environment.TickCount64 - start < 1800);
        return false;
    }
}
