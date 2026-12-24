using System.Diagnostics;
using System.Text.Json;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Same pair and work area, vary only which member starts in the foreground.
    // The test double proposes a layout. The application still handles approval,
    // input ownership, both native requests and both frame reads.
    static async Task PairSpeed()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 220, 0), Background = [] });
        host.Activate();
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "window behind");
        var draft = host.Drafts.Single();
        draft.Discard = true;
        var back = draft.Hwnd();
        using var process = Process.GetCurrentProcess();
        foreach (var display in Display.All())
        {
            host.Switch(display);
            var work = display.Work;
            for (int round = 0; round < 6; round++)
            {
                foreach (bool secondActive in round % 2 == 0 ? new[] { true, false } : [false, true])
                {
                    Assert(Native.Pid(back) == Environment.ProcessId && Native.Pid(handle) == fixture.Id &&
                        Native.SetWindowPos(back, 0, work.Left + 180, work.Top + 85, 920, 483, 0x14) &&
                        Native.SetWindowPos(handle, 0, work.Left + 460, work.Top + 230, 930, 520, 0x14), "reset frames");
                    if (secondActive) await FocusFixture();
                    else await FocusOwned(back, Environment.ProcessId);
                    await Task.Delay(150);
                    Assert(display.Bounds.Covers(VisibleWindow(back)) && display.Bounds.Covers(VisibleWindow(handle)) &&
                        Native.GetForegroundWindow() == (secondActive ? handle : back), "wrong initial focus");
                    int mark = events.Count;
                    double start = timer.Elapsed.TotalMilliseconds, grant = 0;
                    var cpu = process.TotalProcessorTime;
                    var reply = await PlaceRequest("Левую часть отдай документу, правую счетам", q =>
                        ArrangePlan("sideBySide", WindowNumber(q, "aerisnotes"), WindowNumber(q, "invoices")),
                        true, true, () => grant = timer.Elapsed.TotalMilliseconds);
                    double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    var trace = events.Skip(mark).ToArray();
                    var actions = trace.Where(e => e.Event == "placement").Select(e => e.Ms - grant).ToArray();
                    var verified = trace.Where(e => e.Event == "placed").Select(e => e.Ms - grant).ToArray();
                    Assert(reply.Contains("Перекрытия нет") && grant > start && actions.Length == 2 &&
                        verified.Length == 2 && VisibleWindow(back) == (work with { Right = work.Center.X }) &&
                        VisibleWindow(handle) == (work with { Left = work.Center.X }), "pair verification " + reply);
                    Console.WriteLine("Pair timing " + JsonSerializer.Serialize(new
                    {
                        scale = display.Scale, round, secondActive, cpuMs,
                        consent = trace.Single(e => e.Event == "consent").Ms - start, actions, verified,
                        end = trace.Single(e => e.Event == "end").Ms - grant,
                        transfers = trace.Count(e => e.Event == "transfer-wait"),
                        uia = trace.Count(e => e.Event == "focus-uia")
                    }));
                }
            }
        }
        draft.Close();
        host.Command(LocalCommand.End);
    }
}
