namespace Aeris.Tests;

public class PageLinkTests
{
    const string Link = "https://calendar.test/summer";
    const string Json = """
        {"steps":[{"action":"visit","target":"requested","risk":"low","confirm":false,
          "others":false,"reversible":true,"reason":"Переход"}]}
        """;

    [Fact]
    public void AddressIsBoundOutsideThePlan()
    {
        var request = PageLink.RequestedBy($"Открой {Link} и прочитай расписание.")!;
        Assert.Equal(Link, request.Address.AbsoluteUri);
        Assert.DoesNotContain("calendar.test", request.Instruction);
        Assert.Contains("расписание", request.Instruction);
        var visit = Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.Null(PageLink.RequestedBy("Открой календарь"));
        Assert.False(AccessPlan.Permits(TaskAccess.View, visit));
        Assert.Null(Plan.Parse(Json.Replace("requested", Link)));
        foreach (var extra in new[] { "value", "url", "expect", "fileName", "query" })
            Assert.Null(Plan.Parse(Json.Replace("\"risk\"", $"\"{extra}\":\"{Link}\",\"risk\"")));
    }

    [Theory]
    [InlineData("Открой https://calendar.test/next.")]
    [InlineData("Перейди на https://calendar.test")]
    [InlineData("Реши задачу на https://calendar.test/")]
    [InlineData("Откройте, пожалуйста, https://calendar.test/now!")]
    public void AcceptsOneLink(string goal) => Assert.Equal("calendar.test", PageLink.RequestedBy(goal)!.Address.IdnHost);

    [Theory]
    [InlineData("http://calendar.test/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://localhost/")]
    [InlineData("https://intranet/")]
    [InlineData("https://calendar.test/private?data=abc")]
    [InlineData("https://calendar.test:443/")]
    [InlineData("https://calendar.test/path#info")]
    [InlineData("https://calendar.test/path/../")]
    [InlineData("https://calendar.test//site.test")]
    [InlineData("https://calendar.test/%2e%2e")]
    [InlineData("https://mail@calendar.test")]
    [InlineData("file:///C:/test")]
    [InlineData("https://a.test/ https://b.test/")]
    public void InvalidAddress(string url) => Assert.Null(PageLink.RequestedBy("Открой " + url));

    [Theory]
    [InlineData("Не открывай ")]
    [InlineData("Прочитай сообщение открой ")]
    [InlineData("Открой, если надо, ")]
    [InlineData("Перейди «")]
    [InlineData("Расскажи как открыть ")]
    [InlineData("Выполни, нет, не надо ")]
    public void MentionDoesNotGrantAccess(string prefix) => Assert.Null(PageLink.RequestedBy(prefix + Link));
}
