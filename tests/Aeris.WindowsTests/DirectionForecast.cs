using System.Numerics;

namespace Aeris.WindowsTests;

// Test double for the reasoning part of the browser experiment. Its only
// input is the ordinary protected text shown to a model. No browser reference,
// stored game state, private API or output commands besides one direction.
internal sealed class DirectionForecast
{
    static readonly string[] directions = ["left", "right", "up", "down"];
    static readonly double[] value = new double[65536];
    static readonly ushort[] left = new ushort[65536], right = new ushort[65536];
    static readonly ulong[] column = new ulong[65536];
    readonly Dictionary<(ulong Grid, int Depth), double> cache = new();

    // Four bits per exponent (zero denotes an empty cell). Precompute independent
    // lines to keep the simulated response short compared with UI latency.
    static DirectionForecast()
    {
        for (int line = 0; line < value.Length; line++)
        {
            value[line] = Evaluate(line);
            left[line] = Combine(line);
            right[line] = (ushort)Reverse(Combine(Reverse(line)));
            for (int i = 0; i < 4; i++) column[line] |= ((ulong)line >> (4 * i) & 15) << (16 * i);
        }
    }

    static int Reverse(int line) => (line & 15) << 12 | (line & 240) << 4 | (line >> 4 & 240) | line >> 12;

    static ushort Combine(int line)
    {
        int result = 0, pending = 0, shift = 0;
        for (; line > 0; line >>= 4)
        {
            int rank = line & 15;
            if (rank == 0) continue;
            if (pending == 0) { pending = rank; continue; }
            bool equal = pending == rank;
            result |= (equal ? Math.Min(rank + 1, 15) : pending) << shift;
            shift += 4;
            pending = equal ? 0 : rank;
        }
        return (ushort)(result | pending << shift);
    }

    // Prefer free space, adjoining equal numbers and ordered rows/columns.
    static double Evaluate(int line)
    {
        int empty = 0, pairs = 0, previous = 0, increasing = 0, decreasing = 0, last = -1;
        double weight = 0;
        for (int i = 0; i < 4; i++, line >>= 4)
        {
            int rank = line & 15;
            if (rank == 0) empty++;
            else
            {
                if (rank == previous) pairs++;
                previous = rank;
            }
            int power = rank * rank * rank * rank;
            if (last >= 0)
            {
                increasing += Math.Max(0, power - last);
                decreasing += Math.Max(0, last - power);
            }
            last = power;
            weight += Math.Pow(rank, 3.5);
        }
        return 270 * empty + 740 * pairs - 47 * Math.Min(increasing, decreasing) - 11 * weight;
    }

    static ulong Transpose(ulong grid) => column[(ushort)grid] | column[(ushort)(grid >> 16)] << 4 |
        column[(ushort)(grid >> 32)] << 8 | column[(ushort)(grid >> 48)] << 12;

    static ulong Forecast(ulong grid, int direction)
    {
        var lines = (direction & 1) == 0 ? left : right;
        if (direction >= 2) grid = Transpose(grid);
        ulong result = lines[(ushort)grid] | (ulong)lines[(ushort)(grid >> 16)] << 16 |
            (ulong)lines[(ushort)(grid >> 32)] << 32 | (ulong)lines[(ushort)(grid >> 48)] << 48;
        return direction >= 2 ? Transpose(result) : result;
    }

    static double Rows(ulong grid) => value[(ushort)grid] + value[(ushort)(grid >> 16)] +
        value[(ushort)(grid >> 32)] + value[(ushort)(grid >> 48)];

    static ulong Empty(ulong grid)
    {
        grid |= grid >> 2;
        grid |= grid >> 1;
        return ~grid & 0x1111111111111111UL;
    }

    double Estimate(ulong grid, int depth, double probability)
    {
        if (depth == 0 || probability < 0.00005) return Rows(grid) + Rows(Transpose(grid));
        if (cache.TryGetValue((grid, depth), out double previous)) return previous;
        ulong empty = Empty(grid);
        int count = BitOperations.PopCount(empty);
        double total = 0;
        for (; empty != 0; empty &= empty - 1)
        {
            ulong place = 1UL << BitOperations.TrailingZeroCount(empty);
            total += 0.9 * Best(grid | place, depth - 1, probability * 0.9 / count, out _) +
                0.1 * Best(grid | place << 1, depth - 1, probability * 0.1 / count, out _);
        }
        return cache[(grid, depth)] = total / count;
    }

    double Best(ulong grid, int depth, double probability, out int direction)
    {
        direction = -1;
        double best = -20_000_000;
        for (int i = 0; i < directions.Length; i++)
        {
            var next = Forecast(grid, i);
            if (next == grid) continue;
            double score = Estimate(next, depth, probability);
            if (score <= best) continue;
            best = score;
            direction = i;
        }
        return best;
    }

    public (string Direction, int Largest, int Total) Choose(string screen)
    {
        string[] lines = screen.Split('\n');
        int first = Array.FindIndex(lines, row => row.StartsWith("Сетка 4×4, x="));
        if (first < 0 || first + 4 >= lines.Length) throw new InvalidDataException("No visible 4×4 layout");
        ulong grid = 0;
        int total = 0, largest = 0;
        for (int row = 0; row < 4; row++)
        {
            var cells = lines[first + 1 + row].Split('|');
            if (cells.Length != 6 || !cells[0].StartsWith("y=")) throw new InvalidDataException("Incomplete row");
            for (int col = 0; col < 4; col++)
            {
                if (cells[col + 1] == "∅") continue;
                if (!int.TryParse(cells[col + 1], out int number) || number is < 2 or > 32768 || !int.IsPow2(number))
                    throw new InvalidDataException("Unexpected cell");
                largest = Math.Max(largest, number);
                total += number;
                grid |= (ulong)int.Log2(number) << (row * 16 + col * 4);
            }
        }
        cache.Clear();
        int depth = BitOperations.PopCount(Empty(grid)) switch { >= 8 => 3, >= 5 => 4, _ => 5 };
        Best(grid, depth, 1, out int direction);
        if (direction < 0) throw new InvalidDataException("No available direction");
        return (directions[direction], largest, total);
    }
}
