using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Aeris.Cloud;
using Aeris.Core;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Preferences
{
    ObservableCollection<PlannerRef> plannerModels = null!;
    ObservableCollection<object> eyesChoices = null!;
    ObservableCollection<object> fallbackChoices = null!;
    ComboBox primaryCombo = null!;
    ComboBox eyesCombo = null!;
    readonly List<ComboBox> fallbackCombos = [];
    Func<CloudSettings>? readCurrentCloud;
    Action<CloudSettings>? ApplyImportedCloud;

    static readonly string[] DefaultChatGptModels =
    [
        "gpt-6-luna", "gpt-6.1-terra", "gpt-6.2-sol", "gpt-6.3-astra"
    ];

    CloudSettings ReadCurrentCloudSnapshot() => readCurrentCloud?.Invoke() ?? edit.Cloud;

    static CloudSettings MigrateLegacyChatGptNames(CloudSettings cloud)
    {
        bool changed = false;
        var profiles = new Dictionary<string, ModelProfile>(cloud.Profiles);
        var primary = cloud.Primary;
        var eyes = cloud.Eyes;

        foreach (var legacy in new[] { "ChatGPT · Мозг", "ChatGPT · Глаза" })
        {
            if (profiles.TryGetValue(legacy, out var prof) && prof.UseChatGptOAuth)
            {
                string nextName = ConfigPreset.ChatGptPrefix + prof.Id;
                profiles.Remove(legacy);
                profiles[nextName] = prof;
                if (primary.Kind == Model.Custom && primary.Name == legacy) primary = new(Model.Custom, nextName);
                if (eyes is { Kind: Model.Custom } e && e.Name == legacy) eyes = new(Model.Custom, nextName);
                changed = true;
            }
        }
        return changed ? cloud with { Primary = primary, Eyes = eyes, Profiles = profiles } : cloud;
    }

    static bool IsAutoChatGptProfile(string name, ModelProfile? profile) =>
        profile?.UseChatGptOAuth == true && name.StartsWith(ConfigPreset.ChatGptPrefix, StringComparison.Ordinal);

    static string SameModelLabel => AppLocale.T("Та же модель", "Same model");
    static string NoneLabel => AppLocale.T("Нет", "None");

    void ModelsPage()
    {
        var pageName = AppLocale.T("Модели и сеть", "Models & Network");
        Page(pageName);
        Index(pageName, "модели сеть прокси ключи роли мозг глаза речь stt размышления reasoning effort chatgpt подписка вход oauth openai openrouter anthropic claude deepseek ollama резерв models network proxy keys roles brain eyes speech voice fallback");

        var cloud = MigrateLegacyChatGptNames(edit.Cloud);
        if (!cloud.Profiles.ContainsValue(OpenRouter.Qwen4) && !cloud.Profiles.ContainsKey("Qwen4 · OpenRouter"))
        {
            var profiles = new Dictionary<string, ModelProfile>(cloud.Profiles) { ["Qwen4 · OpenRouter"] = OpenRouter.Qwen4 };
            cloud = cloud with { Profiles = profiles };
        }

        plannerModels = new ObservableCollection<PlannerRef>();
        bool chatGptConnected = !desktop.Isolated && ChatGptOAuth.IsConnected;
        if (chatGptConnected)
        {
            foreach (var id in DefaultChatGptModels)
                plannerModels.Add(new(Model.Custom, ConfigPreset.ChatGptPrefix + id));
        }
        foreach (var (name, profile) in cloud.Profiles)
        {
            if (profile.IsGeminiLive) continue;
            var r = new PlannerRef(Model.Custom, name);
            if (!plannerModels.Contains(r)) plannerModels.Add(r);
        }
        foreach (var m in Models.Planners)
            plannerModels.Add(new PlannerRef(m));

        eyesChoices = new ObservableCollection<object>([SameModelLabel, .. plannerModels.Cast<object>()]);
        fallbackChoices = new ObservableCollection<object>([NoneLabel, .. plannerModels.Cast<object>()]);

        void SyncChatGptModelsIntoRoles(IReadOnlyList<string> modelIds, string? selectBrainId = null, string? selectEyesId = null)
        {
            var prevPrimary = primaryCombo.SelectedItem as PlannerRef?;
            var prevEyes = eyesCombo.SelectedItem;

            // Remove old ChatGPT subscription entries so we replace cleanly with live plan list.
            for (int i = plannerModels.Count - 1; i >= 0; i--)
            {
                if (plannerModels[i].Kind == Model.Custom &&
                    plannerModels[i].Name?.StartsWith(ConfigPreset.ChatGptPrefix, StringComparison.Ordinal) == true)
                {
                    var item = plannerModels[i];
                    plannerModels.RemoveAt(i);
                    eyesChoices.Remove(item);
                    fallbackChoices.Remove(item);
                }
            }

            var ordered = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in modelIds)
                if (!string.IsNullOrWhiteSpace(id) && seen.Add(id.Trim())) ordered.Add(id.Trim());

            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var r = new PlannerRef(Model.Custom, ConfigPreset.ChatGptPrefix + ordered[i]);
                plannerModels.Insert(0, r);
                eyesChoices.Insert(1, r);
                fallbackChoices.Insert(1, r);
            }

            if (selectBrainId != null)
            {
                var br = new PlannerRef(Model.Custom, ConfigPreset.ChatGptPrefix + selectBrainId);
                if (!plannerModels.Contains(br))
                {
                    plannerModels.Insert(0, br);
                    eyesChoices.Insert(1, br);
                    fallbackChoices.Insert(1, br);
                }
                primaryCombo.SelectedItem = br;
            }
            else if (prevPrimary is { } pp && plannerModels.Contains(pp))
            {
                primaryCombo.SelectedItem = pp;
            }
            else if (plannerModels.Count > 0)
            {
                primaryCombo.SelectedItem = plannerModels[0];
            }

            if (selectEyesId != null)
            {
                var er = new PlannerRef(Model.Custom, ConfigPreset.ChatGptPrefix + selectEyesId);
                if (!plannerModels.Contains(er))
                {
                    plannerModels.Insert(0, er);
                    eyesChoices.Insert(1, er);
                    fallbackChoices.Insert(1, er);
                }
                eyesCombo.SelectedItem = er;
            }
            else if (prevEyes != null && eyesChoices.Contains(prevEyes))
            {
                eyesCombo.SelectedItem = prevEyes;
            }
            else
            {
                eyesCombo.SelectedItem = SameModelLabel;
            }
        }

        Card(AppLocale.T("Модели", "Models"), () =>
        {
            primaryCombo = new ComboBox { Width = 265, ItemsSource = plannerModels, SelectedItem = cloud.Primary };
            if (primaryCombo.SelectedItem == null && plannerModels.Count > 0) primaryCombo.SelectedItem = plannerModels[0];
            var brainLabel = AppLocale.T("Мозг", "Brain");
            AutomationProperties.SetName(primaryCombo, brainLabel);
            Row(brainLabel, primaryCombo);

            eyesCombo = new ComboBox
            {
                Width = 265,
                ItemsSource = eyesChoices,
                SelectedItem = cloud.Eyes is { } e && eyesChoices.Contains(e) ? e : SameModelLabel
            };
            var eyesLabel = AppLocale.T("Глаза", "Eyes");
            AutomationProperties.SetName(eyesCombo, eyesLabel);
            Row(eyesLabel, eyesCombo);

            string[] effortValues = ["none", "low", "medium", "high"];
            string[] effortLabels =
            [
                AppLocale.T("Без размышлений (none)", "None (fastest)"),
                AppLocale.T("Лёгкий (low)", "Low"),
                AppLocale.T("Средний (medium)", "Medium"),
                AppLocale.T("Высокий (high)", "High")
            ];
            var effortCombo = new ComboBox
            {
                Width = 265,
                ItemsSource = effortLabels,
                SelectedIndex = Math.Max(0, Array.IndexOf(effortValues, cloud.EffectiveReasoningEffort))
            };
            AutomationProperties.SetName(effortCombo, AppLocale.T("Уровень размышлений", "Reasoning effort"));
            Row(AppLocale.T("Размышления", "Reasoning"), effortCombo);

            var effSpeech = cloud.EffectiveSpeech;
            var speechCombo = new ComboBox
            {
                Width = 265,
                ItemsSource = new[]
                {
                    AppLocale.T("Локально (Whisper)", "Local (Whisper)"),
                    "Inworld · OpenRouter",
                    AppLocale.T("Свой STT (OpenAI / Groq / Local)", "Custom STT (OpenAI / Groq / Local)")
                },
                SelectedIndex = (int)effSpeech.Provider
            };
            AutomationProperties.SetName(speechCombo, AppLocale.T("Распознавание речи", "Speech recognition"));
            Row(AppLocale.T("Речь", "Speech"), speechCombo);

            var customSttHost = new StackPanel
            {
                Margin = new(0, 6, 0, 4),
                Visibility = effSpeech.Provider == SpeechProvider.OpenAiCompatible ? Visibility.Visible : Visibility.Collapsed
            };
            content.Children.Add(customSttHost);
            speechCombo.SelectionChanged += (_, _) =>
                customSttHost.Visibility = speechCombo.SelectedIndex == (int)SpeechProvider.OpenAiCompatible
                    ? Visibility.Visible : Visibility.Collapsed;

            var prev = content;
            content = customSttHost;
            var sttUrl = Field(AppLocale.T("URL STT", "STT URL"), effSpeech.Url ?? "https://api.openai.com/v1/audio/transcriptions", null, 280);
            var sttModel = Field(AppLocale.T("Модель STT", "STT Model"), effSpeech.ModelId ?? "gpt-4o-mini-transcribe", null, 220);
            if (!desktop.Isolated) ProfileKey(sttUrl, AppLocale.T("Ключ STT", "STT API Key"));
            content = prev;

            apply.Add(() =>
            {
                var prov = (SpeechProvider)Math.Clamp(speechCombo.SelectedIndex, 0, 2);
                var sp = prov == SpeechProvider.OpenAiCompatible
                    ? new SpeechConfig(prov, sttUrl.Text.Trim(), sttModel.Text.Trim())
                    : new SpeechConfig(prov);
                sp.Validate();
                var eff = effortValues[Math.Clamp(effortCombo.SelectedIndex, 0, effortValues.Length - 1)];
                edit.Cloud = edit.Cloud with { Enabled = true, Speech = sp, ReasoningEffort = eff, Inworld = prov == SpeechProvider.Inworld };
            });

            readCurrentCloud = () => edit.Cloud with
            {
                Enabled = true,
                Primary = primaryCombo.SelectedItem is PlannerRef pr ? pr : edit.Cloud.Primary,
                Eyes = eyesCombo.SelectedItem is PlannerRef er ? er : null,
                ReasoningEffort = effortValues[Math.Clamp(effortCombo.SelectedIndex, 0, effortValues.Length - 1)],
                Speech = (SpeechProvider)Math.Clamp(speechCombo.SelectedIndex, 0, 2) == SpeechProvider.OpenAiCompatible
                    ? new SpeechConfig(SpeechProvider.OpenAiCompatible, sttUrl.Text.Trim(), sttModel.Text.Trim())
                    : new SpeechConfig((SpeechProvider)Math.Clamp(speechCombo.SelectedIndex, 0, 2))
            };
        });

        ChatGptSubscriptionCard(SyncChatGptModelsIntoRoles);
        BuiltinKeysCard();
        CustomModelsCard(cloud, cb => ApplyImportedCloud = cb);
        FallbacksCard();
        ProxyCard();
    }

    static UIElement ChatGptLogo()
    {
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new(8),
            Background = new SolidColorBrush(Color.FromRgb(16, 163, 127)),
            Margin = new(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        // Official OpenAI / ChatGPT brand mark (Simple Icons 24x24 vector path)
        badge.Child = new System.Windows.Shapes.Path
        {
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            Fill = Brushes.White,
            Data = Geometry.Parse("M22.2819 9.8211a5.9847 5.9847 0 0 0-.5157-4.9108 6.0462 6.0462 0 0 0-6.5098-2.9A6.0651 6.0651 0 0 0 4.9807 4.1818a5.9847 5.9847 0 0 0-3.9977 2.9 6.0462 6.0462 0 0 0 .7427 7.0966 5.98 5.98 0 0 0 .511 4.9107 6.051 6.051 0 0 0 6.5146 2.9001A5.9847 5.9847 0 0 0 13.2599 24a6.0557 6.0557 0 0 0 5.7718-4.2058 5.9894 5.9894 0 0 0 3.9977-2.9001 6.0557 6.0557 0 0 0-.7475-7.0729zm-9.022 12.6081a4.4755 4.4755 0 0 1-2.8764-1.0408l.1419-.0804 4.7783-2.7582a.7948.7948 0 0 0 .3927-.6813v-6.7369l2.02 1.1686a.071.071 0 0 1 .038.052v5.5826a4.504 4.504 0 0 1-4.4945 4.4944zm-9.6607-4.1254a4.4708 4.4708 0 0 1-.5346-3.0137l.142.0852 4.783 2.7582a.7712.7712 0 0 0 .7806 0l5.8428-3.3685v2.3324a.0804.0804 0 0 1-.0332.0615L9.74 19.9502a4.4992 4.4992 0 0 1-6.1408-1.6464zM2.3408 7.8956a4.485 4.485 0 0 1 2.3655-1.9728V11.6a.7664.7664 0 0 0 .3879.6765l5.8144 3.3543-2.0201 1.1685a.0757.0757 0 0 1-.071 0l-4.8303-2.7865A4.504 4.504 0 0 1 2.3408 7.872zm16.5963 3.8558L13.1038 8.364 15.1192 7.2a.0757.0757 0 0 1 .071 0l4.8303 2.7913a4.4944 4.4944 0 0 1-.6765 8.1042v-5.6772a.79.79 0 0 0-.407-.667zm2.0107-3.0231l-.142-.0852-4.7735-2.7818a.7759.7759 0 0 0-.7854 0L9.409 9.2297V6.8974a.0662.0662 0 0 1 .0284-.0615l4.8303-2.7866a4.4992 4.4992 0 0 1 6.6802 4.66zM8.3065 12.863l-2.02-1.1638a.0804.0804 0 0 1-.038-.0567V6.0742a4.4992 4.4992 0 0 1 7.3757-3.4537l-.142.0805L8.704 5.459a.7948.7948 0 0 0-.3927.6813zm1.0976-2.3654l2.602-1.4998 2.6069 1.4998v2.9994l-2.5974 1.4997-2.6067-1.4997Z")
        };
        return badge;
    }

    void ChatGptSubscriptionCard(Action<IReadOnlyList<string>, string?, string?> syncModels)
    {
        Card(null, () =>
        {
            // Custom header with ChatGPT logo + right-aligned action buttons
            var header = new DockPanel { Margin = new(0, 0, 0, 8) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            var signInBtn = new Button
            {
                Style = (Style)FindResource("PrimaryButton"),
                Content = AppLocale.T("Войти через ChatGPT", "Sign in with ChatGPT"),
                Padding = new(14, 7, 14, 7)
            };
            var refreshTip = AppLocale.T("Обновить список моделей подписки", "Refresh subscription models");
            var refreshBtn = new Button
            {
                Width = 34,
                Height = 34,
                Padding = new(0),
                Margin = new(0, 0, 6, 0),
                ToolTip = refreshTip,
                Content = new System.Windows.Shapes.Path
                {
                    Width = 14,
                    Height = 14,
                    Stretch = Stretch.Uniform,
                    Stroke = (Brush)FindResource("Ink"),
                    StrokeThickness = 1.7,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Data = Geometry.Parse("M12,7 A5,5 0 1 1 10.5,3.4 M10.5,1.2 L10.5,3.8 L7.9,3.8")
                }
            };
            AutomationProperties.SetName(refreshBtn, refreshTip);
            var signOutBtn = new Button
            {
                Content = AppLocale.T("Выйти", "Sign out"),
                Padding = new(13, 7, 13, 7)
            };
            actions.Children.Add(signInBtn);
            actions.Children.Add(refreshBtn);
            actions.Children.Add(signOutBtn);
            header.Children.Add(actions);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
            titleStack.Children.Add(ChatGptLogo());
            var titleTexts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleTexts.Children.Add(new TextBlock
            {
                Text = AppLocale.T("Подписка ChatGPT", "ChatGPT Subscription"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Ink")
            });
            var statusText = new TextBlock { FontSize = 12, Margin = new(0, 2, 0, 0) };
            titleTexts.Children.Add(statusText);
            titleStack.Children.Add(titleTexts);
            header.Children.Add(titleStack);
            content.Children.Add(header);

            var detail = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)FindResource("Dim"),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            content.Children.Add(detail);

            void SetDetail(string? text)
            {
                detail.Text = text ?? "";
                detail.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            }

            void RefreshUi()
            {
                var acc = desktop.Isolated ? null : ChatGptOAuth.CurrentAccount();
                bool connected = acc != null;
                statusText.Foreground = connected
                    ? new SolidColorBrush(Color.FromRgb(110, 231, 183))
                    : (Brush)FindResource("Dim");
                statusText.Text = connected
                    ? $"● {acc!.Email}"
                    : AppLocale.T("Лимит Plus/Pro без API-ключа", "Use Plus/Pro plan without an API key");
                signInBtn.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
                refreshBtn.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
                signOutBtn.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            }
            RefreshUi();

            CancellationTokenSource? signInCts = null;
            Closed += (_, _) => signInCts?.Cancel();

            async Task FetchPlanModelsAsync(bool selectDefaults, string? prefixMessage)
            {
                if (desktop.Isolated) return;
                refreshBtn.IsEnabled = false;
                try
                {
                    signInCts ??= new CancellationTokenSource();
                    var token = await ChatGptOAuth.GetAccessTokenAsync(edit.Cloud.NetworkProxy(), signInCts.Token);
                    var disc = await ProviderCatalog.FetchModelsAsync(
                        new Uri(ChatGptOAuth.InferenceUrl), ModelApi.Responses, token, edit.Cloud.NetworkProxy(), signInCts.Token);
                    if (disc.Ok && disc.Models.Count > 0)
                    {
                        string? pickBrain = null, pickEyes = null;
                        if (selectDefaults)
                        {
                            var fast = disc.Models.FirstOrDefault(m =>
                                m.Id.Contains("luna", StringComparison.OrdinalIgnoreCase) ||
                                m.Id.Contains("mini", StringComparison.OrdinalIgnoreCase)) ?? disc.Models[0];
                            var vision = disc.Models.FirstOrDefault(m =>
                                m.Id.Contains("terra", StringComparison.OrdinalIgnoreCase) ||
                                m.Id.Contains("sol", StringComparison.OrdinalIgnoreCase))
                                ?? disc.Models.FirstOrDefault(m => m.Vision && m.Id != fast.Id)
                                ?? fast;
                            pickBrain = fast.Id;
                            pickEyes = vision.Id;
                        }
                        syncModels(disc.Models.Select(m => m.Id).ToList(), pickBrain, pickEyes);
                        SetDetail((prefixMessage != null ? prefixMessage + " · " : "") + AppLocale.T(
                            $"Загружено моделей подписки: {disc.Models.Count}. Выберите их в блоке «Модели» выше.",
                            $"Loaded {disc.Models.Count} subscription models. Select them in the Models card above."));
                    }
                    else
                    {
                        if (selectDefaults) syncModels(DefaultChatGptModels, "gpt-6-luna", "gpt-6.1-terra");
                        SetDetail(prefixMessage ?? disc.Message);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (selectDefaults) syncModels(DefaultChatGptModels, "gpt-6-luna", "gpt-6.1-terra");
                    SetDetail(prefixMessage ?? ex.Message);
                }
                finally { refreshBtn.IsEnabled = true; }
            }

            if (!desktop.Isolated && ChatGptOAuth.IsConnected)
                Loaded += async (_, _) => await FetchPlanModelsAsync(selectDefaults: false, prefixMessage: null);

            signInBtn.Click += async (_, _) =>
            {
                if (desktop.Isolated) return;
                signInBtn.IsEnabled = false;
                SetDetail(AppLocale.T("Открыл браузер — подтвердите вход в ChatGPT…", "Browser opened — finish signing in to ChatGPT…"));
                signInCts?.Cancel();
                signInCts = new CancellationTokenSource();
                try
                {
                    var acc = await ChatGptOAuth.SignInAsync(edit.Cloud.NetworkProxy(), null, signInCts.Token);
                    RefreshUi();
                    await FetchPlanModelsAsync(selectDefaults: true, prefixMessage: AppLocale.T($"Вход выполнен ({acc.Email})", $"Signed in ({acc.Email})"));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    SetDetail(ex.Message);
                }
                finally { signInBtn.IsEnabled = true; }
            };

            refreshBtn.Click += async (_, _) => await FetchPlanModelsAsync(selectDefaults: false, prefixMessage: null);

            signOutBtn.Click += (_, _) =>
            {
                if (!desktop.Isolated) ChatGptOAuth.SignOut();
                RefreshUi();
                syncModels([], null, null);
                SetDetail(AppLocale.T("Аккаунт ChatGPT отключён.", "ChatGPT account disconnected."));
            };
        });
    }

    void ExportPreset(CloudSettings snapshot)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = AppLocale.T("Сохранить настройки в файл (без ключей и паролей)", "Export settings to file (no keys or passwords)"),
                Filter = AppLocale.T("Настройки AERIS|*.json", "AERIS Settings|*.json"),
                FileName = "aeris-settings.json"
            };
            if (dlg.ShowDialog(this) != true) return;
            File.WriteAllText(dlg.FileName, ConfigPreset.ExportJson(snapshot));
            Error.Text = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error.Text = AppLocale.T("Не удалось сохранить файл настроек.", "Failed to save settings file.");
        }
    }

    void ImportPreset(Action<CloudSettings> onImported)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = AppLocale.T("Загрузить настройки из файла", "Import settings from file"),
                Filter = AppLocale.T("Настройки AERIS|*.json", "AERIS Settings|*.json")
            };
            if (dlg.ShowDialog(this) != true) return;
            var json = File.ReadAllText(dlg.FileName);
            var imported = MigrateLegacyChatGptNames(ConfigPreset.ImportJson(json, edit.Cloud));
            onImported(imported);
            Error.Text = "";
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            Error.Text = ex.Message;
        }
    }

    void BuiltinKeysCard()
    {
        Card(AppLocale.T("Ключи API", "API Keys"), () =>
        {
            var pills = new WrapPanel { Margin = new(0, 0, 0, 8) };
            content.Children.Add(pills);

            void DrawPills()
            {
                pills.Children.Clear();
                if (desktop.Isolated) return;
                var items = new (string Name, Model Model)[]
                {
                    ("OpenAI", Model.Terra),
                    ("DeepSeek", Model.Flash),
                    ("Mistral", Model.Nano)
                };
                foreach (var (name, m) in items)
                {
                    bool ok = Credentials.Installed(m);
                    pills.Children.Add(new Border
                    {
                        CornerRadius = new(12),
                        Background = ok ? new SolidColorBrush(Color.FromArgb(35, 16, 185, 129)) : new SolidColorBrush(Color.FromRgb(25, 36, 56)),
                        BorderBrush = ok ? new SolidColorBrush(Color.FromArgb(90, 52, 211, 153)) : new SolidColorBrush(Color.FromRgb(45, 62, 92)),
                        BorderThickness = new(1),
                        Padding = new(10, 4, 10, 4),
                        Margin = new(0, 0, 8, 6),
                        Child = new TextBlock
                        {
                            Text = (ok ? "● " : "○ ") + name,
                            FontSize = 12.5,
                            Foreground = ok ? new SolidColorBrush(Color.FromRgb(110, 231, 183)) : (Brush)FindResource("Dim")
                        }
                    });
                }
            }
            DrawPills();

            if (!desktop.Isolated)
            {
                var provSelect = new ComboBox { ItemsSource = new[] { "OpenAI", "DeepSeek", "Mistral" }, SelectedIndex = 0, Width = 122 };
                AutomationProperties.SetName(provSelect, AppLocale.T("Провайдер ключа", "API key provider"));
                var keyBox = new PasswordBox { Width = 175, MaxLength = 512, Margin = new(6, 0, 0, 0) };
                AutomationProperties.SetName(keyBox, AppLocale.T("Ключ провайдера", "Provider API key"));
                var saveBtn = new Button { Content = AppLocale.T("Записать", "Save"), Margin = new(6, 0, 0, 0) };
                var status = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Dim"), Margin = new(0, 2, 0, 0) };
                Row(AppLocale.T("Задать ключ", "Set key"), provSelect, keyBox, saveBtn);
                content.Children.Add(status);
                saveBtn.Click += (_, _) =>
                {
                    var targetModel = provSelect.SelectedIndex switch { 1 => Model.Flash, 2 => Model.Nano, _ => Model.Terra };
                    status.Text = SaveSecretToPath(keyBox, Credentials.BuiltinPath(targetModel));
                    DrawPills();
                };
            }
        });
    }

    void ProxyCard()
    {
        Card(AppLocale.T("Прокси", "Proxy"), () =>
        {
            ModelProxy? saved = null;
            bool unreadable = false;
            try { saved = ModelProxy.Read(edit.Cloud.ProtectedProxy); }
            catch (InvalidDataException ex) { unreadable = true; Hint(ex.Message); }

            var enabled = Toggle(AppLocale.T("Использовать прокси для облака и речи", "Use proxy for cloud models and speech"), saved?.Enabled ?? unreadable, null);
            var fieldsHost = new StackPanel
            {
                Margin = new(0, 8, 0, 0),
                Visibility = enabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed
            };
            content.Children.Add(fieldsHost);
            enabled.Checked += (_, _) => fieldsHost.Visibility = Visibility.Visible;
            enabled.Unchecked += (_, _) => fieldsHost.Visibility = Visibility.Collapsed;

            var prev = content;
            content = fieldsHost;

            string[] schemes = ["http", "https", "socks5"];
            var protocol = Select(AppLocale.T("Тип", "Protocol"), ["HTTP", "HTTPS", "SOCKS5"],
                saved == null ? 0 : Array.IndexOf(schemes, saved.Scheme), null);
            var host = Field(AppLocale.T("Сервер", "Host"), saved?.Host ?? "", null);
            var port = Field(AppLocale.T("Порт", "Port"), saved?.Port.ToString() ?? "", null, 104);
            var user = Field(AppLocale.T("Логин", "Username"), saved?.User ?? "", null);
            var secret = new PasswordBox { Width = 220, Password = saved?.Password ?? "" };
            var passLabel = AppLocale.T("Пароль", "Password");
            AutomationProperties.SetName(secret, passLabel);
            Row(passLabel, secret);

            var clear = new Button { Content = AppLocale.T("Очистить прокси", "Clear proxy"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0) };
            content.Children.Add(clear);
            clear.Click += (_, _) =>
            {
                enabled.IsChecked = false;
                host.Clear();
                port.Clear();
                user.Clear();
                secret.Clear();
            };

            apply.Add(() =>
            {
                bool on = enabled.IsChecked == true;
                string? value = null;
                if (on || host.Text.Trim().Length + port.Text.Trim().Length + user.Text.Length + secret.Password.Length > 0)
                {
                    if (protocol.SelectedIndex < 0 || !int.TryParse(port.Text.Trim(), out int number))
                        throw new FormatException(AppLocale.T("Проверьте тип и порт прокси.", "Check proxy protocol and port."));
                    value = new ModelProxy(on, schemes[protocol.SelectedIndex], host.Text.Trim(),
                        number, user.Text, secret.Password).Protect();
                }
                edit.Cloud = edit.Cloud with { ProtectedProxy = value };
            });

            content = prev;
        });
    }

    static string DisplayTemplateName(ProviderTemplate t) => t.Name switch
    {
        "Ollama (Локально)" => AppLocale.T("Ollama (Локально)", "Ollama (Local)"),
        "LM Studio (Локально)" => AppLocale.T("LM Studio (Локально)", "LM Studio (Local)"),
        "Свой сервер" => AppLocale.T("Свой сервер", "Custom server"),
        _ => t.Name
    };

    void CustomModelsCard(CloudSettings cloud, Action<Action<CloudSettings>> registerPresetHandler)
    {
        Card(AppLocale.T("Свои подключения", "Custom Connections"), () =>
        {
            var templates = ProviderCatalog.BuiltInTemplates;
            var tplCombo = new ComboBox
            {
                Width = 175,
                ItemsSource = templates.Select(DisplayTemplateName).ToArray(),
                SelectedIndex = 1
            };
            AutomationProperties.SetName(tplCombo, AppLocale.T("Шаблон провайдера", "Provider template"));
            var title = new TextBox { Width = 155, MaxLength = 60, Margin = new(6, 0, 0, 0) };
            AutomationProperties.SetName(title, AppLocale.T("Имя нового профиля", "New profile name"));
            var add = new Button { Content = AppLocale.T("+ Добавить", "+ Add"), Margin = new(6, 0, 0, 0) };
            Row(AppLocale.T("Добавить", "Add"), tplCombo, title, add);

            var list = new StackPanel { Margin = new(0, 6, 0, 0) };
            content.Children.Add(list);
            var editors = new Dictionary<string, Func<ModelProfile>>();
            var profileBoxes = new Dictionary<string, Border>();

            void AddProfile(string name, ModelProfile? profile, bool expanded, int insertAt = -1)
            {
                var key = new PlannerRef(Model.Custom, name);
                var body = new StackPanel { Margin = new(0, 8, 0, 0), Visibility = expanded ? Visibility.Visible : Visibility.Collapsed };
                var toggleBtn = new Button
                {
                    Content = expanded ? AppLocale.T("Скрыть", "Hide") : AppLocale.T("Настроить", "Configure"),
                    Padding = new(10, 4, 10, 4),
                    Margin = new(0, 0, 6, 0)
                };
                var removeBtn = new Button { Content = AppLocale.T("Убрать", "Remove"), Padding = new(10, 4, 10, 4) };
                toggleBtn.Click += (_, _) =>
                {
                    bool open = body.Visibility != Visibility.Visible;
                    body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                    toggleBtn.Content = open ? AppLocale.T("Скрыть", "Hide") : AppLocale.T("Настроить", "Configure");
                };

                var header = new DockPanel();
                DockPanel.SetDock(removeBtn, Dock.Right);
                DockPanel.SetDock(toggleBtn, Dock.Right);
                header.Children.Add(removeBtn);
                header.Children.Add(toggleBtn);
                header.Children.Add(new TextBlock
                {
                    Text = name + (profile != null ? $"  ·  {profile.Id}" : ""),
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("Ink"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var box = new Border
                {
                    CornerRadius = new(11),
                    Background = new SolidColorBrush(Color.FromRgb(14, 24, 42)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(34, 52, 80)),
                    BorderThickness = new(1),
                    Padding = new(12, 10, 12, 10),
                    Margin = new(0, 6, 0, 0)
                };
                var outer = new StackPanel();
                outer.Children.Add(header);
                outer.Children.Add(body);
                box.Child = outer;
                if (insertAt >= 0 && insertAt <= list.Children.Count) list.Children.Insert(insertAt, box);
                else list.Children.Add(box);
                profileBoxes[name] = box;

                var prev = content;
                content = body;
                editors[name] = ProfileEditor(profile);
                content = prev;

                removeBtn.Click += (_, _) =>
                {
                    if (Equals(primaryCombo.SelectedItem, key) || Equals(eyesCombo.SelectedItem, key) ||
                        fallbackCombos.Any(b => Equals(b.SelectedItem, key)))
                    {
                        Error.Text = AppLocale.T("Сначала уберите профиль из ролей и резерва.", "Remove this profile from active roles and fallbacks first.");
                        return;
                    }
                    Error.Text = "";
                    plannerModels.Remove(key);
                    eyesChoices.Remove(key);
                    fallbackChoices.Remove(key);
                    editors.Remove(name);
                    profileBoxes.Remove(name);
                    list.Children.Remove(box);
                };
            }

            foreach (var pair in cloud.Profiles)
                if (!IsAutoChatGptProfile(pair.Key, pair.Value))
                    AddProfile(pair.Key, pair.Value, expanded: false);

            add.Click += (_, _) =>
            {
                var tpl = templates[Math.Max(0, tplCombo.SelectedIndex)];
                string name = title.Text.Trim();
                if (name.Length == 0)
                {
                    var baseName = DisplayTemplateName(tpl);
                    name = baseName;
                    int suffix = 2;
                    while (plannerModels.Any(m => m.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)))
                        name = $"{baseName} {suffix++}";
                }
                if (name is "Нет" or "None" or "Та же модель" or "Same model" ||
                    plannerModels.Any(m => m.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    Error.Text = AppLocale.T("Укажите новое имя профиля.", "Enter a unique profile name.");
                    return;
                }
                Error.Text = "";
                title.Clear();
                var seed = new ModelProfile(tpl.DefaultModelId, tpl.Api, tpl.EndpointUrl,
                    tpl.DefaultInputUsd, tpl.DefaultOutputUsd, tpl.DefaultVision, false, tpl.DefaultServiceTier);
                var key = new PlannerRef(Model.Custom, name);
                plannerModels.Add(key);
                eyesChoices.Add(key);
                fallbackChoices.Add(key);
                AddProfile(name, seed, expanded: true);
            };

            registerPresetHandler(nextCloud =>
            {
                foreach (var (name, prof) in nextCloud.Profiles)
                {
                    var key = new PlannerRef(Model.Custom, name);
                    if (!plannerModels.Contains(key))
                    {
                        plannerModels.Add(key);
                        eyesChoices.Add(key);
                        fallbackChoices.Add(key);
                    }
                    if (!IsAutoChatGptProfile(name, prof))
                    {
                        if (!editors.ContainsKey(name))
                            AddProfile(name, prof, expanded: false);
                        else if (profileBoxes.TryGetValue(name, out var oldBox))
                        {
                            int idx = list.Children.IndexOf(oldBox);
                            list.Children.Remove(oldBox);
                            AddProfile(name, prof, expanded: false, insertAt: idx);
                        }
                    }
                }
                primaryCombo.SelectedItem = nextCloud.Primary;
                eyesCombo.SelectedItem = nextCloud.Eyes is { } er ? er : SameModelLabel;
                Error.Text = "";
            });

            apply.Add(() =>
            {
                if (primaryCombo.SelectedItem is not PlannerRef selected)
                    throw new FormatException(AppLocale.T("Выберите модель для роли «Мозг».", "Select a model for the Brain role."));
                PlannerRef? selectedEyes = eyesCombo.SelectedItem is PlannerRef er ? er : null;
                var fallbacks = fallbackCombos.Select(b => b.SelectedItem).OfType<PlannerRef>().ToList();
                var profiles = new Dictionary<string, ModelProfile>();
                foreach (var (name, read) in editors)
                {
                    try { profiles.Add(name, read()); }
                    catch (FormatException ex) { throw new FormatException(AppLocale.T($"Профиль «{name}»: {ex.Message}", $"Profile \"{name}\": {ex.Message}")); }
                }

                // Materialize any selected ChatGPT subscription model directly from its clean "ChatGPT · <id>" name.
                void EnsureChatGptProfile(PlannerRef r)
                {
                    if (r.Kind == Model.Custom && r.Name != null &&
                        r.Name.StartsWith(ConfigPreset.ChatGptPrefix, StringComparison.Ordinal) &&
                        !profiles.ContainsKey(r.Name))
                    {
                        var modelId = r.Name[ConfigPreset.ChatGptPrefix.Length..].Trim();
                        if (modelId.Length > 0) profiles[r.Name] = ConfigPreset.ChatGptModelProfile(modelId);
                    }
                }
                EnsureChatGptProfile(selected);
                if (selectedEyes is { } se) EnsureChatGptProfile(se);
                foreach (var fb in fallbacks) EnsureChatGptProfile(fb);

                edit.Cloud = edit.Cloud with
                {
                    Enabled = true,
                    Primary = selected,
                    Eyes = selectedEyes,
                    Profiles = profiles,
                    Fallbacks = fallbacks
                };
            });
        });
    }

    void FallbacksCard()
    {
        Card(AppLocale.T("Резервная модель", "Fallback Models"), () =>
        {
            Hint(AppLocale.T("Подхватит, если основная временно недоступна.", "Takes over automatically if the primary model is unavailable."));
            var cloud = edit.Cloud;
            for (int i = 0; i < Math.Max(2, cloud.Fallbacks.Count); i++)
            {
                var box = new ComboBox
                {
                    Width = 265,
                    ItemsSource = fallbackChoices,
                    SelectedItem = i < cloud.Fallbacks.Count && fallbackChoices.Contains(cloud.Fallbacks[i]) ? cloud.Fallbacks[i] : NoneLabel
                };
                Row(AppLocale.T($"Резерв {i + 1}", $"Fallback {i + 1}"), box);
                fallbackCombos.Add(box);
            }
        });
    }

    (TextBox Input, TextBox Output) RateFields(ModelProfile? profile)
    {
        Hint(AppLocale.T("USD за 1M токенов (0 для локального сервера).", "USD per 1M tokens (0 for local servers)."));
        return (Field(AppLocale.T("Цена входа", "Input price"), profile?.InputUsd.ToString(CultureInfo.InvariantCulture) ?? "", null, 108),
            Field(AppLocale.T("Цена выхода", "Output price"), profile?.OutputUsd.ToString(CultureInfo.InvariantCulture) ?? "", null, 108));
    }

    static decimal Rate(TextBox field) =>
        decimal.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var rate) ? rate : throw new FormatException(AppLocale.T("Введите цены входа и выхода.", "Enter input and output prices."));

    Func<ModelProfile> ProfileEditor(ModelProfile? profile)
    {
        var protocols = Adapters.Planners.Keys.ToArray();
        var api = Select(AppLocale.T("Формат API", "API format"), protocols.Select(p => Adapters.Planners[p]).ToArray(),
            profile == null ? 0 : Math.Max(0, Array.IndexOf(protocols, profile.Api)), null);
        var address = Field("URL", profile?.Url ?? "", null, 280);
        var id = Field(AppLocale.T("ID модели", "Model ID"), profile?.Id ?? "", null, 240);
        var vision = Toggle(AppLocale.T("Поддерживает изображения", "Supports vision (images)"), profile?.Vision == true, null);
        var json = Toggle(AppLocale.T("Режим json_object", "json_object mode"), profile?.JsonMode == true, null);
        var rates = RateFields(profile);
        string? serviceTier = profile?.ServiceTier;
        bool useChatGptOAuth = profile?.UseChatGptOAuth == true;

        if (!desktop.Isolated)
        {
            PasswordBox? keyBox = null;
            if (useChatGptOAuth) Hint(AppLocale.T("Авторизация через подписку ChatGPT (OAuth).", "Authenticated via ChatGPT subscription (OAuth)."));
            else keyBox = ProfileKey(address, AppLocale.T("Ключ API", "API Key"));
            var fetchBtn = new Button { Content = AppLocale.T("Проверить и загрузить модели", "Test & load models"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 4) };
            var fetchStatus = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
            var pickedCombo = new ComboBox { Width = 280, Visibility = Visibility.Collapsed, Margin = new(0, 0, 0, 6) };
            AutomationProperties.SetName(pickedCombo, AppLocale.T("Найденные модели", "Discovered models"));
            content.Children.Add(fetchBtn);
            content.Children.Add(fetchStatus);
            content.Children.Add(pickedCombo);

            IReadOnlyList<DiscoveredModel> discovered = [];
            fetchBtn.Click += async (_, _) =>
            {
                fetchBtn.IsEnabled = false;
                fetchStatus.Text = AppLocale.T("Проверяю подключение…", "Testing connection…");
                try
                {
                    var uri = ModelProfile.ParseEndpoint(address.Text.Trim());
                    var apiKind = protocols[Math.Max(0, api.SelectedIndex)];
                    string? rawKey = useChatGptOAuth
                        ? await ChatGptOAuth.GetAccessTokenAsync(edit.Cloud.NetworkProxy(), CancellationToken.None)
                        : (keyBox is { Password.Length: > 0 }
                            ? keyBox.Password
                            : Credentials.ReadCustomByEndpoint(uri, allowMissingIfLocal: true));
                    var res = await ProviderCatalog.FetchModelsAsync(uri, apiKind, rawKey, edit.Cloud.NetworkProxy(), CancellationToken.None);
                    fetchStatus.Text = res.Message;
                    discovered = res.Models;
                    if (res.Models.Count > 0)
                    {
                        pickedCombo.ItemsSource = res.Models.Select(m => m.Id).ToArray();
                        pickedCombo.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex) { fetchStatus.Text = ex.Message; }
                finally { fetchBtn.IsEnabled = true; }
            };
            pickedCombo.SelectionChanged += (_, _) =>
            {
                if (pickedCombo.SelectedIndex < 0 || pickedCombo.SelectedIndex >= discovered.Count) return;
                var m = discovered[pickedCombo.SelectedIndex];
                id.Text = m.Id;
                vision.IsChecked = m.Vision;
                if (m.InputUsd is { } inR) rates.Input.Text = inR.ToString(CultureInfo.InvariantCulture);
                if (m.OutputUsd is { } outR) rates.Output.Text = outR.ToString(CultureInfo.InvariantCulture);
            };
        }

        return () =>
        {
            var result = new ModelProfile(id.Text.Trim(), protocols[Math.Max(0, api.SelectedIndex)], address.Text.Trim(),
                Rate(rates.Input), Rate(rates.Output), vision.IsChecked == true, json.IsChecked == true, serviceTier, useChatGptOAuth);
            result.Validate();
            return result;
        };
    }

    PasswordBox ProfileKey(TextBox address, string caption)
    {
        var entry = new PasswordBox { Width = 148, MaxLength = 512 };
        AutomationProperties.SetName(entry, caption);
        var save = new Button { Content = AppLocale.T("Записать", "Save"), Margin = new(6, 0, 0, 0) };
        Row(caption, entry, save);
        var status = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Dim"), Margin = new(0, 2, 0, 6) };
        content.Children.Add(status);
        string KeyPath() => Credentials.CustomPath(ModelProfile.ParseEndpoint(address.Text.Trim()));
        void Refresh()
        {
            entry.Clear();
            try
            {
                status.Text = File.Exists(KeyPath())
                    ? AppLocale.T("● Ключ записан", "● Key saved")
                    : AppLocale.T("○ Ключ не задан", "○ Key not set");
            }
            catch (FormatException) { status.Text = AppLocale.T("Сначала укажите URL.", "Enter a URL first."); }
        }
        Refresh();
        address.TextChanged += (_, _) => Refresh();
        save.Click += (_, _) =>
        {
            try { status.Text = SaveSecretToPath(entry, KeyPath()); }
            catch (FormatException ex) { status.Text = ex.Message; }
        };
        return entry;
    }

    static string SaveSecretToPath(PasswordBox entry, string targetPath)
    {
        using var secret = entry.SecurePassword;
        entry.Clear();
        if (secret.Length == 0) return AppLocale.T("Введите ключ.", "Enter an API key.");
        var key = new byte[secret.Length];
        var source = Marshal.SecureStringToBSTR(secret);
        try
        {
            for (int i = 0; i < key.Length; i++)
            {
                int c = Marshal.ReadInt16(source, i * 2);
                if (c is < 33 or > 126) return AppLocale.T("Только ASCII без пробелов.", "ASCII characters without spaces only.");
                key[i] = (byte)c;
            }
            LocalFile.Save(targetPath, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
            return AppLocale.T("● Ключ записан", "● Key saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return AppLocale.T("Не удалось записать ключ.", "Failed to save key.");
        }
        finally
        {
            Marshal.ZeroFreeBSTR(source);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    void SpendingPage()
    {
        Card(AppLocale.T("Расходы и лимиты", "Spending & Limits"), () =>
        {
            var periods = new[]
            {
                AppLocale.T("Сеанс", "Session"),
                AppLocale.T("Сегодня", "Today"),
                AppLocale.T("Неделя", "Week"),
                AppLocale.T("Месяц", "Month"),
                AppLocale.T("Прошлая задача", "Last task")
            };
            var period = Select(AppLocale.T("Период", "Period"), periods, 1, null);
            var report = new TextBlock
            {
                Text = AppLocale.T("Нет данных", "No data"),
                FontSize = 13,
                Foreground = (Brush)FindResource("Dim"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new(0, 6, 0, 8)
            };
            content.Children.Add(report);

            var actions = new WrapPanel { Margin = new(0, 0, 0, 8) };
            var refresh = new Button { Content = AppLocale.T("Обновить", "Refresh"), Margin = new(0, 0, 8, 0) };
            var balance = new Button { Content = AppLocale.T("Баланс DeepSeek", "DeepSeek Balance") };
            var amount = new TextBlock { FontSize = 12.5, Foreground = (Brush)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
            actions.Children.Add(refresh);
            actions.Children.Add(balance);
            actions.Children.Add(amount);
            content.Children.Add(actions);

            int sequence = 0;
            async void Update()
            {
                if (period.SelectedIndex < 0) return;
                int id = ++sequence;
                try
                {
                    var totals = await desktop.StatementAsync((Period)period.SelectedIndex);
                    if (id != sequence) return;
                    var text = Desktop.Total(totals);
                    if (totals.PerHour is { } cost && totals.Held == 0)
                        text += AppLocale.T($"  ·  ≈ ${cost:0.####}/ч", $"  ·  ≈ ${cost:0.####}/hr");
                    foreach (var row in totals.Items)
                    {
                        text += AppLocale.T(
                            $"\n{row.Label} · {row.Calls} запр. · ${row.Estimated:0.####}",
                            $"\n{row.Label} · {row.Calls} calls · ${row.Estimated:0.####}");
                        if (row.Held > 0) text += AppLocale.T($" (резерв ${row.Held:0.####})", $" (held ${row.Held:0.####})");
                    }
                    report.Text = text;
                }
                catch { if (id == sequence) report.Text = AppLocale.T("Не удалось прочитать журнал расходов.", "Failed to read spending log."); }
            }
            report.Loaded += (_, _) => Update();
            period.SelectionChanged += (_, _) => Update();
            refresh.Click += (_, _) => Update();
            balance.Click += async (_, _) =>
            {
                balance.IsEnabled = false;
                amount.Text = await desktop.BalanceAsync();
                balance.IsEnabled = true;
            };

            Group(AppLocale.T("Лимиты, USD", "Limits (USD)"));
            void Limit(string name, decimal? value, Action<decimal?> save)
            {
                Field(name, value?.ToString() ?? "", s =>
                {
                    if (s.Length == 0) { save(null); return; }
                    if (!decimal.TryParse(s.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                            out var number) || number is < .000001m or > 100000m)
                        throw new FormatException(AppLocale.T("Сумма от 0.000001 до 100000 USD или пусто.", "Amount must be between 0.000001 and 100000 USD, or blank."));
                    save(number);
                }, 120);
            }
            Limit(AppLocale.T("На сеанс", "Per session"), edit.Limits.Session, n => edit.Limits = edit.Limits with { Session = n });
            Limit(AppLocale.T("На день", "Per day"), edit.Limits.Day, n => edit.Limits = edit.Limits with { Day = n });
            Limit(AppLocale.T("На месяц", "Per month"), edit.Limits.Month, n => edit.Limits = edit.Limits with { Month = n });
        });
    }
}
