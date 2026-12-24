using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record Fact(string Id, string Kind, string Label, string Value, Box Rect, bool Enabled,
    string Help, AutomationElement Source, bool? Checked = null, bool? Selected = null)
{
    // A reference identifies a particular control in a particular layout.
    // Never use an ordinal that could silently bind to a neighbour after a redraw.
    // Letters only. A hexadecimal prefix followed by an English state
    // such as "empty" can look like bank details to the privacy filter.
    internal const string Alphabet = "BCDFGHJLMNQRSTWX";
    internal string Reference => string.Create(11, SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Id}/{Kind}/{Rect}/{Label}")), static (text, hash) =>
    {
        text[0] = '@';
        for (int i = 0; i < 5; i++)
        {
            text[2 * i + 1] = Alphabet[hash[i] >> 4];
            text[2 * i + 2] = Alphabet[hash[i] & 15];
        }
    });
    internal bool Focused { get; init; }
    // "menu" or "dialog" when the control belongs to an open popup/menu/dialog overlay.
    internal string Overlay { get; init; } = "";
    // A local fingerprint, never included in the projection sent to the model.
    internal string? LinkVersion { get; init; }
    internal Slider? Scale { get; init; }
    internal bool? Expanded { get; init; }
    internal bool Selectable => Selected != null && Kind is "ListItem" or "TabItem" or "TreeItem" or "RadioButton";
    internal bool Protected => Label.Contains(Privacy.Hidden) || Value.Contains(Privacy.Hidden);
}
// Ordered only within one post-action observation. Never included in the model's view.
internal sealed record ProgressReading(string Id, Box Bounds, double Value);

// A field may be enumerated or recognized before its label, including when
// the label extends beyond the visible area. Share the geometry across both paths.
internal readonly record struct SensitiveLabel(Box Area, bool Column = false)
{
    internal bool Shields(Box value, double scale)
    {
        int across = Math.Max(Area.Left, value.Left) - Math.Min(Area.Right, value.Right);
        bool sameLine = value.Top < Area.Bottom && value.Bottom > Area.Top;
        if (sameLine && across <= 200 * scale) return true;
        return across < 0 && value.Top >= Area.Bottom && (Column || value.Top - Area.Bottom <= 44 * scale);
    }
}

internal sealed record Inspection(string Caption, Fact[] Elements, string Version)
{
    internal string Layout { get; init; } = "";
    internal string DocumentVersion { get; init; } = "";
    readonly Dictionary<string, Fact> shortToFact = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> refToShort = new(StringComparer.Ordinal);
    int nextShort;

    internal static bool IsShortRef(string label) =>
        label.Length is >= 2 and <= 5 && label[0] == '#' && label[1] is >= '1' and <= '9' &&
        label.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    // Extracts a leading #N token if the model appended a descriptive parenthetical like "#12 (панель задач)".
    internal static string? LeadingShortRef(string target)
    {
        if (IsShortRef(target)) return target;
        if (target.Length < 4 || target[0] != '#') return null;
        int space = target.IndexOf(' ');
        if (space < 2 || space > 5) return null;
        var head = target[..space];
        var tail = target.AsSpan(space + 1).Trim();
        return IsShortRef(head) && tail.Length >= 2 && tail[0] == '(' && tail[^1] == ')' ? head : null;
    }

    // Assigns a compact #1..#N handle scoped strictly to this Inspection snapshot.
    // Keyed by Fact.Reference (never raw RuntimeId, which can be empty or duplicated).
    internal string AssignShortRef(Fact fact)
    {
        var key = fact.Reference;
        if (refToShort.TryGetValue(key, out var existing)) return existing;
        string tag = "#" + (++nextShort);
        shortToFact[tag] = fact;
        refToShort[key] = tag;
        return tag;
    }

    internal string? ResolveShortRef(string target) =>
        LeadingShortRef(target) is { } tag && shortToFact.TryGetValue(tag, out var fact) ? fact.Reference : null;

    internal string? ShortRefOf(Fact fact) =>
        refToShort.TryGetValue(fact.Reference, out var tag) ? tag : null;

    internal bool ContainsRenderedRef(string renderedText, Fact fact) =>
        renderedText.Contains(fact.Reference, StringComparison.Ordinal) ||
        ShortRefOf(fact) is { } tag && renderedText.Contains(tag, StringComparison.Ordinal);

    internal string? LinkIdentity(string label, string? elementId = null)
    {
        if (DocumentVersion.Length == 0) return null;
        var name = Commands.Normalize(label);
        if (name.Length == 0) return null;
        var links = Elements.Where(f => Commands.Normalize(f.Label) == name).ToArray();
        if (links.Where(f => f.Kind == "Hyperlink").Take(2).ToArray() is not
            [{ Enabled: true, LinkVersion: { } key } link] || link.Label.Contains(Privacy.Hidden) ||
            elementId != null && link.Id != elementId ||
            links.Any(f => f != link && (f.Kind != "Text" || !link.Rect.Covers(f.Rect)))) return null;
        return DocumentVersion + "." + key;
    }
    internal bool HasProgress { get; init; }
    internal ProgressReading? Progress { get; init; }

    internal Fact? Unique(string label)
    {
        string key = Commands.Normalize(label);
        if (key.Length == 0) return null;
        var matches = Elements.Where(f => Commands.Normalize(f.Label) == key).Take(2).ToArray();
        return matches is [{ Enabled: true, Protected: false } fact] ? fact : null;
    }

    // A control may expose its title again as a nested text node.
    // Never collapse separate controls with the same label into one.
    internal static Fact? ControlWithCaption(IEnumerable<Fact> matches)
    {
        using var items = matches.GetEnumerator();
        if (!items.MoveNext() || items.Current is not { Enabled: true, Protected: false } control) return null;
        while (items.MoveNext())
            if (items.Current is not { Kind: "Text", Protected: false } title || !control.Rect.Covers(title.Rect))
                return null;
        return control;
    }

    internal static bool IsReference(string label) => label.Length == 11 && label[0] == '@' &&
        label.AsSpan(1).IndexOfAnyExcept(Fact.Alphabet + "bcdfghjlmnqrstwx") < 0;

    internal Fact? Choice(string label)
    {
        if (IsShortRef(label))
            return shortToFact.TryGetValue(label, out var mapped) && mapped.Enabled && !mapped.Protected &&
                !mapped.Help.Contains(Privacy.Hidden) ? mapped : null;
        if (IsReference(label))
            return Elements.Where(f => f.Reference.Equals(label, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray()
                is [{ Enabled: true, Protected: false } fact] && !fact.Help.Contains(Privacy.Hidden) ? fact : null;
        string key = Commands.Normalize(label);
        return key.Length == 0 ? null : ControlWithCaption(Elements.Where(f => Commands.Normalize(f.Label) == key));
    }

    // A ticker elsewhere is irrelevant to a uniquely identified, reversible control.
    // Preserve the document, selection, fields and nearby context, including row labels.
    internal bool SameControl(Inspection next, Step step)
    {
        if (step.Compared || !step.Impact.LowRiskEstimate || step.Action is not
            (ActionKind.Click or ActionKind.Point or ActionKind.Select or ActionKind.On or ActionKind.Off) ||
            Caption != next.Caption || DocumentVersion != next.DocumentVersion ||
            Choice(step.Target) is not { } a || next.Choice(step.Target) is not { } b ||
            a.Id != b.Id || a.Kind != b.Kind || a.Label != b.Label || a.Help != b.Help ||
            a.Value != b.Value || a.LinkVersion != b.LinkVersion || a.Checked != b.Checked || a.Selected != b.Selected ||
            RiskPolicy.MayChangeData(a.Label + " " + a.Help) || Scope.Sending(a.Label) ||
            RiskPolicy.Button(a.Label, a.Checked != null) == Effect.Unknown) return false;
        static IEnumerable<string> Context(Inspection state, Fact target) =>
            state.Elements.Where(f => f.Id != target.Id && (f.Protected || f.Selected == true ||
                f.Kind is "Document" or "Edit" or "ComboBox" ||
                f.Rect.Top < target.Rect.Bottom && f.Rect.Bottom > target.Rect.Top))
                .Select(f => $"{f.Id}/{f.Kind}/{f.Label.Length}:{f.Label}/{f.Value}/{f.Selected}/{f.Enabled}");
        return Context(this, a).SequenceEqual(Context(next, b));
    }

    internal Target? Find(nint handle, string label)
    {
        if (IsReference(label) || IsShortRef(label)) return Choice(label) is { } hit ? AsTarget(handle, hit) : null;
        var key = Commands.Normalize(label);
        if (key.Length == 0 || key == Commands.Normalize(Privacy.Hidden)) return null;
        Target? found = null;
        foreach (var fact in Elements)
        {
            if (Commands.Normalize(fact.Label) != key || fact.Label.Contains(Privacy.Hidden)) continue;
            if (found != null && found.Rect.Covers(fact.Rect)) continue;
            if (found != null) throw new InvalidOperationException("Есть несколько совпадений.");
            found = AsTarget(handle, fact);
        }
        return found;
    }

    internal static Target AsTarget(nint handle, Fact fact) => new(handle, fact.Id, fact.Label, fact.Rect,
        fact.Checked, fact.Help, fact.Source);

    internal string Context => string.Join("\n", Elements.Where(x => x.Kind is "Edit" or "Document" or "Text" or "ListItem" or "ComboBox")
        .OrderBy(x => x.Kind is "Edit" or "Document" or "ComboBox" ? 0 : x.Kind == "Text" ? 1 : 2)
        .Select(x => $"{x.Label} {x.Value}".Trim()).Where(x => x.Length > 0).Distinct());
    internal string Relevant => string.Join("\n", Elements.Where(x => x.Kind is "Edit" or "Document" or "ComboBox" ||
            x.Selected == true || x.Kind == "Text" && x.Label.Length > 0)
        .OrderBy(x => x.Kind == "Text" ? 1 : 0)
        .Select(x => $"{x.Label}  {x.Value}".Trim()).Where(x => x.Length > 0).Distinct());

    static void Add(StringBuilder b, string s) => b.Append(s.Length).Append('/').Append(s);
    static string Digest(StringBuilder text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));

    static string Size(string s, int max) => s.Length > max ? s[..max] + "…" : s;

    internal static Inspection Read(AppWindow window, Display screen, CancellationToken ct, CheckList? list = null,
        bool measureProgress = false)
    {
        ct.ThrowIfCancellationRequested();
        var caption = Native.Title(window.Handle);
        var signature = new StringBuilder();
        var layout = new StringBuilder();
        Add(signature, caption);
        var document = new StringBuilder();
        Add(document, caption);
        var request = new CacheRequest();
        foreach (var prop in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.IsEnabledProperty,
            AutomationElement.BoundingRectangleProperty, AutomationElement.RuntimeIdProperty, ValuePattern.ValueProperty,
            AutomationElement.HasKeyboardFocusProperty,
            TogglePattern.ToggleStateProperty, SelectionItemPattern.IsSelectedProperty, AutomationElement.HelpTextProperty,
            ExpandCollapsePattern.ExpandCollapseStateProperty, AutomationElement.IsInvokePatternAvailableProperty,
            AutomationElement.IsSelectionItemPatternAvailableProperty })
            request.Add(prop);
        if (measureProgress) request.Add(RangeValuePattern.ValueProperty);
        if (list != null)
            foreach (var prop in new[] { AutomationElement.IsPasswordProperty, AutomationElement.IsControlElementProperty,
                AutomationElement.IsOffscreenProperty, AutomationElement.NativeWindowHandleProperty })
                request.Add(prop);
        var content = window.PageBounds ?? Native.ClientArea(window.Handle);
        if (content is not { } area) return new("", [], "");
        var region = area.Clip(screen.Bounds);
        if (region.Area == 0) return new("", [], "");
        var filter = new AndCondition(new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsPasswordProperty, false),
            new PropertyCondition(AutomationElement.IsControlElementProperty, true),
            new NotCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TitleBar)));
        var facts = new List<Fact>();
        var items = list?.Refresh(window, screen, request, ct);
        if (items == null)
        {
            try
            {
                var root = AutomationElement.FromHandle(window.WebContent ?? window.Handle);
                if (root == null) return new(Privacy.Clean(caption), [], $"visual/{window.Handle}/{Environment.TickCount64}");
                using (request.Activate()) items = root.FindAll(TreeScope.Descendants, filter)?.Cast<AutomationElement>().ToArray() ?? [];
                list?.Remember(window, screen, items);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                return new(Privacy.Clean(caption), [], $"visual/{window.Handle}/{Environment.TickCount64}");
            }
        }
        bool protectNext = false, hasProgress = false;
        ProgressReading? progress = null;
        var sensitiveLabels = new List<SensitiveLabel>();
        var menuBoxes = new List<Box>();
        var dialogBoxes = new List<Box>();
        foreach (AutomationElement item in items)
        {
            if (item == null) continue;
            ct.ThrowIfCancellationRequested();
            try
            {
                var rect = item.Cached.BoundingRectangle;
                if (rect.IsEmpty) continue;
                var box = new Box((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
                if (box.Area == 0 || !region.Overlaps(box)) continue;
                var progName = item.Cached.ControlType?.ProgrammaticName;
                if (string.IsNullOrEmpty(progName)) continue;
                var kind = progName.Split('.')[^1];
                if (kind == "Menu")
                {
                    if (region.Covers(box)) menuBoxes.Add(box);
                    continue;
                }
                if (kind == "Window")
                {
                    if (region.Covers(box) && box.Area < region.Area * 9 / 10) dialogBoxes.Add(box);
                    continue;
                }
                if (kind is "TitleBar" or "ScrollBar" or "Thumb" or "Pane") continue;
                if (kind == "ToolBar")
                {
                    // Keep named toolbars (e.g. Explorer/File Dialog address bars like "Адрес: C:\...") as read-only context.
                    if (string.IsNullOrWhiteSpace(item.Cached.Name)) continue;
                    kind = "StatusBar";
                }
                bool captionKind = kind is "Text" or "HeaderItem" or "Custom";
                bool inside = region.Covers(box) || !captionKind && region.Contains(box.Center);
                if (!inside && !captionKind) continue;
                string label = item.Cached.Name ?? "";
                bool sensitive = Privacy.SensitiveField(label);
                if (sensitive && captionKind) sensitiveLabels.Add(new(region.Clip(box), kind == "HeaderItem"));
                // UIA can keep exactly the same tree when cells are rearranged.
                // Include the local positions used to group rows and mask nearby
                // values. Moving the whole window preserves these relationships.
                if (inside || sensitive && captionKind)
                    layout.Append(box.Left - area.Left).Append(',').Append(box.Top - area.Top).Append(',')
                        .Append(box.Width).Append(',').Append(box.Height).Append('|');
                if (!inside) continue;
                var value = item.GetCachedPropertyValue(ValuePattern.ValueProperty, true) as string ?? "";
                if (value.Length == 0 && kind == "Document" && !window.Surface.Browser && !sensitive && !protectNext &&
                    !Privacy.SensitiveField(label) && item.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern) &&
                    textPattern is TextPattern tp && tp.DocumentRange is { } docRange)
                {
                    var textValue = docRange.GetText(1500) ?? "";
                    if (textValue.Length > 0 && Privacy.Clean(textValue) == textValue && !textValue.Contains(Privacy.Hidden))
                        value = textValue;
                }
                var toggle = item.GetCachedPropertyValue(TogglePattern.ToggleStateProperty, true) as ToggleState?;
                if (toggle is ToggleState state) value = state.ToString();
                var selected = item.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty, true) as bool?;
                if (selected == true) value += " (выбрано)";
                bool? expanded = null;
                if (kind == "TreeItem")
                {
                    expanded = item.GetCachedPropertyValue(ExpandCollapsePattern.ExpandCollapseStateProperty, true) switch
                    {
                        ExpandCollapseState.Expanded => true,
                        ExpandCollapseState.Collapsed => false,
                        _ => null
                    };
                    value += expanded switch { true => " (раскрыто)", false => " (свёрнуто)", _ => "" };
                }
                var runtime = item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty, true) as int[] ?? [];
                var id = string.Join(".", runtime.Length == 0 ? (item.GetRuntimeId() ?? []) : runtime);
                var help = item.Cached.HelpText ?? "";
                if (kind == "Document" || kind == "TabItem" && selected == true)
                {
                    Add(document, id);
                    Add(document, label);
                    Add(document, value);
                }
                Add(layout, id);
                Add(signature, id); Add(signature, kind); Add(signature, label); Add(signature, value);
                Add(signature, selected?.ToString() ?? "");
                Add(signature, help); Add(signature, item.Cached.IsEnabled ? "available" : "blocked");
                sensitive |= kind is "Edit" or "Document" or "ComboBox" && Privacy.SensitiveField(help);
                if (sensitive || protectNext)
                {
                    label = Privacy.Hidden;
                    value = Privacy.Hidden;
                    help = Privacy.Hidden;
                }
                if (kind == "ProgressBar")
                {
                    // Count even unnamed bars to reject a pre-existing or ambiguous source.
                    progress = measureProgress && !hasProgress && !protectNext && !sensitive &&
                        item.GetCachedPropertyValue(RangeValuePattern.ValueProperty, true) is double valueNow &&
                        double.IsFinite(valueNow) ? new(id, box, valueNow) : null;
                    hasProgress = true;
                }
                protectNext = sensitive && kind is "Text" or "HeaderItem";
                var visible = Privacy.Clean(label);
                var text = Privacy.Clean(value);
                if (string.IsNullOrWhiteSpace(visible + text) && kind is not ("Edit" or "Button" or "Document" or "RadioButton" or "CheckBox" or "TabItem" or "ListItem")) continue;
                string? linkVersion = null;
                if (kind == "Hyperlink" && RiskPolicy.WebNavigation(label, help, value))
                {
                    var link = new StringBuilder();
                    Add(link, id); Add(link, label); Add(link, value); Add(link, help);
                    linkVersion = Digest(link);
                }
                // UIA can expose both an inert list container and its identically
                // named button. Keep the actual input target, never merge siblings
                // or drop a wrapper with its own operation or distinct evidence.
                if (kind == "Button" && item.Cached.IsEnabled && visible.Length != 0 && !visible.Contains(Privacy.Hidden) &&
                    facts.Count > 0 && facts[^1] is { Kind: "ListItem", Enabled: true, Protected: false,
                        Checked: null, Selected: null, Value: "" } wrapper &&
                    wrapper.Label == visible && (wrapper.Help.Length == 0 || wrapper.Help == help) &&
                    wrapper.Rect.Covers(box) && box.Area >= wrapper.Rect.Area / 2 &&
                    wrapper.Source.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is false &&
                    wrapper.Source.GetCachedPropertyValue(AutomationElement.IsSelectionItemPatternAvailableProperty) is false)
                {
                    try
                    {
                        if (TreeWalker.ControlViewWalker.GetParent(item) is { } parent && Automation.Compare(parent, wrapper.Source))
                            facts.RemoveAt(facts.Count - 1);
                    }
                    catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException) { }
                }
                string overlay = kind == "MenuItem" || menuBoxes.Any(m => m.Covers(box)) ? "menu"
                    : dialogBoxes.Any(d => d.Covers(box)) ? "dialog" : "";
                facts.Add(new(id, kind, Size(visible, 512), Size(text, 3000), box, item.Cached.IsEnabled,
                    Size(Privacy.Clean(help), 512), item, toggle switch { ToggleState.On => true, ToggleState.Off => false, _ => null }, selected)
                    { Expanded = expanded, LinkVersion = linkVersion, Focused = item.Cached.HasKeyboardFocus, Overlay = overlay });
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException or NullReferenceException)
            {
                continue;
            }
        }
        if (sensitiveLabels.Count != 0)
        {
            if (progress != null && sensitiveLabels.Any(l => l.Shields(progress.Bounds, screen.Scale)))
                progress = null;
            for (int i = 0; i < facts.Count; i++)
            {
                var f = facts[i];
                if (f.Label == Privacy.Hidden) continue;
                if (sensitiveLabels.Any(l => l.Shields(f.Rect, screen.Scale)))
                    facts[i] = f with { Label = Privacy.Hidden, Value = Privacy.Hidden, Help = Privacy.Hidden };
            }
        }
        var positions = Digest(layout);
        Add(signature, positions);
        return new(Privacy.Clean(caption), facts.ToArray(), Digest(signature))
            { Layout = positions, DocumentVersion = Digest(document), HasProgress = hasProgress, Progress = progress };
    }
}
