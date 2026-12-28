using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>Rejects references to <c>example</c> values inside production code (functions, checks, transitions,
/// projections, and field defaults). Examples stay available inside <c>example</c>, <c>verify</c>, and
/// <c>forall</c> blocks (#1762).</summary>
internal static class ExampleIsolationAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        var reported = new HashSet<SourceLocation>();

        foreach (var root in TransitionAnalyzer.CodeHirRoots(hir))
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (ExampleReadBy(node, hir) is not var (owner, name) || !reported.Add(node.Location))
                    continue;

                var qualified = OwnerName(owner) is { } ownerName ? $"{ownerName}.{name}" : name;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ExampleReferencedInProduction,
                    $"Example '{qualified}' is only available in 'example', 'verify', and 'forall' blocks and cannot be referenced in production code",
                    DiagnosticSeverity.Error,
                    node.Location)
                {
                    Help = "construct the value through its declared creation path or pass it as a parameter",
                });
            }
        }

        return diagnostics;
    }

    /// <summary>The example <paramref name="node"/> names, or reads a field of, with the record that owns it.</summary>
    internal static (BoundType? Owner, string Name)? ExampleReadBy(BoundNode node, BoundModule hir)
    {
        if (node is BoundExampleReference reference)
            return ((reference.Symbol as BoundExampleSymbol)?.Owner, reference.Name);

        if (node is BoundPath { Symbol: BoundMemberSymbol { ExampleOwner: { } pathOwner } } path)
        {
            var root = hir.Analysis.ExampleRoot(path.Parts)?.Length ?? 2;
            return (pathOwner, root - 1 >= 0 && root - 1 < path.Parts.Length ? path.Parts[root - 1] : path.Parts[^1]);
        }

        // A dotted call binds the method name on the member, but the example belongs to the receiver.
        if (BoundModule.SymbolOf(node) is BoundMemberSymbol { ExampleOwner: not null } &&
            (node is BoundCall call ? call.Callee : node) is BoundMemberAccess access &&
            SyntaxView.Of(access.Syntax) is QualifiedNameExpressionSyntax dotted &&
            hir.PathValueRootOf(dotted) is { Symbol: BoundExampleSymbol rootExample })
            return (rootExample.Owner, rootExample.Name);

        return BoundModule.SymbolOf(node) switch
        {
            BoundExampleSymbol example => (example.Owner, example.Name),
            BoundMemberSymbol { ExampleOwner: { } exampleOwner } member => (exampleOwner, member.Name),
            _ => null,
        };
    }

    private static string? OwnerName(BoundType? owner) => owner?.Identity switch
    {
        BoundTypeIdentity.Declared declared => declared.Name,
        BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
        _ => owner?.ToString(),
    };
}
