using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

// The query never enumerates processes, files or volume labels. The only
// delayed sample is the CPU interval, taken on demand and cancellable.
internal static class ComputerStatus
{
    [StructLayout(LayoutKind.Sequential)]
    struct Power
    {
        public byte Ac, Flags, Percent, Saver;
        public uint Seconds, Full;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PhysicalMemory
    {
        public uint Size, Load;
        public ulong Total, Available, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32")]
    static extern bool GetSystemPowerStatus(out Power power);

    [DllImport("kernel32")]
    static extern bool GlobalMemoryStatusEx(ref PhysicalMemory info);

    [DllImport("kernel32")]
    static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    internal static async Task<string?> Measure(SystemQuery query, Display display, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!query.Valid) return null;
        switch (query.Metric)
        {
            case SystemMetric.Battery:
                return GetSystemPowerStatus(out var power) ? PowerReading(power.Ac, power.Flags, power.Percent) : null;
            case SystemMetric.Memory:
                var info = new PhysicalMemory { Size = (uint)Marshal.SizeOf<PhysicalMemory>() };
                return GlobalMemoryStatusEx(ref info) && info.Available <= info.Total && info.Total > 0
                    ? Capacity("Оперативная память", info.Available, info.Total) : null;
            case SystemMetric.Storage:
                return Disk(query.Drive);
            case SystemMetric.Cpu:
                if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
                long start = Environment.TickCount64;
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (!GetSystemTimes(out var nextIdle, out var nextKernel, out var nextUser) ||
                    nextIdle < idle || nextKernel < kernel || nextUser < user) return null;
                int? load = ProcessorLoad(nextIdle - idle, nextKernel - kernel, nextUser - user);
                return load == null ? null : $"Загрузка процессора за {Environment.TickCount64 - start} мс — {load}%.";
            case SystemMetric.Display:
                return $"Рабочий монитор — {display.Bounds.Width}×{display.Bounds.Height}, масштаб {display.Scale:P0}.";
            default:
                return null;
        }
    }

    internal static string? PowerReading(byte ac, byte flags, byte percent)
    {
        string source = ac switch { 0 => "Без сети питания", 1 => "Питание от сети", _ => "Источник питания неизвестен" };
        if (flags != 255 && (flags & 128) != 0) return $"{source}. Батареи нет.";
        if (percent > 100 && ac is not (0 or 1)) return null;
        string charge = percent <= 100 ? $"Заряд батареи — {percent}%" : "Заряд батареи неизвестен";
        bool charging = flags != 255 && (flags & 8) != 0;
        return $"{source}. {charge}" + (charging ? ", идёт зарядка." : ".");
    }

    // Windows includes idle ticks in the kernel counter.
    internal static int? ProcessorLoad(ulong idle, ulong kernel, ulong user)
    {
        if (idle > kernel || kernel > ulong.MaxValue - user) return null;
        ulong total = kernel + user;
        return total == 0 ? null : (int)Math.Round((total - idle) * 100d / total);
    }

    static string Capacity(string name, ulong available, ulong total)
    {
        const double gib = 1024d * 1024 * 1024;
        return $"{name} — доступно {available / gib:F2} из {total / gib:F2} ГиБ.";
    }

    static string? Disk(string letter)
    {
        try
        {
            var root = letter.Length == 0 ? Path.GetPathRoot(Environment.SystemDirectory) : letter + @":\";
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return null;
            long available = drive.AvailableFreeSpace, total = drive.TotalSize;
            if (available < 0 || total <= 0 || available > total) return null;
            string name = letter.Length == 0 ? "Системный диск" : "Диск";
            return Capacity($"{name} {root[0]}", (ulong)available, (ulong)total);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
