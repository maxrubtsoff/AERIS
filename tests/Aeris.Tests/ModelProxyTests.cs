using System.Net;
using System.Net.Sockets;
using Aeris.Cloud;

namespace Aeris.Tests;

public sealed class ModelProxyTests
{
    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("socks5")]
    public void RemoteOnly(string scheme)
    {
        var settings = new ModelProxy(true, scheme, "proxy.invalid", 8080, "test", "p@ss:word");
        using var handler = ProviderConnection.Handler(settings.Create());
        Assert.True(handler.UseProxy);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        var proxy = handler.Proxy!;
        foreach (var endpoint in new[] { OpenRouter.Qwen4.Endpoint, new Uri("wss://openrouter.ai/api/alpha/realtime") })
        {
            Assert.False(proxy.IsBypassed(endpoint));
            var target = proxy.GetProxy(endpoint)!;
            Assert.Equal(new Uri($"{scheme}://proxy.invalid:8080"), target);
            Assert.Empty(target.UserInfo);
            Assert.Equal("p@ss:word", proxy.Credentials!.GetCredential(target, "Basic")!.Password);
        }
        foreach (var host in new[] { "localhost", "127.0.0.1", "[::1]" })
            Assert.True(proxy.IsBypassed(new Uri($"http://{host}:1234/")));
    }

    [Fact]
    public void DirectDoesNotUseSystemProxy()
    {
        using var handler = ProviderConnection.Handler(new ModelProxy(false, "http", "proxy.invalid", 81, "", "").Create());
        Assert.False(handler.UseProxy);
        Assert.Null(handler.Proxy);
    }

    [Theory]
    [InlineData("file", "proxy.invalid", 80)]
    [InlineData("http", "login:secret@proxy.invalid", 80)]
    [InlineData("http", "https://proxy.invalid/path", 80)]
    [InlineData("http", "", 80)]
    [InlineData("socks5", "proxy.invalid", 0)]
    [InlineData("https", "proxy.invalid", 65536)]
    public void RejectInvalidRoute(string scheme, string host, int port) =>
        Assert.Throws<FormatException>(() => new ModelProxy(true, scheme, host, port, "", "").Create());

    [Fact]
    public async Task DeniedTunnelDoesNotRetryDirectly()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var proxy = new ModelProxy(true, "http", "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, "", "");
        var profile = OpenRouter.Qwen4 with { Url = "https://example.invalid/v1/chat/completions" };
        var check = ProviderConnection.Reachable(Model.Custom, limit.Token, profile, proxy.Create());
        using var peer = await listener.AcceptTcpClientAsync(limit.Token);
        var stream = peer.GetStream();
        using var reader = new StreamReader(stream);
        Assert.Equal("CONNECT example.invalid:443 HTTP/1.1", await reader.ReadLineAsync(limit.Token));
        while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } header)
            Assert.DoesNotContain("Authorization", header);
        await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), limit.Token);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => check);
        Assert.Equal(HttpRequestError.ProxyTunnelError, ex.HttpRequestError);
        Assert.Equal(HttpStatusCode.ProxyAuthenticationRequired, ex.StatusCode);
    }
}
