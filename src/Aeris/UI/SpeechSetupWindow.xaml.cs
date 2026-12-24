using System.ComponentModel;
using System.Windows;
using Aeris.Core;
using Aeris.Speech;

namespace Aeris.UI;

public partial class SpeechSetupWindow : Window
{
    readonly SpeechSetupState initialState;
    CancellationTokenSource? cts;
    bool installing;

    internal bool SelectedGpu => GpuCheck.Visibility == Visibility.Visible && GpuCheck.IsChecked == true;
    internal bool InstalledSuccessfully { get; private set; }

    internal SpeechSetupWindow(SpeechSetupState state)
    {
        InitializeComponent();
        initialState = state;

        Title = AppLocale.T("AERIS • Голосовой движок Whisper", "AERIS • Whisper Speech Engine");
        TitleText.Text = AppLocale.T("Установка локального распознавания речи", "Install Local Speech Recognition");
        SubtitleText.Text = AppLocale.T("Whisper · работает офлайн на вашем ПК", "Whisper · runs offline on your PC");
        DescriptionText.Text = AppLocale.T(
            "Для голосового управления и мгновенной команды «Стоп» AERIS использует локальный движок Whisper. Запись с микрофона обрабатывается прямо на вашем компьютере.",
            "AERIS uses the local Whisper engine for voice control and instant Stop detection. Microphone audio is processed directly on your computer.");
        GpuCheck.Content = AppLocale.T(
            "Ускорение NVIDIA GPU (Whisper Turbo — быстрее и точнее)",
            "NVIDIA GPU acceleration (Whisper Turbo — faster & more accurate)");
        SizeLabel.Text = AppLocale.T("Примерный объём загрузки", "Estimated download size");
        HintText.Text = AppLocale.T("Python в систему ставить не нужно.", "No system-wide Python installation required.");
        LaterBtn.Content = AppLocale.T("Позже", "Later");
        InstallBtn.Content = AppLocale.T("Установить", "Install");

        GpuCheck.Visibility = state.HasNvidiaGpu ? Visibility.Visible : Visibility.Collapsed;
        GpuCheck.IsChecked = state.HasNvidiaGpu && state.RecognizerMode != "cpu";
        GpuCheck.Checked += (_, _) => UpdateSummary();
        GpuCheck.Unchecked += (_, _) => UpdateSummary();

        UpdateSummary();

        InstallBtn.Click += async (_, _) => await StartInstallAsync();
        LaterBtn.Click += (_, _) =>
        {
            if (installing)
            {
                LaterBtn.IsEnabled = false;
                StageText.Text = AppLocale.T("Отменяю установку…", "Cancelling installation…");
                cts?.Cancel();
            }
            else
            {
                DialogResult = false;
                Close();
            }
        };
    }

    void UpdateSummary()
    {
        var gpu = SelectedGpu;
        var items = new List<string>();
        if (!initialState.HasPython)
            items.Add(AppLocale.T(
                "• Изолированный Python 3.12 и библиотеки faster-whisper / sherpa-onnx",
                "• Isolated Python 3.12 runtime and faster-whisper / sherpa-onnx libraries"));
        if (gpu && !initialState.HasWhisperTurbo)
            items.Add(AppLocale.T(
                "• Офлайн-модель Whisper Large-v3 Turbo (NVIDIA CUDA)",
                "• Offline Whisper Large-v3 Turbo model (NVIDIA CUDA)"));
        else if (!gpu && !initialState.HasWhisperSmall)
            items.Add(AppLocale.T(
                "• Офлайн-модель Whisper Small (CPU)",
                "• Offline Whisper Small model (CPU)"));
        if (!initialState.HasSpeakerModel || !initialState.HasStopModel)
            items.Add(AppLocale.T(
                "• Локальные модули голоса и быстрой команды «Стоп»",
                "• Local voice profile and fast Stop command modules"));

        ComponentsText.Text = items.Count > 0
            ? AppLocale.T("При установке будет загружено:\n", "Components to download:\n") + string.Join("\n", items)
            : AppLocale.T("Все необходимые компоненты уже установлены.", "All required components are already installed.");
        SizeText.Text = initialState.EstimatedDownloadText(gpu);
    }

    async Task StartInstallAsync()
    {
        if (installing) return;
        installing = true;
        ErrorText.Visibility = Visibility.Collapsed;
        ErrorText.Text = "";
        ProgressHost.Visibility = Visibility.Visible;
        GpuCheck.IsEnabled = false;
        InstallBtn.IsEnabled = false;
        LaterBtn.Content = AppLocale.T("Отмена", "Cancel");
        HintText.Text = AppLocale.T("Не закрывайте окно до завершения.", "Keep this window open until installation completes.");

        cts = new CancellationTokenSource();
        var useGpu = SelectedGpu;
        var progress = new Progress<SpeechSetupProgress>(p =>
        {
            var clamped = Math.Clamp(p.Percent, 0, 100);
            StageText.Text = p.Stage;
            DetailText.Text = p.Detail;
            PercentText.Text = $"{clamped:0}%";
            if (ProgressFill.Parent is FrameworkElement track && track.ActualWidth > 0)
                ProgressFill.Width = track.ActualWidth * (clamped / 100.0);
        });

        try
        {
            await SpeechSetup.InstallAsync(useGpu, progress, cts.Token);
            InstalledSuccessfully = true;
            installing = false;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            installing = false;
            ResetAfterFailure(AppLocale.T(
                "Установка отменена. Вы сможете запустить её позже в Настройки → Основное.",
                "Installation cancelled. You can run it later in Settings → General."));
        }
        catch (Exception ex)
        {
            installing = false;
            ResetAfterFailure(AppLocale.T(
                $"Не удалось завершить установку: {ex.Message}",
                $"Installation failed: {ex.Message}"));
        }
        finally
        {
            cts?.Dispose();
            cts = null;
        }
    }

    void ResetAfterFailure(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        GpuCheck.IsEnabled = true;
        InstallBtn.IsEnabled = true;
        InstallBtn.Content = AppLocale.T("Повторить", "Retry");
        LaterBtn.IsEnabled = true;
        LaterBtn.Content = AppLocale.T("Позже", "Later");
        HintText.Text = AppLocale.T(
            "Можно продолжить без голоса и установить позже.",
            "You can continue without voice and install later.");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (installing)
        {
            cts?.Cancel();
            e.Cancel = true;
            LaterBtn.IsEnabled = false;
            StageText.Text = AppLocale.T("Отменяю установку…", "Cancelling installation…");
            return;
        }
        base.OnClosing(e);
    }
}
