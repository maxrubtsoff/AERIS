using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SearchServices(List<Uri> documents)
    {
        const string query = "глубина озера";
        const string command = "Найди в интернете глубина озера";
        int initial = documents.Count;
        var options = host.Options with { Search = new(), Cloud = new() };
        host.Configure(options);
        host.Activate();
        Func<PromptSnapshot, Reply> Propose(string template, string value = query) => prompt =>
        {
            Assert(prompt.Available == "ask search(template)" && prompt.Request.EndsWith(query) &&
                prompt.History.Length == 0 && prompt.Screen.Length == 0, "excessive context for the service");
            return PlanReply(ActionRow("search", template, value));
        };
        var service = SearchFixture.General;
        using var planner = new ScriptedPlanner(Propose(service, "другой запрос"),
            Propose("https://search.test/?item={query}&extra=1"), Propose("https://a.test/?item={query}"),
            Propose(service), Propose(service));
        async Task Finish() => await Until(() => !host.Control.Running, "finish search " + host.LastMessage);
        for (int i = 0; i < 3; i++)
        {
            host.Submit(command);
            await Finish();
            Assert(host.Pending == null && documents.Count == initial, "search on mismatch or exclusion");
        }
        foreach (bool accept in new[] { false, true })
        {
            host.Submit(command);
            await Until(() => host.Pending != null || !host.Control.Running, "web confirmation");
            Assert(host.Pending?.Risk == Risk.High && host.LastMessage!.Contains("search.test") &&
                host.LastMessage.Contains(query) && documents.Count == initial, "no service review " + host.LastMessage);
            host.Respond(host.Pending!.Id, accept);
            await Finish();
            Assert(documents.Count == initial + (accept ? 1 : 0), "unconfirmed or missing search " + host.LastMessage);
        }
        Assert(documents.Last() == WebSearch.Address(service, query) && host.LastMessage!.Contains("Проверено") &&
            host.Options.Search == new WebSearch(), "final URL or implicit trust");
        planner.Verify(5);
        host.Command(LocalCommand.End);
        Console.WriteLine("Search PASS: no default, anonymous service selection, substitution, invalid parameters, exclusion, refusal, consent");
    }
}
