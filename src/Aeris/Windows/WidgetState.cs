using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record WidgetState(bool? Flag, Slider? Scale = null, nint Handle = 0)
{
    // Only the planning view needs the scale. Other UIA readers do not issue
    // extra messages. A native range requires both tool permissions.
    internal static Inspection IncludeScales(Inspection state, AppWindow window, Workspace workspace, CancellationToken ct)
    {
        bool Integration() => !ct.IsCancellationRequested && workspace.Allows(window, tool: Tool.Integration);
        for (int i = 0; i < state.Elements.Length; i++)
        {
            var fact = state.Elements[i];
            if (fact.Kind != "Slider" || fact.Protected) continue;
            ct.ThrowIfCancellationRequested();
            if (!workspace.Allows(window)) break;
            if (Read(window, fact, WidgetAction.Set, Integration)?.Scale is { Valid: true } scale)
                state.Elements[i] = fact with { Scale = scale };
        }
        return state;
    }

    internal static WidgetState? Read(AppWindow window, Fact fact, WidgetAction action, Func<bool> integration)
    {
        if (fact.Protected || !fact.Enabled) return null;
        var item = fact.Source;
        try
        {
            if (action == WidgetAction.Focus)
            {
                if (!item.Current.IsKeyboardFocusable) return null;
                return new(item.Current.HasKeyboardFocus);
            }
            if (action is WidgetAction.Expand or WidgetAction.Collapse)
            {
                if (!item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expandable)) return null;
                return ((ExpandCollapsePattern)expandable).Current.ExpandCollapseState switch
                {
                    ExpandCollapseState.Expanded => new(true),
                    ExpandCollapseState.Collapsed => new(false),
                    _ => null
                };
            }
            if (fact.Kind != "Slider") return null;
            if (item.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
            {
                var values = ((RangeValuePattern)range).Current;
                if (values.IsReadOnly) return null;
                return new(null, new(values.Minimum, values.Maximum, values.Value, values.SmallChange));
            }
            var handle = (nint)item.Current.NativeWindowHandle;
            return TrackBar.Read(window, handle, fact.Rect, integration) is { } scale ? new(null, scale, handle) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }

    internal WidgetState? Desired(WidgetChange change)
    {
        if (Flag != null) return this with { Flag = change.Action != WidgetAction.Collapse };
        if (Scale is not { } scale || change.Resolve(scale) is not { } value) return null;
        if (Handle != 0 && value != Math.Truncate(value)) return null;
        return this with { Scale = scale with { Current = value } };
    }

    // One dispatch at most. A slow or throwing provider can have applied the
    // change already. The caller treats loss of the acknowledgement as unknown.
    internal bool Apply(AppWindow window, Fact fact, WidgetAction action, WidgetState desired,
        Func<bool> allowed, Func<bool> integration)
    {
        var item = fact.Source;
        if (!allowed() || item.Current.IsOffscreen || item.Current.IsPassword ||
            !item.Current.IsEnabled || Privacy.Clean(item.Current.Name) != fact.Label ||
            Read(window, fact, action, integration) != this) return false;
        switch (action)
        {
            case WidgetAction.Focus:
                if (!allowed()) return false;
                item.SetFocus();
                break;
            case WidgetAction.Expand:
            case WidgetAction.Collapse:
                if (!item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var branch) || !allowed()) return false;
                if (action == WidgetAction.Expand) ((ExpandCollapsePattern)branch).Expand();
                else ((ExpandCollapsePattern)branch).Collapse();
                break;
            default:
                if (desired.Scale is not { } target) return false;
                if (Handle != 0)
                    return TrackBar.Set(window, Handle, fact.Rect, target.Current, () => allowed() && integration());
                if (!item.TryGetCurrentPattern(RangeValuePattern.Pattern, out var scale) || !allowed()) return false;
                ((RangeValuePattern)scale).SetValue(target.Current);
                break;
        }
        return true;
    }
}
