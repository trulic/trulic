using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call to a declared callable whose argument count differs from the
/// declaration (<c>TRULIC2128</c>, #1036). It runs on the rewritten program, so
/// a call written on a receiver has become the call the emitter lowers, with
/// the receiver as its first argument. <see cref="ModuleAnalysis.CallParameterSlots"/>
/// answers which function a spelling names, from the same index the emitter
/// coerces arguments through. A subject application in a function's rows is
/// judged against the function under test (<see cref="SubjectApplications"/>).
/// </summary>
public static class CallArityAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var entryHeads = TransitionRowHeads(module);
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        {
            var binders = BoundSites.CollectEvaluated(
                    root, analysis, node => node is CallExpr)
                .ToDictionary(
                    site => (site.Node.Location, site.Node.End),
                    site => site.Binders);
            Walk(root.Node, analysis, binders, entryHeads, diagnostics);
        }
        SubjectApplications(module, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// The subject keyword in a function's rows, a <c>forall</c> row too, past
    /// the leading application the row-input rules judge: <c>it(args)</c>
    /// takes the count the row's inputs take, one argument for each parameter
    /// and then up to one for each capability
    /// (<see cref="Typer.PositionalRowSlot(FunctionDecl, int)"/>), and a bare
    /// <c>it</c> that <see cref="SubjectApplicationLowerer.AppliedFunction"/>
    /// does not apply is refused rather than read as a call.
    /// </summary>
    private static void SubjectApplications(ModuleDecl module, List<Diagnostic> diagnostics)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                         .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
                foreach (var root in ExpressionRootEnumerator.RootsOf(row))
                    WalkSubject(root.Node, function, diagnostics);
    }

    private static void WalkSubject(AstNode node, FunctionDecl underTest, List<Diagnostic> diagnostics)
    {
        if (node is CallExpr { Target: ItExpr } application)
        {
            var written = application.Arguments.Count;
            if (written < underTest.Params.Count
                || (written > 0 && Typer.PositionalRowSlot(underTest, written - 1) is null))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FunctionCallArity,
                    $"'{underTest.Name}' takes {Takes(underTest)}, and this call passes {written}.",
                    DiagnosticSeverity.Error,
                    application.Location));
            foreach (var argument in application.Arguments)
                WalkSubject(argument, underTest, diagnostics);
            return;
        }
        if (node is ItExpr && SubjectApplicationLowerer.AppliedFunction(node, underTest) is null)
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FunctionCallArity,
                $"'{underTest.Name}' takes {Takes(underTest)}, and a bare `it` passes none; "
                + "write `it(…)` with one argument for each parameter.",
                DiagnosticSeverity.Error,
                node.Location));
        foreach (var child in AstWalk.EvaluatedChildren(node))
            WalkSubject(child, underTest, diagnostics);
    }

    private static string Takes(FunctionDecl function) =>
        function.Capabilities.Count switch
        {
            0 => Count(function.Params.Count),
            1 => $"{Count(function.Params.Count)} and up to 1 capability",
            var capabilities => $"{Count(function.Params.Count)} and up to {capabilities} capabilities",
        };

    /// <summary>The head of each transition row: it names the block's entry,
    /// whose arity <see cref="TransitionAnalyzer"/> judges, and not a function
    /// or type that shares the entry's name.</summary>
    private static HashSet<(SourceLocation, SourceLocation?)> TransitionRowHeads(ModuleDecl module)
    {
        var heads = new HashSet<(SourceLocation, SourceLocation?)>();
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                UnionDecl union => union.Transitions,
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                _ => null,
            };
            foreach (var row in block?.VerifyBlocks.SelectMany(verify => verify.Assertions) ?? [])
                if (row.TransitionHead() is { } head)
                    heads.Add((head.Location, head.End));
        }
        return heads;
    }

    private static void Walk(
        AstNode node,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<(SourceLocation, SourceLocation?), ISet<string>> binders,
        HashSet<(SourceLocation, SourceLocation?)> entryHeads,
        List<Diagnostic> diagnostics)
    {
        if (node is CallExpr call
            && !entryHeads.Contains((call.Location, call.End))
            && binders.TryGetValue((call.Location, call.End), out var atCall)
            && Declared(call, analysis, atCall) is { } declared
            && declared.Count != Written(call))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FunctionCallArity,
                Message(call, declared.Count),
                DiagnosticSeverity.Error,
                call.Location));
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Walk(child, analysis, binders, entryHeads, diagnostics);
    }

    /// <summary>The parameters of the function the call names, from the
    /// owner. A member-access target counts its receiver.</summary>
    private static IReadOnlyList<ParamDecl?>? Declared(
        CallExpr call, ModuleAnalysis analysis, ISet<string> binders) =>
        call.Target switch
        {
            IdentifierExpr or QualifiedIdentifierExpr =>
                analysis.CallParameterSlots(call.Target, binders),
            MemberAccessExpr member => analysis.ReceiverCallParameterSlots(member),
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
