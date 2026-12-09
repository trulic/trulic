using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

public static class TraitEmitter
{
    public static string Emit(TraitDecl decl, IReadOnlyDictionary<string, string>? docCrefs = null) =>
        Emit(decl, docCrefs, new CodeGenSession());

    internal static string Emit(TraitDecl decl, IReadOnlyDictionary<string, string>? docCrefs, CodeGenSession session)
    {
        var sb = new StringBuilder();
        var ifaceName = EmittedTypeNames.ForTrait(decl.Name);

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} interface {ifaceName}");
        sb.AppendLine("{");

        foreach (var field in decl.Fields)
        {
            var fieldType = session.Common.ResolveType(field.Type);
            sb.Append(CommonEmitter.EmitDocComment(field.Doc, "    ", docCrefs));
            sb.AppendLine($"    {fieldType} {field.Name} {{ get; }}");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }
}
