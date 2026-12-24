using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Aeris.Windows;
using Aeris.Cloud;
using Aeris.Speech;
using Aeris.UI;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static IEnumerable<T> Under<T>(DependencyObject root) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var nested in Under<T>(child)) yield return nested;
        }
    }

    static void CheckProxySettings()
    {
        var file = new OptionsFile(Path.Combine(Output, $"proxy-{Guid.NewGuid():N}"));
        var opts = new Options { Cloud = new(false), Voice = new(Microphone: false) };
        opts.Shortcuts[LocalCommand.Stop] = Preferences.ParseShortcut("Ctrl+Alt+F11");
        file.Save(opts);
        host = new Desktop(file, () => { }, _ => false, devices: false);
        Assert(host.Options.Cloud.NetworkProxy() == null, "unexpected default proxy");
        const string password = "test#secret:@";
        foreach (bool on in new[] { true, false, true })
        {
            host.Settings();
            var view = host.PreferencesWindow!;
            view.Navigate("Модели и сеть");
            view.UpdateLayout();
            Assert(!Under<Expander>(view).Any(), "legacy Expander found in S1 settings");
            var toggle = Under<CheckBox>(view).Single(c => c.Content?.ToString()?.StartsWith("Использовать прокси") == true);
            Assert(toggle.IsChecked != on, "proxy switch was not restored");
            toggle.IsChecked = on;
            view.UpdateLayout();
            TextBox Field(string caption) => Under<TextBox>(view.Body).Single(t => AutomationProperties.GetName(t) == caption);
            var secret = Under<PasswordBox>(view.Body).Single(p => AutomationProperties.GetName(p) == "Пароль");
            if (host.Options.Cloud.ProtectedProxy == null)
            {
                Field("Сервер").Text = "proxy.invalid";
                Field("Порт").Text = "70000";
                Field("Логин").Text = "example-user";
                secret.Password = password;
                view.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(host.PreferencesWindow != null && file.Load().Cloud.ProtectedProxy == null, "invalid port saved");
                Field("Порт").Text = "8080";
            }
            else Assert(secret.Password == password, "stored password lost");
            view.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null, view.Error.Text);
            var cloud = file.Load().Cloud;
            Assert((cloud.NetworkProxy() != null) == on && (host.Options.Cloud.NetworkProxy() != null) == on, "route mismatch");
            var raw = File.ReadAllText(Path.Combine(file.Root, "settings.json"));
            Assert(!raw.Contains(password) && !raw.Contains("proxy.invalid") && !raw.Contains("example-user"), "plaintext stored");
            var saved = ModelProxy.Read(cloud.ProtectedProxy)!;
            Assert(saved.Password == password && saved.User == "example-user" && saved.Port == 8080, "proxy data lost");
        }
        try { ModelProxy.Read("damaged"); throw new Exception("silent direct fallback"); }
        catch (InvalidDataException) { }
        host.Dispose();
        Console.WriteLine("Proxy settings PASS");
    }

    static void CheckSpeechSetup()
    {
        var tempRoot = Path.Combine(Output, $"speech-setup-{Guid.NewGuid():N}");
        var tempHome = Path.Combine(tempRoot, "home");
        var tempCache = Path.Combine(tempRoot, "hf");
        Directory.CreateDirectory(tempHome);
        Directory.CreateDirectory(tempCache);

        var emptyCpu = SpeechSetup.Inspect("auto", tempHome, tempCache, hasNvidiaGpu: false);
        Assert(!emptyCpu.Ready && !emptyCpu.HasPython && !emptyCpu.HasRequiredWhisper && !emptyCpu.HasSpeakerModel,
            "empty environment must not report speech ready");
        Assert(emptyCpu.EstimatedDownloadText(false).Contains("МБ"), "expected MB estimate for CPU Whisper");

        var emptyGpu = SpeechSetup.Inspect("auto", tempHome, tempCache, hasNvidiaGpu: true);
        Assert(emptyGpu.EstimatedDownloadText(true).Contains("ГБ"), "expected GB estimate for GPU Whisper");

        // Render the actual WPF notification/setup dialog to verify XAML resources & bindings.
        var dialog = new SpeechSetupWindow(emptyGpu);
        dialog.Show();
        dialog.UpdateLayout();
        Assert(dialog.SelectedGpu, "GPU acceleration should default to checked when NVIDIA GPU is detected");
        dialog.Close();

        // Populate CPU Whisper + Python + speaker model and verify inspection transitions cleanly.
        var py = Path.Combine(tempHome, "tools", "speech", "Scripts", "python.exe");
        var speaker = Path.Combine(tempHome, "tools", "speaker", "wespeaker_en_voxceleb_resnet34_LM.onnx");
        var smallBin = Path.Combine(tempCache, SpeechSetup.WhisperSmallCacheDir, "snapshots", "rev1", "model.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(py)!);
        Directory.CreateDirectory(Path.GetDirectoryName(speaker)!);
        Directory.CreateDirectory(Path.GetDirectoryName(smallBin)!);
        File.WriteAllText(py, "");
        File.WriteAllText(speaker, "");
        File.WriteAllText(smallBin, "");

        var readyAuto = SpeechSetup.Inspect("auto", tempHome, tempCache, hasNvidiaGpu: true);
        Assert(readyAuto.Ready && readyAuto.HasWhisperSmall && !readyAuto.HasWhisperTurbo,
            "CPU Whisper should satisfy auto mode");
        var needCuda = SpeechSetup.Inspect("cuda", tempHome, tempCache, hasNvidiaGpu: true);
        Assert(!needCuda.Ready, "explicit cuda mode must require Whisper Turbo");

        Console.WriteLine("Speech setup & Whisper dialog PASS");
    }

    static void CheckNativeAgentPruning()
    {
        var msgs = new List<AgentMessage> { AgentMessage.User("Выполни серию шагов", null) };
        for (int i = 0; i < 3; i++)
        {
            msgs.Add(AgentMessage.Tool($"c{i}",
                $"Выполнен клик #{i}.\n\nАктивное окно: Browser\nВидимые элементы (target='#N' или x,y 0..1000):\n#1 Кнопка {i}",
                null));
        }
        // Under cap (3 UIA dumps, 0 images): must keep prefix intact for prompt caching.
        Assert(!Desktop.NativeAgent.PruneMessages(msgs), "must not prune at or below text observation cap");

        // 4th UIA dump in Spot-Eyes mode (0 images): must prune older dumps down to the 2 newest.
        msgs.Add(AgentMessage.Tool("c3",
            "Выполнен клик #3.\n\nАктивное окно: Browser\nВидимые элементы (target='#N' или x,y 0..1000):\n#1 Кнопка 3",
            null));
        Assert(Desktop.NativeAgent.PruneMessages(msgs), "Spot-Eyes text observations must prune even with 0 images");

        int fullDumps = msgs.Count(m => m.Role == AgentRole.ToolResult && m.Text.Contains("Видимые элементы (target=", StringComparison.Ordinal));
        int prunedDumps = msgs.Count(m => m.Role == AgentRole.ToolResult && m.Text.Contains("[устаревший список элементов скрыт]", StringComparison.Ordinal));
        Assert(fullDumps == 2 && prunedDumps == 2, $"expected 2 full + 2 pruned dumps, got {fullDumps}/{prunedDumps}");
        Assert(msgs[^1].Text.Contains("#1 Кнопка 3") && msgs[^2].Text.Contains("#1 Кнопка 2"), "newest 2 observations must stay intact");
        Assert(msgs[1].Text.StartsWith("Выполнен клик #0."), "pruned entry must preserve action summary");
        Console.WriteLine("NativeAgent Spot-Eyes pruning PASS");
    }

    static async Task CheckUiRedesign()
    {
        CheckSettingsFile();
        CheckProxySettings();
        CheckSpeechSetup();
        CheckNativeAgentPruning();

        var file = new OptionsFile(Path.Combine(Output, $"ui-s1-{Guid.NewGuid():N}"));
        var initial = new Options { Cloud = new(false), Voice = new(Microphone: false), Motion = true };
        initial.Shortcuts[LocalCommand.Stop] = Preferences.ParseShortcut("Ctrl+Alt+F12");
        file.Save(initial);
        host = new Desktop(file, () => { }, _ => false, devices: false);
        try
        {
            // 1. Test D1 Drop (IrisOrb) smooth 60 FPS spring physics & all poses
            var drop = host.Icon;
            drop.Show();
            await Until(() => drop.IsVisible && drop.ActualWidth > 0, "D1 drop visible");
            drop.Set(Pose.Idle, working: false, motion: true);
            Assert(drop.Current == Pose.Idle && drop.Sphere.CurrentOpen <= 0.05, "D1 initial idle open");

            drop.Set(Pose.Listen, working: false, motion: true);
            Assert(drop.Current == Pose.Listen, "D1 pose listen");
            double openBefore = drop.Sphere.CurrentOpen;
            drop.Sphere.Step(0.016);
            double openAfterOneFrame = drop.Sphere.CurrentOpen;
            Assert(openAfterOneFrame > openBefore && openAfterOneFrame < 0.80,
                $"D1 must animate smoothly on wake (got {openBefore:F3} -> {openAfterOneFrame:F3})");
            for (int f = 0; f < 65; f++) drop.Sphere.Step(0.016);
            Assert(Math.Abs(drop.Sphere.CurrentOpen - 0.88) < 0.06,
                $"D1 spring did not settle near Listen target ({drop.Sphere.CurrentOpen:F3})");

            // Render key D1 poses to PNG for visual inspection
            var renderPoses = new (Pose Pose, bool Work, string Name)[]
            {
                (Pose.Idle, false, "idle"),
                (Pose.Listen, false, "listen"),
                (Pose.Hearing, false, "hearing"),
                (Pose.Work, true, "work"),
                (Pose.Held, false, "held")
            };
            foreach (var (pose, work, tag) in renderPoses)
            {
                drop.Set(pose, work, motion: true);
                for (int f = 0; f < 45; f++) drop.Sphere.Step(0.016);
                drop.Sphere.InvalidateVisual();
                drop.UpdateLayout();
                await Task.Delay(35);
                Render(drop, "ui-d1-" + tag);
            }
            // Verify every single Pose enum value transitions & renders cleanly without exception
            foreach (var pose in Enum.GetValues<Pose>())
            {
                drop.Set(pose, pose == Pose.Work, motion: true);
                drop.Sphere.Step(0.016);
                drop.Sphere.InvalidateVisual();
            }
            drop.Set(Pose.Idle, false, motion: false);
            Assert(drop.Sphere.CurrentOpen == 0.0, "D1 reduced-motion snap");
            Console.WriteLine("Drop D1 60 FPS PASS (all 12 poses + spring interpolation)");

            // 2. Test S1 Settings window: 4 tabs, zero Expanders, layout/overflow/clipping, search, Save & Cancel
            host.Settings();
            var view = host.PreferencesWindow!;
            await Until(() => view.IsVisible, "S1 preferences visible");
            await Task.Delay(120);
            view.UpdateLayout();

            var nav = view.Navigation.Children.OfType<Button>().ToList();
            Assert(nav.Count == 3, $"expected 3 clean S1 pages, got {nav.Count}");
            Assert(view.ExportBtn.IsVisible && view.ImportBtn.IsVisible, "header export/import icon buttons");
            int totalToggles = 0, totalCombos = 0;
            for (int i = 0; i < nav.Count; i++)
            {
                var btn = nav[i];
                string name = AutomationProperties.GetName(btn);
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(40);
                view.UpdateLayout();
                Assert(view.Heading.Text == name, $"heading mismatch {view.Heading.Text} != {name}");
                Assert(view.Scroll.ScrollableWidth <= 1, $"horizontal overflow on {name}: {view.Scroll.ScrollableWidth}");
                Assert(!Under<Expander>(view).Any(), $"Expander found on {name}");

                foreach (var input in Under<FrameworkElement>(view.Body).Where(c => c is Button or CheckBox or ComboBox or TextBox))
                {
                    if (!input.IsVisible) continue;
                    if (input is ComboBox or TextBox)
                        Assert(AutomationProperties.GetName(input).Length > 0, $"missing accessible name on {name}");
                    var x = input.TranslatePoint(new(), view.Body).X;
                    Assert(x >= -2 && x + input.ActualWidth <= view.Body.ActualWidth + 2,
                        $"clipped control on {name}: x={x:F1}, w={input.ActualWidth:F1}, body={view.Body.ActualWidth:F1}");
                }

                totalToggles += Under<CheckBox>(view.Body).Count();
                totalCombos += Under<ComboBox>(view.Body).Count();
                Render(view, $"ui-s1-page-{i}");
            }
            Assert(totalToggles >= 3 && totalCombos >= 6, $"unexpected control counts: toggles={totalToggles}, combos={totalCombos}");

            // Test SearchBox navigation
            view.SearchBox.Text = "прокси";
            await Task.Delay(25);
            Assert(view.Heading.Text == "Модели и сеть", $"search 'прокси' went to {view.Heading.Text}");
            view.SearchBox.Text = "лимит";
            await Task.Delay(25);
            Assert(view.Heading.Text == "Расходы и защита", $"search 'лимит' went to {view.Heading.Text}");
            view.SearchBox.Text = "клавиши";
            await Task.Delay(25);
            Assert(view.Heading.Text == "Основное", $"search 'клавиши' went to {view.Heading.Text}");

            // Test unified Role Builder (Brain + Eyes + Speech) with neutral model names
            view.Navigate("Модели и сеть");
            view.UpdateLayout();
            var brainCombo = Under<ComboBox>(view.Body).Single(c => AutomationProperties.GetName(c) == "Мозг");
            var eyesCombo = Under<ComboBox>(view.Body).Single(c => AutomationProperties.GetName(c) == "Глаза");
            var speechCombo = Under<ComboBox>(view.Body).Single(c => AutomationProperties.GetName(c) == "Распознавание речи");
            Assert(brainCombo.Items.Count >= 5 && eyesCombo.Items.Count >= 6 && speechCombo.Items.Count == 3, "role builder combos");
            foreach (var item in brainCombo.Items)
            {
                var label = item?.ToString() ?? "";
                Assert(!label.Contains("Продвинутый") && !label.Contains("Экономичный"), $"subjective tier label leaked: {label}");
            }
            brainCombo.SelectedItem = new PlannerRef(Model.LunaFast);
            eyesCombo.SelectedItem = new PlannerRef(Model.Terra);

            // Verify secret-free JSON export/import round-trip
            var proxyCloud = new CloudSettings(true, new PlannerRef(Model.Custom, "LocalOllama"))
            {
                Eyes = new PlannerRef(Model.Terra),
                ProtectedProxy = new ModelProxy(true, "https", "secret-proxy.local", 8080, "u", "super-secret-pass").Protect(),
                Profiles = new() { ["LocalOllama"] = new("qwen2.5:14b", ModelApi.ChatCompletions, "http://127.0.0.1:11434/v1/chat/completions", 0m, 0m) },
                Speech = new SpeechConfig(SpeechProvider.OpenAiCompatible, "http://127.0.0.1:8000/v1/audio/transcriptions", "whisper-large-v3")
            };
            var exported = ConfigPreset.ExportJson(proxyCloud, "Test Pack");
            Assert(!exported.Contains("super-secret-pass") && !exported.Contains("secret-proxy.local") && !exported.Contains("ProtectedProxy"),
                "exported config leaked proxy secret!");
            var reimported = ConfigPreset.ImportJson(exported, new CloudSettings { ProtectedProxy = proxyCloud.ProtectedProxy });
            Assert(reimported.Primary == proxyCloud.Primary && reimported.Eyes == proxyCloud.Eyes &&
                   reimported.Speech?.ModelId == "whisper-large-v3" && reimported.ProtectedProxy == proxyCloud.ProtectedProxy,
                "config preset import round-trip mismatch");

            // Verify ChatGPT subscription preset uses clean "ChatGPT · <model>" names without synthetic Мозг/Глаза wrappers
            var subCloud = ConfigPreset.BuildChatGptSubscription(new CloudSettings(), "gpt-5.4-mini", "gpt-5.4");
            Assert(subCloud.Primary.Name == "ChatGPT · gpt-5.4-mini" && subCloud.Eyes?.Name == "ChatGPT · gpt-5.4", "clean ChatGPT profile names");

            view.Navigate("Основное");
            view.UpdateLayout();
            var motionToggle = Under<CheckBox>(view.Body).Single(c => c.Content?.ToString() == "Плавная анимация Капли");
            ((IToggleProvider)new CheckBoxAutomationPeer(motionToggle)).Toggle();
            var wakeName = Under<TextBox>(view.Body).Single(t => AutomationProperties.GetName(t) == "Имя для вызова");
            wakeName.Text = "Айрис";

            view.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null, "save failed: " + view.Error.Text);
            var saved = file.Load();
            Assert(saved.Motion == false && saved.Name == "Айрис" &&
                   saved.Cloud.Primary.Kind == Model.LunaFast && saved.Cloud.Eyes?.Kind == Model.Terra,
                $"S1 save mismatch: motion={saved.Motion}, name={saved.Name}, primary={saved.Cloud.Primary}, eyes={saved.Cloud.Eyes}");

            // Test Cancel discards edits
            host.Settings();
            var view2 = host.PreferencesWindow!;
            view2.Navigate("Основное");
            view2.UpdateLayout();
            Under<TextBox>(view2.Body).Single(t => AutomationProperties.GetName(t) == "Имя для вызова").Text = "НеСохранять";
            view2.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null && file.Load().Name == "Айрис", "cancel did not discard edits");

            // Test Drop quick microphone toggle
            bool micBefore = host.Options.Voice.Microphone;
            host.ToggleMicrophone();
            Assert(host.Options.Voice.Microphone == !micBefore, "ToggleMicrophone did not flip mic state");
            host.ToggleMicrophone();
            Assert(host.Options.Voice.Microphone == micBefore, "ToggleMicrophone did not restore mic state");

            // Test automatic hot-reload when settings.json is modified externally before opening Preferences
            var extOptions = file.Load();
            extOptions.Cloud = extOptions.Cloud with { Primary = new PlannerRef(Model.Flash), ReasoningEffort = "medium" };
            var settingsJsonPath = Path.Combine(file.Root, "settings.json");
            await Task.Delay(30);
            new OptionsFile(file.Root).Save(extOptions);
            File.SetLastWriteTimeUtc(settingsJsonPath, DateTime.UtcNow.AddSeconds(2));
            host.Settings();
            var view3 = host.PreferencesWindow!;
            Assert(host.Options.Cloud.Primary.Kind == Model.Flash && host.Options.Cloud.EffectiveReasoningEffort == "medium",
                "external settings.json edit was not hot-reloaded");
            view3.Navigate("Модели и сеть");
            view3.UpdateLayout();
            var reloadedBrain = Under<ComboBox>(view3.Body).Single(c => AutomationProperties.GetName(c) == "Мозг");
            Assert(reloadedBrain.SelectedItem is PlannerRef rpr && rpr.Kind == Model.Flash, "reloaded primary not reflected in UI");
            view3.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Test instant live UI translation (RU -> EN -> Cancel rollback -> EN + Save -> Auto) via footer flag dropdown
            host.Settings();
            var viewLang = host.PreferencesWindow!;
            viewLang.Navigate("Основное");
            viewLang.UpdateLayout();
            var whisperLangCombo = Under<ComboBox>(viewLang.Body).Single(c => AutomationProperties.GetName(c) == "Язык Whisper");
            Assert(viewLang.LangLabel.Text.StartsWith("Авто") && whisperLangCombo.Items.Count >= 4, "language controls");

            // Open popup and verify exactly 3 items (Auto, Russian, English — no future placeholders)
            viewLang.LangBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(viewLang.LangMenuItems.Children.Count == 3, $"expected 3 language menu items, got {viewLang.LangMenuItems.Children.Count}");
            var enMenuItem = viewLang.LangMenuItems.Children.OfType<Button>().Single(b => b.Tag?.ToString() == AppLocale.English);
            enMenuItem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            viewLang.UpdateLayout();

            // Window must translate IMMEDIATELY without clicking Save!
            Assert(viewLang.Title == "AERIS • Settings" && viewLang.Heading.Text == "General" &&
                   viewLang.Save.Content?.ToString() == "Save" && viewLang.LangLabel.Text == "English",
                $"instant EN translation failed: title={viewLang.Title}, heading={viewLang.Heading.Text}");

            // Cancel must roll back AppLocale cleanly
            viewLang.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null && AppLocale.IsRussian && host.Options.Language == AppLocale.Auto,
                "Cancel did not roll back live language preview");

            // Now switch to EN + Whisper auto-detect and Save
            host.Settings();
            var viewSaveEn = host.PreferencesWindow!;
            await Until(() => viewSaveEn.IsVisible, "reopened preferences visible");
            viewSaveEn.SelectUiLanguageLive(AppLocale.English);
            viewSaveEn.UpdateLayout();
            Render(viewSaveEn, "ui-s1-en-page-0");
            Under<ComboBox>(viewSaveEn.Body).Single(c => AutomationProperties.GetName(c) == "Whisper language").SelectedIndex = 1;
            viewSaveEn.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null, "language save failed: " + viewSaveEn.Error.Text);
            Assert(AppLocale.IsEnglish && host.Options.Language == AppLocale.English &&
                   host.Options.Voice.Language == AppLocale.Detect &&
                   host.Options.ResolvedSpeechLanguage == null &&
                   host.Options.Commands[LocalCommand.Stop] == "Stop",
                $"English switch mismatch: lang={host.Options.Language}, voiceLang={host.Options.Voice.Language}, stop={host.Options.Commands[LocalCommand.Stop]}");

            // Reopen Preferences in English and verify translated pages, search, and zero layout clipping
            host.Settings();
            var viewEn = host.PreferencesWindow!;
            await Until(() => viewEn.IsVisible, "EN preferences visible");
            await Task.Delay(80);
            viewEn.UpdateLayout();
            Assert(viewEn.Title == "AERIS • Settings" && viewEn.Save.Content?.ToString() == "Save" && viewEn.LangLabel.Text == "English", "EN chrome labels");
            viewEn.SearchBox.Text = "proxy";
            await Task.Delay(25);
            Assert(viewEn.Heading.Text == "Models & Network", $"EN search 'proxy' went to {viewEn.Heading.Text}");
            viewEn.Navigate("General");
            viewEn.UpdateLayout();
            foreach (var input in Under<FrameworkElement>(viewEn.Body).Where(c => c is Button or CheckBox or ComboBox or TextBox))
            {
                if (!input.IsVisible) continue;
                var x = input.TranslatePoint(new(), viewEn.Body).X;
                Assert(x >= -2 && x + input.ActualWidth <= viewEn.Body.ActualWidth + 2,
                    $"EN clipped control: x={x:F1}, w={input.ActualWidth:F1}, body={viewEn.Body.ActualWidth:F1}");
            }
            // Restore Auto UI + Auto Whisper language
            viewEn.SelectUiLanguageLive(AppLocale.Auto);
            viewEn.UpdateLayout();
            Assert(viewEn.Heading.Text == "Основное" && viewEn.LangLabel.Text.StartsWith("Авто"), "instant RU restore failed");
            Under<ComboBox>(viewEn.Body).Single(c => AutomationProperties.GetName(c) == "Язык Whisper").SelectedIndex = 0;
            viewEn.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(host.PreferencesWindow == null && host.Options.Language == AppLocale.Auto &&
                   host.Options.Voice.Language == AppLocale.Auto,
                "restore Auto language failed");

            Console.WriteLine($"Settings S1 PASS: 3 clean pages, 0 Expanders, {totalToggles} toggles, {totalCombos} combos, RU/EN localization + Whisper language");

            // 3. Test OS primitives (WebFetcher HTML->text & mismatch warning, InstalledPrograms catalog, SystemDevices read)
            Assert(WebFetcher.HtmlToText("<html><script>evil()</script><body><h1>Привет</h1> <p>Мир &amp; Тест</p></body></html>") == "Привет Мир & Тест",
                "WebFetcher HtmlToText");
            bool badUrlRejected = false;
            try { WebFetcher.ValidateHttpUri("file:///C:/Windows/win.ini"); }
            catch (FormatException) { badUrlRejected = true; }
            Assert(badUrlRejected, "WebFetcher must reject file:// URLs");
            var apps = InstalledPrograms.Read();
            Assert(apps.Length > 0, "InstalledPrograms catalog empty");
            var audioOut = await new SystemDevices().Read("output", CancellationToken.None);
            Assert(audioOut != null && audioOut.Level is >= 0 and <= 100, "SystemDevices output read");
            Console.WriteLine($"OS Primitives PASS: {apps.Length} apps, output volume={audioOut!.Level}% (muted={!audioOut.Enabled})");
        }
        finally
        {
            host.Dispose();
        }
    }

    static void CheckSettingsFile()
    {
        var store = new OptionsFile(Directory.CreateDirectory(Path.Combine(Output, $"settings-{Guid.NewGuid():N}")).FullName);
        string file = Path.Combine(store.Root, "settings.json");
        var valid = new Options { Cloud = new(false), Voice = new(Microphone: false) };
        store.Save(valid);
        var persisted = File.ReadAllBytes(file);
        void Reject(string json)
        {
            File.WriteAllText(file, json);
            bool rejected = false;
            try { store.Load(); }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException) { rejected = true; }
            Assert(rejected && File.ReadAllText(file) == json, "invalid options used or silently overwritten");
        }
        Reject("""{"Name":"A","Name":"B"}""");
        Reject("""{"Cloud":null}""");
        Reject("""{"Shortcuts":{}}""");
        Reject("""{"Commands":{}}""");
        Reject("""{"Programs":[null]}""");
        Reject("""{"Voice":{"Vocabulary":"A\nB"}}""");
        Reject("""{"Exclusions":[{"Type":77,"Value":"alpha"}]}""");
        Reject("""{"Limits":{"Day":-1}}""");
        Reject("""{"Tools":[100]}""");
        Reject("""{"Cloud":{"Primary":"missing"}}""");
        Reject("""{"Cloud":{"Primary":4}}""");
        Reject("""{"Cloud":{"Primary":5}}""");
        File.WriteAllText(file, """{"Cloud":{"Primary":1,"Fallbacks":[0,3]}}""");
        Assert(store.Load().Cloud.Order.Select(m => m.Kind).SequenceEqual([Model.Flash, Model.Luna]),
            "retire Live without changing other numeric IDs");
        File.WriteAllText(file, """{"Cloud":{"Enabled":true,"Primary":3,"Fallbacks":[1],"Video":true}}""");
        var retired = store.Load().Cloud;
        Assert(!retired.Enabled && !retired.Video && retired.Fallbacks.Count == 0, "retired provider must not redirect data");
        File.WriteAllText(file, """
            {"Cloud":{"Enabled":true,"GoogleSocksPort":10808,"Primary":"old","Profiles":{
                "old":{"Id":"models/gemini-live-1","Api":1,"Url":"https://example.org","InputUsd":1,"OutputUsd":1}
            }}}
            """);
        var migrated = store.Load().Cloud;
        Assert(!migrated.Enabled && migrated.Profiles.Count == 0, "custom Live route survived migration");
        var local = new ModelProfile("local-a", ModelApi.ChatCompletions, "http://127.0.0.1:1234/v1/chat/completions", 0, 0);
        var saved = new CloudSettings(Primary: new PlannerRef(Model.Custom, "Локальная"))
        {
            Profiles = new() { ["Локальная"] = local, ["Запасная"] = local with { Id = "local-b" } },
            Fallbacks = [new PlannerRef(Model.Custom, "Запасная"), Model.Luna]
        };
        store.Save(valid with { Cloud = saved });
        var loaded = store.Load().Cloud;
        Assert(loaded.Order.SequenceEqual(saved.Order) && loaded.Profile(loaded.Primary) == local &&
            loaded.HasLocal && !loaded.Video && loaded.Profile(loaded.Fallbacks[0])?.Id == "local-b",
            "model profiles lost across settings round trip");
        var malformed = valid with { Programs = [new("Почта", @"C:\Demo\Mail.exe", "описание" + Environment.NewLine + "новая команда")] };
        Reject(JsonSerializer.Serialize(malformed));
        File.WriteAllBytes(file, persisted);
        bool failed = false;
        try { store.Save(malformed); }
        catch (FormatException) { failed = true; }
        var actual = store.Load();
        Assert(failed && persisted.SequenceEqual(File.ReadAllBytes(file)) && !actual.Cloud.Enabled &&
            !actual.Voice.Microphone, "invalid write or unexpected default");
        Console.WriteLine("Settings file PASS: invalid registrations, safety controls, exclusions and duplicate entries");
    }

    static async Task PreferencesTest(OptionsFile file)
    {
        CheckSettingsFile();
        host.Command(LocalCommand.End);
        var original = host.Options;
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            host.Settings();
            var view = host.PreferencesWindow!;
            await Until(() => screen.Work.Covers(view.Bounds()) && view.IsVisible, "preferences on selected screen");
            await Task.Delay(180);
            Assert(screen.Work.Covers(view.Bounds()), "preferences moved after DPI change");
            string prefix = screen.Primary ? "settings" : "settings-compact";
            if (!screen.Primary) { view.Width = view.MinWidth; view.Height = view.MinHeight; }
            var navigation = view.Navigation.Children.OfType<Button>().ToList();
            Assert(navigation.Count == 3, "missing settings pages");
            int menus = 0, checks = 0, edited = 0;
            foreach (var button in navigation)
            {
                string name = AutomationProperties.GetName(button);
                button.RaiseEvent(new(Button.ClickEvent));
                await Task.Delay(40);
                view.UpdateLayout();
                Assert(view.Heading.Text == name && view.Scroll.HorizontalOffset == 0 &&
                    view.Scroll.ScrollableWidth <= 1, "page layout " + name);
                var y = button.TranslatePoint(new(), view.Sections).Y;
                Assert(y >= -1 && y + button.ActualHeight <= view.Sections.ActualHeight + 1, "section clipped " + name);
                var inputs = Under<FrameworkElement>(view.Body).Where(c => c is Button or CheckBox or ComboBox or TextBox);
                foreach (var input in inputs)
                {
                    if (input is TextBox wake && AutomationProperties.GetName(wake) == "Имя для вызова")
                    {
                        wake.Text = "Айрис";
                    }
                    if (!input.IsVisible) continue;
                    if (input is ComboBox or TextBox)
                        Assert(AutomationProperties.GetName(input).Length > 0, "missing accessible name on " + name);
                    var x = input.TranslatePoint(new(), view.Body).X;
                    Assert(x >= -2 && x + input.ActualWidth <= view.Body.ActualWidth + 2, "clipped field " + name);
                }
                Render(view, prefix + "-" + navigation.IndexOf(button));
                foreach (var box in Under<CheckBox>(view.Body).Where(c => c.IsEnabled))
                {
                    checks++;
                    if (box.Content?.ToString() != "Плавная анимация Капли") continue;
                    ((IToggleProvider)new CheckBoxAutomationPeer(box)).Toggle();
                    Assert(box.IsChecked == !original.Motion, "check mark");
                    edited++;
                }
                foreach (var combo in Under<ComboBox>(view.Body))
                {
                    menus++;
                    Assert(combo.SelectedIndex >= 0 && combo.Items.Count > 0, "selection lost " + name);
                    if (AutomationProperties.GetName(combo) != "Движок Whisper") continue;
                    var peer = (IExpandCollapseProvider)new ComboBoxAutomationPeer(combo);
                    var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
                    peer.Expand();
                    await Until(() => popup.IsOpen && popup.Child is { IsVisible: true }, "open combo");
                    await Task.Delay(65);
                    var items = Under<ComboBoxItem>(popup.Child!).ToList();
                    Assert(items.Count == combo.Items.Count && items.All(i => i.ActualHeight >= 23) &&
                        ((FrameworkElement)popup.Child!).ActualWidth >= combo.ActualWidth - 1, "combo list");
                    combo.SelectedIndex = (combo.SelectedIndex + 1) % combo.Items.Count;
                    peer.Collapse();
                    Assert(!combo.IsDropDownOpen, "close combo");
                    edited++;
                }
                if (view.Scroll.ScrollableHeight > 0)
                {
                    view.Scroll.ScrollToBottom();
                    await Until(() => view.Scroll.VerticalOffset > 0, "scroll " + name);
                    var bar = Under<ScrollBar>(view.Scroll).First(s => s.IsVisible && s.Orientation == Orientation.Vertical);
                    var grip = Under<Thumb>(bar).First();
                    Assert(grip.ActualHeight > 5 && grip.ActualHeight < bar.ActualHeight && bar.ActualWidth <= 14,
                        $"scroll bar {name} {bar.ActualWidth} x {bar.ActualHeight}, thumb {grip.ActualHeight}");
                }
            }
            Assert(menus >= 6 && checks >= 3 && edited == 2, "settings missing");
            if (screen.Primary)
            {
                view.Save.RaiseEvent(new(Button.ClickEvent));
                var updated = file.Load();
                Assert(host.PreferencesWindow == null && updated.Motion == !original.Motion &&
                    updated.Name == "Айрис" &&
                    updated.Voice.Recognizer != original.Voice.Recognizer, "save options " + view.Error.Text);
                host.Configure(original);
            }
            else
            {
                view.Cancel.RaiseEvent(new(Button.ClickEvent));
                Assert(host.PreferencesWindow == null && file.Load().Motion == original.Motion &&
                    file.Load().Voice == original.Voice, "cancel changes");
            }
            Console.WriteLine($"Preferences PASS: scale {screen.Scale}, {navigation.Count} pages, {menus} menus, {checks} toggles");
        }
        host.Switch(Display.All()[0]);
        await FocusFixture();
    }
}
