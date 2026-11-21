using System.Text;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits the union a host meets where one call can reject on several channels
/// (#751): a function whose <c>rejects</c> clause names more than one owner
/// (<c>rejects MathError | WireId.OutOfRange</c>), or an alias whose checks
/// name rejections of more than one owner. Each variant wraps one owner's
/// value, and <c>Kind</c> is that value, so a host matches the kind it wants
/// through one property: <c>error.Kind is MathError.Variants.DivideByZero</c>.
/// </summary>
internal static class RejectionUnionEmitter
{
    /// <summary>One owner the union carries: the variant's name and the C#
    /// type of the owner's values.</summary>
    internal readonly record struct Group(string Variant, string Type);

    /// <summary>The names a variant record may not take: the members it
    /// declares (its value, the <c>Kind</c> it wraps and the members of a
    /// positional record), and the members <c>object</c> gives the
    /// <c>Variants</c> class it sits in, which it would hide (CS0108).</summary>
    private static readonly string[] RecordMemberNames =
        ["Value", "Kind", .. CommonEmitter.PositionalRecordMembers, .. CommonEmitter.HiddenObjectMembers];

    /// <summary>
    /// The groups with each variant record named apart from the members it
    /// declares (CS0542) or would hide (CS0108): an owner named <c>Value</c>
    /// or <c>GetType</c> gets the record <c>Value_</c> or <c>GetType_</c>,
    /// with an underscore more while another variant holds the name. Nothing the compiler generates outside this union names its
    /// records (language reference §4.2).
    /// </summary>
    private static List<Group> WithRecordNames(IReadOnlyList<Group> groups)
    {
        var taken = new HashSet<string>(groups.Select(group => group.Variant), StringComparer.Ordinal);
        return groups.Select(group =>
        {
            if (!RecordMemberNames.Contains(group.Variant))
                return group;
            var record = group.Variant + "_";
            while (!taken.Add(record))
                record += "_";
            return group with { Variant = record };
        }).ToList();
    }

    /// <summary>
    /// The union <paramref name="name"/>, nested at <paramref name="indent"/>.
    /// It converts implicitly from each owner's type, and <c>From</c> takes any
    /// rejection a callee hands on, a union of another call included. A
    /// variant named like the union hides it inside <c>Variants</c>, so there
    /// each variant derives from <paramref name="qualifiedName"/>.
    /// </summary>
    public static string Emit(
        string name, IReadOnlyList<Group> groups, string summary, string indent, string accessibility = "public",
        string? qualifiedName = null)
    {
        var baseName = qualifiedName is not null && groups.Any(group => group.Variant == name) ? qualifiedName : name;
        groups = WithRecordNames(groups);
        var sb = new StringBuilder();
        var i1 = indent + "    ";
        var i2 = i1 + "    ";
        var i3 = i2 + "    ";
        sb.AppendLine($"{indent}/// <summary>{CommonEmitter.EscapeXmlText(summary)}</summary>");
        sb.AppendLine($"{indent}{accessibility} abstract record {name} : {EmittedTypeNames.IRejectionUnion}");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{i1}private {name}() {{ }}");
        sb.AppendLine();
        sb.AppendLine($"{i1}/// <summary>The rejection this value wraps.</summary>");
        sb.AppendLine($"{i1}public abstract object Kind {{ get; }}");
        sb.AppendLine();
        sb.AppendLine($"{i1}/// <summary>One record per owner the union carries.</summary>");
        sb.AppendLine($"{i1}public static class Variants");
        sb.AppendLine($"{i1}{{");
        foreach (var group in groups)
        {
            sb.AppendLine($"{i2}public sealed record {group.Variant}({group.Type} Value) : {baseName}");
            sb.AppendLine($"{i2}{{");
            sb.AppendLine($"{i3}public override object Kind => Value;");
            sb.AppendLine($"{i2}}}");
        }
        sb.AppendLine($"{i1}}}");
        sb.AppendLine();
        foreach (var group in groups)
            sb.AppendLine($"{i1}public static implicit operator {name}({group.Type} value) => new Variants.{group.Variant}(value);");
        sb.AppendLine();
        sb.AppendLine($"{i1}/// <summary>The union value for <paramref name=\"kind\"/>, a rejection of one");
        sb.AppendLine($"{i1}/// of the owners, or a union that wraps one.</summary>");
        sb.AppendLine($"{i1}public static {name} From(object kind) => kind switch");
        sb.AppendLine($"{i1}{{");
        sb.AppendLine($"{i2}{name} self => self,");
        sb.AppendLine($"{i2}{EmittedTypeNames.IRejectionUnion} union => From(union.Kind),");
        foreach (var group in groups)
            sb.AppendLine($"{i2}{group.Type} value => new Variants.{group.Variant}(value),");
        sb.AppendLine($"{i2}_ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"The rejection is not one {name} carries.\", nameof(kind)),");
        sb.AppendLine($"{i1}}};");
        sb.AppendLine();
        sb.AppendLine($"{i1}public override string ToString() => {CommonEmitter.RuntimeRender}.Describe(Kind) ?? \"\";");
        sb.AppendLine($"{indent}}}");
        return sb.ToString();
    }
}
