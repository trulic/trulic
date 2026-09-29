using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call to a declared function whose argument count differs from the
/// declaration (<c>TRULIC2127</c>, #1036). It runs on the rewritten program, so
/// a call written on a receiver has become the call the emitter lowers, with
/// the receiver as its first argument. <see cref="ModuleAnalysis.CallParameterSlots"/>
/// answers which function a spelling names, from the same index the emitter
/// coerces arguments through.
/// </summary>
public static class CallArityAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
            Walk(root.Node, analysis, diagnostics);
        return diagnostics;
    }

    private static void Walk(AstNode node, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (node is CallExpr call && Declared(call, analysis) is { } declared
            && declared.Count != Written(call))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FunctionCallArity,
                Message(call, declared.Count),
                DiagnosticSeverity.Error,
                call.Location));
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Walk(child, analysis, diagnostics);
    }

    /// <summary>
    /// The parameters of the function the call names. A member-access target
    /// the rewrite left in place is a call the emitter still lowers to the
    /// function of that name, with the receiver as its first argument.
    /// </summary>
    private static IReadOnlyList<ParamDecl?>? Declared(CallExpr call, ModuleAnalysis analysis) =>
        call.Target switch
        {
            IdentifierExpr or QualifiedIdentifierExpr => analysis.CallParameterSlots(call.Target),
            MemberAccessExpr member => analysis.CallParameterSlots(
                new IdentifierExpr(member.MemberName, member.Location)),
            _ => null,
        };

    private static int Written(CallExpr call) =>
        call.Arguments.Count + (call.Target is MemberAccessExpr ? 1 : 0);

    private static string Message(CallExpr call, int declared)
    {
        var name = call.Target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr path => path.Parts[^1],
            MemberAccessExpr member => member.MemberName,
            _ => "",
        };
        var message = $"'{name}' takes {Count(declared)}, and this call passes {Written(call)}.";
        // The rewrite puts the receiver first and keeps the call's location,
        // which is where the receiver starts. A written argument starts after
        // the call.
        return call.Target is MemberAccessExpr
            || call.Arguments.Count > 0 && !Before(call.Location, call.Arguments[0].Location)
            ? message + " A receiver written before the name is the first argument."
            : message;
    }

    private static bool Before(SourceLocation a, SourceLocation b) =>
        a.Line < b.Line || (a.Line == b.Line && a.Column < b.Column);

    private static string Count(int arguments) =>
        arguments == 1 ? "1 argument" : $"{arguments} arguments";
}
