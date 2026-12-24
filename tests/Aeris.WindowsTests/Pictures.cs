using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Recording;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static (int Red, int Green) IllustrationColors(byte[] png, bool checkPosition = false)
    {
        using var buffer = new MemoryStream(png);
        var decoder = BitmapDecoder.Create(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgr32, null, 0);
        int stride = image.PixelWidth * 4;
        var pixels = new byte[image.PixelHeight * stride];
        image.CopyPixels(pixels, stride, 0);
        int red = 0, green = 0;
        long redX = 0, greenX = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 45) continue;
            if (pixels[i + 1] < 45 && pixels[i + 2] > 210)
            {
                red++;
                redX += i % stride / 4;
            }
            if (pixels[i + 1] > 210 && pixels[i + 2] < 45)
            {
                green++;
                greenX += i % stride / 4;
            }
        }
        if (checkPosition)
        {
            if (red > 0) Assert(redX / red < image.PixelWidth / 2, "wrong side of red block");
            if (green > 0) Assert(greenX / green > image.PixelWidth / 2, "wrong side of green block");
        }
        return (red, green);
    }

    static async Task Pictures()
    {
        var original = host.Options;
        var options = new RecordingOptions(Enabled: true, After: Retention.Archive);
        Assert(!options.Illustrations, "by default images must stay hidden");
        host.Command(LocalCommand.End);
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            var active = original with { Tools = [Tool.Input, Tool.Automation], Exclusions = [] };
            host.Configure(active);
            for (int mode = 0; mode <= 8; mode++)
            {
                await Scene(0x807c, mode, "picture " + mode);
                await Task.Delay(180);
                var app = host.Workspace.Identify(handle)!;
                var state = await Task.Run(() => Inspection.Read(app, screen, default));
                Console.WriteLine($"Image {mode} at {screen.Scale}: {string.Join(", ", state.Elements.Select(f =>
                    f.Kind + " " + f.Label))}");
                var images = new RecordingImages();
                async Task<ScreenView?> Read() => await Task.Run(() => host.ProtectedScreen.Read(default, images));
                var scene = await Read();
                Assert(images.Items.Count == 0, "missing earlier observation");
                for (int i = 0; i < 3 && (i < 2 || scene == null || mode == 0 && images.Items.Count == 0); i++)
                {
                    scene = await Read();
                    if (mode != 0) Assert(images.Items.Count == 0, "unsafe image from scenario " + mode);
                }
                Assert(scene != null && scene.Text.Contains("24680"), "no protected scene at " + mode);
                Assert(IllustrationColors(scene!.Image(1920).Bytes) == (0, 0) &&
                    IllustrationColors(scene.Image(1920, jpeg: true).Bytes) == (0, 0), "model projection changed");
                var colors = IllustrationColors(scene.LocalRecording(images).Bytes);
                if (mode != 0)
                {
                    Assert(colors == (0, 0), "protected image in local frame");
                    continue;
                }
                Assert(images.Items.Count == 1 && colors.Red > 15000 && colors.Green == 0,
                    "no permitted image " + colors);
                host.Configure(active with { Exclusions = [new(ExclusionType.Application, app.Surface.App)] });
                Assert(!images.Allowed(host.Workspace) && !scene.StillAllowed(host.Workspace, host.Protection, screen) &&
                    await Read() == null && images.Items.Count == 0, "image survived exclusion");
                host.Configure(active);
                await FocusFixture();
                await Read();
                Assert(images.Items.Count == 0, "reused a position from before exclusion");
                await Read();
                Assert(images.Items.Count == 1, "blocked after new observations");
                host.Configure(active with { Tools = [Tool.Automation] });
                Assert(!images.Allowed(host.Workspace), "image permission survived change of tools");
                await Read();
                Assert(images.Items.Count == 0, "read graphics without pixel access");
                host.Configure(active with { Tools = [Tool.Input] });
                await Read();
                await Read();
                Assert(images.Items.Count == 0, "read graphics without UI Automation");
                host.Configure(active);
                await CheckPictureArchive(active, options, enabled: false);
                await CheckPictureArchive(active, options, enabled: true);
            }
        }
        host.Configure(original);
        Console.WriteLine("Local illustrations PASS");
    }

    static async Task CheckPictureArchive(Options active, RecordingOptions settings, bool enabled)
    {
        await Scene(0x807c, 0, "picture 0");
        var options = settings with { Illustrations = enabled };
        Clip? saved = null;
        void Complete(Clip? file) => saved = file;
        host.Recorded += Complete;
        try
        {
            host.Configure(active with { Recording = options });
            host.Activate();
            var recording = host.Recording!;
            await Until(() => recording.Frames >= 4, "first colour");
            PostMessageW(handle, 0x807d, 0, 0);
            await Until(() => Last == "moved illustration", "picture update");
            long count = recording.Frames;
            await Until(() => recording.Frames >= count + 4, "second colour");
            await Scene(0x807c, 1, "picture 1");
            count = recording.Frames;
            await Until(() => recording.Frames >= count + 4, "protected colour");
            host.Command(LocalCommand.End);
            await host.RecordingFinished;
            Assert(saved != null, "archive missing");
            using var player = new ClipReader(saved!);
            var colors = player.Timeline.Where(p => p.Track == Track.Video)
                .Select(p => IllustrationColors(player.Read(p), checkPosition: true)).ToArray();
            int first = Array.FindIndex(colors, c => c.Red > 15000);
            int second = Array.FindIndex(colors, c => c.Green > 15000);
            Console.WriteLine($"Recording images {enabled}: {player.Duration} ms {colors.Length} frames " +
                $"red {first}, green {second}, archived {saved!.Bytes} bytes");
            Assert(colors.Length >= 12 && colors.TakeLast(3).All(c => c == (0, 0)), "text in recording");
            if (enabled) Assert(first >= 1 && second > first && colors.Skip(second).All(c => c.Red == 0), "motion");
            else Assert(colors.All(c => c == (0, 0)), "default exposed graphics");
        }
        finally
        {
            host.Recorded -= Complete;
            host.Command(LocalCommand.End);
            await host.RecordingFinished;
            host.Configure(active);
        }
    }
}
