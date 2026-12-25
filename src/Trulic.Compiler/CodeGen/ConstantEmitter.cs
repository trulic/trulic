using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a module constant as a property of the module's functions class. The value lives in a static
/// read-only field of a nested holder class, so the runtime computes it at most once, before its first read; the build
/// has already judged it (TRULIC2210, TRULIC2211). Outside production the computation records into no row.</summary>
internal static class ConstantEmitter
{
    private const string HolderField = "__value";

    internal static string HolderName(string name) => $"__Constant_{name}";

    internal static string Emit(BoundConstDecl decl, EmitContext? context, IReadOnlyDictionary<string, string>? docCrefs, CodeGenSession session)
    {
        // The holder class is where the value is computed, so a function or constant is read through the class around it.
        using var functionsClass = session.Expressions.InFunctionsClass(inside: false);
        var core = session.Core?.DeclarationsOf<CoreConstant>().FirstOrDefault(constant => constant.Name == decl.Name)
            ?? throw new System.InvalidOperationException($"constant '{decl.Name}' has no core IR in the module being emitted");
        var writer = new IndentedCodeWriter(level: 1);
        var type = session.Common.ResolveType(decl.Type, context);
        string value;
        using (session.Expressions.InBody(CoreLocalNames.ForOperation(
            new CoreEmitContext(session.Core!, writer, context), core.Locals, [core.Value], [])))
            value = session.Expressions.Value(core.Value);
        writer.WriteRendered(CommonEmitter.EmitFunctionXmlDocText(
            decl.Doc, indent: writer.CurrentIndent, capabilities: [], crefs: docCrefs));
        var holder = HolderName(decl.Name);
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} static {type} {CSharpSpelling.EscapeCSharpIdentifier(decl.Name)} => {holder}.{HolderField};");
        writer.WriteLine();
        using (writer.Block($"private static class {holder}"))
            writer.WriteRenderedLine(session.IsProductionEmit
                ? $"internal static readonly {type} {HolderField} = {value};"
                : $"internal static readonly {type} {HolderField} = {EmittedTypeNames.VerificationContext}.Unrecorded(() => {value});");
        return writer.ToString();
    }
}
