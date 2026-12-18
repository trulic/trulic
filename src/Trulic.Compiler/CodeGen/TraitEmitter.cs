using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a trait as a C# interface on an <see cref="IndentedCodeWriter"/>. Its fields, in order, come from the
/// trait's <see cref="CoreTrait"/>; field types and docs from the typed declaration.</summary>
public static class TraitEmitter
{
    internal static string Emit(BoundTraitDecl decl, IReadOnlyDictionary<string, string>? docCrefs, CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreTrait>(decl.Name);
        if (!core.Fields.Select(field => field.Name).SequenceEqual(decl.Fields.Select(field => field.Name), StringComparer.Ordinal))
            throw new InvalidOperationException($"the fields of the trait '{decl.Name}' lower to other fields");
        var writer = new IndentedCodeWriter();
        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        var inputs = session.Expressions.HostFields(decl.Fields);
        var name = EmittedTypeNames.ForTrait(decl.Name);
        // A host can implement several traits. Each needs its own default interface method.
        var contract = $"{EmittedTypeNames.IHostInput}<{name}>";
        var baseClause = inputs.Count == 0 ? "" : $" : {contract}";
        using (writer.Block($"{decl.Visibility.CSharpAccessibility()} interface {name}{baseClause}"))
        {
            session.Expressions.WriteHostFields(writer, inputs, contract);
            foreach (var field in decl.Fields)
            {
                writer.WriteRendered(CommonEmitter.EmitDocText(field.Doc, writer.CurrentIndent, docCrefs));
                writer.WriteLine($"{session.Common.ResolveType(field.Type)} {field.Name} {{ get; }}");
            }
        }
        return writer.ToString();
    }
}
