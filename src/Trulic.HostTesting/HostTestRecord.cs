using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.HostTesting;

internal enum Verdict
{
    Agrees,
    Differs,
    NoVerdict,
    NotRun,
}

internal sealed record RecordedCommand(string Module, string Owner, string Key);
internal sealed record RecordedStep(RecordedCommand? Command, Verdict Result, string[] Compared, string[] Ignored, string? Difference);
internal sealed record RecordedCase(Verdict Result, RecordedStep[] Steps);

internal sealed record HostTestRecord(int Version, string Test, string[] Application, string Domain, RecordedCase[] Cases)
{
    internal static bool IsTestName(string name) => name.Contains('.', StringComparison.Ordinal) &&
        (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '+' or '`');

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<Verdict>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
}
