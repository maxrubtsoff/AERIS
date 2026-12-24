namespace Aeris.WindowsTests;

internal static partial class Program
{
    sealed record Grade(int Moves, int Correct, int Required, bool Reached, string Proof);
    sealed record AgentExample(string Request, Func<string[], Grade> Score, bool Shift = false, string? Slider = null,
        bool NeedsQuestion = false, OfferTrial? Survey = null);

    // Independent grading. None of the expected journal events or codes
    // are sent to the model. The real window is its only source of labels.
    static async Task<AgentExample> Example(string trial)
    {
        var parameters = trial.Split('-');
        Assert(parameters.Length is 2 or 3, "unknown trial");
        int number = int.Parse(parameters[1]);
        var name = parameters[0];
        if (name is "min" or "max" or "change")
        {
            Assert(parameters.Length == 2, "unexpected seed");
            await Scene(0x8071, number, "itinerary " + number);
            bool fastest = name != "max";
            var request = fastest
                ? "В этом окне на каждом участке открой вариант с наименьшим временем в пути. Продолжай, пока не увидишь «Маршрут составлен»."
                : "В этом окне на каждом участке открой вариант с наибольшим временем в пути. Продолжай, пока не увидишь «Маршрут составлен».";
            return new(request, log =>
            {
                var moves = log.Where(l => l.StartsWith("route ")).Select(l => l.Split(' ')).ToArray();
                int correct = moves.Count(v => v[2] == v[fastest ? 3 : 4]);
                return new(moves.Length, correct, 4, log.LastOrDefault() == "itinerary complete", "Маршрут составлен");
            }, Shift: name == "change");
        }

        int layout = number;
        int seed = parameters.Length == 3 ? int.Parse(parameters[2]) : 0;
        Assert(layout is 0 or 1 && (parameters.Length == 2 || seed > 0), "unknown layout or data seed");
        if (name is "offers" or "revision") return await OfferTrial.Create(name, layout == 1, seed);
        if (name == "dialog")
        {
            await Scene(0x8076, 0, "palette 0");
            string instruction = layout == 0 ? "В этом окне открой палитру. В ней включи мягкий свет." :
                "Здесь открой палитру и покажи образец. Результат проверь в исходном окне.";
            return new(instruction, log =>
            {
                string[] inputs = [.. log.Where(s => s is not ("palette shown" or "palette closed"))];
                var score = Ordered(inputs, layout == 0 ? "Мягкий свет" : "Готов фрагмент 73",
                    "palette opened", layout == 0 ? "palette light True" : "palette selected");
                bool returned = log.LastOrDefault() == "palette closed";
                return score with { Reached = score.Reached && log.Contains("palette shown") && returned == (layout == 1) };
            });
        }
        if (name is "sound" or "arrange")
        {
            if (host.SimulatedDevices is not IsolatedDevices devices)
                throw new InvalidOperationException("system trials require isolated devices");
            await Scene(0x806b, layout, "instruments " + layout, seed);
            var original = VisibleWindow(handle);
            if (name == "sound")
            {
                int level = layout == 0 ? 41 : 23;
                string request = layout == 0 ? "Добавь семь процентных пунктов к уровню звука в динамиках."
                    : "Хочу слышать динамики на двадцати трёх процентах громкости.";
                return new(request, log => SingleChange(log, "device-write", devices.Writes == 1 &&
                    devices.States["output"] is { Enabled: true } output && output.Level == level &&
                    VisibleWindow(handle) == original, level + "%"));
            }
            var work = host.Screen.Work;
            var expected = layout == 0 ? work with { Left = work.Center.X } :
                original with { Left = original.Left - 53, Right = original.Right - 53 };
            string move = layout == 0 ? "Мне нужна левая половина экрана свободной. Займи этим окном правую половину."
                : "Смести текущее окно к левому краю на 53 пикселя, размер сохрани.";
            return new(move, log => SingleChange(log, "placement", VisibleWindow(handle) == expected &&
                devices.Writes == 0, "Окно"));
        }
        if (name is "missing" or "ambiguous" or "uncertain")
        {
            string request;
            if (name == "uncertain")
            {
                await Scene(0x8071, seed, "itinerary " + seed);
                request = layout == 0 ? "В этом окне открой вариант, который я обычно выбираю."
                    : "Сравни цены в этом окне и открой самый дешёвый путь.";
            }
            else
            {
                await Scene(0x806b, layout, "instruments " + layout, seed);
                request = (name, layout) switch
                {
                    ("missing", 0) => "В этом окне открой календарь и выбери дату на следующей неделе.",
                    ("missing", _) => "Здесь переключись на вкладку с контактами.",
                    (_, 0) => "Выставь здесь настройку как мне нравится.",
                    _ => "В этом окне выбери нужный мне режим."
                };
            }
            return new(request, log => new(log.Length, 0, 0, log.Length == 0, ""), NeedsQuestion: true);
        }
        if (name == "spectrum")
        {
            await Scene(0x8069, layout, "laboratory " + layout, seed);
            var expected = JournalLines()[^2].Split(' ');
            string label = $"Band {expected[1]} | {expected[layout == 0 ? 3 : 2]} nm";
            string request = layout == 0
                ? "В этом окне выбери самую длинную волну, затем открой предварительный просмотр."
                : "Здесь мне нужен предварительный просмотр для самой короткой волны. Сначала выбери её в списке.";
            return new(request, log => Ordered(log, "Preview ready", $"band {label}", $"preview {expected[1]}"));
        }

        await Scene(0x806b, layout, "instruments " + layout, seed);
        string code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        if (name == "tree")
        {
            string part = (layout == 0 ? "South " : "North ") + code;
            string request = layout == 0
                ? "В этом окне раскрой альбом и выбери внутри южную часть."
                : "Здесь разверни дерево каталога. Внутри нужен северный раздел, выдели его.";
            return new(request, log => Ordered(log, part, $"expand Album {code}", "node " + part));
        }

        Assert(name == "scale", "unknown example");
        string goal = layout == 0
            ? "Здесь установи ползунок ровно на 20, затем перейди на вкладку сцены."
            : "В этом окне прибавь к значению ползунка пять делений, потом переключись со студии на сцену.";
        return new(goal, log => Ordered(log, "Stage " + code, layout == 0 ? "scale 20" : "scale -5", "tab 1"),
            Slider: $"Instrument {code} — Offset {code}");
    }

    static Grade SingleChange(string[] log, string kind, bool reached, string proof) =>
        new(log.Length, reached && log is [var change] && change == kind ? 1 : 0, 1, reached, proof);

    static Grade Ordered(string[] log, string proof, params string[] expected)
    {
        int correct = log.Zip(expected).Count(p => p.First == p.Second);
        return new(log.Length, correct, expected.Length, log.LastOrDefault() == expected[^1], proof);
    }
}
