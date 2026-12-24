using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Reply DevicePlan(string key, string action, int? amount = null, bool complete = true, bool confirm = false)
    {
        var row = new Dictionary<string, object>
        {
            ["action"] = "device", ["target"] = key, ["value"] = action, ["complete"] = complete, ["confirm"] = confirm,
            ["risk"] = "low", ["reversible"] = true, ["others"] = false, ["reason"] = "Испытание устройства"
        };
        if (amount.HasValue) row.Add("amount", amount.Value);
        return PlanReply(row);
    }

    sealed class IsolatedDevices : ISystemDevices
    {
        public IReadOnlyList<string> Controls => ["output", "input", "radio.Bluetooth", "radio.WiFi", "radio.Demo"];
        public Dictionary<string, DeviceState> States { get; } = new()
        {
            ["output"] = new(DeviceType.Output, "output", "HIDDEN_AUDIO_ID", true, 34),
            ["input"] = new(DeviceType.Input, "input", "HIDDEN_INPUT_ID", true, 44),
            ["radio.Bluetooth"] = new(DeviceType.Radio, "radio.Bluetooth", "HIDDEN_BT_ID", true),
            ["radio.WiFi"] = new(DeviceType.Radio, "radio.WiFi", "HIDDEN_RADIO_ID", true),
            ["radio.Demo"] = new(DeviceType.Radio, "radio.Demo", "HIDDEN_SIM_ID", false)
        };
        public int Writes, Permissions;
        public bool Deny, Ignore, Reject, Switch, Block;
        public int DelayReads;
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceState? delayed;

        public Task<DeviceState?> Read(string key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (delayed?.Key == key && --DelayReads <= 0)
            {
                States[key] = delayed;
                delayed = null;
            }
            return Task.FromResult(States.GetValueOrDefault(key));
        }

        public Task<bool> Authorize(DeviceState state, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (state.Type == DeviceType.Radio) Permissions++;
            if (Switch) States[state.Key] = state with { Identity = "HIDDEN_CHANGED_ID" };
            return Task.FromResult(!Deny);
        }

        public async Task<DeviceWrite> Write(DeviceState before, DeviceState after, Func<bool> valid, CancellationToken ct)
        {
            if (Block)
            {
                Paused.TrySetResult();
                await Resume.Task; // Simulates a driver that ignores the caller's cancellation token.
            }
            if (!valid() || States.GetValueOrDefault(before.Key) != before) return DeviceWrite.Changed;
            Writes++;
            if (Reject) return DeviceWrite.Denied;
            Assert(before.OneChange(after), "invalid change");
            if (DelayReads > 0) delayed = after;
            else if (!Ignore) States[before.Key] = after;
            return DeviceWrite.Sent;
        }
    }

    // Only the read path of the real adapter is used. It never requests radio
    // consent, records sound, writes levels, switches radios or logs identifiers.
    static async Task<Dictionary<string, DeviceState?>> PhysicalRead()
    {
        var hardware = new SystemDevices();
        var result = new Dictionary<string, DeviceState?>();
        using var limit = new CancellationTokenSource(12000);
        foreach (var key in hardware.Controls)
        {
            try { result[key] = await hardware.Read(key, limit.Token); }
            catch (Exception ex) when (ex is DeviceUnavailable or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                result[key] = null;
                Console.WriteLine($"Read-only {key} {ex.GetType().Name}");
            }
            if (result[key] != null) Assert(result[key]!.Valid, "invalid OS snapshot " + key);
        }
        Assert(result["output"] != null, "no audio output");
        Console.WriteLine("OS read-only " + string.Join(", ", result.Select(p => $"{p.Key}={(p.Value != null ? "available" : "missing")}")));
        return result;
    }

    static async Task SystemDeviceTests()
    {
        var physical = await PhysicalRead();
        var settings = host.Options with { Tools = [Tool.Integration, Tool.Automation],
            Transfer = new(Transfer.Automatic, 110, 0), Cloud = new() };
        host.Configure(settings);
        host.Activate();
        var devices = new IsolatedDevices();
        host.SimulatedDevices = devices;
        const string output = "output", input = "input", bt = "radio.Bluetooth", wifi = "radio.WiFi";
        DeviceState Speaker() => devices.States[output];
        async Task<string> Run(string goal, Reply proposed, int writes, Risk? review = null,
            bool confirm = true, Action? intervene = null, bool offered = true)
        {
            int before = devices.Writes;
            int mark = events.Count;
            using var provider = new ScriptedPlanner(q =>
            {
                Assert(q.Available.Contains("device(") == offered, "wrong list of devices");
                if (offered) Assert(devices.Controls.All(q.Available.Contains), "missing capability " + q.Available);
                Assert(!q.ToString().Contains("HIDDEN_") && !q.Screen.Contains("Фрегат") && !q.Screen.Contains("Альфа"),
                    "excess data in device request");
                return proposed;
            });
            host.Submit(goal);
            await Until(() => !host.Control.Running || host.Pending != null, "device action " + goal);
            Assert(host.Pending?.Risk == review && !host.LastMessage!.Contains("HIDDEN_"),
                $"review {host.Pending?.Risk} vs {review} in {goal}, result {host.LastMessage}");
            if (host.Pending is { } approval)
            {
                if (goal.Contains("мыш")) Assert(host.LastMessage!.Contains("мышь"), "no peripheral warning");
                Assert(devices.Writes == before, "write before approval");
                intervene?.Invoke();
                host.Respond(approval.Id, confirm);
            }
            await Until(() => !host.Control.Running, "device result");
            provider.Verify(1);
            Assert(!events.Skip(mark).Any(e => e.Event == "inspect-controls"), "device inspected unrelated window " + goal);
            var result = host.LastMessage ?? "";
            Console.WriteLine($"Device {goal} -> {result}");
            Assert(devices.Writes == before + writes && !result.Contains("HIDDEN_"), "unexpected write or leaked identifier " + result);
            return result;
        }

        var status = await Run("Насколько сейчас громко?", DevicePlan(output, "read"), 0);
        Assert(status.Contains("34%"), "volume read");
        await Run("Проверь, работает ли сейчас беспроводной модуль блютуз.", DevicePlan(wifi, "disable"), 0);
        await Run("Узнай текущее состояние системного звука.", DevicePlan(output, "increase"), 0);
        Assert(devices.Permissions == 0 && Speaker().Level == 34, "inspection became a write");
        await Run("Чуток громче", DevicePlan(output, "increase"), 1);
        Assert(Speaker().Level == 39, "default step");
        await Run("Давай на девять потише", DevicePlan(output, "decrease", 9), 1);
        Assert(Speaker().Level == 30, "relative");
        await Run("Оставь ровно четверть", DevicePlan(output, "set", 25), 1);
        Assert(Speaker().Level == 25, "absolute");
        await Run("Мне нужна тишина", DevicePlan(output, "disable"), 1);
        await Run("Подготовь уровень 30", DevicePlan(output, "set", 30), 1);
        Assert(!Speaker().Enabled && Speaker().Level == 30, "silent increase unmuted");
        await Run("Теперь верни как было со звуком", DevicePlan(output, "enable"), 1, Risk.Significant);
        Assert(Speaker().Enabled && Speaker().Level == 30, "unmute");
        await Run("Прибавь на половину шкалы", DevicePlan(output, "increase", 50), 0, Risk.High, false);
        await Run("Поставь на максимум", DevicePlan(output, "set", 100), 1, Risk.High);
        Assert(Speaker().Level == 100, "loud");
        await Run("Чуть громче", DevicePlan(output, "increase"), 0);
        await Run("Верни средний уровень", DevicePlan(output, "set", 50), 1, Risk.Significant);
        await Run("Сделай потише", DevicePlan(output, "decrease", 3, confirm: true), 1, Risk.Significant);
        Assert(Speaker().Level == 47, "model requested consent");

        await Run("Убери микрофон", DevicePlan(input, "disable"), 0, Risk.High, false);
        await Run("Убери микрофон", DevicePlan(input, "disable"), 1, Risk.High);
        Assert(!devices.States[input].Enabled, "input mute");
        await Run("Разреши ввод звука", DevicePlan(input, "enable"), 1, Risk.High);
        Assert(devices.States[input].Enabled, "input unmute");
        status = await Run("У меня работает блютуз?", DevicePlan(bt, "read"), 0);
        Assert(status.Contains("Bluetooth включён") && devices.Permissions == 0, "radio status required permission");
        await Run("Отключи канал для мыши", DevicePlan(bt, "disable"), 0, Risk.High, false);
        Assert(devices.Permissions == 0, "permission requested before acceptance");
        devices.Deny = true;
        status = await Run("Убери беспроводное соединение с гарнитурой", DevicePlan(bt, "disable"), 0, Risk.High);
        Assert(status.Contains("Windows не разрешила") && devices.Permissions == 1, "OS refusal");
        devices.Deny = false;
        devices.DelayReads = 3;
        await Run("Выключи Bluetooth", DevicePlan(bt, "disable"), 1, Risk.High);
        Assert(!devices.States[bt].Enabled && devices.DelayReads == 0, "radio verification");
        await Run("Теперь обратно", DevicePlan(bt, "enable"), 1, Risk.High);
        await Run("Разорви подключение к сети", DevicePlan(wifi, "disable"), 1, Risk.High);
        await Run("Подними экспериментальный канал", DevicePlan("radio.Demo", "enable"), 1, Risk.High);
        Assert(!devices.States[wifi].Enabled && devices.States[bt].Enabled && devices.States["radio.Demo"].Enabled,
            "wrong adapter");

        const string lower = "Можно немного тише";
        devices.Ignore = true;
        status = await Run(lower, DevicePlan(output, "decrease"), 1);
        Assert(status == Report.Unknown.Text && Speaker().Level == 47, "false positive from driver");
        devices.Ignore = false;
        devices.Reject = true;
        status = await Run("Восстанови сетевое соединение", DevicePlan(wifi, "enable"), 1, Risk.High);
        Assert(status.Contains("Windows не разрешила") && !devices.States[wifi].Enabled, "radio write denied");
        devices.Reject = false;
        await Run("Прочитай сообщение о звуке", DevicePlan(output, "disable"), 0);
        await Run("Погромче… нет, оставь как есть", DevicePlan(output, "increase"), 0);
        await Run("Уровень не меняй", DevicePlan(output, "increase"), 0);
        await Run("Включи резерв", DevicePlan("radio.Missing", "enable"), 0);
        await Run("Прими новое значение", DevicePlan(output, "set", 200), 0);
        await Run("Введи число", DevicePlan(bt, "set", 3), 0);
        int startLevel = Speaker().Level!.Value;
        await Run("Задай девяносто процентов", DevicePlan(output, "set", 90), 0, Risk.High,
            intervene: () => devices.States[output] = Speaker() with { Level = startLevel + 1 });
        Assert(Speaker().Level == startLevel + 1, "manual change after confirmation lost");
        await Run("Задай девяносто процентов", DevicePlan(output, "set", 90), 0, Risk.High,
            intervene: () => devices.States[output] = Speaker() with { Identity = "HIDDEN_REPLACEMENT" });
        devices.Switch = true;
        status = await Run(lower, DevicePlan(output, "decrease"), 0);
        Assert(status.Contains("изменилось"), "late reassignment " + status);
        devices.Switch = false;

        devices.States.Remove(input);
        status = await Run("Микрофон сейчас включён?", DevicePlan(input, "read"), 0);
        Assert(status.Contains("Не нашёл"), "missing endpoint");
        host.Configure(settings with { Tools = [Tool.Input, Tool.Automation] });
        await Run(lower, DevicePlan(output, "decrease"), 0, offered: false);
        host.Configure(settings);

        int sent = devices.Writes;
        using (var provider = new ScriptedPlanner(_ => DevicePlan(output, "increase", complete: false),
            q =>
            {
                Assert(q.LastResult.Contains("Проверено") && !q.ToString().Contains("HIDDEN_"), "device feedback");
                return DevicePlan(output, "InCrEaSe");
            }))
        {
            host.Submit("Добавь одно деление и проверь");
            await Until(() => !host.Control.Running, "same device command");
            provider.Verify(2);
            Assert(devices.Writes == sent + 1, "repeated a verified increase");
        }
        devices.Block = true;
        sent = devices.Writes;
        using (var provider = new ScriptedPlanner(_ => DevicePlan(output, "decrease")))
        {
            host.Submit(lower);
            await devices.Paused.Task.WaitAsync(TimeSpan.FromSeconds(4));
            host.Command(LocalCommand.Stop);
            devices.Resume.TrySetResult();
            await Task.Delay(170);
            Assert(devices.Writes == sent && !host.Control.Running, "late device write after stop");
            provider.Verify(1);
        }
        host.SimulatedDevices = null;
        host.Command(LocalCommand.End);
        var final = await PhysicalRead();
        Assert(physical.Count == final.Count && physical.All(p => p.Value == final[p.Key]), "physical device state differs");
        Console.WriteLine($"System controls PASS: {devices.Writes} simulated writes including denials, " +
            "OS read-only before and after identical, approval, blocked, delayed, disconnected, manual, stop");
    }
}
