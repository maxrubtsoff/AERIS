namespace Aeris.Tests;

public sealed class QuestionTests
{

    [Fact]
    public async Task ContinuingTheTaskInheritsNoPermission()
    {
        var control = new Control();
        var first = control.Begin();
        var permit = await control.WaitAsync(first);
        var operation = new Operation(new("editor", "window"), Effect.Write, "row", "version", "Текст", "Выбор", "");
        var review = Assert.Single(Review.Groups(first, [operation]));
        Assert.True(review.Accept(review.Id, first));
        Assert.True(control.End(first));
        var continued = control.Begin(first.Id);
        Assert.Equal(first.Id, continued.Id);
        Assert.False(control.Valid(permit));
        Assert.False(control.Reviewed);
        Assert.False(review.Consume(continued, operation));
        Assert.True(control.End(continued));
        Assert.NotEqual(first.Id, control.Begin().Id);
    }


}
