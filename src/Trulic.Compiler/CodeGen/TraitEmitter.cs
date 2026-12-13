using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a trait as a C# interface on an <see cref="IndentedCodeWriter"/>. Its fields, in order, come from the
/// trait's <see cref="CoreTrait"/>; field types and docs from the typed declaration.</summary>
public static class TraitEmitter
{
    public static string Emit(TraitDecl decl, IReadOnlyDictionary<string, string>? docCrefs = null)
    {
        var session = CodeGenSession.ForDeclarations(null, [decl]);
        return Emit(session.Declared<BoundTraitDecl>(decl.Name), docCrefs, session);
    }

    internal static string Emit(BoundTraitDecl decl, IReadOnlyDictionary<string, string>? docCrefs, CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreTrait>(decl.Name);
        if (!core.Fields.Select(field => field.Name).SequenceEqual(decl.Fields.Select(field => field.Name), StringComparer.Ordinal))
            throw new InvalidOperationException($"the fields of the trait '{decl.Name}' lower to other fields");
        var writer = new IndentedCodeWriter();
        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        using (writer.Block($"{decl.Visibility.CSharpAccessibility()} interface {EmittedTypeNames.ForTrait(decl.Name)}"))
        {
            foreach (var field in decl.Fields)
            {
                writer.WriteRendered(CommonEmitter.EmitDocText(field.Doc, writer.CurrentIndent, docCrefs));
                writer.WriteLine($"{session.Common.ResolveType(field.Type)} {field.Name} {{ get; }}");
            }
        }
        return writer.ToString();
    }
}
