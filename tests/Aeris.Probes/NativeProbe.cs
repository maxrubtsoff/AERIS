using System.Diagnostics;
using System.Text.Json;
using Aeris.Core;

namespace Aeris.Probes;

internal static class NativeProbe
{
    internal static async Task<int> Run()
    {
        System.Net.IWebProxy? proxy = null;
        var settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS", "settings.json");
        if (File.Exists(settingsPath))
        {
            using var cfg = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (cfg.RootElement.TryGetProperty("Cloud", out var cloud) &&
                cloud.TryGetProperty("ProtectedProxy", out var pp) && pp.ValueKind == JsonValueKind.String)
                proxy = ModelProxy.Read(pp.GetString())?.Create();
        }
        var book = new Spending(Path.Combine("artifacts", "probe-budget"));
        using var client = new ProviderConnection(book, proxy);
        var session = Guid.NewGuid();

        using var schemaDoc = JsonDocument.Parse("""{"type":"object","properties":{"command":{"type":"string"}},"required":["command"],"additionalProperties":false}""");
        var shellTool = new AgentToolDef("shell", "Выполнить команду Windows PowerShell 5.1", schemaDoc.RootElement.Clone());

        // 1. Multi-turn function_call + function_call_output + reasoning=low + web_search=true
        var task1 = Guid.NewGuid();
        var sw1 = Stopwatch.StartNew();
        var msgs1 = new List<AgentMessage>
        {
            AgentMessage.User("Узнай имя этого компьютера через инструмент shell и ответь одной короткой фразой на русском.")
        };
        var turn1 = new Query(session, task1, Model.Terra, "", 1024)
        {
            Instructions = "Ты AERIS. Используй инструменты, отвечай кратко на русском.",
            Agent = new AgentTurn(msgs1.ToArray(), [shellTool], WebSearch: true, ReasoningEffort: "low")
        };
        var r1 = await client.AskAsync(turn1, CancellationToken.None);
        Console.WriteLine($"[T1-call1] {sw1.ElapsedMilliseconds}ms in={r1.Usage?.Input} out={r1.Usage?.Output} tools={r1.ToolCalls?.Length ?? 0} text='{r1.Text}'");
        if (r1.ToolCalls is not [{ Name: "shell" } call])
        {
            Console.Error.WriteLine("FAIL T1: expected shell tool call");
            return 2;
        }
        Console.WriteLine($"[T1-args] {call.Arguments}");
        msgs1.Add(AgentMessage.Assistant(r1.Text, r1.ToolCalls));
        msgs1.Add(AgentMessage.Tool(call.CallId, $"exit=0\n{Environment.MachineName}"));

        var sw2 = Stopwatch.StartNew();
        var turn2 = new Query(session, task1, Model.Terra, "", 1024)
        {
            Instructions = "Ты AERIS. Используй инструменты, отвечай кратко на русском.",
            Agent = new AgentTurn(msgs1.ToArray(), [shellTool], WebSearch: true, ReasoningEffort: "low")
        };
        var r2 = await client.AskAsync(turn2, CancellationToken.None);
        Console.WriteLine($"[T1-call2] {sw2.ElapsedMilliseconds}ms in={r2.Usage?.Input} out={r2.Usage?.Output} tools={r2.ToolCalls?.Length ?? 0} text='{r2.Text}'");
        if (!r2.Text.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("FAIL T1: final answer did not include machine name");
            return 3;
        }

        // 2. Native background web_search (no Chrome, no shell)
        var task2 = Guid.NewGuid();
        var sw3 = Stopwatch.StartNew();
        var turn3 = new Query(session, task2, Model.Terra, "", 1024)
        {
            Instructions = "Ты AERIS. Для поиска фактов и стандартов используй встроенный web_search, не запускай браузер. Отвечай кратко на русском.",
            Agent = new AgentTurn(
                [AgentMessage.User("Уточни через web_search поля страницы по ГОСТ 7.32-2017 (левое, правое, верхнее, нижнее) и ответь одной строкой.")],
                [shellTool], WebSearch: true, ReasoningEffort: "low")
        };
        var r3 = await client.AskAsync(turn3, CancellationToken.None);
        Console.WriteLine($"[T2-web] {sw3.ElapsedMilliseconds}ms in={r3.Usage?.Input} out={r3.Usage?.Output} tools={r3.ToolCalls?.Length ?? 0} text='{r3.Text}'");
        if (string.IsNullOrWhiteSpace(r3.Text) || (r3.ToolCalls?.Length ?? 0) != 0)
        {
            Console.Error.WriteLine("FAIL T2: expected direct web_search answer without local tool call");
            return 4;
        }

        Console.WriteLine("PASS native-probe: multi-turn tool_call + reasoning=low + native web_search verified live on Terra!");

        // 3. Measure fast text-only models (Flash / DeepSeek and Luna / LunaFast) with tool_call
        foreach (var fastModel in new[] { Model.Flash, Model.LunaFast, Model.Luna })
        {
            if (!Credentials.Installed(fastModel))
            {
                Console.WriteLine($"[Fast-{fastModel}] not installed");
                continue;
            }
            var sw = Stopwatch.StartNew();
            try
            {
                var q = new Query(session, Guid.NewGuid(), fastModel, "", 512)
                {
                    Instructions = "Ты AERIS. Для открытия или поиска программы используй инструмент shell.",
                    Agent = new AgentTurn(
                        [AgentMessage.User("Открой Word. Открытые окна: WINWORD — Документ1 - Word.")],
                        [shellTool], WebSearch: false, ReasoningEffort: "low")
                };
                var r = await client.AskAsync(q, CancellationToken.None);
                Console.WriteLine($"[Fast-{fastModel}] OK {sw.ElapsedMilliseconds}ms in={r.Usage?.Input} out={r.Usage?.Output} tools={r.ToolCalls?.Length ?? 0} call={r.ToolCalls?.FirstOrDefault()?.Name} text='{r.Text}'");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Fast-{fastModel}] ERR {sw.ElapsedMilliseconds}ms {ex.GetType().Name}: {ex.Message}");
            }
        }
        return 0;
    }
}
