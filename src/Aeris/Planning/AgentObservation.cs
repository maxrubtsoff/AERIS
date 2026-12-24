using System.Text;
using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        nint inspectedWindow;
        nint visualWindow;
        string? zoomRegion;
        enum FrameChange { Observation, Binding, Capture, Crop, Layers, Controls }
        sealed class UnstableFrame(FrameChange change) : Exception
        {
            internal FrameChange Change => change;
        }

        sealed record Snapshot(View View, Permit Original, Box Area, WindowPixels? Pixels, Pixel? Cursor) : IDisposable
        {
            internal Permit Permit { get; set; } = Original;
            internal Inspection? State => View.Controls;
            internal nint Focus { get; init; }
            internal long At { get; init; } = Environment.TickCount64;
            internal double ClockMs { get; init; }

            public void Dispose()
            {
                Pixels?.Dispose();
                if (View.Picture is { } picture) Array.Clear(picture.Bytes);
            }
        }

        bool Current() => !desk.closed && desk.Active && !desk.moving && desk.Control.Current == job && DialogCurrent &&
            desk.Screen == display && desk.screenRevision == location && desk.Protection.Revision == rules &&
            (Anchor != 0 ? desk.Workspace.Directed(window!, Anchor) :
                Native.GetForegroundWindow() == foreground && (window == null ||
                    window.Handle == foreground && desk.Workspace.Identify(foreground) == window && desk.Workspace.Visible(window)));

        static string StripDirtyMarker(string? title) =>
            string.IsNullOrEmpty(title) ? "" : title.Trim().TrimStart('*', '•', '●').TrimEnd('*', '•', '●').Trim();

        static bool SameDocumentTitle(string? a, string? b) =>
            string.Equals(StripDirtyMarker(a), StripDirtyMarker(b), StringComparison.Ordinal);

        bool Current(Snapshot sample) => Current() && desk.Control.Valid(sample.Permit) &&
            sample.View.Window == window && (window == null || desk.Matches(sample.View)) &&
            (sample.Pixels == null || desk.Workspace.Allows(window!, tool: Tool.Input));

        // During an active stroke/drag/type (or subsequent steps of the same series after our own edit),
        // an editor/canvas legitimately adds or clears a dirty marker ('*' / '•') in the same window's title.
        // Still require the exact same window handle, bounds, permit, rules, focus and document title.
        bool CurrentSameDocument(Snapshot sample)
        {
            if (Current(sample)) return true;
            if (!Current() || !desk.Control.Valid(sample.Permit) || sample.View.Window != window) return false;
            if (window == null) return true;
            if (sample.Pixels != null && !desk.Workspace.Allows(window, tool: Tool.Input)) return false;
            if (sample.View.Anchor != 0 || sample.View.Binding is not { } binding) return false;
            return Native.GetWindowRect(window.Handle, out var rect) && rect == binding.Bounds &&
                SameDocumentTitle(binding.Caption, Privacy.Clean(Native.Title(window.Handle))) &&
                desk.Workspace.Allows(window);
        }

        async Task<Snapshot> Observe(bool sendImage, bool needPixels = true, bool metadataOnly = false, bool forceImage = false)
        {
            // Redraws while sampling invalidate only that read. Do not spend a
            // model turn or repeat an action to obtain a coherent frame.
            for (int attempt = 0; ; attempt++)
            {
                var permit = await desk.Control.WaitAsync(job, independent: Anchor != 0, waiting: desk.Waiting);
                try { return await Sample(permit, sendImage, needPixels, metadataOnly, forceImage); }
                catch (UnstableFrame ex)
                {
                    if (!Current()) throw new ViewUnavailable();
                    desk.Trace?.Invoke("resample-" + ex.Change);
                    if (attempt >= 2) throw;
                    await Task.Delay(80 << attempt, job.Cancellation);
                }
            }
        }

        static bool NeedsImage(Inspection state, Box area)
        {
            if (area.Area == 0) return false;
            int interactive = state.Elements.Count(f => Interactive(f) && f.Enabled && area.Covers(f.Rect));
            if (interactive < 4 && state.Elements.Length < 10) return true;
            var center = area.Center;
            bool hasTextContainerAtCenter = state.Elements.Any(f =>
                f.Kind is "Document" or "Edit" or "List" or "Table" or "DataGrid" or "Tree" or "Text" &&
                f.Rect.Contains(center));
            if (hasTextContainerAtCenter) return false;
            return state.Elements.Any(f =>
                f.Kind is "Group" or "Custom" or "Image" &&
                f.Rect.Contains(center) && area.Clip(f.Rect).Area >= area.Area / 10 &&
                !state.Elements.Any(child => child != f && Interactive(child) && f.Rect.Covers(child.Rect)));
        }

        async Task<Snapshot> Sample(Permit permit, bool sendImage, bool needPixels, bool metadataOnly, bool forceImage = false)
        {
            if (!Current()) throw new ViewUnavailable();
            var app = window;
            var anchor = Anchor;
            var empty = new View(app, display, rules, "none", "Нет доступного содержимого окна.") { Anchor = anchor };
            if (metadataOnly || restrictedText || !Has(TaskAccess.View))
                return new(empty with { Text = "" }, permit, default, null, null)
                    { Focus = app == null ? 0 : Fields.FocusedChild(app.Handle), ClockMs = desk.Clocks.Clock.NowMs() };
            bool shellAllowed = desk.ShellEnabled;
            if (app == null || ShellSurface.IsShellWindow(app.Handle))
            {
                if (!shellAllowed)
                    return new(empty, permit, default, null, null) { ClockMs = desk.Clocks.Clock.NowMs() };
                var shellState = await Read(job, () =>
                {
                    var items = ShellSurface.ReadTaskbar(display, job.Cancellation)
                        .Concat(ShellSurface.ReadDesktop(display, job.Cancellation))
                        .ToArray();
                    return new Inspection("Рабочий стол и панель задач", items, $"shell/{items.Length}/{display.Handle}");
                });
                string shellText = DescribeShell(shellState, display.Bounds);
                PageImage? shellPicture = desk.Unrestricted && sendImage
                    ? await Task.Run(() => desk.Capture.CaptureMonitorImage(display, desk.Options.Vision, job.Cancellation), job.Cancellation)
                    : null;
                var shellView = new View(app, display, rules, shellState.Version, shellText, shellPicture)
                {
                    Anchor = anchor, Controls = shellState, ReadPermit = permit,
                    StatusLines = IndicatorsFromControls(shellState, display.Bounds)
                };
                return new(shellView, permit, display.Bounds, null, null) { ClockMs = desk.Clocks.Clock.NowMs() };
            }
            if (!desk.Workspace.Directed(app, anchor))
                return new(empty, permit, default, null, null) { ClockMs = desk.Clocks.Clock.NowMs() };
            if (Native.ClientArea(app.Handle) is not { } client) throw new UnstableFrame(FrameChange.Binding);
            var area = client.Clip(display.Bounds);
            if (app.PageBounds is { } page) area = area.Clip(page);
            if (area.Area == 0) return new(empty, permit, default, null, null);
            string? activeZoom = null;
            if (sendImage && zoomRegion is { } requestedZoom && ScreenPath.ParseRegion(requestedZoom) is { } zoomNorm)
            {
                var zoomed = ScreenPath.MapRegion(area, zoomNorm);
                if (zoomed.Width >= 24 && zoomed.Height >= 24)
                {
                    area = zoomed;
                    activeZoom = requestedZoom;
                }
                zoomRegion = null;
            }
            else if (desk.Options.Vision.Quality == Detail.CloseUp)
            {
                var pointer = desk.Capture.PointerAt(display);
                var center = pointer.Source == app.Surface ? new Pixel(pointer.X, pointer.Y) : area.Center;
                int width = Math.Min(960, area.Width), height = Math.Min(640, area.Height);
                var start = area.Clamp(new(center.X - width / 2, center.Y - height / 2), width, height);
                area = new(start.X, start.Y, start.X + width, start.Y + height);
            }
            var token = job.Cancellation;
            bool Allowed() => Current() && desk.Workspace.Directed(app, anchor) && desk.Control.Valid(permit) &&
                Native.ClientArea(app.Handle) == client;
            bool samePidPopups = desk.Unrestricted;
            // Overlap GDI frame capture with UIA enumeration when pixels are already known to be needed.
            bool preCapture = anchor == 0 && (sendImage && (desk.Unrestricted || forceImage || visualWindow == app.Handle) || !sendImage && needPixels) &&
                desk.Workspace.Allows(app, tool: Tool.Input);
            Task<LocalFrame?>? preFrameTask = preCapture
                ? Task.Run(() => Allowed() ? desk.Capture.Take(display, token, app, samePidPopups) : null, token)
                : null;
            desk.Trace?.Invoke("inspect-controls");
            bool hasSelection = false;
            Inspection state;
            try
            {
                state = await Read(job, () =>
                {
                    if (!Allowed()) throw new UnstableFrame(FrameChange.Observation);
                    var scan = Inspection.Read(app, display, token);
                    // Some providers instantiate their document tree on first UIA access.
                    // Give it one bounded refresh instead of sending a toolbar-only view.
                    if (inspectedWindow != app.Handle && app.Surface.Browser && !scan.Elements.Any(f => f.Kind == "Document"))
                    {
                        if (token.WaitHandle.WaitOne(130)) token.ThrowIfCancellationRequested();
                        if (!Allowed()) throw new UnstableFrame(FrameChange.Observation);
                        scan = Inspection.Read(app, display, token);
                    }
                    inspectedWindow = app.Handle;
                    hasSelection = !app.Surface.Browser && Fields.HasSelection(app, desk.Workspace, scan, token, anchor);
                    if (shellAllowed && anchor == 0 && sendImage)
                    {
                        var shellItems = ShellSurface.ReadCached(display, token);
                        if (shellItems.Length > 0)
                            scan = scan with { Elements = [.. scan.Elements, .. shellItems] };
                    }
                    return scan;
                });
            }
            catch
            {
                DisposePreFrame(preFrameTask);
                throw;
            }
            if (!Allowed()) { DisposePreFrame(preFrameTask); throw new UnstableFrame(FrameChange.Observation); }
            desk.Session.RecordWindow(app.Surface, state.Caption);
            var binding = new WindowBinding(state.Caption, Native.GetWindowRect(app.Handle, out var rect) ? rect : throw new UnstableFrame(FrameChange.Binding));
            if (!binding.Matches(app.Handle)) { DisposePreFrame(preFrameTask); throw new UnstableFrame(FrameChange.Binding); }

            bool attachImage = sendImage && (desk.Unrestricted || forceImage || visualWindow == app.Handle || NeedsImage(state, area));
            if (attachImage) visualWindow = app.Handle;
            bool capturePixels = anchor == 0 && (attachImage || !sendImage && needPixels) && desk.Workspace.Allows(app, tool: Tool.Input);
            if (!capturePixels) DisposePreFrame(preFrameTask);
            bool needOcr = state.Elements.Length < 8;
            WindowPixels? pixels = null;
            PageImage? picture = null;
            try
            {
                if (capturePixels)
                {
                    var capture = Task.Run(async () =>
                    {
                        if (!Allowed()) { DisposePreFrame(preFrameTask); throw new UnstableFrame(FrameChange.Observation); }
                        LocalFrame? frame = null;
                        if (preFrameTask != null)
                        {
                            frame = await preFrameTask.ConfigureAwait(false);
                            if (frame != null && !desk.Capture.Layout(display, app, samePidPopups).SequenceEqual(frame.Layers))
                            {
                                frame.Dispose();
                                frame = null;
                            }
                        }
                        using var activeFrame = frame ?? desk.Capture.Take(display, token, app, samePidPopups);
                        if (!Allowed()) throw new UnstableFrame(FrameChange.Observation);
                        if (activeFrame == null)
                        {
                            if (desk.Capture.Layout(display, app, samePidPopups).Length > 0) throw new UnstableFrame(FrameChange.Capture);
                            return null;
                        }
                        var crop = await WindowPixels.Read(activeFrame, app, state, area, token, runOcr: needOcr, unrestricted: desk.Unrestricted);
                        if (crop == null) return null;
                        try
                        {
                            // Discard a frame spanning a window switch, occlusion change, or bounds/title change.
                            if (!Allowed()) throw new UnstableFrame(FrameChange.Observation);
                            if (area != crop.Area) throw new UnstableFrame(FrameChange.Crop);
                            if (!desk.Capture.Layout(display, app, samePidPopups).SequenceEqual(activeFrame.Layers)) throw new UnstableFrame(FrameChange.Layers);
                            if (!binding.Matches(app.Handle)) throw new UnstableFrame(FrameChange.Binding);
                            return crop;
                        }
                        catch { crop.Dispose(); throw; }
                    }, token);
                    try { pixels = await capture.WaitAsync(TimeSpan.FromSeconds(5), token); }
                    catch
                    {
                        _ = capture.ContinueWith(t =>
                        {
                            if (t.IsCompletedSuccessfully) t.Result?.Dispose();
                            else _ = t.Exception;
                        }, TaskScheduler.Default);
                        throw;
                    }
                    if (pixels != null && attachImage)
                        picture = await Task.Run(() => pixels.Encode(desk.Options.Vision, preferJpeg: desk.Unrestricted), token);
                }
                if (!Allowed()) throw new UnstableFrame(FrameChange.Observation);
                if (!binding.Matches(app.Handle)) throw new UnstableFrame(FrameChange.Binding);
                var cursor = desk.Capture.PointerAt(display);
                var p = new Pixel(cursor.X, cursor.Y);
                Pixel? relative = cursor.Source == app.Surface && area.Contains(p) && pixels?.Visible(p) != false
                    ? ScreenPath.Relative(area, p) : null;
                string text = Describe(app, state, pixels, area);
                if (activeZoom != null)
                    text = $"Приближена область окна {activeZoom} (координаты 0..1000 относятся к этому кадру).\n" + text;
                if (hasSelection)
                    text = "В активном поле есть выделенный текст (hasSelection=true; для чтения/правки выделения доступен fragment).\n" + text;
                if (anchor != 0)
                    text = "Окно уже доступно в фоне. Действуй напрямую по имени элемента без смены фокуса. " +
                        "Только если доступных элементов недостаточно, выбери один switch с target=current.\n" + text;
                var view = new View(app, display, rules, $"{app.Handle}/{state.Version}", text, picture)
                {
                    Anchor = anchor, Controls = state, Binding = binding, ReadPermit = permit, HasSelection = hasSelection,
                    Lines = pixels?.Lines.ToArray() ?? [],
                    Rows = ScreenRow.Arrange(state.Elements.Where(f => !f.Protected && area.Covers(f.Rect) &&
                            f.Kind is "Text" or "StatusBar" && f.Label.Length > 0 &&
                            (pixels == null || pixels.Visible(f.Rect.Center)) && text.Contains(f.Label, StringComparison.Ordinal))
                        .Select(f => new Caption(f.Label, f.Rect, f.Kind)).ToList()),
                    StatusLines = IndicatorsFromControls(state, area)
                };
                return new(view, permit, area, pixels, relative) { Focus = Fields.KeyFocus(app.Handle), ClockMs = desk.Clocks.Clock.NowMs() };
            }
            catch
            {
                pixels?.Dispose();
                if (picture != null) Array.Clear(picture.Bytes);
                throw;
            }
        }

        static void DisposePreFrame(Task<LocalFrame?>? task)
        {
            if (task == null) return;
            _ = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result?.Dispose();
                else _ = t.Exception;
            }, TaskScheduler.Default);
        }

        static string[] IndicatorsFromControls(Inspection state, Box area) =>
            [.. state.Elements.Where(f => !f.Protected && area.Covers(f.Rect) && f.Kind is "Text" or "StatusBar" or "TabItem")
                .Select(f => f.Label)];

        string Describe(AppWindow app, Inspection state, WindowPixels? pixels, Box area, bool interactiveOnly = false)
        {
            var text = new StringBuilder(ProtectedScreen.Clean(app.Surface.App))
                .Append(" · ").AppendLine(ProtectedScreen.Clean(state.Caption));
            int textBudget = desk.Unrestricted ? 13000 : 10500;
            void Row(string role, Box box, string label, string value)
            {
                if (text.Length > textBudget || !area.Contains(box.Center) ||
                    string.IsNullOrWhiteSpace(label + value) && !role.Contains('@') && !role.Contains('#') || ProtectedScreen.Clean(label + " " + value) == Privacy.Hidden)
                    return;
                var center = ScreenPath.Relative(area, box.Center);
                text.Append(center.X).Append(',').Append(center.Y).Append(' ').Append(role);
                if (area.Covers(box) && box.Area >= area.Area / 100)
                {
                    var start = ScreenPath.Relative(area, new(box.Left, box.Top));
                    var end = ScreenPath.Relative(area, new(box.Right - 1, box.Bottom - 1));
                    text.Append(" bounds=").Append(start.X).Append(',').Append(start.Y)
                        .Append("..").Append(end.X).Append(',').Append(end.Y);
                }
                text.Append(" | ").Append(Short(label, 180));
                if (value.Length > 0) text.Append(" | ").Append(Short(value, role.StartsWith("Document ", StringComparison.Ordinal) ? 800 : 260));
                text.AppendLine();
            }
            static bool IsShellFact(Fact f) => f.Overlay is "taskbar" or "desktop" or "desktop-covered";
            static int Priority(Fact f) => f.Overlay is "menu" or "dialog" && Interactive(f) && f.Enabled ? 0 :
                f.Focused ? 1 :
                !IsShellFact(f) && Interactive(f) && f.Enabled ? 2 :
                !IsShellFact(f) && (f.Kind is "StatusBar" or "HeaderItem" or "Group" or "GroupBox" || f.Kind == "Text" && f.Label.Length <= 100) ? 3 : 4;
            foreach (var f in state.Elements.Where(e => !IsShellFact(e)).OrderBy(Priority))
            {
                bool editableDocument = f.Kind == "Document" && !app.Surface.Browser;
                if (interactiveOnly && !Interactive(f) && !editableDocument || f.Protected || f.Help.Contains(Privacy.Hidden) ||
                    !(desk.Unrestricted ? area.Contains(f.Rect.Center) : area.Covers(f.Rect)) ||
                    pixels != null && !pixels.Visible(f.Rect.Center) && f.Kind is not ("Edit" or "Document")) continue;
                string role = f.Enabled ? f.Kind : f.Kind + " disabled";
                if ((Interactive(f) || editableDocument) && f.Enabled)
                {
                    role += " " + state.AssignShortRef(f);
                    if (f.Overlay == "menu") role += " (в открытом меню)";
                    else if (f.Overlay == "dialog") role += " (в открытом диалоге)";
                    if (f.Selectable) role += " selectable";
                    if (f.Focused) role += " focused";
                    if (f.Kind is "Edit" or "Document") role += f.Value.Length == 0 ? " empty" : " filled";
                    var group = state.Elements.Where(g => !IsShellFact(g) && g.Kind is "Group" or "GroupBox" && !g.Protected &&
                        g.Label.Length > 0 && area.Covers(g.Rect) && g.Rect.Covers(f.Rect) && g.Rect.Area > f.Rect.Area &&
                        ProtectedScreen.Clean(g.Label) != Privacy.Hidden)
                        .MinBy(g => g.Rect.Area);
                    if (group != null) role += " [" + Short(group.Label, 60) + "]";
                }
                if (f.Checked != null) role += f.Checked.Value ? " checked" : " unchecked";
                if (f.Selected != null) role += f.Selected.Value ? " selected" : " unselected";
                string safeValue = f.Kind == "Hyperlink" || f.Checked.HasValue ? "" :
                    f.Kind is "Edit" or "ComboBox" or "Document"
                        ? (!Privacy.SensitiveField(f.Label + " " + f.Help) && Privacy.Clean(f.Value) == f.Value ? f.Value : "")
                        : f.Value;
                Row(role, f.Rect, f.Label, safeValue);
            }
            if (!interactiveOnly)
            {
                AppendShellRows(text, state, display.Bounds, includeAllDesktop: false);
                var others = desk.OpenWindowSummaries(app.Handle);
                if (others.Length > 0 && text.Length < 10200)
                    text.Append("Другие окна: ").AppendLine(string.Join("; ", others));
            }
            if (pixels != null && !interactiveOnly)
                foreach (var line in pixels.Lines)
                    if (!state.Elements.Any(f => f.Label == line.Text && f.Rect.Overlaps(line.Bounds)))
                        Row("OCR", line.Bounds, line.Text, "");
            return desk.HideLocalPaths(text.ToString());
        }

        string DescribeShell(Inspection state, Box monitor)
        {
            var text = new StringBuilder("Windows · Рабочий стол и панель задач\n");
            AppendShellRows(text, state, monitor, includeAllDesktop: true);
            var others = desk.OpenWindowSummaries(window?.Handle ?? 0);
            if (others.Length > 0 && text.Length < 10200)
                text.Append("Открытые окна: ").AppendLine(string.Join("; ", others));
            return desk.HideLocalPaths(text.ToString());
        }

        void AppendShellRows(StringBuilder text, Inspection state, Box monitor, bool includeAllDesktop)
        {
            var goalTerms = Conversation.Terms(goal).Where(t => t.Length >= 3).ToArray();
            bool MatchesGoal(string label)
            {
                if (goalTerms.Length == 0) return false;
                var norm = Commands.Normalize(label);
                return goalTerms.Any(t => norm.Contains(t, StringComparison.Ordinal) ||
                    t.Length >= 4 && norm.Contains(t[..Math.Min(t.Length, 4)], StringComparison.Ordinal));
            }
            var taskbar = state.Elements.Where(f => f.Overlay == "taskbar" && f.Enabled && !f.Protected && monitor.Covers(f.Rect))
                .OrderByDescending(f => MatchesGoal(f.Label)).Take(40).ToArray();
            var desktop = state.Elements.Where(f => f.Overlay is "desktop" or "desktop-covered" && !f.Protected && monitor.Covers(f.Rect))
                .Where(f => includeAllDesktop || f.Overlay == "desktop" || MatchesGoal(f.Label))
                .OrderByDescending(f => MatchesGoal(f.Label))
                .ThenBy(f => f.Overlay == "desktop" ? 0 : 1)
                .Take(includeAllDesktop ? 90 : 25).ToArray();
            void ShellRow(Fact f, string zone)
            {
                if (text.Length > 10200) return;
                var center = ScreenPath.Relative(monitor, f.Rect.Center);
                var tag = state.AssignShortRef(f);
                text.Append(center.X).Append(',').Append(center.Y).Append(' ')
                    .Append(f.Kind).Append(' ').Append(tag).Append(' ').Append(zone)
                    .Append(" | ").AppendLine(Short(f.Label, 140));
            }
            foreach (var f in taskbar) ShellRow(f, "(панель задач)");
            foreach (var f in desktop) ShellRow(f, f.Overlay == "desktop" ? "(рабочий стол)" : "(рабочий стол, под окном)");
        }

        string DuringSpeech(Snapshot view)
        {
            if (speech == null || speech.Display != display || speech.Revision != location || speech.Rules != rules ||
                window == null || view.State == null || speech.Through <= speech.From || acted) return "";
            var context = new StringBuilder();
            var memory = desk.Observer.Memory;
            foreach (var word in words ?? [])
            {
                var time = word.Start + (word.End - word.Start) / 2;
                if (time < speech.From || time > speech.Through || context.Length > 750 ||
                    memory.At(time, display.Handle) is not { } p || p.Source != window.Surface || time - p.Time > 250 ||
                    !desk.AtRecordedPoint(p, window) || !ScreenQuote.Contains(goal, word.Text)) continue;
                var at = new Pixel(p.X, p.Y);
                if (!view.Area.Contains(at) || view.Pixels?.Visible(at) == false) continue;
                var point = ScreenPath.Relative(view.Area, at);
                context.Append(Short(word.Text, 48)).Append(" @").Append(point.X).Append(',').Append(point.Y).AppendLine();
            }
            var changed = memory.Appeared(speech.From, speech.Through, display.Handle, window.Surface);
            foreach (var status in StatusEvidence.ForPrompt(changed, view.View.Text))
                context.Append(" + ").AppendLine(status);
            return context.ToString();
        }
    }
}
