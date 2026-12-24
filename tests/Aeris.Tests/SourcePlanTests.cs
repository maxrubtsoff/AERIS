using System.Text.Json;

namespace Aeris.Tests;

public sealed class SourcePlanTests
{
    static object Row(string action, string target, bool complete = false) => new
    {
        action, target, complete, risk = "low", confirm = false, reversible = true, others = false, reason = "Чтение"
    };

    static object Group(params string[] ids) => new
    {
        action = "source", ids, risk = "low", confirm = false, reversible = true, others = false, reason = "Чтение"
    };

    static Plan? Parse(params object[] rows) => Plan.Parse(JsonSerializer.Serialize(new { steps = rows }));

    [Fact]
    public void InventoryIsSeparateFromReading()
    {
        var list = Assert.Single(Parse(Row("sources", ""))!.Steps);
        Assert.True(list.Passive);
        Assert.Null(Parse(Row("sources", "t1")));
        Assert.Null(Parse(Row("sources", "", true)));
        Assert.Null(Parse(Row("read", ""), Row("sources", "")));
        Assert.Null(Parse(Row("source", "w1")));
        Assert.Null(Parse(Group()));
        Assert.Null(Parse(Group("w1")));
        Assert.Null(Parse(Group("w1", "w1")));
        Assert.Null(Parse(Group("t1", "t2"), Group("t3", "t4")));
        Assert.Null(Parse(Group("t1", "t2"), Row("click", "Применить")));
        var chosen = Assert.Single(Parse(Group("t3", "w2", "t1"))!.Steps);
        Assert.True(chosen.Passive);
        Assert.NotNull(chosen.SourceIds);
        Assert.Equal(["t3", "w2", "t1"], chosen.SourceIds);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"t1,t2\"")]
    [InlineData("[\"t1\", null]")]
    [InlineData("[\"t1\",\"t2\"], \"target\":\"t3\"")]
    [InlineData("[\"t1\",\"t2\"], \"complete\":true")]
    public void InvalidGroupCannotBeReadAsOneTarget(string fields)
    {
        var row = JsonSerializer.Serialize(Group("t1", "t2")).Replace("[\"t1\",\"t2\"]", fields);
        string plan = "{\"steps\":[" + row + "]}";
        Assert.Null(Plan.Parse(plan));
        Assert.Null(Plan.Parse(plan, constrained: true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("t0")]
    [InlineData("t02")]
    [InlineData("t-2")]
    [InlineData("w")]
    [InlineData("W1")]
    [InlineData("w١")]
    [InlineData("w123456")]
    [InlineData("t1, t2")]
    [InlineData("next")]
    [InlineData("Список")]
    public void InvalidIdNeverEntersSelectionOrSchema(string id)
    {
        Assert.Null(Parse(Group(id, "w1")));
        Assert.Throws<ArgumentException>(() => PlanTool.Source([id, "w1"]));
    }

    [Fact]
    public void NamesStayOutOfSchemaAndInstructions()
    {
        var sources = new SourceNote[] { new("w8", "Обзор Яшма"), new("t3", "Секретный ключ: SENTINEL") };
        var tool = PlanTool.Source(sources.Select(s => s.Id));
        var schema = Plan.ResponseSchema([tool]);
        var fields = schema.GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
        var ids = fields.GetProperty("ids");
        Assert.Equal(2, ids.GetProperty("minItems").GetInt32());
        Assert.Equal(["w8", "t3"], ids.GetProperty("items").GetProperty("enum").EnumerateArray().Select(i => i.GetString()));
        Assert.False(fields.TryGetProperty("target", out _));
        Assert.False(fields.TryGetProperty("complete", out _));
        var prompt = Plan.ToolResult("Сопоставь", [tool, ActionKind.Ask], PlanTopic.Sources, sources: sources);
        Assert.DoesNotContain("Яшма", schema.GetRawText() + prompt.Instructions);
        Assert.DoesNotContain("SENTINEL", prompt.Data);
        Assert.Contains("Яшма", prompt.Data);
        Assert.DoesNotContain("Яшма", AgentPlan.Input("Цель", "", "", "", [ActionKind.Read]).Data);
    }
}
