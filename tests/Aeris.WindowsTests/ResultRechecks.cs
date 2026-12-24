using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ResultRechecks()
    {
        foreach (bool window in new[] { false, true })
        foreach (string scenario in new[] { "current", "changed", "stop", "wrong", "mixed", "incomplete", "repeat", "no-reader", "satisfied", "stale" })
        {
            await Scene(0x806b, 0, "instruments 0");
            var devices = new IsolatedDevices();
            host.SimulatedDevices = devices;
            var original = VisibleWindow(handle);
            int start = events.Count;
            int Count(string name) => events.Skip(start).Count(e => e.Event == name);
            bool satisfied = scenario is "satisfied" or "stale";
            Reply Action(bool complete)
            {
                if (window) return satisfied ? ArrangePlan("restore", complete: complete) :
                    ArrangePlan("right", pixels: 39, complete: complete);
                return satisfied ? DevicePlan("output", "set", 34, complete) : DevicePlan("output", "increase", 7, complete);
            }
            Reply Verification(PromptSnapshot q)
            {
                Assert(q.Available.Contains("check(lastResult)") && q.LastResult.Contains(satisfied ? "уже" : "проверено", StringComparison.OrdinalIgnoreCase) &&
                    !q.LastResult.Contains("HIDDEN_"), "incorrect last result " + q.LastResult);
                if (!window && !satisfied)
                    Assert(q.LastResult.Contains("41%") && q.LastResult.Contains("34%") && q.LastResult.Contains("+7 "),
                        "missing change to device level " + q.LastResult);
                if (scenario == "repeat") return Action(true);
                if (scenario == "mixed")
                    return PlanReply(ActionRow("check", "lastResult"), ActionRow("on", "Unexpected"));
                if (scenario == "incomplete") return PlanReply(ActionRow("check", "lastResult"));
                return SingleControl("check", scenario == "wrong" ? "unrelated" : "lastResult", "");
            }
            void Intervene(string point)
            {
                if (point != "recheck-result") return;
                if (scenario == "stop") host.Command(LocalCommand.Stop);
                if (scenario is not ("changed" or "stale")) return;
                if (window)
                {
                    Assert(Native.Pid(handle) == fixture.Id, "wrong window");
                    Assert(Native.GetWindowRect(handle, out var box), "lost fixture");
                    Assert(Native.SetWindowPos(handle, 0, box.Left + 12, box.Top, 0, 0, 0x15), "manual move");
                }
                else
                    devices.States["output"] = devices.States["output"] with { Identity = "OTHER_OUTPUT" };
            }
            bool missing = scenario == "no-reader";
            using var provider = missing
                ? new ScriptedPlanner(q =>
                {
                    Assert(!q.Available.Contains("check(lastResult)"), "previous task reused a receipt");
                    return SingleControl("check", "lastResult", "");
                })
                : new ScriptedPlanner(_ => Action(false), Verification);
            host.Trace += Intervene;
            try
            {
                string request = window ? "Передвинь активное окно на 39 пикселей вправо." :
                    "Прибавь к громкости динамиков семь процентных пунктов.";
                if (satisfied) request = window ? "Восстанови активное окно." : "Установи громкость динамиков на 34%.";
                host.Submit(request);
                await Until(() => !host.Control.Running, "system result " + scenario);
                provider.Verify(missing ? 1 : 2);
                var actual = VisibleWindow(handle);
                bool sent = !missing && !satisfied;
                int distance = window && sent ? 39 : 0;
                if (window && scenario is "changed" or "stale") distance += 12;
                Assert(actual == (original with { Left = original.Left + distance, Right = original.Right + distance }) &&
                    Count("placement") == (window && sent ? 1 : 0) && devices.Writes == (!window && sent ? 1 : 0) &&
                    devices.States["output"].Level == (!window && sent ? 41 : 34), "incorrect dispatch " + scenario);
                bool verifies = satisfied || scenario is "current" or "changed" or "stop";
                Assert(Count("recheck-result") == (verifies ? 1 : 0) &&
                    Count("task-verified") == (scenario is "current" or "satisfied" ? 1 : 0) &&
                    (scenario != "current" || host.LastMessage!.Contains(window ? "39 пикс" : "41%")),
                    $"result {scenario} window={window} {host.LastMessage}");
            }
            finally
            {
                host.Trace -= Intervene;
                host.Command(LocalCommand.End);
                host.SimulatedDevices = null;
            }
        }
        Console.WriteLine("Recheck system changes PASS: 20 cases, isolated devices and a real window");
    }
}
