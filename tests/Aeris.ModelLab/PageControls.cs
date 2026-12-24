using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;

namespace Aeris.ModelLab;

// Only a fresh profile and the exact local fixture URL. Never enumerate a user's browser.
sealed class PageControls(string profile, Uri page) : IDisposable
{
    readonly ClientWebSocket socket = new();
    int sequence;

    async Task<JsonElement> Call(string method, object args, CancellationToken token)
    {
        int id = ++sequence;
        var body = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = args });
        await socket.SendAsync(body, WebSocketMessageType.Text, true, token);
        var buffer = new byte[16384];
        while (true)
        {
            using var bytes = new MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (part.MessageType != WebSocketMessageType.Text || bytes.Length + part.Count > 1048576)
                    throw new InvalidDataException("browser message");
                bytes.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            using var doc = JsonDocument.Parse(bytes.ToArray());
            if (!doc.RootElement.TryGetProperty("id", out var key) || key.GetInt32() != id) continue;
            if (!doc.RootElement.TryGetProperty("result", out var result) || result.TryGetProperty("exceptionDetails", out _))
                throw new InvalidOperationException("browser operation unavailable");
            return result.Clone();
        }
    }

    async Task Connect(CancellationToken token)
    {
        if (!page.IsFile || page.IsUnc) throw new InvalidOperationException("external browser target");
        var portFile = Path.Combine(profile, "DevToolsActivePort");
        int port = int.Parse((await File.ReadAllLinesAsync(portFile, token))[0]);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
        using var tabs = JsonDocument.Parse(await http.GetByteArrayAsync($"http://127.0.0.1:{port}/json/list", token));
        var target = tabs.RootElement.EnumerateArray().Single(t => t.GetProperty("type").GetString() == "page" &&
            t.GetProperty("url").GetString() == page.AbsoluteUri);
        var uri = new Uri(target.GetProperty("webSocketDebuggerUrl").GetString()!);
        if (uri.Scheme != "ws" || uri.Host != "127.0.0.1" || uri.Port != port ||
            !uri.AbsolutePath.StartsWith("/devtools/page/", StringComparison.Ordinal))
            throw new InvalidOperationException("untrusted browser endpoint");
        socket.Options.Proxy = null;
        await socket.ConnectAsync(uri, token);
    }

    // Keep references inside an isolated world. The model supplies only an integer,
    // a permitted verb and a string value. No generated script or arbitrary selector.
    const string Collect = """
        ((url, offset) => {
          if (location.href !== url || top !== self) throw Error();
          const describe = e => {
            if (!e.isConnected || e.matches(':disabled,[readonly],[inert]') ||
                e.closest('[inert],[aria-hidden=true]') || !e.checkVisibility({opacityProperty:true,visibilityProperty:true})) return;
            const r = e.getBoundingClientRect();
            if (r.width < 1 || r.height < 1 || r.top < 0 || r.left < 0 || r.right > innerWidth || r.bottom > innerHeight ||
                !e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))) return;
            const name = (e.ariaLabel || e.labels?.[0]?.innerText || e.innerText || e.placeholder || '').trim().slice(0,100);
            if (!name) return;
            let role = e.type, actions, state = '';
            if (e.matches('button[type=button]')) actions='invoke';
            else if (role==='radio') {actions=e.checked?'':'select'; state=e.checked?'selected':'unselected'}
            else if (role==='checkbox') {actions=e.checked?'uncheck':'check'; state=e.checked?'checked':'unchecked'}
            else if (['text','search','textarea'].includes(role) && ['', 'off'].includes(e.autocomplete) && e.value.length<=120) {
              actions='fill'; state=e.value
            } else return;
            return {role,name,actions,state}
          };
          const refs = new Map(), list=[];
          for (const e of document.querySelectorAll('input,textarea,button')) {
            const item=describe(e);
            if (!item) continue;
            const id=offset+list.length+1;
            refs.set(id,{e,item});
            list.push({id,...item});
            if (list.length===128) break;
          }
          globalThis.submitControl = (id, verb, text) => {
            const pair=refs.get(id);
            if (location.href!==url || !pair || pair.item.actions!==verb ||
                JSON.stringify(describe(pair.e))!==JSON.stringify(pair.item)) return 'stale';
            const e=pair.e;
            if (verb==='fill') {
              e.value=text;
              e.dispatchEvent(new Event('input',{bubbles:true}));
              e.dispatchEvent(new Event('change',{bubbles:true}));
            } else e.click();
            if (verb==='invoke') return 'submitted';
            if (!e.isConnected) return 'unknown';
            return (verb==='fill' ? e.value===text : e.checked===(verb!=='uncheck')) ? 'verified' : 'unknown'
          };
          return list
        })
        """;

    internal async Task<Elements> Read(int offset, Func<bool> valid, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        if (socket.State == WebSocketState.None) await Connect(limit.Token);
        var frame = (await Call("Page.getFrameTree", new { }, limit.Token)).GetProperty("frameTree").GetProperty("frame");
        if (frame.GetProperty("url").GetString() != page.AbsoluteUri) throw new InvalidOperationException("navigation");
        var world = await Call("Page.createIsolatedWorld", new { frameId = frame.GetProperty("id").GetString(),
            worldName = "ModelLab" }, limit.Token);
        int contextId = world.GetProperty("executionContextId").GetInt32();
        async Task<JsonElement> Evaluate(string expression, CancellationToken ct)
        {
            if (!valid()) throw new InvalidOperationException("browser target changed");
            var r = await Call("Runtime.evaluate", new { contextId, expression, returnByValue = true }, ct);
            return r.GetProperty("result").GetProperty("value");
        }
        var data = await Evaluate($"{Collect}({JsonSerializer.Serialize(page.AbsoluteUri)},{offset})", limit.Token);
        var result = new Elements("dom");
        foreach (var item in data.Deserialize<ElementInfo[]>()!)
            result.Add(item, async (move, ct) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                string args = JsonSerializer.Serialize(new object[] { move.id, move.action, move.text });
                var response = await Evaluate($"globalThis.submitControl(...{args})", timeout.Token);
                return response.GetString() switch
                {
                    "verified" => Submission.Verified, "submitted" => Submission.Submitted,
                    "stale" => Submission.Stale, _ => Submission.Unknown
                };
            });
        return result;
    }

    public void Dispose() => socket.Dispose();
}
