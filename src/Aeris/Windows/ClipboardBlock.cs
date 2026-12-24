using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

// The system takes ownership of a movable HGLOBAL only on successful publication.
internal sealed class ClipboardBlock : SafeHandle
{
    const uint MoveableZeroed = 0x0042;
    const int MaxUnits = 2 * TextFragment.MaxContent + 1;
    readonly int bytes;
    public override bool IsInvalid => handle == 0;

    ClipboardBlock(int size) : base(0, true)
    {
        bytes = size;
        SetHandle(GlobalAlloc(MoveableZeroed, (nuint)size));
    }

    internal static ClipboardBlock Marker() => new(sizeof(uint));

    internal static ClipboardBlock? Encode(string value)
    {
        int length = value.Length;
        if (length == 0 || length >= MaxUnits) return null;
        var block = new ClipboardBlock((length + 1) * sizeof(char));
        nint data = block.IsInvalid ? 0 : GlobalLock(block.handle);
        if (data == 0) { block.Dispose(); return null; }
        var copy = value.ToCharArray();
        try { Marshal.Copy(copy, 0, data, length); }
        finally
        {
            Array.Clear(copy);
            GlobalUnlock(block.handle);
        }
        return block;
    }

    internal bool Publish(IClipboardPort port, uint format)
    {
        if (IsInvalid || IsClosed || !port.Put(format, handle)) return false;
        SetHandleAsInvalid();
        return true;
    }

    // Incoming blocks belong to the system. Copy a bounded number of UTF-16
    // units, require a terminator inside the allocation and never free them.
    internal static string? Decode(nint block)
    {
        if (block == 0) return null;
        nuint size = GlobalSize(block);
        if (size < 2 * sizeof(char) || size > MaxUnits * sizeof(char) + 32 || (size & 1) != 0) return null;
        nint data = GlobalLock(block);
        if (data == 0) return null;
        var copy = new char[Math.Min((int)size / sizeof(char), MaxUnits)];
        try
        {
            Marshal.Copy(data, copy, 0, copy.Length);
            int length = Array.IndexOf(copy, '\0');
            return length > 0 ? new string(copy, 0, length) : null;
        }
        finally
        {
            Array.Clear(copy);
            GlobalUnlock(block);
        }
    }

    protected override bool ReleaseHandle()
    {
        nint data = GlobalLock(handle);
        if (data != 0)
        {
            try { Marshal.Copy(new byte[bytes], 0, data, bytes); }
            finally { GlobalUnlock(handle); }
        }
        return GlobalFree(handle) == 0;
    }

    [DllImport("kernel32")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32")] static extern nint GlobalLock(nint block);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint block);
    [DllImport("kernel32")] static extern nuint GlobalSize(nint block);
    [DllImport("kernel32")] static extern nint GlobalFree(nint block);
}
