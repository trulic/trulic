using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The results of a branch that no slot types must share a type (#1216). A
/// slot gives each result of an <c>if</c>, <c>match</c> or <c>table</c> its
/// type, so the emitter lands each one there; where nothing does — the value
/// of an unannotated <c>let</c>, an operand of <c>==</c> beside one that
/// types as nothing, the receiver of an intrinsic member, and a
/// <c>Some</c> payload, a list literal element, a <c>List.Repeat</c> item,
/// an added item or a <c>map</c> callback body inside one of them — the host
/// reads the branch's type from its results alone, and two results of
/// different declarations, or of two instantiations of one generic shape or
/// entity, have none (CS0173, CS8506). The results are read in their own
/// scopes (<see cref="ResultSites.Of"/>) and judged as a value at a slot is
/// (<see cref="DeclaredTypeFit"/>): two results agree when either fills the
/// other's type, so an alias and its base (which the binder joins at the
/// base, <see cref="ExpressionTypes.BranchJoin"/>), the variants of one union, a
/// shape beside a trait it declares, <c>None</c> beside <c>Some(x)</c>, an
/// empty list beside a full one and two numeric types agree.
/// </summary>
internal static class BranchResultAgreement
{
    /// <summary>A branch whose result <paramref name="Result"/> has no
    /// common type with an earlier result of type <paramref name="Earlier"/>.</summary>
    internal sealed record Disagreement(
        AstNode Branch, AstNode Result, BoundType Earlier, BoundType Other, DeclaredTypeFit.Mismatch Mismatch);

    /// <summary>
    /// Each branch below <paramref name="value"/> (the value itself, or one
    /// inside a <c>Some</c>, a list builder or a <c>map</c> callback) whose
    /// results have no common type, with the first result that disagrees
    /// with an earlier one. A value no slot types is passed here.
    /// </summary>
    public static IReadOnlyList<Disagreement> Of(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var found = new List<Disagreement>();
        var branches = new List<AstNode>();
        var results = new Dictionary<AstNode, List<ResultSites.OwnResult>>(ByReference.Instance);
        foreach (var result in ResultSites.Of(value, scope, types, boundTypes, analysis))
        {
            if (result.Branch is not { } branch)
                continue;
            if (!results.TryGetValue(branch, out var list))
            {
                results[branch] = list = [];
                branches.Add(branch);
            }
            list.Add(result);
        }
        foreach (var branch in branches)
        {
            var seen = new List<BoundType>();
            foreach (var result in results[branch])
            {
                var type = result.InBranch(analysis);
                if (seen.Select(earlier => (Earlier: earlier, Mismatch: Clash(earlier, type, analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } mismatch } clash)
                {
                    found.Add(new Disagreement(branch, result.Node, clash.Earlier, type, mismatch));
                    break;
                }
                seen.Add(type);
            }
        }
        return found;
    }

    /// <summary>Whether a branch below <paramref name="value"/> gives results
    /// with no common type, as <see cref="Of"/> reads it.</summary>
    public static bool Disagrees(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        Of(value, scope, types, boundTypes, analysis).Count > 0;

    /// <summary>Why two results have no common type: neither fills the
    /// other's type. Null where either does.</summary>
    private static DeclaredTypeFit.Mismatch? Clash(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        DeclaredTypeFit.Judge(earlier, other, analysis) is { } mismatch
        && DeclaredTypeFit.Judge(other, earlier, analysis) is not null
            ? mismatch
            : null;

    /// <summary>The refusal of one disagreement, at the result that
    /// disagrees. Each code is raised by name, so the prose gate reads its
    /// severity.</summary>
    public static Diagnostic Diagnose(Disagreement disagreement)
    {
        var (earlier, other) = (disagreement.Earlier.Type.Format(), disagreement.Other.Type.Format());
        var lead = $"The branches of this {KindOf(disagreement.Branch)} give `{earlier}` and `{other}`, which have no common type: "
            + (disagreement.Mismatch.Kind == DeclaredTypeFit.Misfit.TypeArguments
                ? "their type arguments differ, and a generic type converts to no other instantiation of itself"
                : DeclaredTypeFit.Reason(disagreement.Mismatch, "their"))
            + ". Nothing here states the type the value fills. ";
        const string remedy = "Make every branch give one type, or state the type, as `let v: T = …` does.";
        return disagreement.Mismatch.Kind == DeclaredTypeFit.Misfit.TypeArguments
            ? new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch,
                lead + remedy,
                DiagnosticSeverity.Error,
                disagreement.Result.Location)
            : new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                lead + remedy,
                DiagnosticSeverity.Error,
                disagreement.Result.Location);
    }

    private static string KindOf(AstNode branch) => branch switch
    {
        IfExpr => "`if`",
        MatchExpr => "`match`",
        TableExpr => "`table`",
        _ => "block",
    };

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
