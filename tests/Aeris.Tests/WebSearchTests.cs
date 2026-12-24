namespace Aeris.Tests;

public class WebSearchTests
{
    const string Service = "https://catalog.test/find?term={query}";
    const string Pictures = "https://images.test/?words={query}";

    [Fact]
    public void NoServiceUntilSelected()
    {
        Assert.Empty(new WebSearch().General);
        var services = new WebSearch(Service, Pictures);
        services.Validate();
        Assert.Equal(Pictures, services.Images);
        Assert.Equal(Service, services.General);
        Assert.Empty(new WebSearch(Service).Images);
    }

    [Fact]
    public void KeepsTheExactValueSeparateFromTheAddress()
    {
        const string query = "Берег & горы + ― #1?";
        var address = WebSearch.Address(Service, query)!;
        Assert.Single(address.Query.Split('&'));
        Assert.Equal("?term=" + query, Uri.UnescapeDataString(address.Query));
        Assert.True(WebSearch.Verified(address, new(address.AbsoluteUri + "&lang=ru")));
        Assert.False(WebSearch.Verified(address, new(address.AbsoluteUri + "&term=тест")));
        Assert.False(WebSearch.Verified(address, new(address.AbsoluteUri + "лишнее")));
        Assert.False(WebSearch.Verified(address, new(address.AbsoluteUri.Replace("catalog.test", "other.test"))));
        Assert.False(WebSearch.Verified(address, new(address.AbsoluteUri.Replace("https://", "http://"))));
        Assert.Null(WebSearch.Address(Service, "Секретный ключ 12345"));
    }

    [Fact]
    public void BrowserReadbackRequiresMatchingOriginQueryAndTitle()
    {
        var url = WebSearch.Address("https://www.catalog.test/find?mode=photos&q={query}", "новый дом")!;
        Assert.True(WebSearch.Displayed(url, "catalog.test/find?q=новый+дом&section=1", "Новый дом — результаты"));
        Assert.False(WebSearch.Displayed(url, "another.test/?q=новый+дом", "Новый дом"));
        Assert.False(WebSearch.Displayed(url, "http://catalog.test/?q=новый+дом", "Новый дом"));
        Assert.False(WebSearch.Displayed(url, "catalog.test/?q=новый+дом&q=old", "Новый дом"));
        Assert.False(WebSearch.Displayed(url, "catalog.test/?q=новый+дом", "Другое"));
        Assert.False(WebSearch.ValidTemplate("https://catalog.test/?q=photos&q={query}"));
        Assert.False(WebSearch.ValidTemplate("https://catalog.test/?token=abc&q={query}"));
        Assert.False(WebSearch.ValidTemplate("https://catalog.test/?mode=photos&k=b&q={query}"));
    }

    [Theory]
    [InlineData("file:///C:/test?q={query}")]
    [InlineData("http://catalog.test/?q={query}")]
    [InlineData("https://127.0.0.1/?q={query}")]
    [InlineData("https://x.local/search?name={query}")]
    [InlineData("https://example.test:8080/find?q={query}")]
    [InlineData("https://user:pass@catalog.test/?q={query}")]
    [InlineData("https://catalog.test/submit?api_key={query}")]
    [InlineData("https://catalog.test/submit?q={query}&user=1234")]
    [InlineData("https://catalog.test/submit?user=1234?q={query}")]
    [InlineData("https://catalog.test/submit??q={query}")]
    [InlineData("https://catalog.test/submit?q={query}#x")]
    [InlineData("https://catalog.test/{query}")]
    [InlineData("https://catalog.test/bad/../path/?q={query}")]
    [InlineData("https://{query}.test/?q={query}")]
    public void RejectsImplicitDataAndUnsafeSubstitution(string template)
    {
        Assert.Throws<FormatException>(() => new WebSearch(template).Validate());
        Assert.Null(WebSearch.Address(template, "берег"));
    }
}
