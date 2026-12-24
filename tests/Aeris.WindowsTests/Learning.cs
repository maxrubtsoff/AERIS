using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Learning()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation],
            Transfer = new(Transfer.Warn, 250, 200), Consent = new() });
        var registered = new float[Speakers.Dimension];
        registered[5] = 1;
        var id = host.Voices.Save("Обучение", [registered, registered, registered]);
        await Scene(0x805b, 0, "lesson ready");
        async Task<string> Tell(string text)
        {
            await FocusFixture();
            host.OnSpeech(new("utterance", Text: text, Start: Environment.TickCount64,
                Embedding: registered, Words: [], Final: true));
            await Until(() => !host.Control.Running || host.Pending != null, "lesson result");
            return host.LastMessage ?? "";
        }
        async Task Manual(string expected)
        {
            Keys(0x87);
            PostMessageW(handle, 0x805c, 0, 0);
            await Until(() => Last == expected && !host.Marker.IsVisible, "manual work");
        }

        if (host.Options.Name != "Аэрис")
        {
            await Tell("Аэрис, наблюдай за моей работой");
            Assert(!host.Active && !host.Observer.Running, "old name activated");
        }
        string watching = await Tell(host.Options.Name + ", наблюдай за моей работой");
        Assert(host.Active && host.Observer.Running, "new name missed");
        var observed = host.Observer.Samples;
        await Manual("student on");
        await Until(() => host.Observer.Samples > observed, "observation");
        Assert(watching.StartsWith("Наблюдаю") && host.LastMessage == watching && host.Pending == null, "uninvited help");
        string result = await Tell("Подскажи, как выключить фильтр");
        Assert(result.StartsWith("Ваш ход") && host.Marker.IsVisible && Last == "student on", result);
        await Manual("student off");
        int count = JournalLines().Length;
        result = await Tell("Теперь сделай сам");
        Assert(result.StartsWith("Уже выполнено") && count == JournalLines().Length, result);
        result = await Tell("Научи меня включать фильтр");
        Assert(result.StartsWith("Ваш ход") && host.Marker.IsVisible && Last == "student off", result);
        result = await Tell("Продолжи сам");
        Assert(Last == "student on" && result.StartsWith("Проверено") && count + 1 == JournalLines().Length, result);
        result = await Tell("Покажи где включить фильтр");
        Assert(Last == "student on" && result.StartsWith("Уже выполнено"), result);
        result = await Tell("Подскажи, как нажать кнопку Следующий пример");
        Assert(result.StartsWith("Ваш ход") && host.Marker.IsVisible, result);
        await Manual("student off");
        result = await Tell("Сделай сам");
        Assert(result.Contains("окно изменилось") && Last == "student off" && host.Pending == null, result);
        host.Command(LocalCommand.End);
        result = await Tell(host.Options.Name + ", сделай сам");
        Assert(result.Contains("Какой шаг") && Last == "student off", result);
        host.Command(LocalCommand.End);
        host.Voices.Delete(id);
        Console.WriteLine("Learning PASS: passive observation, handoff after manual completion, single change, stale and expired hint");
    }
}
