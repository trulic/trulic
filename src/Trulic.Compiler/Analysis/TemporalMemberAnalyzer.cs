using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call-spelled time member the table has no row for (#795, #796,
/// ADR-0029).
/// <para>
/// Every call name in <see cref="TemporalMembers.CallNames"/> is reserved, so
/// every receiver and every argument reaches the emitter. Only a row the table
/// carries has C# to lower. A call with no row would emit a host member that
/// does not exist. That is a program which passes analysis and fails at
/// Roslyn, the shape #791 measures.
/// </para>
/// <para>
/// Three questions, in this order. The argument COUNT is syntactic, so it is
/// known where no type is. The RECEIVER decides which row applies. The
/// ARGUMENT type then decides whether that row's C# takes the value given.
/// </para>
/// <para>
/// POSITIVE determination only. A type that does not resolve is not refused.
/// Declining only un-types. Refusing states a fault that may not be there.
/// </para>
/// </summary>
public static class TemporalMemberAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => module is null
            ? []
            : Analyze(module, ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) return [];
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));
        var diagnostics = new List<Diagnostic>();

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsTemporalMemberCall))
            {
                var call = (CallExpr)site.Node;
                if (TemporalMembers.CalledMember(call, site.Scope, analysis) is not { } target) continue;
                if (!TemporalMembers.CallNames.Contains(target.MemberName)) continue;
                Check(call, target, site.Scope, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    private static void Check(
        CallExpr call,
        MemberAccessExpr target,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var name = target.MemberName;
        var subject = ExpressionTypes.DescribeInput(target.Object);

        // ARITY FIRST, because an argument count is syntactic. It is known
        // where the receiver's type is not. So this fires on a receiver the
        // rule below declines to judge. Without it `at.in()` reaches the
        // emitter and names a host member that does not exist.
        if (TemporalMembers.ArityOf(name) is { } arity && call.Arguments.Count != arity)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberArity,
                $"`.{name}` takes exactly {arity} {Argument(name)}, and `{subject}.{name}` is "
                + $"given {call.Arguments.Count}. {Remedy(name)}",
                DiagnosticSeverity.Error,
                call.Location));
            return;
        }

        // A whole map entry has no declared base, so it is named by its bound
        // type, as a receiver of any other type is refused (#1143).
        var receiver = ExpressionTypes.BaseOrAggregateName(target.Object, scope, analysis);
        if (receiver is null) return;

        if (TemporalMembers.Of(receiver, name) is not { } member)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberReceiver,
                $"`.{name}` is defined on {Carriers(name)}, and `{subject}` is "
                + $"{TypeProse.Describe(receiver)}."
                + (Remedy(name) is { Length: > 0 } remedy ? " " + remedy : ""),
                DiagnosticSeverity.Error,
                call.Location));
            return;
        }

        if (member.Argument is null || call.Arguments.Count == 0) return;
        var given = ExpressionTypes.BaseOrAggregateName(call.Arguments[0], scope, analysis);
        if (given is null || given == member.Argument) return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TemporalMemberArgument,
            $"`.{name}` takes {TypeProse.Describe(member.Argument)}, and "
            + $"`{ExpressionTypes.DescribeInput(call.Arguments[0])}` is "
            + $"{TypeProse.Describe(given)}.",
            DiagnosticSeverity.Error,
            call.Location));
    }

    /// <summary>The argument type a member takes, read from the table so the
    /// message names it rather than a count alone.</summary>
    private static string Argument(string name) =>
        TemporalMembers.ArgumentOf(name) is { } type ? $"`{type}`" : "argument";

    /// <summary>The receiver types a member is defined on, read from the table
    /// and rendered as English.</summary>
    private static string Carriers(string name)
    {
        var receivers = TemporalMembers.ReceiversCarrying(name)
            .Select(TypeProse.Describe)
            .ToList();
        return receivers.Count == 1
            ? receivers[0]
            : string.Join(", ", receivers.Take(receivers.Count - 1)) + " and " + receivers[^1];
    }

    /// <summary>
    /// What the author can write instead. One sentence for each call-spelled
    /// member, because the advice that lands is the one that names the domain.
    /// A member with no entry adds no sentence, rather than a general one that
    /// helps nobody.
    /// </summary>
    private static string Remedy(string name) => name switch
    {
        "in" => "A `Date`, a `Time` and a `LocalDateTime` carry no zone already, so they need no "
            + "projection.",
        "daysUntil" => "Two calendar days count the days between them. Subtract two `Instant` "
            + "values for the window between them.",
        _ => string.Empty,
    };


    private static bool IsTemporalMemberCall(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr member }
            && TemporalMembers.CallNames.Contains(member.MemberName)
        || node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path }
            && TemporalMembers.CallNames.Contains(path.Parts[^1]);
}
