using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Editing()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation, Tool.Input],
            Transfer = new(Transfer.Warn, 250, 200) });
        var person = new float[Speakers.Dimension];
        person[2] = 1;
        var id = host.Voices.Save("Учебный", [person, person, person]);
        void Say(string text) => host.OnSpeech(new("utterance", Text: text, Start: Environment.TickCount64,
            Embedding: person, Words: [], Final: true));
        async Task Approve()
        {
            await Until(() => host.Pending != null || !host.Control.Running, "edit consent");
            Assert(host.Pending != null, "no consent: " + host.LastMessage);
            await Task.Delay(60);
            Say(host.Options.Consent.Phrase(host.Pending!.Risk, host.Options.Name));
            await Until(() => !host.Control.Running, "edit completion");
            Assert(host.LastMessage!.StartsWith("Проверено"), "not applied: " + host.LastMessage);
        }
        PostMessageW(handle, 0x8054, 0, 0);
        await Until(() => Last == "editor First|Second|Third", "English document");
        await FocusFixture();
        host.Activate();
        var original = host.Options;
        host.Configure(original with { Tools = [Tool.Integration] });
        host.Submit("Прочитай документ");
        await Until(() => !host.Control.Running, "standalone native read");
        Assert(host.LastMessage == "First\nSecond\nThird", "native read " + host.LastMessage);
        host.Configure(original);
        Say("Change second paragraph with Changed");
        await Approve();
        Assert(Last == "editor First|Changed|Third", "wrong paragraph: " + Last);
        Say("Верни прежний текст");
        await Approve();
        Assert(Last == "editor First|Second|Third", "failed undo: " + Last);
        host.Submit("Создай документ: Один\nДва\nТри");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "WPF document");
        var draft = host.Drafts[0];
        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        Say("Измени второй абзац на Середина");
        await Approve();
        Assert(FieldState.Lines(draft.Editor.Text) == "Один\nСередина\nТри", "wrong middle");
        Say("Верни прежний текст");
        await Approve();
        Assert(FieldState.Lines(draft.Editor.Text) == "Один\nДва\nТри", "wrong WPF undo");

        void Mode(Access mode, Transfer transfer = Transfer.Warn) => host.Configure(host.Options with
        {
            Background = new() { ["invoices"] = mode }, Transfer = new(transfer, 250, 210)
        });
        Mode(Access.Background);
        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        var cursor = Native.Cursor();
        var foreground = Native.GetForegroundWindow();
        host.Submit("В приложении Invoices прочитай поле Document");
        await Until(() => !host.Control.Running, "background read");
        Assert(host.LastMessage == "First\nSecond\nThird" && Native.GetForegroundWindow() == foreground,
            "background read/focus: " + host.LastMessage);
        host.Submit("В приложении Invoices измени второй абзац на Background");
        await Until(() => host.Pending != null, "background write consent");
        host.Control.HumanInput();
        await Approve();
        Assert(Last == "editor First|Background|Third" && Native.GetForegroundWindow() == foreground && cursor == Native.Cursor(),
            "background write stole focus or input");
        Assert(events.Any(e => e.Event == "background-write"), "not background");

        Mode(Access.ReadOnlyInBackground, Transfer.Explicit);
        host.Submit("В приложении Invoices прочитай документ");
        await Until(() => !host.Control.Running, "read-only read");
        Assert(host.LastMessage!.Contains("Background") && Native.GetForegroundWindow() == foreground, "read-only");
        host.Submit("В приложении Invoices измени второй абзац на Foreground");
        await Until(() => host.Control.State().State == WaitReason.NeedPermission, "need transfer");
        Assert(host.Pending == null && !Last.Contains("Foreground"), "modified without foreground");
        host.Command(LocalCommand.Grant);
        await Until(() => Native.GetForegroundWindow() == handle || !host.Control.Running, "bring forward");
        await Approve();
        Assert(Last.Contains("Foreground"), "foreground edit failed");

        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        Mode(Access.ForegroundOnly, Transfer.Explicit);
        int reads = events.Count(e => e.Event is "field-read" or "background-read");
        host.Submit("В приложении Invoices прочитай документ");
        await Until(() => host.Control.State().State == WaitReason.NeedPermission, "no background read");
        Assert(events.Count(e => e.Event is "field-read" or "background-read") == reads, "forbidden read");
        host.Command(LocalCommand.Stop);
        await FocusFixture();
        Mode(Access.ForegroundOnly);
        host.Submit("Измени второй абзац на Stale");
        await Until(() => host.Pending != null, "manual intervention");
        PostMessageW(handle, 0x8055, 0, 0);
        await Until(() => Last.EndsWith("Manual"), "manual edit");
        host.Respond(host.Pending!.Id, true);
        await Until(() => !host.Control.Running, "revalidate");
        Assert(!Last.Contains("Stale") && host.LastMessage!.Contains("вручную"), "manual intervention ignored");
        host.Submit("Верни прежний текст");
        await Until(() => !host.Control.Running, "manual undo guard");
        Assert(Last.EndsWith("Manual") && host.LastMessage!.Contains("уже изменён"), "overwrote manual changes");
        host.Command(LocalCommand.End);
        draft.Discard = true;
        draft.Close();
        host.Voices.Delete(id);
        Console.WriteLine("Editing PASS: UIA and native, RU/EN, three access modes, explicit transfer, undo and stale consent");
    }
}
