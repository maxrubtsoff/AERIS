using System.Windows.Automation;

namespace Aeris.Windows;

// The caller owns policy, identity checks and post-action verification. After a
// provider call even a timeout means "unknown", never permission for a second click.
internal static class DirectControls
{
    internal static bool Submit(object pattern, string verb, string text, Func<bool> ready)
    {
        switch (pattern)
        {
            case InvokePattern button when verb == "invoke":
                if (!ready()) return false;
                button.Invoke();
                return true;
            case SelectionItemPattern item when verb == "select":
                if (item.Current.IsSelected || !ready()) return false;
                item.Select();
                return true;
            case TogglePattern toggle when verb is "check" or "uncheck":
                var expected = verb == "check" ? ToggleState.Off : ToggleState.On;
                if (toggle.Current.ToggleState != expected || !ready()) return false;
                toggle.Toggle();
                return true;
            case ExpandCollapsePattern menu when verb is "expand" or "collapse":
                var from = verb == "expand" ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded;
                if (menu.Current.ExpandCollapseState != from || !ready()) return false;
                if (verb == "expand") menu.Expand(); else menu.Collapse();
                return true;
            case ValuePattern edit when verb == "fill":
                if (edit.Current.IsReadOnly || !ready()) return false;
                edit.SetValue(text);
                return true;
            default:
                return false;
        }
    }
}
