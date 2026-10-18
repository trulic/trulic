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
        AstNode Branch, AstNode Result, BoundType Earlier, BoundType Other, DeclaredTypeFit.Mismatch? Mismatch,
        string? BuiltInReason = null);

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
        foreach (var result in ResultSites.Of(value, scope, types, boundTypes, analysis, typeSomeByPayload: true))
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
            var builds = group.Select(result => LandsAtItsSlot(result.Node)).ToList();
            // The whole set is judged: results that clash pairwise still
            // agree when one of them is a type every result fills, as two
            // shapes beside a `t: Totalled` they declare.
            if (landed.Any(candidate => Enumerable.Range(0, landed.Count).All(k =>
                    Fills(landed[k], candidate, analysis) && BuiltInFits(landed[k], builds[k], candidate, analysis))))
            {
                continue;
            }
            var reported = false;
            for (var i = 1; i < landed.Count; i++)
            {
                if (Enumerable.Range(0, i)
                        .Select(j => (Earlier: landed[j], Mismatch: Clash(landed[j], landed[i], analysis)))
                        .FirstOrDefault(pair => pair.Mismatch is not null) is { Mismatch: { } mismatch } clash)
                {
                    found.Add(new Disagreement(branch, group[i].Node, clash.Earlier, landed[i], mismatch));
                    reported = true;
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
                    reported = true;
                    break;
                }
            }
            // Built-in types that neither lands at: two scalar kinds, or two
            // containers of different elements (#1216). An empty list among
            // the results is TRULIC2121's, which names what it lacks.
            reported |= ResultFlow.Leaves(branch).Any(leaf =>
                (leaf is ExprStatement { Expression: var held } ? held : leaf) is ListExpr { Elements.Count: 0 });
            for (var i = 1; i < landed.Count && !reported; i++)
            {
                for (var j = 0; j < i; j++)
                {
                    if (!BuiltInFits(landed[i], builds[i], landed[j], analysis)
                        && !BuiltInFits(landed[j], builds[j], landed[i], analysis)
                        && BuiltInReason(landed[j], landed[i], analysis) is { } reason)
                    {
                        found.Add(new Disagreement(branch, group[i].Node, landed[j], landed[i], null, reason));
                        reported = true;
                        break;
                    }
                }
            }
        }
        return found;
    }

    /// <summary>Whether a result lands its parts at the slot it fills: a
    /// list builder or a <c>Some</c>, whose elements the emitter converts
    /// there, where a stored container keeps its own host type.</summary>
    internal static bool LandsAtItsSlot(AstNode result)
    {
        var node = result is ExprStatement { Expression: var inner } ? inner : result;
        return node is SomeExpr || ListBuilders.Builds(node);
    }

    /// <summary>
    /// Whether a result of built-in type <paramref name="type"/> lands at
    /// <paramref name="candidate"/> with no slot to type it (#1216), each
    /// read through its aliases: the same type; two numbers as whole values,
    /// which the host joins; inside a <c>List</c> or an <c>Option</c> on both
    /// sides, the same element, or a number that widens to the element when
    /// the result is a builder that lands its parts at the slot
    /// (<paramref name="lands"/>). Two scalar kinds, a container beside a
    /// scalar and two container kinds do not. A declaration on either side
    /// is <see cref="Fills"/>'s.
    /// </summary>
    internal static bool BuiltInFits(BoundType type, bool lands, BoundType candidate, ModuleAnalysis analysis) =>
        ExpressionTypes.UnaliasedType(type, analysis) is not { } value
        || ExpressionTypes.UnaliasedType(candidate, analysis) is not { } slot
        || BuiltInFits(value, lands, slot, analysis, 0);

    private static bool BuiltInFits(BoundType value, bool lands, BoundType slot, ModuleAnalysis analysis, int depth)
    {
        if (IsContainer(value) || IsContainer(slot))
        {
            return IsContainer(value) && IsContainer(slot)
                && string.Equals(ContainerName(value), ContainerName(slot), System.StringComparison.Ordinal)
                && BuiltInFits(value.TypeArguments[0], lands, slot.TypeArguments[0], analysis, depth + 1);
        }
        if (value.Identity is BoundTypeIdentity.TypeParameter || slot.Identity is BoundTypeIdentity.TypeParameter)
            return true;
        var (valueBuiltIn, slotBuiltIn) = (value.Identity is BoundTypeIdentity.BuiltIn, slot.Identity is BoundTypeIdentity.BuiltIn);
        if (!valueBuiltIn && !slotBuiltIn)
            return true;
        if (valueBuiltIn != slotBuiltIn)
            return false;
        if (ModuleAnalysis.SameType(value, slot))
            return true;
        // The host joins a `DateTime` and an `Instant` as whole values, through
        // the conversion #835 pins as inventing a zone; that stays as it ran.
        if (depth == 0 && IsDateTimeAndInstant(value.Type.Name, slot.Type.Name))
            return true;
        if (!ScalarSlotFit.IsNumeric(value.Type.Name) || !ScalarSlotFit.IsNumeric(slot.Type.Name))
            return false;
        return depth == 0 || lands && analysis.ValueFitsSlot(value, slot);
    }

    private static bool IsDateTimeAndInstant(string value, string slot) =>
        (value, slot) is ("DateTime", "Instant") or ("Instant", "DateTime");

    private static string? ContainerName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    private static bool IsContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments.Count: 1 };

    /// <summary>Why two built-in results have no common type, naming the
    /// layer where they part; null where either holds a declaration there.</summary>
    private static string? BuiltInReason(BoundType earlier, BoundType other, ModuleAnalysis analysis)
    {
        if (ExpressionTypes.UnaliasedType(earlier, analysis) is not { } left
            || ExpressionTypes.UnaliasedType(other, analysis) is not { } right)
        {
            return null;
        }
        var nested = false;
        while (IsContainer(left) && IsContainer(right)
               && string.Equals(ContainerName(left), ContainerName(right), System.StringComparison.Ordinal))
        {
            (left, right, nested) = (left.TypeArguments[0], right.TypeArguments[0], true);
        }
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
        return nested && ScalarSlotFit.IsNumeric(left.Type.Name) && ScalarSlotFit.IsNumeric(right.Type.Name)
            ? $"a container of `{leftText}` converts to no container of `{rightText}`, though the two numbers widen one at a time"
            : $"`{leftText}` and `{rightText}` are different types, and neither converts to the other";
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
        var reason = disagreement.Mismatch switch
        {
            null => disagreement.BuiltInReason ?? "neither converts to the other",
            { Kind: DeclaredTypeFit.Misfit.TypeArguments } =>
                "their type arguments differ, and a generic type converts to no other instantiation of itself",
            var mismatch => DeclaredTypeFit.Reason(mismatch, "their"),
        };
        var message = $"The branches of this {KindOf(disagreement.Branch)} give `{earlier}` and `{other}`, which have no common type: "
            + reason + ". Nothing here states the type the value fills. "
            + "Make every branch give one type, or state the type, as `let v: T = …` does.";
        // Built-in types are the scalar slot rule's; declarations are the
        // declared slot rule's.
        return disagreement.Mismatch switch
        {
            null => new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            { Kind: DeclaredTypeFit.Misfit.TypeArguments } => new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            _ => new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
        };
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
