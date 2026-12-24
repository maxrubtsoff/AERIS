using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void ClipboardBlocks()
    {
        const string message = " 🧑‍🍳 лето \n  Ветер\n";
        using var port = new MemoryClipboard();
        var clip = new PlainClipboard(port, 97);
        ClipboardStamp Now() => clip.Stamp!.Value;
        string? Read() => clip.Read(Now(), () => true);
        ClipboardWrite Copy() => clip.Copy(Now(), message, () => true);
        port.Seed(51, "Точка");
        var first = Now();
        Assert(Read() == "Точка", "external owner");
        var initial = Copy();
        Assert(initial.Cleared && initial.Verified == Now() && Now().Owner == 97 &&
            port.Published.SequenceEqual([port.ExcludeFormat, 13u]) && Read() == message, "Unicode round trip");
        Assert(clip.Read(first, () => true) == null && !clip.Copy(first, message, () => true).Cleared, "stale version");
        port.Seed(51, "Строка\r\nМоре");
        Assert(Read() == "Строка\nМоре", "line endings");
        port.Seed(0, "Нет владельца");
        Assert(Read() == null, "unknown owner");
        port.Seed(51, "Текст");
        port.Protected = true;
        int reads = port.Reads;
        Assert(Read() == null && port.Reads == reads, "sensitive format accessed");
        port.Protected = false;
        port.Busy = true;
        Assert(Read() == null && !Copy().Cleared && port.Reads == reads, "busy");
        port.Busy = false;
        port.OnOpen = port.ChangeVersion;
        Assert(Read() == null && !Copy().Cleared && port.Reads == reads, "race before access");
        port.OnOpen = null;
        port.OnGet = port.ChangeVersion;
        Assert(Read() == null, "race during retrieval");
        port.OnGet = null;
        port.FailClear = true;
        Assert(!Copy().Cleared && Read() == "Текст", "failure before mutation");
        port.FailClear = false;
        uint privacy = port.ExcludeFormat;
        port.ExcludeFormat = 0;
        Assert(!Copy().Cleared && Read() == "Текст", "unregistered exclusion");
        port.ExcludeFormat = privacy;
        port.FailPublication = privacy;
        Assert(Copy() == new ClipboardWrite(true, null) && Read() == null &&
            port.Published.Count == 0, "no unmarked data");
        port.FailPublication = 13;
        Assert(Copy() == new ClipboardWrite(true, null) && Read() == null, "lost publication");
        port.FailPublication = 0;
        bool valid = true;
        port.OnClear = () => valid = false;
        var stopped = clip.Copy(Now(), message, () => valid);
        Assert(stopped == new ClipboardWrite(true, null) && Read() == null, "stopped after clear");
        port.OnClear = null;
        port.OnClose = port.ChangeVersion;
        Assert(Copy() == new ClipboardWrite(true, null) && Read() == null, "replaced after close");
        port.OnClose = null;
        port.FailClose = true;
        Assert(Copy() == new ClipboardWrite(true, null) && Read() == null, "unknown result on close failure");
        port.FailClose = false;
        int opened = port.Opens;
        Assert(!clip.Copy(Now(), message, () => false).Cleared && clip.Read(Now(), () => false) == null &&
            port.Opens == opened, "already cancelled");
        foreach (string unsafeText in new[] { "Пароль: кусок", "A\u0001B", "   ", "a\u200bb",
                     @"C:\data\notes.txt", new string('я', TextFragment.MaxContent + 1), "x\ud800" })
        {
            port.Seed(51, unsafeText);
            Assert(Read() == null && !clip.Copy(Now(), unsafeText, () => true).Cleared, "unsafe content");
        }
        var many = string.Concat(Enumerable.Repeat("x\n", TextFragment.MaxContent / 2));
        Assert(clip.Copy(Now(), many, () => true).Verified == Now() && Read() == many, "maximum content");
        Console.WriteLine($"Memory clipboard PASS, {port.Opens} opens and {port.Closes} closes, {port.Clears} clears");
    }
}
