using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses <c>.in(zone)</c> on a receiver that is not an <c>Instant</c> (#795,
/// ADR-0029).
/// <para>
/// <c>in</c> is a reserved member-call name, so every receiver reaches the
/// emitter. Only an <c>Instant</c> has a projection to lower, and a receiver
/// with none would emit a host member that does not exist — a program that
/// passed `compile check` and failed at Roslyn, which is the shape #791
/// measures.
/// </para>
/// <para>
/// POSITIVE determination only. The receiver's type must resolve, and it must
/// not be an <c>Instant</c>. An unresolvable receiver is not refused, because
/// declining only un-types while refusing states a fault that may not be
/// there.
/// </para>
/// </summary>
public static class TemporalMemberAnalyzer
{
    private const string Projection = "in";

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) return [];
        var analysis = ModuleAnalysis.Build(module, allModules ?? [module]);
        var diagnostics = new List<Diagnostic>();

        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsProjectionCall))
            {
                var call = (CallExpr)site.Node;
                var target = (MemberAccessExpr)call.Target;
                var receiver = ExpressionTypes.BaseTypeOf(target.Object, site.Scope, analysis);
                if (receiver is null or "Instant") continue;

                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ProjectionReceiverIsNotAnInstant,
                    $"`.in(zone)` projects an `Instant` onto a civil label, and "
                    + $"`{ExpressionTypes.DescribeInput(target.Object)}` is a `{receiver}`. "
                    + "A `Date`, a `Time` and a `DateTime` carry no zone already, so they need "
                    + "no projection.",
                    DiagnosticSeverity.Error,
                    call.Location));
            }
        }
        return diagnostics;
    }

    private static bool IsProjectionCall(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr { MemberName: Projection } };
}
