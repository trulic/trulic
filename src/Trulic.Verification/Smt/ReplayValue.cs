using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Trulic.Runtime;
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
        IReadOnlyList<object> list => new("List", Items: list.Select(Pack).ToArray()),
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
        _ => throw new JsonException(),
    };

    internal static string Display(IReadOnlyDictionary<string, object> values) =>
        string.Join(", ", values.Select(p => p.Key + " = " + Text(p.Value)));

    private static string Text(object value) => value switch
    {
        string s => JsonSerializer.Serialize(s),
        RecordValue record => record.TypeName + " { " + Display(record.Fields) + " }",
        VariantValue variant => variant.Union + "." + variant.Variant + (variant.Payload is { Count: > 0 } payload
            ? "(" + string.Join(", ", payload.Select(Text)) + ")" : ""),
        IReadOnlyList<object> items => "[" + string.Join(", ", items.Select(Text)) + "]",
        _ => Show(value),
    };
}
