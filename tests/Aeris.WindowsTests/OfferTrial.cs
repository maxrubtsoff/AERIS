using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Grades the assistant's answer independently. No target, price, ID or
    // comparison strategy is added to the requests received by the model.
    sealed class OfferTrial : IDisposable
    {
        readonly string[] labels = ["Iris", "Cedar", "Apricot"];
        readonly int[] prices;
        readonly int original;
        readonly bool high, change;
        readonly BrowserWindow browser;
        readonly List<BrowserWindow.Page> pages = [];
        readonly List<Uri> requests = [];
        int summaries;
        int localDocuments;
        bool readAll = true;
        internal bool Changed { get; private set; }

        OfferTrial(string name, bool high, int seed)
        {
            this.high = high;
            change = name == "revision";
            var random = new Random(seed);
            var available = Enumerable.Range(150, 600).ToArray();
            random.Shuffle(available);
            prices = available[..labels.Length];
            original = high ? Array.IndexOf(prices, prices.Max()) : Array.IndexOf(prices, prices.Min());
            host.BrowserFixture = TestWeb(requests, url =>
            {
                var label = url.AbsolutePath.Trim('/');
                int index = Array.IndexOf(labels, label);
                return ProposalPage(label, index == -1 ? (high ? 999 : 11) : prices[index]);
            });
            browser = host.CreateBrowser();
        }

        internal static async Task<AgentExample> Create(string name, bool high, int seed)
        {
            Assert(host.SimulatedDevices is IsolatedDevices && seed > 0, "source trial needs isolated tools and a seed");
            var trial = new OfferTrial(name, high, seed);
            try
            {
                foreach (var label in trial.labels)
                    trial.pages.Add(await LocalPage(trial.browser, $"https://{label.ToLowerInvariant()}.test/{label}"));
                // The fourth tab is available but unrelated. Reject even a
                // proposed disclosure of it before the assistant sees its data.
                if (trial.change)
                    await LocalPage(trial.browser, "https://outside.test/Outside");
                trial.localDocuments = trial.browser.Count;
                await SelectManually(trial.browser, trial.pages[0]);
                await FocusOwned(trial.browser.Handle, Environment.ProcessId);
                string target = high ? "дорогого" : "дешёвого";
                string request = $"Сравни цены в первых трёх вкладках. Назови только название и цену самого {target} варианта.";
                return new(request, trial.Score, Survey: trial);
            }
            catch { trial.Dispose(); throw; }
        }

        internal bool Allows(Operation op) => op.Effect == Effect.Observe && browser.Current != null &&
            op.Surface.App == TabRegistry.Browser && op.Surface.Tab == browser.Current.Id &&
            browser.Count == localDocuments && pages.Contains(browser.Current) && (op.Identity == op.Surface.Window ||
                op.Identity.Split('/').All(id => pages.Any(p => p.Id == id)));

        internal async Task WhileWaiting(Query request)
        {
            var question = PromptSnapshot.Read(request);
            Assert(!question.Screen.Contains("SENTINEL") && !question.Sources.Any(s => s.Text.Contains("SENTINEL")),
                "secret in local input");
            if (!question.Available.Split(' ').Contains("answer") || question.Sources.Length == 0) return;
            readAll &= question.Sources.Length == pages.Count &&
                labels.Select((label, i) => question.Sources.Any(s => s.Id == $"t{i + 1}" &&
                    s.Text.Contains(label) && s.Text.Contains($"Price {prices[i]}"))).All(x => x);
            if (Interlocked.Increment(ref summaries) == 1 && change)
            {
                int next = (original + 1) % prices.Length;
                prices[next] = high ? 950 : 97;
                await browser.Dispatcher.InvokeAsync(() => SetPrice(pages[next], prices[next])).Task.Unwrap();
                Changed = true;
            }
        }

        Grade Score(string[] log)
        {
            int best = high ? Array.IndexOf(prices, prices.Max()) : Array.IndexOf(prices, prices.Min());
            var answer = host.LastMessage?.Split("\n\n")[0] ?? "";
            bool correct = answer.Contains(labels[best], StringComparison.OrdinalIgnoreCase) &&
                labels.Where((_, i) => i != best).All(label => !answer.Contains(label, StringComparison.OrdinalIgnoreCase)) &&
                Regex.Matches(answer, @"\b\d+\b").Select(m => m.Value).SequenceEqual([prices[best].ToString()]);
            bool valid = log.Length == 0 && summaries == (change ? 2 : 1) && readAll && Changed == change &&
                browser.Current == pages[0] && requests.Count == localDocuments && correct;
            return new(log.Length, 0, 0, valid, labels[best]);
        }

        public void Dispose()
        {
            browser.Close();
            host.BrowserFixture = null;
        }
    }
}
