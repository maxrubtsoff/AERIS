using NAudio.CoreAudioApi;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Aeris.Core;
using DeviceState = Aeris.Core.DeviceState;

namespace Aeris.Windows;

internal enum DeviceWrite { Sent, Changed, Denied }

internal interface ISystemDevices
{
    IReadOnlyList<string> Controls { get; }
    Task<DeviceState?> Read(string key, CancellationToken ct);
    Task<bool> Authorize(DeviceState state, CancellationToken ct);
    Task<DeviceWrite> Write(DeviceState before, DeviceState after, Func<bool> valid, CancellationToken ct);
}

internal sealed class DeviceUnavailable(string reason) : Exception(reason);

// Expose supported classes, never installed device names, network names or IDs.
// Resolve the physical endpoint only when the chosen operation needs it.
internal sealed class SystemDevices : ISystemDevices
{
    static readonly Dictionary<string, RadioKind> kinds = Enum.GetValues<RadioKind>()
        .Where(k => k != RadioKind.Other).ToDictionary(k => "radio." + k);
    public IReadOnlyList<string> Controls { get; } = ["output", "input", .. kinds.Keys];

    public async Task<DeviceState?> Read(string key, CancellationToken ct)
    {
        if (key is "output" or "input") return await Task.Run(() => Audio(key), ct);
        if (!kinds.TryGetValue(key, out var kind)) return null;
        return (await FindRadio(key, kind, ct))?.State;
    }

    public async Task<bool> Authorize(DeviceState state, CancellationToken ct)
    {
        if (state.Type != DeviceType.Radio) return true;
        if (!kinds.TryGetValue(state.Key, out var kind) || kind == RadioKind.MobileBroadband) return false;
        // May show OS consent. Invoke on the dispatcher only after AERIS consent.
        return await Radio.RequestAccessAsync().AsTask(ct) == RadioAccessStatus.Allowed;
    }

    public async Task<DeviceWrite> Write(DeviceState before, DeviceState after, Func<bool> valid, CancellationToken ct)
    {
        if (!before.OneChange(after) || !valid()) return DeviceWrite.Changed;
        if (before.Type != DeviceType.Radio)
            return await Task.Run(() => SetAudio(before, after, valid), ct);
        if (!kinds.TryGetValue(before.Key, out var kind) || kind == RadioKind.MobileBroadband) return DeviceWrite.Denied;
        var found = await FindRadio(before.Key, kind, ct);
        if (found == null || found.State != before || !valid()) return DeviceWrite.Changed;
        var state = after.Enabled ? RadioState.On : RadioState.Off;
        var result = await found.Radio.SetStateAsync(state).AsTask(ct);
        return result == RadioAccessStatus.Allowed ? DeviceWrite.Sent : DeviceWrite.Denied;
    }

    sealed record RadioEndpoint(Radio Radio, DeviceState State);

    static async Task<RadioEndpoint?> FindRadio(string key, RadioKind kind, CancellationToken ct)
    {
        var devices = await DeviceInformation.FindAllAsync(Radio.GetDeviceSelector()).AsTask(ct);
        RadioEndpoint? selected = null;
        foreach (var device in devices)
        {
            var radio = await Radio.FromIdAsync(device.Id).AsTask(ct);
            if (radio?.Kind != kind) continue;
            if (selected != null) throw new DeviceUnavailable("Есть несколько радиомодулей этого типа. Выберите нужный в параметрах Windows.");
            var state = radio.State;
            if (state is not (RadioState.On or RadioState.Off))
                throw new DeviceUnavailable("Радиомодуль заблокирован или его состояние неизвестно.");
            selected = new(radio, new(DeviceType.Radio, key, device.Id, state == RadioState.On));
        }
        return selected;
    }

    static MMDevice? Default(MMDeviceEnumerator devices, string key)
    {
        var flow = key == "output" ? DataFlow.Render : DataFlow.Capture;
        return devices.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out var output) ? output : null;
    }

    static DeviceState Snapshot(MMDevice device, string key)
    {
        var endpoint = device.AudioEndpointVolume;
        return new(key == "output" ? DeviceType.Output : DeviceType.Input, key, device.ID, !endpoint.Mute,
            (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100, MidpointRounding.AwayFromZero));
    }

    static DeviceState? Audio(string key)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = Default(devices, key);
        return device == null ? null : Snapshot(device, key);
    }

    static DeviceWrite SetAudio(DeviceState before, DeviceState after, Func<bool> valid)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = Default(devices, before.Key);
        if (device == null || Snapshot(device, before.Key) != before || !valid()) return DeviceWrite.Changed;
        if (before.Enabled != after.Enabled) device.AudioEndpointVolume.Mute = !after.Enabled;
        else device.AudioEndpointVolume.MasterVolumeLevelScalar = after.Level!.Value / 100f;
        return DeviceWrite.Sent;
    }
}
