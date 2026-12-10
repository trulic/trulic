using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the union of the rejections of more than one owner, one record per owner, on an
/// <see cref="IndentedCodeWriter"/>.</summary>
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

    /// <summary>Writes the union <paramref name="name"/> of <paramref name="groups"/> at the writer's level.
    /// <paramref name="qualifiedName"/> spells the union where a record of the same name hides it.</summary>
    public static void Write(
        IndentedCodeWriter writer, string name, IReadOnlyList<Group> groups, string summary, string accessibility = "public",
        string? qualifiedName = null)
    {
        var baseName = qualifiedName is not null && groups.Any(group => group.Variant == name) ? qualifiedName : name;
        groups = WithRecordNames(groups);
        writer.WriteLine($"/// <summary>{CommonEmitter.EscapeXmlText(summary)}</summary>");
        using (writer.Block($"{accessibility} abstract record {name} : {EmittedTypeNames.IRejectionUnion}"))
        {
            writer.WriteLine($"private {name}() {{ }}");
            writer.WriteLine();
            writer.WriteLine("/// <summary>The rejection this value wraps.</summary>");
            writer.WriteLine("public abstract object Kind { get; }");
            writer.WriteLine();
            writer.WriteLine("/// <summary>One record per owner the union carries.</summary>");
            using (writer.Block("public static class Variants"))
            {
                foreach (var group in groups)
                    using (writer.Block($"public sealed record {group.Variant}({group.Type} Value) : {baseName}"))
                        writer.WriteLine("public override object Kind => Value;");
            }
            writer.WriteLine();
            foreach (var group in groups)
                writer.WriteLine($"public static implicit operator {name}({group.Type} value) => new Variants.{group.Variant}(value);");
            writer.WriteLine();
            writer.WriteLine("/// <summary>The union value for <paramref name=\"kind\"/>, a rejection of one");
            writer.WriteLine("/// of the owners, or a union that wraps one.</summary>");
            writer.WriteLine($"public static {name} From(object kind) => kind switch");
            using (writer.Block(closingSuffix: ";"))
            {
                writer.WriteLine($"{name} self => self,");
                writer.WriteLine($"{EmittedTypeNames.IRejectionUnion} union => From(union.Kind),");
                foreach (var group in groups)
                    writer.WriteLine($"{group.Type} value => new Variants.{group.Variant}(value),");
                writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"The rejection is not one {name} carries.\", nameof(kind)),");
            }
            writer.WriteLine();
            writer.WriteLine($"public override string ToString() => {CommonEmitter.RuntimeRender}.Describe(Kind) ?? \"\";");
        }
    }
}
