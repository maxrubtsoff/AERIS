using System.Runtime.InteropServices;

namespace Aeris.Windows;

internal readonly record struct ClipboardStamp(uint Sequence, nint Owner);

// An isolated desktop never opens the interactive session's clipboard.
internal interface IClipboardPort
{
    ClipboardStamp? Stamp { get; }
    uint ExcludeFormat { get; }
    bool Protected { get; }
    bool Open(nint owner);
    bool Close();
    bool Clear();
    nint Get(uint format);
    bool Put(uint format, nint block);
}

internal sealed class WindowsClipboard : IClipboardPort
{
    const uint FileDrop = 15;

    public ClipboardStamp? Stamp
    {
        get
        {
            uint version = GetClipboardSequenceNumber();
            nint owner = GetClipboardOwner();
            return version != 0 && version == GetClipboardSequenceNumber() ? new(version, owner) : null;
        }
    }

    public uint ExcludeFormat => RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");

    // Some programs mark confidential text with a history or sync preference.
    // Avoid retrieving even the text format from those external owners.
    public bool Protected => IsClipboardFormatAvailable(FileDrop) || Marked(ExcludeFormat) ||
        Marked(RegisterClipboardFormatW("CanIncludeInClipboardHistory")) ||
        Marked(RegisterClipboardFormatW("CanUploadToCloudClipboard"));

    static bool Marked(uint format) => format == 0 || IsClipboardFormatAvailable(format);
    public bool Open(nint owner) => OpenClipboard(owner);
    public bool Close() => CloseClipboard();
    public bool Clear() => EmptyClipboard();
    public nint Get(uint format) => GetClipboardData(format);
    public bool Put(uint format, nint block) => SetClipboardData(format, block) != 0;

    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] static extern nint GetClipboardOwner();
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern nint GetClipboardData(uint format);
    [DllImport("user32")] static extern nint SetClipboardData(uint format, nint block);
}
