namespace Aeris.Core;

public enum SystemMetric { Battery, Cpu, Memory, Storage, Display }

// The only optional argument is an local drive letter.
// No model-provided process, path, counter, registry key or command is evaluated.
public sealed record SystemQuery(SystemMetric Metric, string Drive = "")
{
    public bool Valid => Enum.IsDefined(Metric) &&
        (Drive.Length == 0 || Metric == SystemMetric.Storage && Drive.Length == 1 && char.IsAsciiLetter(Drive[0]));


}
