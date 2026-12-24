using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Optional check on this PC. No real process starts, no shortcut or
    // command is invoked, no registry data leaves the test.
    static async Task CheckInstalled(string process, string[] phrases)
    {
        var clock = Stopwatch.StartNew();
        var catalog = await Task.Run(InstalledPrograms.Read);
        Console.WriteLine($"Windows catalog: {catalog.Length} entries in {clock.ElapsedMilliseconds} ms");
        RegisteredApp? expected = null;
        foreach (var phrase in phrases)
        {
            var name = phrase; // A resolved model target, never a full utterance.
            var (app, match) = InstalledPrograms.Find(catalog, name);
            Assert(app?.ProcessName == process && (expected == null ||
                string.Equals(app.Executable, expected.Executable, StringComparison.OrdinalIgnoreCase)), "wrong proposal " + phrase);
            expected = app;
            Console.WriteLine($"Name resolution {phrase} -> {process} ({match})");
        }
        Assert(expected != null && (await expected.Fingerprint(default)).Length == 64, "invalid target");
        if (WebHandlers.Refresh().Contains(process))
        {
            var rules = new Boundaries();
            rules.Ignore(new(ExclusionType.Site, "hidden.test"));
            Assert(!rules.Allows(WebHandlers.Current.Describe(process, "launch")), "external web client escaped rule");
        }
        Console.WriteLine("Installed program PASS, read only");
    }

    // Explicit, local-only smoke test. The expected process is an independent
    // guard, never a hint to the resolver or a substitute for the real catalog.
    static async Task LaunchInstalled(string expected, string name, bool complete)
    {
        var catalog = await Task.Run(InstalledPrograms.Read);
        var (entry, match) = InstalledPrograms.Find(catalog, name);
        if (entry == null || entry.ProcessName != expected || entry.Running())
            throw new InvalidOperationException("Need a unique, closed application for this check.");
        var file = new OptionsFile(Path.Combine(Output, $"launch-{Guid.NewGuid():N}"));
        bool OwnProcess(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return string.Equals(process.MainModule?.FileName, entry.Executable, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return false; }
        }
        host = new Desktop(file, () => { }, OwnProcess, devices: false)
        {
            FixtureExecutable = entry.Executable, FixturePrograms = catalog
        };
        var clock = Stopwatch.StartNew();
        var trace = new List<string>();
        host.Trace += step =>
        {
            trace.Add(step);
            Console.WriteLine($"{clock.ElapsedMilliseconds} ms {step}");
        };
        host.Start();
        host.Activate();
        using var provider = new ScriptedPlanner(
            _ => PlanReply(new { action = "read", target = "act", launch = name, complete, observation = "controls",
                risk = "low", confirm = false, reversible = true, others = false, reason = "Запуск" }),
            _ => SingleControl("check", "lastResult", ""));
        try
        {
            clock.Restart();
            host.Submit("Открой " + name);
            await Until(() => !host.Control.Running || host.Pending != null, "application launch", 18000);
            var windows = host.Workspace.Applications().Where(entry.Owns).ToArray();
            Assert(windows.Length > 0 && trace.Count(s => s == "launch") == 1 && host.Pending == null &&
                !trace.Any(s => s is "transfer-wait" or "countdown" or "consent") && trace.Contains("task-verified"),
                "unverified or interrupted launch " + host.LastMessage);
            Assert(provider.Requests.Count == (complete ? 1 : 2), "unexpected extra model decision");
            Console.WriteLine($"PASS {name} -> {entry.Name} ({match})");
        }
        finally
        {
            host.Command(LocalCommand.End);
            if (trace.Contains("launch") && host.Workspace.Applications().Where(entry.Owns).ToArray() is [var window] &&
                OwnProcess(window.Pid) && Native.Pid(window.Handle) == window.Pid)
                PostMessageW(window.Handle, 0x10, 0, 0);
        }
    }

    static async Task DiscoveredPrograms(RegisteredApp fixtureApp, Func<int> launches, Action close)
    {
        var app = fixtureApp with { Name = "Atlas Studio" };
        var settings = host.Options with { Programs = [], Cloud = new(), Exclusions = [] };
        host.Configure(settings);
        host.FixturePrograms = [app];
        var before = launches();
        await FocusFixture();
        int opened = host.Browsers.Count;
        try
        {
            async Task Done() => await Until(() => !host.Control.Running, "finish local launch", 15000);
            async Task<Review> Offer(string phrase)
            {
                host.Submit(phrase);
                await Until(() => host.Pending != null || !host.Control.Running, "discovered offer");
                Assert(host.Pending is { Risk: >= Risk.Significant } && host.LastMessage!.Contains(app.Name) &&
                    host.LastMessage.Contains(app.Executable), "missing launch details " + host.LastMessage);
                return host.Pending!;
            }

            var proposal = await Offer("Атлас Студио.");
            host.Respond(proposal.Id, false);
            await Done();
            proposal = await Offer("Атлас Студин");
            Assert(host.LastMessage!.Contains("похожую"), "uncertain match not disclosed");
            host.Respond(proposal.Id, false);
            await Done();
            proposal = await Offer("Atlas Studio");
            host.Protection.Ignore(new(ExclusionType.Application, app.ProcessName));
            host.Respond(proposal.Id, true);
            await Done();
            Assert(launches() == before, "exclusion during approval");
            host.Submit("Открой Atlas Studio");
            await Done();
            Assert(host.LastMessage == Desktop.Excluded, "excluded program not blocked");
            host.Protection.End();
            host.FixturePrograms = [app, app with { Executable = Path.Combine(Output, "other.exe") }];
            host.Submit("Открой Atlas Studio");
            await Done();
            Assert(host.LastMessage!.Contains("несколько"), "duplicate program");
            host.FixturePrograms = [app];
            proposal = await Offer("Atlas Studio");
            host.Command(LocalCommand.Stop);
            host.Respond(proposal.Id, true);
            await Done();
            Assert(launches() == before, "late consent");
            host.Submit("Открой Атлас Студио");
            await Until(() => !host.Control.Running || host.Pending != null, "automatic launch", 15000);
            Assert(host.Pending == null, "explicit launch requested a review");
            Assert(launches() == before + 1 && Native.Pid(Native.GetForegroundWindow()) == secondaryPid, "failed to launch");
            var launched = Native.GetForegroundWindow();
            Assert(Native.ShowWindowAsync(launched, 6), "minimize test window");
            await Until(() => Native.IsIconic(launched), "minimize");
            await FocusFixture();
            host.Submit("Открой Atlas Studio");
            await Until(() => host.Pending != null || !host.Control.Running, "restore", 15000);
            Assert(host.Pending == null, "restoring a named window requested a review");
            Assert(launches() == before + 1 && !Native.IsIconic(launched) &&
                Native.GetForegroundWindow() == launched, "duplicate start or wrong foreground");
            Assert(host.Browsers.Count == opened, "unexpected built-in browser");
            Console.WriteLine("App discovery PASS: empty manual list, alternate alphabet, uncertainty, exclusion, ambiguity, Stop, launch, restore");
        }
        finally
        {
            close();
            host.FixturePrograms = [];
            host.Protection.End();
            host.Configure(settings);
        }
    }

    static async Task SpokenNames(Dictation audio, bool checkInstalled)
    {
        await FocusFixture();
        string dir = Path.Combine(Output, "names-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"TestWindow-{Guid.NewGuid():N}.exe");
        File.Copy(fixture.StartInfo.FileName, file);
        host.FixtureExecutable = file;
        host.FixturePrograms = [new("Google Chrome", file), new("Chrome", file)];
        host.Configure(host.Options with { Cloud = new(), Programs = [] });
        bool prepared = false;
        void StopBeforeLaunch(string stage)
        {
            if (stage != "launch-ready") return;
            prepared = true;
            host.Command(LocalCommand.Stop);
        }
        host.Trace += StopBeforeLaunch;
        var emptyTrace = host.VoiceTrace.Description;
        try
        {
            var transcripts = new List<string>();
            int success = 0;
            foreach (var phrase in new[] { "Аэрис, открой Гугл Хром.", "Открой Хром.", "Хром.",
                "Открой браузер Гугл Хром.", "Аэрис, открой Хрон." })
            {
                prepared = false;
                var heard = await audio.Say(phrase);
                if (Speakers.Identify(host.Voices.Available, heard.Embedding ?? [], false) == null)
                {
                    Assert(host.Pending == null && !host.Control.Running && host.Browsers.Count == 0,
                        "unrecognized speaker took action");
                    Console.WriteLine("Speaker not recognized, repeating with wake word");
                    audio.Retry();
                    Commands.Addressed(host.Options.Name, phrase, out var retry);
                    heard = await audio.Say(host.Options.Name + ", " + retry);
                }
                await Until(() => !host.Control.Running || host.Pending != null, "spoken name");
                if (prepared)
                {
                    Commands.Addressed(host.Options.Name, heard.Text ?? "", out var request);
                    Assert(host.VoiceTrace.Description != emptyTrace &&
                        !host.VoiceTrace.Description.Contains(file) && !host.VoiceTrace.Description.Contains(phrase),
                        "voice trace missing or includes unfiltered input");
                    transcripts.Add(request);
                    success++;
                }
                else Console.WriteLine("No launch candidate for " + phrase);
                Assert(host.Browsers.Count == 0 && !host.Control.Running, "unexpected window");
            }
            Console.WriteLine($"Spoken program candidates {success}/5");
            Assert(success == 5, "not all names resolved");
            if (checkInstalled) await CheckInstalled("chrome", [.. transcripts]);
        }
        finally
        {
            host.Trace -= StopBeforeLaunch;
            host.FixturePrograms = [];
            host.FixtureExecutable = null;
            host.Command(LocalCommand.End);
        }
    }
}
