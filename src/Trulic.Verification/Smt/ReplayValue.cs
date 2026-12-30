using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Trulic.Compiler.Formatting;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

// The source signature supplies the declared types. Keep the representation of each scalar, including signed zero.
internal sealed record ReplayValue(string Kind, string? Value = null, string? Owner = null,
    Dictionary<string, ReplayValue>? Fields = null, ReplayValue[]? Items = null, int[]? Bits = null)
{
    internal static Dictionary<string, ReplayValue> Pack(IReadOnlyDictionary<string, object> values) =>
        values.ToDictionary(p => p.Key, p => Pack(p.Value), StringComparer.Ordinal);

    internal static ReplayValue Pack(object value) => value switch
    {
        BigInteger n => new("Integer", n.ToString(CultureInfo.InvariantCulture)),
        decimal d => new("Decimal", Bits: decimal.GetBits(d)),
        Rational r => new("Rational", FormattableString.Invariant($"{r.Numerator}/{r.Denominator}")),
        bool b => new("Boolean", b ? "true" : "false"),
        string s => new("String", s),
        RecordValue record => new("Record", Owner: record.TypeName, Fields: Pack(record.Fields)),
        VariantValue variant => new("Case", variant.Variant, variant.Union, Items: variant.Payload?.Select(Pack).ToArray()),
        Option<object?> option => new("Option", Items: option.IsSome ? [Pack(option.Value!)] : []),
        MapValue map => new("Map", Items: map.Entries.SelectMany(pair => new[] { Pack(pair.Key), Pack(pair.Value!) }).ToArray()),
        IReadOnlyList<object> list => new("List", Items: list.Select(Pack).ToArray()),
        // A search uses only the default collation, so the record needs no name for another one.
        Collation collation when collation.Equals(CanonicalCapabilityDefaults.Collation) => new("Collation"),
        _ when HostScalar.Of(value) is { } scalar => new(scalar.Name, scalar.Text(value)),
        _ => throw new JsonException(),
    };

    internal static Dictionary<string, object> Unpack(Dictionary<string, ReplayValue> fields) =>
        fields.ToDictionary(p => p.Key, p => Read(p.Value), StringComparer.Ordinal);

    private static BigInteger Number(string text) => text.Length <= 4096
        ? BigInteger.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : throw new JsonException();

    private static object Read(ReplayValue? value) => value switch
    {
        { Kind: "Integer", Value: { } n } => Number(n),
        { Kind: "Decimal", Bits: { Length: 4 } bits } => new decimal(bits),
        { Kind: "Rational", Value: { } r } when r.Split('/') is [var a, var b] => new Rational(Number(a), Number(b)),
        { Kind: "Boolean", Value: "true" or "false" } => value.Value == "true",
        { Kind: "String", Value: { } s } => s,
        { Kind: "Record", Owner: { } type, Fields: { } fields } => new RecordValue(type, Unpack(fields)),
        { Kind: "Case", Owner: { } owner, Value: { } member } => new VariantValue(owner, member, value.Items?.Select(Read).ToArray()),
        { Kind: "List", Items: { } items } => items.Select(Read).ToArray(),
        { Kind: "Option", Items: [] } => Option.None<object?>(),
        { Kind: "Option", Items: [var held] } => Option.Some<object?>(Read(held)),
        { Kind: "Map", Items: { } items } when items.Length % 2 == 0 =>
            new MapValue([.. items.Chunk(2).Select(pair => new KeyValuePair<object, object?>(Read(pair[0]), Read(pair[1])))]),
        { Kind: "Collation" } => CanonicalCapabilityDefaults.Collation,
        { Kind: { } kind, Value: { } text } when HostScalar.Named(kind) is { } scalar => scalar.TryRead(text) ?? throw new JsonException(),
        _ => throw new JsonException(),
    };

    internal static string Display(IReadOnlyDictionary<string, object> values) =>
        string.Join(", ", values.Select(p => p.Key + " = " + Text(p.Value)));

    internal static string Answer(SubjectOutcome outcome) =>
        outcome is { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue error }
            ? error.Union + Payload(error, true) : Text(outcome.Value, true);

    private static string Payload(VariantValue variant, bool qualified) => variant.Payload is { Count: > 0 } payload
        ? "(" + string.Join(", ", payload.Select(item => Text(item, qualified))) + ")" : "";

    internal static string Text(object value) => Text(value, false);

    private static string Text(object value, bool qualified)
    {
        string ShowItem(object item) => Text(item, qualified);
        return value switch
        {
            string s => ShownText.Quoted(s),
            RecordValue record => (qualified ? record.Declaration ?? record.TypeName : record.TypeName)
                + " { " + string.Join(", ", record.Fields.Select(f => f.Key + ": " + ShowItem(f.Value))) + " }",
            VariantValue variant => variant.Union + "." + variant.Variant + Payload(variant, qualified),
            Option<object?> option => option.IsSome ? "Some(" + ShowItem(option.Value!) + ")" : "None",
            MapValue map => "Map { " + string.Join(", ", map.Entries.Select(pair => ShowItem(pair.Key) + ": " + ShowItem(pair.Value!))) + " }",
            IReadOnlyList<object> items => "[" + string.Join(", ", items.Select(ShowItem)) + "]",
            Collation => "the default collation",
            _ => HostScalar.Of(value)?.Literal(value) ?? Show(value),
        };
    }
}
