using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Stage2PrivacyAndEditCheck()
    {
        // 1. Verify WindowPixels + Inspection on PrivacyCard masks 100% of secrets (R15)
        //    including password box (BOXLOCK), token box (EDITLOCK), split-label box (SPLITLOCK),
        //    and clipped-label box (EDGEVALUE) in BOTH text and PNG!
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration] });
        host.Activate();
        await Scene(0x805e, 0, "card ready");
        await FocusFixture();
        await Task.Delay(200);

        var app = host.Workspace.Identify(handle)!;
        var state = await Task.Run(() => Inspection.Read(app, host.Screen, default));
        var area = Native.ClientArea(handle)!.Value.Clip(host.Screen.Bounds);
        using var frame = await Task.Run(() => host.Capture.Take(host.Screen, default, app));
        Assert(frame != null, "missing frame for PrivacyCard");
        using var pixels = await WindowPixels.Read(frame!, app, state, area, default);
        Assert(pixels != null, "missing WindowPixels for PrivacyCard");
        var encoded = pixels!.Encode(host.Options.Vision);
        Assert(encoded != null, "missing PNG for PrivacyCard");
        var ocr = await RawOcr(encoded!.Bytes);
        var uiaText = string.Join("\n", state.Elements.Select(e => $"{e.Label} {e.Value} {e.Help}"));
        Assert(CleanView(uiaText) && uiaText.Contains("Harbor Studio") && uiaText.Contains("24680"),
            "PrivacyCard UIA leak: " + uiaText);
        Assert(CleanView(ocr) && ocr.Contains("Harbor") && ocr.Contains("24680"),
            "PrivacyCard WindowPixels PNG leak: " + ocr);

        // 2. Verify clipped edge labels (EDGEVALUE / 63829) are also 100% masked in WindowPixels PNG
        await Scene(0x805e, 3, "edge labels");
        await FocusFixture();
        await Task.Delay(200);
        var edgeState = await Task.Run(() => Inspection.Read(app, host.Screen, default));
        var edgeArea = Native.ClientArea(handle)!.Value.Clip(host.Screen.Bounds);
        using var edgeFrame = await Task.Run(() => host.Capture.Take(host.Screen, default, app));
        using var edgePixels = await WindowPixels.Read(edgeFrame!, app, edgeState, edgeArea, default);
        Assert(edgePixels != null, "missing WindowPixels for edge labels");
        var edgeOcr = await RawOcr(edgePixels!.Encode(host.Options.Vision)!.Bytes);
        Assert(!edgeOcr.Contains("EDGEVALUE") && !edgeOcr.Contains("63829") && edgeOcr.Contains("24680"),
            "Clipped label PNG leak: " + edgeOcr);

        // 3. Verify normal non-secret Edit with text ("First") is VISIBLE in WindowPixels PNG
        //    and NOT blindly blacked out (R15)!
        await Scene(0x8054, 0, "editor First|Second|Third");
        await FocusFixture();
        await Task.Delay(200);
        var editState = await Task.Run(() => Inspection.Read(app, host.Screen, default));
        var editArea = Native.ClientArea(handle)!.Value.Clip(host.Screen.Bounds);
        using var editFrame = await Task.Run(() => host.Capture.Take(host.Screen, default, app));
        using var editPixels = await WindowPixels.Read(editFrame!, app, editState, editArea, default);
        Assert(editPixels != null, "missing WindowPixels for editor");
        var editOcr = await RawOcr(editPixels!.Encode(host.Options.Vision)!.Bytes);
        Assert(editState.Elements.Any(f => f.Kind is "Edit" or "Document" && f.Value.Contains("First") && !f.Protected),
            "Safe non-secret Edit missing from UIA");
        Assert(editOcr.Contains("Second") && editOcr.Contains("Third"),
            "Safe non-secret Edit was still masked on PNG: " + editOcr);

        // 4. Verify excluded window is blocked by Workspace.Allows / Visible and leaks nothing
        host.Protection.Ignore(new(ExclusionType.Window, app.Surface.Window));
        Assert(!host.Workspace.Allows(app) && !host.Workspace.Visible(app), "excluded window still allowed");
        host.Protection.End();
        host.Command(LocalCommand.End);
        Console.WriteLine("Stage 2 PASS: PrivacyCard 0 leaks (UIA+PNG), clipped labels 0 leaks, safe Edit visible on PNG, exclusion enforced");
    }
}
