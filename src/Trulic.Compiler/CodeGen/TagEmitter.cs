using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a tag as a C# attribute class on an <see cref="IndentedCodeWriter"/>. Its fields and whether it
/// propagates come from the tag's <see cref="CoreTag"/>; field types and redaction from the typed declaration.</summary>
public static class TagEmitter
{
    internal static string Emit(BoundTagDecl decl, CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreTag>(decl.Name);
        if (!core.Fields.Select(field => field.Name).SequenceEqual(decl.Fields.Select(field => field.Name), StringComparer.Ordinal))
            throw new InvalidOperationException($"the fields of the tag '{decl.Name}' lower to other fields");
        var writer = new IndentedCodeWriter();
        var name = EmittedTypeNames.ForTag(decl.Name);

        writer.WriteLine($"[{EmittedFrameworkTypeNames.AttributeUsageAttribute}({EmittedFrameworkTypeNames.AttributeTargets}.Property | {EmittedFrameworkTypeNames.AttributeTargets}.Parameter | {EmittedFrameworkTypeNames.AttributeTargets}.Class, AllowMultiple = false)]");
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        if (decl.Fields.Length > 0)
        {
            var paramList = string.Join(", ", decl.Fields.Select(f =>
                $"{session.Common.ResolveType(f.Type)} {ParameterOf(f.Name)}"));
            using (writer.Block($"public sealed class {name}({paramList}) : {EmittedFrameworkTypeNames.Attribute}"))
            {
                foreach (var field in decl.Fields)
                    writer.WriteLine($"public {session.Common.ResolveType(field.Type)} {field.Name} {{ get; }} = {ParameterOf(field.Name)};");
            }
        }
        else
        {
            using (writer.Block($"public sealed class {name} : {EmittedFrameworkTypeNames.Attribute}"))
            {
                if (core.Propagates)
                    writer.WriteLine("public bool Propagates => true;");
                if (decl.Redacts)
                    writer.WriteLine("public bool Redacts => true;");
                if (!decl.Blocks.IsEmpty)
                    writer.WriteLine($"public string[] Blocks => {Destinations(decl)};");
            }
        }

        return writer.ToString();
    }

    internal static string Destinations(BoundTagDecl tag) =>
        "new string[] { " + string.Join(", ", tag.Blocks.Select(name => $"\"{name}\"")) + " }";

    private static string ParameterOf(string field) => CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(field));
}
