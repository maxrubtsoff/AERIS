namespace Aeris.ModelLab;

// Independent fixture check. No model, screenshots, system keyboard or mouse.
static class BackgroundCheck
{
    internal static async Task<int> Run(InterfaceMode mode)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var watch = new System.Threading.Timer(_ =>
        {
            if (Native.Down(Keys.Escape)) stop.Cancel();
        }, null, 0, 20);
        var folder = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts/model-lab",
            $"background-{Guid.NewGuid():N}"))).FullName;
        using var fixtures = new Fixtures(folder, mode);
        var trial = await fixtures.Open("transfer", stop.Token);
        var front = trial.Windows[0];
        var back = trial.Windows[1];
        await front.Focus(stop.Token);
        var point = Cursor.Position;
        var area = back.BoundArea();
        bool Bound() => !stop.IsCancellationRequested && front.Active && !back.Active &&
            back.BoundArea() == area && Cursor.Position == point;
        async Task<Elements> Scan(int offset) => back.Page != null
            ? await back.Page.Read(offset, Bound, stop.Token)
            : Elements.ReadWindows(back, area, offset, Bound, stop.Token);
        var controls = await Scan(0);
        foreach (var verb in new[] { "select", "fill", "check" })
        {
            var item = controls.Items.First(i => i.actions == verb);
            var move = new Move(verb, 0, 0, 0, 0, verb == "fill" ? "Тест" : "", "") { id = item.id };
            var outcome = await controls.Submit(move, stop.Token);
            Console.WriteLine($"{controls.Route} {verb} {outcome} foregroundUnchanged={front.Active} pointerUnchanged={Cursor.Position == point}");
            if (!Bound() || outcome != Submission.Verified) return 1;
            if (await controls.Submit(move, stop.Token) != Submission.Stale) return 1;
        }
        var after = await Scan(1000);
        return Bound() && new[] { "checked", "selected", "Тест" }.All(s => after.Items.Any(i => i.state == s))
            && await after.Submit(new Move("fill", 0, 0, 0, 0, "x", "") { id = 1 }, stop.Token) == Submission.Stale ? 0 : 1;
    }
}
