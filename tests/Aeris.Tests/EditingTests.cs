namespace Aeris.Tests;

public class EditingTests
{
    [Theory]
    [InlineData("Notes.Suite.Editor")]
    [InlineData("Notes.Suite.Editor.exe")]
    [InlineData("NOTES.suite.Editor.EXE")]
    public void ProcessNameInCommandKeepsEveryComponent(string name)
    {
        AgentPlan.AssertRequest($"В приложении {name} прочитай документ");
        Assert.True(Scope.RegistrationName(name));
    }

    [Fact]
    public void LiteralTypingKeepsPunctuationAndNeverAllowsControlCharacters()
    {
        Assert.Equal("План 17, Excel", AgentPlanTests.Parse("type", "caret", "План 17, Excel")?.Value);
        Assert.Equal("Stone River", AgentPlanTests.Parse("type", "caret", "Stone River")?.Value);
        Assert.Null(AgentPlanTests.Parse("type", "caret", "План\nДалее"));
        AgentPlan.AssertRequest("Не набери в активном поле: План");
    }

    [Theory]
    [InlineData("Измени второй абзац на новый текст")]
    [InlineData("Замени 2 абзац: новый текст")]
    [InlineData("Replace second paragraph with новый текст")]
    public void ChangesJustOneNonEmptyParagraph(string request)
    {
        AgentPlan.AssertRequest(request);
        var edit = AgentPlanTests.Parse("document", "paragraph", "новый текст", amount: 2)!.Edit!;
        Assert.Equal(EditKind.Paragraph, edit.Kind);
        Assert.Equal("один\r\n\r\nновый текст\r\nтри\r\n", edit.Apply("один\r\n\r\nдва\r\nтри\r\n"));
        Assert.Null(edit.Apply("только один"));
    }

    [Fact]
    public void SpokenPunctuationDoesNotBecomeADocument()
    {
        Assert.Equal("", AgentPlanTests.Parse("document", "create")!.Edit!.Value);
        Assert.Equal("Доброе утро.", AgentPlanTests.Parse("document", "append", "Доброе утро.")!.Edit!.Value);
        AgentPlan.AssertRequest("Создай черновик. Затем отправь его.");
        AgentPlan.AssertRequest("Создай черновик, нет, отмени.");
    }

    [Fact]
    public void TargetAndRawText()
    {
        var edit = AgentPlanTests.Parse("document", "write", "My TEST", reference: "Название")!.Edit!;
        Assert.Equal(new EditRequest(EditKind.Write, "Название", "My TEST"), edit);
        Assert.Null(AgentPlanTests.Parse("document", "write", "My TEST"));
        Assert.Equal("a\nb", AgentPlanTests.Parse("document", "create", "a\nb")!.Edit!.Value);
    }

    [Fact]
    public void RestoreOnlyCurrentContentsOfSameField()
    {
        var edits = new Edits();
        var surface = new Surface("notes", "a");
        edits.Remember(new(surface, "1", "one", "two"));
        edits.Remember(new(surface, "1", "two", "three"));
        Assert.Null(edits.Restore(surface, "1", "manual"));
        Assert.Null(edits.Restore(surface, "2", "three"));
        Assert.Null(edits.Restore(surface with { Window = "b" }, "1", "three"));
        Assert.Equal("two", edits.Restore(surface, "1", "three"));
        edits.Reverted(surface, "1");
        Assert.Equal("one", edits.Restore(surface, "1", "two"));
        edits.Clear();
        Assert.Null(edits.Restore(surface, "1", "two"));
    }
}
