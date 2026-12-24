using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Windows;

namespace Aeris.ModelLab;

enum InterfaceMode { Pixels, Tree, Mixed, Hybrid }

// References are valid only in the observation that yielded them. Native handles,
// selectors and scripts never cross the model boundary.
record ElementInfo(int id, string role, string name, string actions, string state);
enum Submission { Stale, Submitted, Verified, Unknown }

sealed class Elements
{
    readonly Dictionary<int, Func<Move, CancellationToken, Task<Submission>>> send = [];
    internal List<ElementInfo> Items { get; } = [];
    internal string Route { get; }

    internal Elements(string route) => Route = route;

    internal void Add(ElementInfo info, Func<Move, CancellationToken, Task<Submission>> action)
    {
        Items.Add(info);
        send.Add(info.id, action);
    }

    internal static bool Direct(string action) => action is "invoke" or "check" or "uncheck" or "select"
        or "expand" or "collapse" or "fill";

    internal Task<Submission> Submit(Move move, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!send.TryGetValue(move.id, out var submit) ||
            !Items.Single(i => i.id == move.id).actions.Split(' ').Contains(move.action) ||
            move.action == "fill" && (move.text.Length > 120 || move.text.Any(char.IsControl)))
            return Task.FromResult(Submission.Stale);
        return submit(move, token);
    }

    internal static Elements ReadWindows(Window window, Rectangle area, int offset, Func<bool> valid,
        CancellationToken token)
    {
        var result = new Elements("uia");
        var request = new CacheRequest();
        foreach (var prop in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty,
            AutomationElement.BoundingRectangleProperty, AutomationElement.RuntimeIdProperty, AutomationElement.ProcessIdProperty,
            AutomationElement.IsInvokePatternAvailableProperty, SelectionItemPattern.IsSelectedProperty,
            TogglePattern.ToggleStateProperty, ExpandCollapsePattern.ExpandCollapseStateProperty,
            ValuePattern.ValueProperty, ValuePattern.IsReadOnlyProperty })
            request.Add(prop);
        var filter = new AndCondition(new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsPasswordProperty, false));
        var seen = new HashSet<string>();
        foreach (var handle in window.ObservedHandles)
        {
            token.ThrowIfCancellationRequested();
            var root = AutomationElement.FromHandle(handle);
            if (window.IsWeb)
            {
                root = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                if (root == null) continue;
            }
            AutomationElementCollection items;
            using (request.Activate()) items = root.FindAll(TreeScope.Descendants, filter);
            foreach (AutomationElement item in items)
            {
                token.ThrowIfCancellationRequested();
                if (result.Items.Count >= 128) break;
                var cached = item.Cached;
                var rect = cached.BoundingRectangle;
                if (cached.ProcessId != window.Pid || rect.IsEmpty || rect.Width < 1 || rect.Height < 1 ||
                    rect.Left < area.Left || rect.Top < area.Top || rect.Right > area.Right || rect.Bottom > area.Bottom) continue;
                var role = cached.ControlType.ProgrammaticName.Split('.')[^1];
                var name = cached.Name.Trim();
                if (role is "TitleBar" or "Window" or "ToolBar" or "Pane" or "Document" ||
                    name.Length is 0 or > 100) continue;
                var rid = item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty, true) as int[];
                if (rid is not { Length: > 0 } || !seen.Add(string.Join(".", rid))) continue;
                object Get(AutomationProperty p) => item.GetCachedPropertyValue(p, true);
                List<string> verbs = [];
                string state = "";
                if (role == "Edit" && Get(ValuePattern.IsReadOnlyProperty) is false &&
                    Get(ValuePattern.ValueProperty) is string value && value.Length <= 120)
                {
                    state = value;
                    verbs.Add("fill");
                }
                if (Get(TogglePattern.ToggleStateProperty) is ToggleState check && check != ToggleState.Indeterminate)
                {
                    state = check == ToggleState.On ? "checked" : "unchecked";
                    verbs.Add(check == ToggleState.On ? "uncheck" : "check");
                }
                if (Get(SelectionItemPattern.IsSelectedProperty) is bool selected)
                {
                    state = selected ? "selected" : "unselected";
                    if (!selected) verbs.Add("select");
                }
                if (Get(ExpandCollapsePattern.ExpandCollapseStateProperty) is ExpandCollapseState menu &&
                    menu is ExpandCollapseState.Expanded or ExpandCollapseState.Collapsed)
                    verbs.Add(menu == ExpandCollapseState.Expanded ? "collapse" : "expand");
                if (verbs.Count == 0 && state == "" && Get(AutomationElement.IsInvokePatternAvailableProperty) is true)
                    verbs.Add("invoke");
                if (verbs.Count == 0 && state == "" && role != "Text") continue;
                var info = new ElementInfo(offset + result.Items.Count + 1, role, name, string.Join(' ', verbs), state);
                bool Current()
                {
                    var c = item.Current;
                    return c.ProcessId == window.Pid && !c.IsPassword && !c.IsOffscreen && c.IsEnabled &&
                        c.Name.Trim() == name && c.ControlType == cached.ControlType &&
                        c.BoundingRectangle == rect && item.GetRuntimeId().SequenceEqual(rid) && valid();
                }
                result.Add(info, (m, ct) => Apply(item, info, m, Current, ct));
            }
        }
        return result;
    }

    static async Task<Submission> Apply(AutomationElement item, ElementInfo info, Move move, Func<bool> current,
        CancellationToken token)
    {
        var pattern = move.action switch
        {
            "invoke" => InvokePattern.Pattern, "select" => SelectionItemPattern.Pattern,
            "fill" => ValuePattern.Pattern, "expand" or "collapse" => ExpandCollapsePattern.Pattern,
            "check" or "uncheck" => TogglePattern.Pattern, _ => throw new InvalidDataException()
        };
        bool dispatched = false;
        try
        {
            if (!current() || !item.TryGetCurrentPattern(pattern, out var action)) return Submission.Stale;
            if (action is ValuePattern edit && edit.Current.Value != info.state) return Submission.Stale;
            if (action is SelectionItemPattern choice && choice.Current.SelectionContainer is { } group &&
                group.TryGetCurrentPattern(SelectionPattern.Pattern, out var multi) &&
                ((SelectionPattern)multi).Current.CanSelectMultiple) return Submission.Stale;
            bool Ready()
            {
                if (!current()) return false;
                token.ThrowIfCancellationRequested();
                return dispatched = true;
            }
            if (!DirectControls.Submit(action, move.action, move.text, Ready)) return Submission.Stale;
            if (action is InvokePattern) return Submission.Submitted;
            for (int i = 0; i < 6; i++)
            {
                if (i > 0) await Task.Delay(40, token);
                if (action switch
                {
                    SelectionItemPattern s => s.Current.IsSelected,
                    ValuePattern v => v.Current.Value == move.text,
                    TogglePattern t => t.Current.ToggleState == (move.action == "check" ? ToggleState.On : ToggleState.Off),
                    ExpandCollapsePattern e => e.Current.ExpandCollapseState ==
                        (move.action == "expand" ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed),
                    _ => false
                }) return Submission.Verified;
            }
            return Submission.Unknown;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return dispatched ? Submission.Unknown : Submission.Stale;
        }
    }
}
