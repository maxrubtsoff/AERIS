using System.Runtime.InteropServices;
using Aeris.Windows;

namespace Aeris.WindowsTests;

// Only HGLOBAL allocation, locking and ownership are real. No system clipboard
// API (including metadata) is used by this port.
internal sealed class MemoryClipboard : IClipboardPort, IDisposable
{
    readonly Dictionary<uint, nint> contents = [];
    uint version = 1;
    nint writer, owner;
    public uint ExcludeFormat { get; set; } = 0xc077;
    public bool Protected { get; set; }
    public bool Busy, FailClear, FailClose;
    public uint FailPublication;
    public Action? OnOpen, OnGet, OnClose, OnClear;
    public int Reads, Clears, Opens, Closes;
    public bool Opened => writer != 0;
    public List<uint> Published { get; } = [];
    public ClipboardStamp? Stamp => new ClipboardStamp(version, owner);

    internal void Seed(nint source, string data)
    {
        if (Opened) throw new InvalidOperationException();
        Release();
        owner = source;
        var block = ClipboardBlock.Encode(data) ?? throw new InvalidOperationException("Bad fixture");
        using (block)
        {
            writer = source == 0 ? 1 : source;
            if (!block.Publish(this, 13)) throw new InvalidOperationException("Failed fixture");
            writer = 0;
        }
        Published.Clear();
    }

    internal void ChangeVersion() => version++;

    public bool Open(nint caller)
    {
        if (Opened || Busy || caller == 0) return false;
        writer = caller;
        Opens++;
        OnOpen?.Invoke();
        return true;
    }

    public bool Close()
    {
        RequireOpen();
        writer = 0;
        Closes++;
        OnClose?.Invoke();
        return !FailClose;
    }

    public bool Clear()
    {
        RequireOpen();
        if (FailClear) return false;
        Release();
        version++;
        Clears++;
        owner = writer;
        OnClear?.Invoke();
        return true;
    }

    public nint Get(uint format)
    {
        RequireOpen();
        Reads++;
        OnGet?.Invoke();
        return contents.GetValueOrDefault(format);
    }

    public bool Put(uint format, nint block)
    {
        RequireOpen();
        if (format == FailPublication) return false;
        contents.Add(format, block);
        Published.Add(format);
        version++;
        return true;
    }

    void RequireOpen()
    {
        if (!Opened) throw new InvalidOperationException("Clipboard access while closed");
    }

    void Release()
    {
        foreach (nint block in contents.Values)
            if (GlobalFree(block) != 0) throw new InvalidOperationException("Invalid clipboard memory ownership");
        contents.Clear();
    }

    public void Dispose()
    {
        if (Opened || Opens != Closes) throw new InvalidOperationException("Clipboard left open");
        Release();
    }

    [DllImport("kernel32")] static extern nint GlobalFree(nint block);
}
