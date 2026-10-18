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
/// (<see cref="DeclaredTypeFit"/>) over the whole set: the results agree
/// when one of them is a type every result fills, so two shapes beside a
/// trait result they declare agree, and an alias and its base (which the binder joins at the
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
            var group = results[branch];
            var landed = group.Select(result => result.InBranch(analysis)).ToList();
            // The whole set is judged: results that clash pairwise still
            // agree when one of them is a type every result fills, as two
            // shapes beside a `t: Totalled` they declare.
            if (landed.Any(candidate => landed.All(type => Fills(type, candidate, analysis))))
                continue;
            for (var i = 1; i < landed.Count; i++)
            {
                if (Enumerable.Range(0, i)
                        .Select(j => (Earlier: landed[j], Mismatch: Clash(landed[j], landed[i], analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } mismatch } clash)
                {
                    found.Add(new Disagreement(branch, group[i].Node, clash.Earlier, landed[i], mismatch));
                    break;
                }
                // A list or an option of a shape beside one of a trait it
                // declares: the declarations agree, but the host converts no
                // container to one of another element.
                if (Enumerable.Range(0, i)
                        .Where(j => !Fills(landed[i], landed[j], analysis) && !Fills(landed[j], landed[i], analysis))
                        .Select(j => (Earlier: landed[j], Mismatch: ElementMismatch(landed[j], landed[i], analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } element } inside)
                {
                    found.Add(new Disagreement(branch, group[i].Node, inside.Earlier, landed[i], element));
                    break;
                }
            }
        }
        return found;
    }

    /// <summary>Whether a result of type <paramref name="type"/> lands at
    /// <paramref name="candidate"/>: the declarations agree
    /// (<see cref="DeclaredTypeFit"/>), and a trait is one the result's
    /// declaration declares.
    /// Inside a <c>List</c> or an <c>Option</c> a trait is filled only by
    /// itself, since the host converts no container to one of another
    /// element.</summary>
    private static bool Fills(BoundType type, BoundType candidate, ModuleAnalysis analysis)
    {
        if (DeclaredTypeFit.Judge(type, candidate, analysis) is not null)
            return false;
        if (TraitConformance.TraitOf(candidate, analysis) is not null)
            return analysis.ValueFitsSlot(type, candidate);
        var (typeElement, candidateElement) = (Element(type, analysis), Element(candidate, analysis));
        return typeElement is null
            || candidateElement is null
            || TraitConformance.TraitOf(Innermost(candidateElement, analysis), analysis) is null
            || ModuleAnalysis.SameType(Innermost(typeElement, analysis), Innermost(candidateElement, analysis));
    }

    /// <summary>The element of a <c>List</c> or the payload of an
    /// <c>Option</c>, through aliases; null for any other type.</summary>
    private static BoundType? Element(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var argument] }
            ? argument
            : null;

    private static BoundType Innermost(BoundType type, ModuleAnalysis analysis) =>
        Element(type, analysis) is { } element ? Innermost(element, analysis) : analysis.ResolveBaseType(type)?.Base ?? type;

    /// <summary>The two declarations inside the containers of two results
    /// that do not fill each other, as a mismatch of declarations; null when
    /// either holds no declaration.</summary>
    private static DeclaredTypeFit.Mismatch? ElementMismatch(BoundType earlier, BoundType other, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(Innermost(earlier, analysis)) is { } earlierDeclaration
        && analysis.DeclarationOf(Innermost(other, analysis)) is { } otherDeclaration
        && !ReferenceEquals(earlierDeclaration.Declaration, otherDeclaration.Declaration)
            ? new DeclaredTypeFit.Mismatch(DeclaredTypeFit.Misfit.Declaration, earlierDeclaration, otherDeclaration)
            : null;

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
