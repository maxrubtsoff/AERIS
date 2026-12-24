using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal ISystemDevices? SimulatedDevices { get; set; }
    readonly SystemDevices systemDevices = new();
    ISystemDevices? DeviceControls => !Options.Tools.Contains(Tool.Integration) ? null :
        isolated ? SimulatedDevices : systemDevices;

    sealed partial class AgentRun
    {
        async Task<Report?> DeviceTurn(Step step, View view)
        {
            if (!desk.Unrestricted && !desk.Matches(view) ||
                desk.DeviceControls is not { } controls || !controls.Controls.Contains(step.Target) ||
                step.Device is not { } action) return new(NoTools, true);
            if (!desk.Unrestricted && step.Passive && !step.Impact.LowRiskEstimate)
                return new("Для проверки устройства нужно уточнить последствия. " + step.Impact.Explanation, true);
            if (!desk.Unrestricted && !progress.TryStart(step, "device")) return new(last + " Этот шаг уже проверен. Как продолжить?", true);

            var result = await desk.AdjustDevice(job, controls, step, action, view);
            if (!result.Verified || step.Complete) return result;
            RememberResult(result);
            return null;
        }
    }

    static string DeviceName(DeviceState device) => device.Type switch
    {
        DeviceType.Output => "Звук",
        DeviceType.Input => "Микрофон",
        _ => device.Key.Split('.').Last()
    };

    static string DeviceInfo(DeviceState device)
    {
        string enabled = device.Enabled ? "включён" : "отключён";
        return $"{DeviceName(device)} {enabled}" + (device.Level is { } level ? $", уровень {level}%" : "");
    }

    static string WarningFor(DeviceState next) => next.Type switch
    {
        DeviceType.Radio when !next.Enabled => "Могут отключиться сеть или беспроводные устройства, включая мышь и клавиатуру.",
        DeviceType.Radio => "Может восстановиться подключение к сети или ранее сопряжённым устройствам.",
        DeviceType.Input when !next.Enabled || next.Level == 0 => "Я могу перестать слышать вас. Останутся текст и горячая клавиша.",
        DeviceType.Input => "Приложения с доступом к микрофону смогут слышать звук.",
        _ when next.Enabled && next.Level >= 75 => "Звук может стать очень громким.",
        _ => "Изменится системный звук всех приложений на этом выходе."
    };

    const string DeviceChanged = "Устройство или его состояние изменилось. Ничего не менял.";
    const string DeviceDenied = "Windows не разрешила изменить состояние. Проверьте права и параметры устройства.";

    Report DeviceResult(ISystemDevices controls, DeviceState state, Report result) =>
        result with
        {
            Recheck = async token => DeviceControls == controls && controls.Controls.Contains(state.Key) &&
                await ReadDevice(controls, state.Key, token) == state && DeviceControls == controls
        };

    async Task<Report> AdjustDevice(Job job, ISystemDevices controls, Step step, DeviceChange action, View view)
    {
        bool dispatch = false;
        bool Permitted() => Active && !closed && !moving && Screen == view.Screen && Protection.Revision == view.Rules &&
            DeviceControls == controls && !job.Cancellation.IsCancellationRequested;
        var ct = job.Cancellation;
        try
        {
            var before = await ReadDevice(controls, step.Target, ct);
            if (!Permitted()) return new(DeviceChanged, true);
            if (before == null) return new("Не нашёл доступного устройства этого типа в Windows.", true);
            if (before.Key != step.Target || action.Apply(before) is not { } after)
                return new("Устройство не поддерживает запрошенное изменение.", true);
            var current = DeviceInfo(before);
            if (action.Action == DeviceAction.Read)
                return DeviceResult(controls, before, Report.Confirmed(current + ".")) with { Speak = step.Complete };
            if (before == after) return DeviceResult(controls, before, Report.Already("Уже выполнено. " + current + "."));
            var effect = before.RiskOf(after);
            if (!Unrestricted && (effect != Risk.Low || !step.Impact.LowRiskEstimate))
            {
                var forecast = step.Impact with { Risk = (Risk)Math.Max((int)effect, (int)step.Impact.Risk), Confirm = true };
                var operation = new Operation(new("Windows", "devices"), Effect.Device, before.Key, before.Identity,
                    current, "После изменения — " + DeviceInfo(after), "", forecast);
                var approval = Review.Groups(job, [operation]).Single();
                if (!await Ask(job, approval, WarningFor(after))) return Report.Cancelled;
                if (!approval.Consume(job, operation) || !Permitted()) return new(DeviceChanged, true);
            }
            await Control.WaitAsync(job, waiting: Waiting);
            if (!Permitted() || before != await ReadDevice(controls, step.Target, ct)) return new(DeviceChanged, true);
            if (!await controls.Authorize(before, ct).WaitAsync(TimeSpan.FromSeconds(45), ct)) return new(DeviceDenied, true);

            var permit = await Control.WaitAsync(job, waiting: Waiting);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            bool Valid() => !timeout.IsCancellationRequested && Permitted() && Control.Valid(permit);
            if (!Valid()) return new(DeviceChanged, true);
            Trace?.Invoke("device-write");
            dispatch = true;
            var write = await controls.Write(before, after, Valid, timeout.Token).WaitAsync(timeout.Token);
            if (write == DeviceWrite.Changed) return new(DeviceChanged, true);
            if (write == DeviceWrite.Denied) return new(DeviceDenied, true);
            // Even a positive native return may mean the change is pending.
            // Observe on the same endpoint. Do not retry a write on timeout.
            long deadline = Environment.TickCount64 + (after.Type == DeviceType.Radio ? 2600 : 500);
            do
            {
                if (!Permitted()) return Report.Unknown;
                var actual = await ReadDevice(controls, step.Target, ct);
                if (actual == null || !Permitted() || !before.SameDevice(actual)) return Report.Unknown;
                if (actual == after)
                {
                    Trace?.Invoke("device-verified");
                    string change = before.Level is int from && actual.Level is int to && from != to ?
                        $" До изменения {from}%, разница {to - from:+0;-0} п. п." : "";
                    var result = Report.Confirmed("Проверено. " + DeviceInfo(actual) + "." + change);
                    return DeviceResult(controls, actual, result);
                }
                if (actual != before) return new("Запрошенное состояние не подтвердилось. " + DeviceInfo(actual) + ".", true);
                await Task.Delay(85, ct);
            } while (Environment.TickCount64 < deadline);
            return Report.Unknown;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (DeviceUnavailable ex) when (!dispatch) { return new(ex.Message, true); }
        catch (UnauthorizedAccessException) when (!dispatch) { return new(DeviceDenied, true); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or
            OperationCanceledException or TimeoutException or UnauthorizedAccessException or DeviceUnavailable)
        {
            return dispatch ? Report.Unknown : new("Не удалось прочитать состояние устройства в Windows.", true);
        }
    }

    static async Task<DeviceState?> ReadDevice(ISystemDevices controls, string target, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        return await controls.Read(target, limit.Token).WaitAsync(limit.Token);
    }
}
