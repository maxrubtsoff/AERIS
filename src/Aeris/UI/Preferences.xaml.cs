using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.UI;

public partial class Preferences : Window
{
    readonly Options edit;
    readonly Desktop desktop;
    readonly AppWindow? activeWindow;
    readonly Dictionary<string, (Button Button, StackPanel Content, string Detail)> pages = [];
    readonly List<(string Page, Action? Reveal, string Keywords)> searchIndex = [];
    readonly List<Action> apply = [];
    StackPanel content = null!;
    string activePage = "";
    string selectedUiLanguage = AppLocale.Auto;
    string searchPlaceholder = "";
    bool committed, suppressSearch;
    TextBox? wakeNameBox;

    internal Preferences(Desktop desktop, AppWindow? active)
    {
        InitializeComponent();
        this.desktop = desktop;
        activeWindow = active;
        edit = JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(desktop.Options))!;
        selectedUiLanguage = AppLocale.NormalizeUiSetting(edit.Language);
        ApplyChromeLocalization();
        SetupLanguageSwitch();
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(this.Hwnd(), 0x11);
        var screen = desktop.Screen;
        var area = screen.Work;
        Height = Math.Min(Height, area.Height / screen.Scale - 24);
        Width = Math.Min(Width, area.Width / screen.Scale - 24);
        Loaded += (_, _) =>
        {
            this.Place(new(area.Center.X - (int)(Width * screen.Scale / 2),
                area.Center.Y - (int)(Height * screen.Scale / 2)));
            RefreshSidebarSpend();
        };
        Closed += (_, _) =>
        {
            if (!committed)
            {
                AppLocale.Apply(desktop.Options.Language);
                CloudLocale.IsRussian = AppLocale.IsRussian;
            }
        };

        BuildPages(0);
        SetupSearch();
        ExportBtn.Click += (_, _) => ExportPreset(ReadCurrentCloudSnapshot());
        ImportBtn.Click += (_, _) => ImportPreset(c => ApplyImportedCloud?.Invoke(c));
        Save.Click += (_, _) => Commit();
        Cancel.Click += (_, _) => Close();
    }

    void BuildPages(int selectIndex)
    {
        pages.Clear();
        Navigation.Children.Clear();
        searchIndex.Clear();
        apply.Clear();
        fallbackCombos.Clear();
        ApplyImportedCloud = null;
        readCurrentCloud = null;
        wakeNameBox = null;

        apply.Add(() =>
        {
            bool changed = selectedUiLanguage != edit.Language;
            edit.Language = selectedUiLanguage;
            if (changed) edit.ApplyLanguageDefaults(selectedUiLanguage);
        });

        GeneralPage();
        ModelsPage();
        PrivacyAndSpendingPage(activeWindow);

        var keys = pages.Keys.ToList();
        Navigate(keys[Math.Clamp(selectIndex, 0, Math.Max(0, keys.Count - 1))]);
    }

    async void RefreshSidebarSpend()
    {
        if (desktop.Isolated)
        {
            TodaySpend.Text = "$0.00";
            return;
        }
        try
        {
            var today = await desktop.StatementAsync(Period.Day);
            decimal spent = today.Items.Sum(i => i.Estimated);
            if (edit.Limits.Day is { } cap && cap > 0)
            {
                TodaySpend.Text = $"${spent:0.00} / ${cap:0.##}";
                double ratio = Math.Clamp((double)(spent / cap), 0, 1);
                SpendBar.Width = Math.Max(spent > 0 ? 6 : 0, 170 * ratio);
            }
            else
            {
                TodaySpend.Text = $"${spent:0.00}";
                SpendBar.Width = spent > 0 ? 32 : 0;
            }
        }
        catch { TodaySpend.Text = "—"; }
    }

    void ApplyChromeLocalization()
    {
        Title = AppLocale.T("AERIS • Настройки", "AERIS • Settings");
        var searchLabel = AppLocale.T("Поиск по настройкам", "Search settings");
        SearchBox.ToolTip = searchLabel;
        AutomationProperties.SetName(SearchBox, searchLabel);
        var nextPlaceholder = AppLocale.T("Поиск…", "Search…");
        if (string.IsNullOrEmpty(searchPlaceholder) || SearchBox.Text == searchPlaceholder)
        {
            suppressSearch = true;
            SearchBox.Text = nextPlaceholder;
            SearchBox.Foreground = (Brush)FindResource("Dim");
            suppressSearch = false;
        }
        searchPlaceholder = nextPlaceholder;
        TodayLabel.Text = AppLocale.T("Сегодня", "Today");
        var importTip = AppLocale.T("Загрузить настройки из файла", "Import settings from file");
        ImportBtn.ToolTip = importTip;
        AutomationProperties.SetName(ImportBtn, importTip);
        var exportTip = AppLocale.T("Сохранить настройки в файл", "Export settings to file");
        ExportBtn.ToolTip = exportTip;
        AutomationProperties.SetName(ExportBtn, exportTip);
        Save.Content = AppLocale.T("Сохранить", "Save");
        Cancel.Content = AppLocale.T("Отмена", "Cancel");
        AutomationProperties.SetName(LangBtn, AppLocale.T("Язык интерфейса", "Interface language"));
    }

    void SetupLanguageSwitch()
    {
        RefreshLanguageControl();
        LangBtn.Click += (_, _) =>
        {
            if (LangPopup.IsOpen) { LangPopup.IsOpen = false; return; }
            BuildLanguageMenu();
            LangPopup.IsOpen = true;
        };
    }

    void RefreshLanguageControl()
    {
        var sysIso = AppLocale.DetectSystemLanguage().ToUpperInvariant();
        LangIconHost.Content = selectedUiLanguage switch
        {
            AppLocale.Russian => CreateRussiaFlag(),
            AppLocale.English => CreateUsFlag(),
            _ => CreateGlobeIcon()
        };
        LangLabel.Text = selectedUiLanguage switch
        {
            AppLocale.Russian => "Русский",
            AppLocale.English => "English",
            _ => AppLocale.T($"Авто ({sysIso})", $"Auto ({sysIso})")
        };
        LangBtn.ToolTip = AppLocale.T("Выбрать язык интерфейса", "Choose interface language");
    }

    void BuildLanguageMenu()
    {
        LangMenuItems.Children.Clear();
        var sysIso = AppLocale.DetectSystemLanguage().ToUpperInvariant();
        var items = new (string Code, string Title, Func<UIElement> Icon)[]
        {
            (AppLocale.Auto, AppLocale.T($"Авто (система · {sysIso})", $"Auto (System · {sysIso})"), CreateGlobeIcon),
            (AppLocale.Russian, "Русский", CreateRussiaFlag),
            (AppLocale.English, "English", CreateUsFlag)
        };

        foreach (var (code, label, iconFactory) in items)
        {
            bool active = code == selectedUiLanguage;
            var row = new DockPanel { LastChildFill = true };
            if (active)
            {
                var check = new System.Windows.Shapes.Path
                {
                    Width = 12,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Stroke = (Brush)FindResource("Accent"),
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new(10, 0, 0, 0),
                    Data = Geometry.Parse("M1,5.5 L4.5,9 L11,1.5")
                };
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
            }

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = iconFactory();
            if (icon is FrameworkElement fe) fe.Margin = new(0, 0, 9, 0);
            left.Children.Add(icon);
            left.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = active ? (Brush)FindResource("Accent") : (Brush)FindResource("Ink"),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(left);

            var btn = new Button
            {
                Content = row,
                Tag = code,
                Padding = new(10, 7, 10, 7),
                Margin = new(0, 1, 0, 1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = active ? new SolidColorBrush(Color.FromArgb(42, 56, 189, 248)) : Brushes.Transparent,
                BorderBrush = Brushes.Transparent
            };
            AutomationProperties.SetName(btn, label);
            btn.Click += (_, _) => SelectUiLanguageLive(code);
            LangMenuItems.Children.Add(btn);
        }
    }

    internal void SelectUiLanguageLive(string nextLanguage)
    {
        LangPopup.IsOpen = false;
        var normalized = AppLocale.NormalizeUiSetting(nextLanguage);
        if (normalized == selectedUiLanguage) return;

        // Snapshot current edits across tabs before rebuilding localized controls.
        int currentIdx = Math.Max(0, pages.Keys.ToList().IndexOf(activePage));
        foreach (var update in apply.Skip(1))
        {
            try { update(); }
            catch { }
        }

        selectedUiLanguage = normalized;
        edit.Language = normalized;
        edit.ApplyLanguageDefaults(normalized);
        AppLocale.Apply(normalized);
        CloudLocale.IsRussian = AppLocale.IsRussian;

        ApplyChromeLocalization();
        RefreshLanguageControl();
        BuildPages(currentIdx);
        Error.Text = "";
    }

    static UIElement CreateGlobeIcon()
    {
        var canvas = new Canvas { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        var stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248));
        var circle = new System.Windows.Shapes.Ellipse
        {
            Width = 13, Height = 13, Stroke = stroke, StrokeThickness = 1.35
        };
        Canvas.SetLeft(circle, 1.5);
        Canvas.SetTop(circle, 1.5);
        var meridian = new System.Windows.Shapes.Ellipse
        {
            Width = 6.2, Height = 13, Stroke = stroke, StrokeThickness = 1.2
        };
        Canvas.SetLeft(meridian, 4.9);
        Canvas.SetTop(meridian, 1.5);
        var lines = new System.Windows.Shapes.Path
        {
            Stroke = stroke,
            StrokeThickness = 1.2,
            Data = Geometry.Parse("M 2,6 H 14 M 2,10 H 14")
        };
        canvas.Children.Add(circle);
        canvas.Children.Add(meridian);
        canvas.Children.Add(lines);
        return canvas;
    }

    static UIElement CreateFlagHost(Canvas flagCanvas) => new Border
    {
        Width = 18,
        Height = 12,
        CornerRadius = new(2.5),
        ClipToBounds = true,
        BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)),
        BorderThickness = new(0.6),
        VerticalAlignment = VerticalAlignment.Center,
        Child = flagCanvas
    };

    static UIElement CreateRussiaFlag()
    {
        var c = new Canvas { Width = 18, Height = 12 };
        void Band(double y, Color color)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = 18, Height = 4, Fill = new SolidColorBrush(color) };
            Canvas.SetTop(r, y);
            c.Children.Add(r);
        }
        Band(0, Color.FromRgb(255, 255, 255));
        Band(4, Color.FromRgb(28, 87, 184));
        Band(8, Color.FromRgb(213, 43, 30));
        return CreateFlagHost(c);
    }

    static UIElement CreateUsFlag()
    {
        var c = new Canvas { Width = 18, Height = 12, Background = Brushes.White };
        var red = new SolidColorBrush(Color.FromRgb(186, 36, 52));
        double stripeH = 12.0 / 13.0;
        for (int i = 0; i < 13; i += 2)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = 18, Height = stripeH + 0.15, Fill = red };
            Canvas.SetTop(r, i * stripeH);
            c.Children.Add(r);
        }
        var canton = new System.Windows.Shapes.Rectangle
        {
            Width = 8.2,
            Height = 7 * stripeH,
            Fill = new SolidColorBrush(Color.FromRgb(42, 58, 122))
        };
        c.Children.Add(canton);
        for (int row = 0; row < 3; row++)
        {
            int cols = row == 1 ? 3 : 4;
            double x0 = row == 1 ? 1.8 : 1.0;
            for (int col = 0; col < cols; col++)
            {
                var dot = new System.Windows.Shapes.Ellipse { Width = 1.05, Height = 1.05, Fill = Brushes.White };
                Canvas.SetLeft(dot, x0 + col * 1.9);
                Canvas.SetTop(dot, 1.0 + row * 1.95);
                c.Children.Add(dot);
            }
        }
        return CreateFlagHost(c);
    }

    void SetupSearch()
    {
        SearchBox.GotKeyboardFocus += (_, _) =>
        {
            if (SearchBox.Text == searchPlaceholder)
            {
                suppressSearch = true;
                SearchBox.Text = "";
                SearchBox.Foreground = (Brush)FindResource("Ink");
                suppressSearch = false;
            }
        };
        SearchBox.LostKeyboardFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                suppressSearch = true;
                SearchBox.Text = searchPlaceholder;
                SearchBox.Foreground = (Brush)FindResource("Dim");
                suppressSearch = false;
            }
        };
        SearchBox.TextChanged += (_, _) =>
        {
            if (suppressSearch) return;
            var q = SearchBox.Text.Trim();
            if (q.Length < 2 || q == searchPlaceholder) return;
            var hit = searchIndex.FirstOrDefault(e => e.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (hit.Page != null)
            {
                Navigate(hit.Page);
                hit.Reveal?.Invoke();
            }
        };
    }

    void Index(string page, string keywords, Action? reveal = null) =>
        searchIndex.Add((page, reveal, keywords));

    void Commit()
    {
        Error.Text = "";
        try
        {
            foreach (var update in apply) update();
            // Core input capabilities are always enabled — never left half-disabled by legacy configs.
            edit.Tools.Add(Tool.Integration);
            edit.Tools.Add(Tool.Automation);
            edit.Tools.Add(Tool.Input);
            desktop.Configure(edit);
            committed = true;
            Close();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Error.Text = ex is IOException or UnauthorizedAccessException
                ? AppLocale.T("Не удалось сохранить настройки.", "Failed to save settings.")
                : ex.Message;
        }
    }

    internal void Navigate(string key)
    {
        if (!pages.TryGetValue(key, out var page)) return;
        activePage = key;
        foreach (var (name, entry) in pages)
        {
            bool active = name == key;
            entry.Button.Background = active ? new SolidColorBrush(Color.FromArgb(46, 56, 189, 248)) : Brushes.Transparent;
            entry.Button.BorderBrush = active ? new SolidColorBrush(Color.FromArgb(95, 56, 189, 248)) : Brushes.Transparent;
            entry.Button.Foreground = (Brush)FindResource(active ? "Accent" : "Ink");
            entry.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Heading.Text = key;
        Subtitle.Text = page.Detail;
        Subtitle.Visibility = string.IsNullOrEmpty(page.Detail) ? Visibility.Collapsed : Visibility.Visible;
        page.Button.BringIntoView();
        Body.Content = page.Content;
        Scroll.ScrollToTop();
    }

    void Page(string name, string detail = "")
    {
        content = new StackPanel { Margin = new(0, 0, 0, 8) };
        var button = new Button
        {
            Style = (Style)FindResource("NavButton"),
            Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
            BorderBrush = Brushes.Transparent
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Navigate(name);
        pages.Add(name, (button, content, detail));
        Navigation.Children.Add(button);
    }

    Border Card(string? title, Action build)
    {
        var inner = new StackPanel();
        if (!string.IsNullOrEmpty(title))
        {
            inner.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Ink"),
                Margin = new(0, 0, 0, 10)
            });
        }
        var card = new Border
        {
            Background = (Brush)FindResource("Card"),
            BorderBrush = (Brush)FindResource("CardBorder"),
            BorderThickness = new(1),
            CornerRadius = new(14),
            Padding = new(16, 14, 16, 14),
            Margin = new(0, 0, 0, 14),
            Child = inner
        };
        var previous = content;
        content = inner;
        build();
        content = previous;
        content.Children.Add(card);
        return card;
    }

    TextBlock Label(string text, bool heading = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = heading ? new(0, 14, 0, 6) : new(0, 3, 12, 3),
        FontSize = heading ? 14 : 13.5,
        FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = (Brush)FindResource(heading ? "Ink" : "Dim")
    };

    void Group(string text) => content.Children.Add(Label(text, true));

    void Hint(string text) => content.Children.Add(new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 12,
        Foreground = (Brush)FindResource("Dim"),
        Margin = new(0, 2, 0, 8)
    });

    void Row(string caption, params FrameworkElement[] controls)
    {
        var grid = new Grid { Margin = new(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
        if (caption.Length > 0)
            grid.Children.Add(new TextBlock
            {
                Text = caption,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 0, 14, 0),
                Foreground = (Brush)FindResource("Ink"),
                FontSize = 13.5
            });
        foreach (var control in controls)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(control, grid.ColumnDefinitions.Count - 1);
            if (caption.Length > 0 && string.IsNullOrEmpty(AutomationProperties.GetName(control)))
                AutomationProperties.SetName(control, caption);
            grid.Children.Add(control);
        }
        content.Children.Add(grid);
    }

    TextBox Field(string caption, string initial, Action<string>? assign, int width = 220)
    {
        var box = new TextBox { Text = initial, Width = width };
        Row(caption, box);
        if (assign != null) apply.Add(() => assign(box.Text.Trim()));
        return box;
    }

    void Number(string caption, int initial, int min, int max, Action<int> assign)
    {
        Field(caption, initial.ToString(), value =>
        {
            if (!int.TryParse(value, out var n) || n < min || n > max)
                throw new FormatException(AppLocale.T($"{caption}: введите от {min} до {max}.", $"{caption}: enter a value from {min} to {max}."));
            assign(n);
        }, 104);
    }

    CheckBox Toggle(string caption, bool value, Action<bool>? assign)
    {
        var box = new CheckBox { Content = caption, IsChecked = value };
        content.Children.Add(box);
        if (assign != null) apply.Add(() => assign(box.IsChecked == true));
        return box;
    }

    ComboBox Select(string caption, string[] items, int initial, Action<int>? assign)
    {
        var combo = new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(initial, 0, Math.Max(0, items.Length - 1)), Width = 240 };
        Row(caption, combo);
        if (assign != null) apply.Add(() => assign(combo.SelectedIndex));
        return combo;
    }

    static string Shortcut(Hotkey key)
    {
        if (key.Key == 0) return "";
        return new KeyGesture(KeyInterop.KeyFromVirtualKey((int)key.Key), (ModifierKeys)key.Modifiers)
            .GetDisplayStringForCulture(CultureInfo.InvariantCulture);
    }

    internal static Hotkey ParseShortcut(string line)
    {
        try
        {
            var gesture = (KeyGesture?)new KeyGestureConverter().ConvertFromInvariantString(line);
            if (gesture == null || gesture.Key == Key.None || gesture.Modifiers == ModifierKeys.None)
                throw new ArgumentException();
            return new((uint)gesture.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key));
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            throw new FormatException(AppLocale.T("Нужно сочетание клавиш, например Ctrl+Alt+F9.", "Enter a key combination, e.g. Ctrl+Alt+F9."));
        }
    }

    void PrivacyAndSpendingPage(AppWindow? window)
    {
        var pageName = AppLocale.T("Расходы и защита", "Spending & Privacy");
        Page(pageName);
        Index(pageName, "расходы лимиты баланс бюджет исключения приватность защита сайты окна spending limits balance budget exclusions privacy sites windows");
        SpendingPage();
        PrivacyCard(window);
    }

    void PrivacyCard(AppWindow? window)
    {
        Card(AppLocale.T("Исключения", "Exclusions"), () =>
        {
            Hint(AppLocale.T("Окна и сайты, куда AERIS не заглядывает.", "Apps, windows, and sites that AERIS will not observe or touch."));
            var kind = new ComboBox
            {
                ItemsSource = new[]
                {
                    AppLocale.T("Приложение", "App"),
                    AppLocale.T("Окно", "Window"),
                    AppLocale.T("Сайт", "Site"),
                    AppLocale.T("Вкладка", "Tab")
                },
                SelectedIndex = 0,
                Width = 132
            };
            var name = new TextBox { Width = 186, Margin = new(6, 0, 0, 0), Text = window?.Surface.App ?? "" };
            AutomationProperties.SetName(kind, AppLocale.T("Вид исключения", "Exclusion type"));
            AutomationProperties.SetName(name, AppLocale.T("Что исключить", "Exclusion target"));
            var add = new Button { Content = AppLocale.T("Добавить", "Add"), Margin = new(6, 0, 0, 0) };
            Row("", kind, name, add);
            kind.SelectionChanged += (_, _) =>
            {
                name.IsReadOnly = kind.SelectedIndex is 1 or 3;
                name.Text = kind.SelectedIndex switch
                {
                    0 => window?.Surface.App,
                    1 => window?.Surface.Window,
                    2 => window?.Surface.Site,
                    _ => window?.Surface.Tab
                } ?? "";
            };
            var rules = new WrapPanel { Margin = new(0, 8, 0, 0) };
            content.Children.Add(rules);

            void Draw()
            {
                rules.Children.Clear();
                if (edit.Exclusions.Count == 0)
                {
                    rules.Children.Add(new TextBlock { Text = AppLocale.T("Список пуст", "No exclusions"), FontSize = 12.5, Foreground = (Brush)FindResource("Dim") });
                    return;
                }
                foreach (var entry in edit.Exclusions)
                {
                    var chip = new Border
                    {
                        CornerRadius = new(14),
                        Background = new SolidColorBrush(Color.FromRgb(24, 39, 64)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(45, 70, 108)),
                        BorderThickness = new(1),
                        Padding = new(10, 4, 6, 4),
                        Margin = new(0, 0, 8, 8)
                    };
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{kind.Items[(int)entry.Type]} · {entry.Value}",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 12.5,
                        Foreground = (Brush)FindResource("Ink")
                    });
                    var remove = new Button
                    {
                        Content = "×",
                        Padding = new(6, 0, 6, 1),
                        Margin = new(6, 0, 0, 0),
                        Background = Brushes.Transparent,
                        FontSize = 14
                    };
                    AutomationProperties.SetName(remove, AppLocale.T($"Удалить {entry.Value}", $"Remove {entry.Value}"));
                    remove.Click += (_, _) => { edit.Exclusions.Remove(entry); Draw(); };
                    row.Children.Add(remove);
                    chip.Child = row;
                    rules.Children.Add(chip);
                }
            }

            add.Click += (_, _) =>
            {
                var type = (ExclusionType)kind.SelectedIndex;
                string value = type == ExclusionType.Site ? Exclusion.Host(name.Text) : name.Text.Trim();
                if (string.IsNullOrWhiteSpace(value)) { Error.Text = AppLocale.T("Укажите приложение или сайт.", "Enter an application or site."); return; }
                var item = new Exclusion(type, value);
                if (!edit.Exclusions.Contains(item)) edit.Exclusions.Add(item);
                Draw();
                Error.Text = "";
            };
            Draw();
        });
    }

    void KeyCard()
    {
        Card(AppLocale.T("Горячие клавиши", "Hotkeys"), () =>
        {
            Hint(AppLocale.T("Очистите поле, чтобы убрать сочетание.", "Clear a field to unassign the shortcut."));
            var shown = new (LocalCommand Cmd, string Title)[]
            {
                (LocalCommand.Stop, AppLocale.T("Стоп", "Stop")),
                (LocalCommand.Pause, AppLocale.T("Пауза", "Pause")),
                (LocalCommand.Resume, AppLocale.T("Продолжить", "Resume")),
                (LocalCommand.Mute, AppLocale.T("Выключить микрофон", "Mute microphone")),
                (LocalCommand.Listen, AppLocale.T("Включить микрофон", "Unmute microphone"))
            };
            foreach (var (command, title) in shown)
            {
                var key = new TextBox { Text = Shortcut(edit.Shortcuts.GetValueOrDefault(command)), Width = 156 };
                AutomationProperties.SetName(key, AppLocale.T($"Клавиши команды «{title}»", $"Hotkey for \"{title}\""));
                Row(title, key);
                apply.Add(() =>
                {
                    if (string.IsNullOrWhiteSpace(key.Text)) edit.Shortcuts.Remove(command);
                    else edit.Shortcuts[command] = ParseShortcut(key.Text.Trim());
                });
            }
        });
    }
}
