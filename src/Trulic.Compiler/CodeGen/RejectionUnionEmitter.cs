using System.Text;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal static class RejectionUnionEmitter
{
    internal readonly record struct Group(string Variant, string Type);

    private static readonly string[] RecordMemberNames =
        ["Value", "Kind", .. ReservedMemberNames.PositionalRecordMembers, .. ReservedMemberNames.HiddenObjectMembers];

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
