using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed class ViewUnavailable : Exception;

    sealed record ViewPermission(AppWindow? Window, Display Display, long Revision)
    {
        internal bool Matches(View view) => view.Window == Window && view.Screen == Display && view.Rules == Revision;
        internal bool Current(Desktop desktop) => desktop.Screen == Display && desktop.Protection.Revision == Revision &&
            Window != null && Native.GetForegroundWindow() == Window.Handle && desktop.Workspace.Identify(Window.Handle) == Window &&
            desktop.Workspace.Visible(Window);
    }
}
