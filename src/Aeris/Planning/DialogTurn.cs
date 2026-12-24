using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // An owned foreground window alone is not proof of a modal interaction.
    // Bind both identities and require the former foreground to be disabled.
    sealed record DialogLink(AppWindow Owner, AppWindow Child, string OwnerTitle, string ChildTitle,
        long ScreenRevision, long Rules, string[] Before, DialogLink? Parent)
    {
        internal volatile bool Replaced;

        bool OwnerPresent(Desktop desk) =>
            !Replaced && desk.changes.TracksTitles &&
            desk.Active && !desk.moving && !desk.closed && desk.screenRevision == ScreenRevision &&
            desk.Protection.Revision == Rules && desk.Workspace.Identify(Owner.Handle) == Owner &&
            desk.Workspace.Visible(Owner);

        internal bool Current(Desktop desk)
        {
            if (Native.GetForegroundWindow() != Child.Handle || !Native.IsWindowEnabled(Child.Handle) ||
                !desk.Workspace.Allows(Child) || Native.Title(Child.Handle) != ChildTitle) return false;
            for (DialogLink? link = this; link != null; link = link.Parent)
            {
                if (!link.OwnerPresent(desk) || Native.IsWindowEnabled(link.Owner.Handle) ||
                    Native.WindowOwner(link.Child.Handle) != link.Owner.Handle ||
                    desk.Workspace.Identify(link.Child.Handle) != link.Child || !desk.Workspace.Visible(link.Child)) return false;
            }
            return true;
        }

        internal bool Returned(Desktop desk) =>
            OwnerPresent(desk) && !Native.IsWindowVisible(Child.Handle) && Native.IsWindowEnabled(Owner.Handle) &&
            Native.GetForegroundWindow() == Owner.Handle && desk.Workspace.Allows(Owner) &&
            Native.Title(Owner.Handle) == OwnerTitle && (Parent == null || Parent.Current(desk));
    }

    sealed partial class AgentRun
    {
        DialogLink? dialog;
        bool DialogCurrent => dialog == null || dialog.Current(desk);

        nint opening;
        bool renamedBeforeOpen;

        void OnWindowRenamed(nint handle)
        {
            if (opening == handle) renamedBeforeOpen = true;
            for (var link = dialog; link != null; link = link.Parent)
                if (link.Owner.Handle == handle || link.Child.Handle == handle) link.Replaced = true;
        }

        // Only a fully submitted, reversible UIA click can open this path.
        // No recovery of partial input, delivery, or an unfinished batch.
        async Task<Report> FollowDialog(PlannedControl action, Report fallback)
        {
            if (action.DialogPermit is not { } permit || !desk.Control.Valid(permit) ||
                action.Origin.Window is not { Surface.Browser: false } owner || action.Attempt is not { } attempt ||
                desk.screenRevision != location || desk.Protection.Revision != rules ||
                desk.Matches(action.Origin)) return fallback;
            var step = action.Step;
            var previous = dialog;
            bool returned = previous != null && previous.Child == owner && previous.Returned(desk);
            if (returned)
            {
                dialog = previous!.Parent;
                window = previous.Owner;
                desk.Track();
            }
            else
            {
                if (renamedBeforeOpen || Native.IsWindowEnabled(owner.Handle) ||
                    desk.ObservationWindow() is not { } child || child.Pid != owner.Pid || child == owner ||
                    child.Surface.Browser || !desk.Workspace.Allows(child) || Native.WindowOwner(child.Handle) != owner.Handle)
                    return fallback;
                string title = Native.Title(child.Handle);
                if (title.Length == 0 || Privacy.Clean(title) != title) return fallback;
                dialog = new(owner, child, action.Origin.Controls!.Caption, title, location, rules,
                    action.Origin.StatusLines, previous);
                if (!dialog.Current(desk)) return fallback;
                window = child;
            }
            foreground = window.Handle;
            using var live = await Observe(false, false);
            if (!Current(live) || !desk.Control.Valid(permit) || returned && !previous!.Returned(desk))
                return Report.Unknown;
            var before = returned ? previous!.Before : action.Origin.StatusLines;
            var found = Match(before, live.View.StatusLines, step.Expect);
            if (found == null && (returned || step.Expect.Length > 0)) return Report.Unknown;
            job.Work.Settle(attempt, confirmed: true);
            return Report.Confirmed(returned ? "Проверен результат в исходном окне." :
                "Открылось связанное диалоговое окно.", found) with { Destination = window };
        }
    }
}
