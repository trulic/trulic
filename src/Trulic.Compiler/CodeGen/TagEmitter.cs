using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a tag as a C# attribute class on an <see cref="IndentedCodeWriter"/>. Its fields and whether it
/// propagates come from the tag's <see cref="CoreTag"/>; field types and the blocks it names from the typed declaration.</summary>
public static class TagEmitter
{
    public static string Emit(TagDecl decl)
    {
        var session = CodeGenSession.ForDeclarations(null, [decl]);
        return Emit(session.Declared<BoundTagDecl>(decl.Name), session);
    }

    internal static string Emit(BoundTagDecl decl, CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreTag>(decl.Name);
        if (!core.Fields.Select(field => field.Name).SequenceEqual(decl.Fields.Select(field => field.Name), StringComparer.Ordinal))
            throw new InvalidOperationException($"the fields of the tag '{decl.Name}' lower to other fields");
        var writer = new IndentedCodeWriter();
        var name = EmittedTypeNames.ForTag(decl.Name);

        writer.WriteLine($"[{EmittedFrameworkTypeNames.AttributeUsageAttribute}({EmittedFrameworkTypeNames.AttributeTargets}.Property | {EmittedFrameworkTypeNames.AttributeTargets}.Parameter | {EmittedFrameworkTypeNames.AttributeTargets}.Class, AllowMultiple = false)]");
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        var blocks = decl.Blocks.Length > 0
            ? $"public string[] Blocks => new[] {{ {string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""))} }};"
            : null;

        if (decl.Fields.Length > 0)
        {
            var paramList = string.Join(", ", decl.Fields.Select(f =>
                $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.ToCamelCase(f.Name)}"));
            using (writer.Block($"public sealed class {name}({paramList}) : {EmittedFrameworkTypeNames.Attribute}"))
            {
                foreach (var field in decl.Fields)
                    writer.WriteLine($"public {session.Common.ResolveType(field.Type)} {field.Name} {{ get; }} = {CSharpSpelling.ToCamelCase(field.Name)};");
                if (core.Propagates)
                {
                    writer.WriteLine();
                    writer.WriteLine("public bool Propagates => true;");
                }
                if (blocks is not null)
                {
                    writer.WriteLine();
                    writer.WriteLine(blocks);
                }
            }
        }
        else
        {
            using (writer.Block($"public sealed class {name} : {EmittedFrameworkTypeNames.Attribute}"))
            {
                if (core.Propagates)
                    writer.WriteLine("public bool Propagates => true;");
                if (blocks is not null)
                    writer.WriteLine(blocks);
            }
        }

        return writer.ToString();
    }
}
