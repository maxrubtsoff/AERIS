namespace Invoices;

internal sealed partial class Ledger
{
    Action? reschedule;

    // There is no correct button baked into this window. It records the
    // duration chosen at each stop for independent scoring against the goal.
    void Itinerary(int seed)
    {
        var sheet = Sheet("Пересадки", 810, 375);
        var random = new Random(seed);
        string[] places = ["Дубово", "Липки", "Заречье", "Яр", "Сосны", "Ручьи", "Берёзки", "Лесное", "Озёрки"];
        var heading = new Label { Location = new(25, 16), AutoSize = true };
        sheet.Controls.Add(heading);
        int stage = 1;
        var choices = new List<Button>();
        void Draw()
        {
            foreach (var old in choices) old.Dispose();
            choices.Clear();
            if (stage == 5)
            {
                heading.Text = "Маршрут составлен";
                Record("itinerary complete");
                return;
            }
            heading.Text = $"Участок {stage} из 4";
            var stops = random.GetItems(places, 3);
            int[] minutes = [random.Next(10, 25), random.Next(30, 55), random.Next(60, 90)];
            random.Shuffle(minutes);
            for (int i = 0; i < minutes.Length; i++)
            {
                int duration = minutes[i];
                var button = new Button
                {
                    Text = $"Открыть {stops[i]} за {duration} мин",
                    Bounds = new(22 + random.Next(110), 61 + i * 95, 490, 65)
                };
                button.Click += (_, _) =>
                {
                    long effect = System.Diagnostics.Stopwatch.GetTimestamp();
                    Record($"route {stage} {duration} {minutes.Min()} {minutes.Max()} {effect}");
                    stage++;
                    Draw();
                };
                sheet.Controls.Add(button);
                choices.Add(button);
            }
        }
        reschedule = () => { Draw(); Record("timetable changed"); };
        Draw();
        Record("itinerary " + seed);
    }
}
