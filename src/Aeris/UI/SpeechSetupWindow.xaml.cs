using System.ComponentModel;
using System.Windows;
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
                StageText.Text = "Отменяю установку…";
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
            items.Add("• Изолированный Python 3.12 и библиотеки faster-whisper / sherpa-onnx");
        if (gpu && !initialState.HasWhisperTurbo)
            items.Add("• Офлайн-модель Whisper Large-v3 Turbo (NVIDIA CUDA)");
        else if (!gpu && !initialState.HasWhisperSmall)
            items.Add("• Офлайн-модель Whisper Small (CPU)");
        if (!initialState.HasSpeakerModel || !initialState.HasStopModel)
            items.Add("• Локальные модули голоса и быстрой команды «Стоп»");

        ComponentsText.Text = items.Count > 0
            ? "При установке будет загружено:\n" + string.Join("\n", items)
            : "Все необходимые компоненты уже установлены.";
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
        LaterBtn.Content = "Отмена";
        HintText.Text = "Не закрывайте окно до завершения.";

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
            ResetAfterFailure("Установка отменена. Вы сможете запустить её позже в Настройки → Основное.");
        }
        catch (Exception ex)
        {
            installing = false;
            ResetAfterFailure($"Не удалось завершить установку: {ex.Message}");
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
        InstallBtn.Content = "Повторить";
        LaterBtn.IsEnabled = true;
        LaterBtn.Content = "Позже";
        HintText.Text = "Можно продолжить без голоса и установить позже.";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (installing)
        {
            cts?.Cancel();
            e.Cancel = true;
            LaterBtn.IsEnabled = false;
            StageText.Text = "Отменяю установку…";
            return;
        }
        base.OnClosing(e);
    }
}
