using Aeris.Core;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        static void OfferComparisons(View view, string screen, ControlChoice[] choices, List<PlanTool> tools)
        {
            if (view.Controls == null || screen.Length == 0 || choices.Length < 2) return;
            for (int i = 0; i < tools.Count; i++)
            {
                var tool = tools[i];
                if (tool.Action is not (ActionKind.Click or ActionKind.Select)) continue;
                var offered = choices.Where(c => c.Action == tool.Action).Select(c => c.Target).ToHashSet();
                if (offered.Count < 2 || !offered.First().Any(char.IsAsciiDigit)) continue;
                // Include the current selection even though it isn't a suggested
                // action. Omitting it could make the runner-up look like the minimum.
                var group = view.Controls.Elements.Where(f => f.Enabled &&
                    (tool.Action == ActionKind.Click ? f.Kind == "Button" : f.Selectable)).ToArray();
                if (group.Any(f => f.Protected || f.Selected != true && !offered.Contains(f.Label) ||
                    !screen.Contains(f.Label, StringComparison.Ordinal))) continue;
                if (ChoiceBounds.From(group.Select(f => f.Label)) is { } bounds)
                    tools[i] = tool with { Comparison = bounds };
            }
        }
    }
}
