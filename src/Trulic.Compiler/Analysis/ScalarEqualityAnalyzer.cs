using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses <c>==</c> / <c>!=</c> over two DIFFERENT governed scalars (#789).
///
/// <para>The emitter lowers every equality through
/// <c>TrulicEquality.AreEqual&lt;T&gt;</c>. Mismatched operand types leave
/// <c>T</c> with no inference, so the author reads CS0411 naming a C# helper
/// nothing in the source spells. One refusal at the equality site closes every
/// pair; the legal-pair table is <see cref="ConversionLattice.EqualityAccepts"/> —
/// identity or an exact numeric common representation (after alias chains).</para>
///
/// <para>Sites: expression <see cref="BinaryExpr"/> comparisons, and verify /
/// forall row equality expectations
/// (<see cref="VerifyExpectation.EqualityValue"/> against the subject's success
/// type). A row's <c>==</c> is never a <see cref="BinaryExpr"/>, so the walk
/// over expression roots alone would miss it.</para>
///
/// <para>Positive determination on BOTH operands. An untyped or non-governed
/// side declines, because over-fire is the expensive failure for a
/// non-overridable error. Sibling-alias pairs
/// (<see cref="DiagnosticCodes.DistinctAliasMixing"/>) keep that cause alone —
/// this pass declines where alias mixing already owns the site.</para>
/// </summary>
public static class ScalarEqualityAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates,
    /// plus each verify-shaped row's own equality expectation against the
    /// subject's success type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is BinaryExpr binary
                    && !NumberBesideARoundedOrDividedValue(
                        binary, site.Scope, ExpressionTypes.SiteTypes.Of(site), analysis))
                {
                    var before = diagnostics.Count;
                    CheckBinary(
                        binary, site.Scope, analysis, diagnostics,
                        ExpressionTypes.SiteTypes.Of(site));
                    if (diagnostics.Count == before)
                        CheckAggregate(binary, site, analysis, diagnostics);
                }
            }
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successType = ExternContracts.GetSuccessType(fn);
            var success = successType.Name;
            var subject = SubjectSite(successType);
            foreach (var block in fn.VerifyBlocks)
                CheckAssertions(
                    block.Assertions, ClaimRowComparison.Scope(success, [], fn, forall: false), forall: false,
                    analysis, diagnostics, subject, functionResult: true);
            foreach (var block in fn.ForallBlocks)
                CheckAssertions(
                    block.Assertions,
                    ClaimRowComparison.Scope(success, block.Bindings, fn, forall: true),
                    forall: true,
                    analysis, diagnostics, subject);
        }

        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
            {
                [ClaimRowComparison.SubjectBinding] = alias.BaseType.Name,
            };
            foreach (var block in alias.VerifyBlocks)
                CheckAssertions(
                    block.Assertions, scope, forall: false, analysis, diagnostics,
                    SubjectSite(alias.BaseType));
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    /// <summary>The row subject's declared type, by the binding a lowered row
    /// names it with, so a <c>Some(&lt;literal&gt;)</c> expectation has an
    /// element to read (#970). A name-keyed scope carries <c>Option</c> alone.</summary>
    private static ExpressionTypes.SiteTypes SubjectSite(TypeRef subject) =>
        new(
            new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
            {
                [ClaimRowComparison.SubjectBinding] = subject,
            },
            null,
            null);

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        bool forall,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        ExpressionTypes.SiteTypes subject,
        bool functionResult = false)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (!Operators.Contains(expected.ComparisonOp))
                continue;
            if (expected.EqualityValue is null)
                continue;
            if (functionResult && expected.ComparisonOp == "=="
                && analysis.Typed.ConversionAt(expected.EqualityValue) is
                    Conversion.ToCase or Conversion.Path(_, Conversion.ToCase))
                continue;
            CheckBinary(
                ClaimRowComparison.Lower(assertion), scope, analysis, diagnostics, subject,
                checkAliasOwner: ClaimRowComparison.DispatchesAliasOwner(
                    assertion, analysis), landing: !forall, row: true);
        }
    }

    /// <summary>
    /// A rounded term or a quotient compared with a number is compared as it
    /// was before the binder typed both terms where they stand (#749). The
    /// host compares a <c>long</c> or a <c>decimal</c> with any number, and
    /// the decision on #749 keeps such an equality as lenient as it was. Each
    /// result of both operands, read at its own site, must be a number or
    /// type as nothing, so a branch with a result of another kind is judged
    /// (<see cref="CheckDeclaredPair"/>). A list or an option built from one
    /// is compared by its type.
    /// </summary>
    private static bool NumberBesideARoundedOrDividedValue(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis)
    {
        return (ExpressionTypes.HoldsDivisionOrRounding(node.Left) || ExpressionTypes.HoldsDivisionOrRounding(node.Right))
            && EachResultIsANumber(node.Left) && EachResultIsANumber(node.Right);

        bool EachResultIsANumber(AstNode operand)
        {
            var baseOf = ExpressionTypes.BuiltInBaseOfParts(
                operand, scope, site.Types, site.BoundTypes, analysis, site.Binders);
            return ResultFlow.Leaves(operand).All(leaf =>
                baseOf(leaf) is not { } baseType
                || IsNumber(baseType));
        }
    }

    private static bool IsNumber(string baseType) => ConversionLattice.IsNumeric(baseType);

    private static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        ExpressionTypes.SiteTypes site,
        bool checkAliasOwner = false,
        bool landing = false,
        bool row = false)
    {
        if (analysis.Typed.HasChildSiblingRefusal(node.Left, analysis) || analysis.Typed.HasChildSiblingRefusal(node.Right, analysis)) return;
        if (analysis.Typed.JoinAt(node.Left)?.RefusedSiblings == true
            || analysis.Typed.JoinAt(node.Right)?.RefusedSiblings == true
            || analysis.Typed.DisagreementsBelow(node.Left).Any(disagreement => analysis.Typed.JoinAt(disagreement.Branch)?.RefusedSiblings == true)
            || analysis.Typed.DisagreementsBelow(node.Right).Any(disagreement => analysis.Typed.JoinAt(disagreement.Branch)?.RefusedSiblings == true))
            return;
        if (NumberBesideARoundedOrDividedValue(node, scope, site, analysis))
            return;
        // The bound types a `Some(<literal>)` payload is read against (#970):
        // a body site carries its own, and a lowered row carries its subject.
        var (left, right) = ExpressionTypes.OperandBaseTypes(
            node, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        // A payload the element's host type cannot hold is refused before
        // any other reading (#1160): the payload is converted to the element,
        // where a bare `b == 300` compares two values.
        if (OptionPayloadOutsideElementRange(node, scope, site, analysis) is { } outside)
        {
            // The element's base is a built-in the article table knows; a
            // declared element is named without one (`TypeProse.Describe`).
            var article = TypeProse.ArticleFor(outside.ElementBase) ?? "a";
            var holds = string.Equals(outside.Element, outside.ElementBase, System.StringComparison.Ordinal)
                ? $"{article} `{outside.ElementBase}` holds {outside.Range}"
                : $"`{outside.Element}` is {article} `{outside.ElementBase}`, which holds {outside.Range}";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.OptionPayloadOutsideElementRange,
                $"`{Spelling(outside.Payload, outside.Depth)}` is compared with "
                + $"`{outside.Compared}`; {holds}, so the payload cannot fill it. "
                + "Write a payload in that range.",
                DiagnosticSeverity.Error,
                node.Location));
            return;
        }
        var leftDeclared = ExpressionTypes.Read(node.Left, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        var rightDeclared = ExpressionTypes.Read(node.Right, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (AliasMixingAnalyzer.OwnsDistinctAliasComparison(
                leftDeclared, rightDeclared, analysis))
        {
            if (checkAliasOwner)
                AliasMixingAnalyzer.CheckComparison(node, scope, site, analysis, diagnostics);
            return;
        }
        if (leftDeclared is not null && rightDeclared is not null
            && ConversionLattice.Siblings(leftDeclared, rightDeclared, analysis) is not null)
        {
            if (checkAliasOwner)
                AliasMixingAnalyzer.CheckComparison(node, scope, site, analysis, diagnostics, landing);
            return;
        }
        var beforeAlias = diagnostics.Count;
        if (checkAliasOwner)
            AliasMixingAnalyzer.CheckComparison(node, scope, site, analysis, diagnostics, landing);
        if (diagnostics.Count != beforeAlias)
            return;
        var before = diagnostics.Count;
        CheckPair(
            left, right, node.Operator, node.Location,
            leftDeclared, rightDeclared, analysis, diagnostics);
        if (diagnostics.Count == before)
            CheckContainerPair(node, scope, site, analysis, diagnostics, row);
        if (diagnostics.Count == before)
            CheckDeclaredPair(node, scope, site, analysis, diagnostics, row);
    }

    /// <summary>
    /// Two operands of different declared types, or of two instantiations of
    /// one generic type, have no common type for the equality helper to infer
    /// (#1198, #1205); <see cref="Binding.ConversionLattice.Judge"/> judges the pair as it
    /// judges a value at a slot. An operand that types as nothing as a whole
    /// (<c>a == (if (flag) { a } else { b })</c>, <c>o == Some(if …)</c>) is
    /// each of its results at the operand that types
    /// (<see cref="Binding.TypedModule.ResultsAt"/>), and when
    /// neither types, each result of the right against the results of the
    /// left (<c>(if (p) { a } else { b }) == (if (q) { b } else { a })</c>).
    /// A trait operand is <see cref="TraitEqualityAnalyzer"/>'s.
    /// </summary>
    private static void CheckDeclaredPair(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        bool row)
    {
        var left = ExpressionTypes.Read(
            node.Left, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        var right = ExpressionTypes.Read(
            node.Right, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (left is not null && right is not null)
        {
            if (row && ReportIfExpectedInstanceDoesNotLand(left, right, node.Right, analysis, diagnostics))
                return;
            var built = Builds(node.Left) || Builds(node.Right);
            if (!built && !row)
            {
                var trait = ConversionLattice.IsStoredTraitBesideItsShape(left, right, analysis) ? node.Left
                    : ConversionLattice.IsStoredTraitBesideItsShape(right, left, analysis) ? node.Right
                    : null;
                if (trait is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DeclaredTypeMismatch,
                        $"`{left.Type.Format()} {node.Operator} {right.Type.Format()}` is not an equality this language defines: "
                        + "a stored container of a shape and one of its trait have different element types. "
                        + "Compare two values of one type.",
                        DiagnosticSeverity.Error,
                        trait.Location));
                    return;
                }
            }
            if (!ForeignBareVariant(node.Left, right, analysis) && !ForeignBareVariant(node.Right, left, analysis))
                ReportIfDeclarationsDiffer(left, right, node.Operator, node.Location, analysis, diagnostics,
                    built);
            return;
        }
        if ((left ?? right) is not { } typed)
        {
            // Neither operand types as a whole: each result of the right is
            // judged against the results of the left as the value it is,
            // inside the containers it sits in, both read in their own
            // scopes. An operand whose own branches give no common type is
            // the typing pass's refusal (TypedModule.DisagreementsBelow,
            // #1216), so the pair is not judged again.
            if (analysis.Typed.DisagreementsBelow(node.Left).Count > 0
                || analysis.Typed.DisagreementsBelow(node.Right).Count > 0)
            {
                return;
            }
            var lefts = Wholes(node.Left, analysis).Select(l => l.Whole).ToList();
            foreach (var (result, whole) in Wholes(node.Right, analysis))
            {
                if (lefts.FirstOrDefault(l =>
                        ConversionLattice.Judge(l, whole, analysis) is { ValueIsATrait: false }) is { } other)
                {
                    ReportIfDeclarationsDiffer(other, whole, node.Operator, result.Location, analysis, diagnostics);
                }
            }
            return;
        }
        var operand = left is null ? node.Left : node.Right;
        foreach (var result in analysis.Typed.ResultsAt(operand, typed, analysis))
        {
            if (analysis.Typed.HasSiblingRefusalBelow(result.Node, analysis)) continue;
            if (result.Type is not { } resultType || ReferenceEquals(result.Node, operand))
                continue;
            var (resultSide, slotSide) = (resultType, result.Slot);
            var (leftType, rightType) = left is null ? (resultSide, slotSide) : (slotSide, resultSide);
            if (AliasMixingAnalyzer.CheckBoundSiblingComparison(node, leftType, rightType, analysis, diagnostics))
                return;
            var before = diagnostics.Count;
            ReportIfDeclarationsDiffer(leftType, rightType, node.Operator, result.Node.Location, analysis, diagnostics);
            if (diagnostics.Count == before)
                ReportIfScalarKindsDiffer(leftType, rightType, node.Operator, result.Node.Location, analysis, diagnostics);
        }
    }

    /// <summary>Each result of an operand that types, as the table types it,
    /// inside the containers it sits in (<see cref="ResultFlow.Results"/>).</summary>
    private static IEnumerable<(AstNode Node, BoundType Whole)> Wholes(AstNode operand, ModuleAnalysis analysis) =>
        ResultFlow.Results(operand)
            .Select(result => (result, Type: analysis.Typed.TypeOf(result.Node)))
            .Where(entry => entry.Type is not null)
            .Select(entry => (entry.result.Node, entry.result.Whole(entry.Type!, analysis)));

    /// <summary>
    /// A built-in result beside a built-in of another kind: a text, a
    /// <c>Boolean</c> or another scalar beside a number, or two scalars that
    /// are not numbers. The host lands the result at the typed operand and
    /// converts neither to the other. Two numbers of other widths are the
    /// host's join, as before.
    /// </summary>
    private static void ReportIfScalarKindsDiffer(
        BoundType left, BoundType right, string op, SourceLocation location,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var (leftBase, rightBase) =
            (ExpressionTypes.BuiltInBaseName(left, analysis), ExpressionTypes.BuiltInBaseName(right, analysis));
        if (leftBase is null || rightBase is null || (IsNumber(leftBase) && IsNumber(rightBase)))
            return;
        CheckPair(leftBase, rightBase, op, location, null, null, analysis, diagnostics);
    }

    /// <summary>A bare variant beside a union that does not declare it is
    /// the foreign-variant refusal (TRULIC2099), not a second one here.</summary>
    private static bool ForeignBareVariant(AstNode operand, BoundType other, ModuleAnalysis analysis) =>
        (operand is CallExpr { Target: IdentifierExpr target } ? target : operand) is IdentifierExpr name
        && analysis.Typed.SymbolOf(name) is Symbol.Variant variant
        && analysis.VariantDomainOf(other, analysis.VariantInjectionScope()) is { } domain
        && !domain.Declares(variant.Name);

    /// <summary>Whether an operand is a builder the emitter builds at the
    /// other operand's type (<c>Some(3)</c>, a list or map literal,
    /// <c>None</c>), so it lands there as a value at a slot does.</summary>
    private static bool Builds(AstNode operand) =>
        operand is SomeExpr or NoneExpr || ListBuilders.Builds(operand)
        || operand is ConstructExpr { Type.Name: "Map" or "Set" or "List" };

    /// <summary>Whether two stored values of <paramref name="left"/> and
    /// <paramref name="right"/>, two declared types other than traits, in that
    /// order, form an equality the declared-pair rule accepts
    /// (<see cref="ReportIfDeclarationsDiffer"/>): a case's value before its
    /// union does, the union before it does not. Built-in values and traits
    /// are other rules' to judge, so they answer false here.</summary>
    internal static bool DeclaredPairCompares(BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        static bool Declared(BoundType type, ModuleAnalysis analysis) =>
            ConversionLattice.IsDeclaredKind(type, analysis)
            && analysis.DeclarationOf(type)?.Declaration is not TraitDecl;
        if (!Declared(left, analysis) || !Declared(right, analysis))
            return false;
        var refusals = new List<Diagnostic>();
        ReportIfDeclarationsDiffer(left, right, "==", new SourceLocation(0, 0), analysis, refusals);
        return refusals.Count == 0;
    }

    private static void ReportIfDeclarationsDiffer(
        BoundType left, BoundType right, string op, SourceLocation location,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool built = false)
    {
        // A builder lands at the other operand's type as at a slot, an
        // instance in it at no other instance of its declaration
        // (ConversionLattice.BuiltLands); two stored values compare as they
        // are (ConversionLattice.StoredCompares).
        Func<BoundType, BoundType, ModuleAnalysis, bool> compares =
            built ? ConversionLattice.BuiltLands : ConversionLattice.StoredCompares;
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
        // A case written before its union fills it only at a slot; an
        // equality converts neither operand, so where the host cannot
        // compare the two (a trait case, or two cases) it is refused. The
        // union written first is another declaration (Judge, below).
        if (CaseNotCompared(left, right, analysis) is { } uncompared)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"`{leftText} {op} {rightText}` is not an equality this language defines: {uncompared}. "
                + "Compare two values of one type.",
                DiagnosticSeverity.Error,
                location));
            return;
        }
        // Two stored containers are judged both ways: a stored element that
        // enters a case of the other side's union disagrees in neither
        // (ConversionLattice.ElementCase). Outside a container a union
        // beside one of its cases is judged as written.
        if (ConversionLattice.Judge(left, right, analysis) is not { ValueIsATrait: false } mismatch
            || ExpressionTypes.IsStoredContainer(left, analysis) && ExpressionTypes.IsStoredContainer(right, analysis)
               && compares(right, left, analysis))
        {
            // A declared value beside a built-in one (#1241): the host's
            // equality helper takes one type, and neither converts.
            if (DeclaredBesideBuiltIn(left, right, analysis) || DeclaredBesideBuiltIn(right, left, analysis))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeclaredTypeMismatch,
                    $"`{leftText} {op} {rightText}` is not an equality this language defines: one is a declared "
                    + "type and the other is built in, and neither converts to the other. Compare two values of one type.",
                    DiagnosticSeverity.Error,
                    location));
            }
            // The same one element down, where neither stored container
            // lands at the other (ConversionLattice.ElementClash).
            else if (ConversionLattice.ElementClash(left, right, analysis) is { } leftClash
                && ConversionLattice.ElementClash(right, left, analysis) is { } rightClash
                && !compares(left, right, analysis)
                && !compares(right, left, analysis))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeclaredTypeMismatch,
                    $"`{leftText} {op} {rightText}` is not an equality this language defines: one holds "
                    + $"`{leftClash.Value.Type.Format()}` where the other holds `{leftClash.Slot.Type.Format()}`, and "
                    + TypeProse.ElementReason(rightClash.Union ? rightClash : leftClash, analysis) + ". Compare two values of one type.",
                    DiagnosticSeverity.Error,
                    location));
            }
            return;
        }
        var (code, remedy) = mismatch.Kind == ConversionLattice.Misfit.TypeArguments
            ? (DiagnosticCodes.GenericTypeArgumentMismatch, "Compare two values of one instantiation.")
            : (DiagnosticCodes.DeclaredTypeMismatch, "Compare two values of one type.");
        diagnostics.Add(new Diagnostic(
            code,
            $"`{leftText} {op} {rightText}` is not an equality this language defines: "
            + TypeProse.Reason(mismatch, "their") + ". " + remedy,
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>
    /// A row's expected value is written at the function's result type, so a
    /// stored instance of another instance of the result's declaration, bare
    /// or in a container, lands there as a returned one does (§3.9), and the
    /// manifest converts it; one that does not land is refused at the
    /// expected value as a returned one is. Whether the pair is such an
    /// instance pair, judged here; false for any other pair, which the
    /// equality rule judges.
    /// </summary>
    private static bool ReportIfExpectedInstanceDoesNotLand(
        BoundType result, BoundType expected, AstNode value, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (ConversionLattice.Judge(expected, result, analysis) is not { Kind: ConversionLattice.Misfit.TypeArguments } mismatch)
            return false;
        if (ConversionLattice.StoredLands(expected, result, analysis))
            return true;
        var (valueName, slotName) = TypeProse.Spellings(expected, result);
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.GenericTypeArgumentMismatch,
            $"A value of type `{valueName}` cannot fill the `{slotName}` slot required here: "
            + $"{TypeProse.ArgumentReason(mismatch, expected, result, analysis)}. "
            + $"Build the value as a `{slotName}`, or declare the slot as `{valueName}`.",
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    /// <summary>Why a value that fills a case of <paramref name="union"/>
    /// at a slot is still no operand beside it: it fills the case only
    /// through a trait, or converts to two cases. Null for any other
    /// pair.</summary>
    private static string? CaseNotCompared(BoundType value, BoundType union, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, union)
            || ConversionLattice.TypeCaseFit(value, union, analysis) is not { } fit)
            return null;
        var unionName = (analysis.ResolveBaseType(union)?.Base ?? union).Type.Name;
        if (fit.Fit is ConversionLatticePolicy.CaseFit.Variants.Ambiguous)
        {
            var names = fit.Cases.Select(c => $"`{c.Case}`").ToList();
            return $"`{value.Type.Format()}` converts to {names.Count} cases of `{unionName}`, "
                + $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}, and is the type of none of them, "
                + "so nothing picks one";
        }
        return fit is { Fit: ConversionLatticePolicy.CaseFit.Variants.Converted, Cases: [{ Step: Conversion.ToTrait } traitCase] }
            ? $"`{value.Type.Format()}` fills the `{traitCase.Case}` case of `{unionName}` only through its trait, "
                + "and an equality converts neither operand"
            : null;
    }

    /// <summary>A declared value beside a built-in one; a trait value is
    /// <see cref="TraitEqualityAnalyzer"/>'s.</summary>
    private static bool DeclaredBesideBuiltIn(BoundType declared, BoundType builtIn, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(declared)?.Base is { } declaredBase
        && ConversionLattice.IsDeclaredKind(declaredBase, analysis)
        && analysis.DeclarationOf(declaredBase)?.Declaration is not TraitDecl
        && analysis.ResolveBaseType(builtIn)?.Base is { } builtInBase
        && ConversionLattice.IsJudgedBuiltIn(builtInBase);

    /// <summary>
    /// The <c>Some(&lt;constant&gt;)</c> payload of <paramref name="node"/>
    /// that the compared element's host type cannot hold, with the element,
    /// its base and the range it holds (#1160); <c>null</c> where there is no
    /// such payload or it fits. The alias rule declines a payload this names,
    /// so a site reports the one refusal: the payload cannot be built at all.
    /// </summary>
    internal static (AstNode Payload, int Depth, string Compared, string Element, string ElementBase, string Range)?
        OptionPayloadOutsideElementRange(
            BinaryExpr node,
            IReadOnlyDictionary<string, string> scope,
            ExpressionTypes.SiteTypes site,
            ModuleAnalysis analysis) =>
        ExpressionTypes.OptionPayloadConstant(node, scope, site, analysis) is { } payload
            ? TransitionAnalyzer.LiteralOutsideHostRepresentation(payload.ElementBase, payload.Payload, out var range)
                ? (payload.Payload, payload.Depth, payload.Compared, payload.Element, payload.ElementBase, range)
                : null
            : FoldedPayloadOutsideElementRange(node, scope, site, analysis);

    /// <summary>
    /// <see cref="OptionPayloadOutsideElementRange"/> for a payload of
    /// constant arithmetic (#1219): <c>o == Some(9223372036854775807 + 1)</c>
    /// with <c>o: Option&lt;Integer&gt;</c> is judged by its folded value
    /// (<see cref="WholeNumberConstants.Fold"/>), as the literal
    /// <c>Some(9223372036854775808)</c> is.
    /// </summary>
    private static (AstNode Payload, int Depth, string Compared, string Element, string ElementBase, string Range)?
        FoldedPayloadOutsideElementRange(
            BinaryExpr node,
            IReadOnlyDictionary<string, string> scope,
            ExpressionTypes.SiteTypes site,
            ModuleAnalysis analysis)
    {
        if (!ScalarLiteralOperands.IsTargetTypingOperator(node.Operator))
            return null;
        var (some, other) = ArithmeticPayload(node.Left) is not null && node.Right is not SomeExpr
            ? (node.Left, node.Right)
            : ArithmeticPayload(node.Right) is not null && node.Left is not SomeExpr
                ? (node.Right, node.Left)
                : (null, null);
        if (some is null || other is null
            || ArithmeticPayload(some) is not var (payload, depth)
            || WholeNumberConstants.Fold(payload) is not { } value
            || ExpressionTypes.Read(
                other, scope, site.Types, site.BoundTypes, analysis, site.Binders) is not { } compared)
        {
            return null;
        }
        var element = compared;
        for (var layer = 0; layer < depth; layer++)
        {
            if (analysis.ResolveBaseType(element)?.Base is not
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments: [var inner],
                })
            {
                return null;
            }
            element = inner;
        }
        if (analysis.ResolveBaseType(element)?.Base.Type.Name is not { } elementBase)
            return null;
        (System.Numerics.BigInteger Lo, System.Numerics.BigInteger Hi)? bounds =
            CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(elementBase) switch
            {
                "long" => (long.MinValue, long.MaxValue),
                "decimal" => (new System.Numerics.BigInteger(decimal.MinValue),
                    new System.Numerics.BigInteger(decimal.MaxValue)),
                _ => null,
            };
        return bounds is var (lo, hi) && (value < lo || value > hi)
            ? (payload, depth, compared.Type.Format(), element.Type.Name, elementBase, $"{lo} to {hi}")
            : null;

        static (AstNode Payload, int Depth)? ArithmeticPayload(AstNode operand) =>
            operand is SomeExpr { Value: var value }
                ? value is SomeExpr
                    ? ArithmeticPayload(value) is var (inner, depth) ? (inner, depth + 1) : null
                    : WholeNumberConstants.IsArithmetic(value) ? (value, 1) : null
                : null;
    }

    /// <summary>The operand as written: the payload, sign included, in its
    /// <c>Some</c> layers: a literal, a signed literal, or constant
    /// arithmetic.</summary>
    private static string Spelling(AstNode payload, int depth)
    {
        var inner = payload switch
        {
            UnaryExpr { Operand: LiteralExpr lit } u => u.Operator + lit.RawValue,
            LiteralExpr lit => lit.RawValue,
            _ => CodeGen.TrulicExpressionFormatter.Format(payload),
        };
        for (var layer = 0; layer < depth; layer++)
            inner = $"Some({inner})";
        return inner;
    }

    private static void CheckContainerPair(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        bool row)
    {
        BoundType? TypeOf(AstNode operand) => ExpressionTypes.Read(
            operand, scope, site.Types, site.BoundTypes, analysis, site.Binders);

        var left = TypeOf(node.Left);
        var right = TypeOf(node.Right);
        if (left is not null && NoneOutsideOption(
                node.Right, left, scope, site.Types, site.BoundTypes, site.Binders, analysis) is { } leftNone)
        {
            AddNone(leftNone);
            return;
        }
        if (right is not null && NoneOutsideOption(
                node.Left, right, scope, site.Types, site.BoundTypes, site.Binders, analysis) is { } rightNone)
        {
            AddNone(rightNone);
            return;
        }
        // A constant takes the other operand's element type, so only a pair of
        // two container kinds is judged beside one (#1440). A row's constant
        // expectation of another kind is not judged: the row compares unequal
        // at run time, so an `==` row fails and a `!=` row passes.
        var constant = IsComparisonConstant(node.Left) != IsComparisonConstant(node.Right);
        if (constant && (row || left is null || right is null))
            return;
        var mismatch = left is not null && right is not null
            ? ContainerMismatch(left, right, analysis, kindsOnly: constant)
            : SyntacticMismatch(node.Left, node.Right, TypeOf, position: null);
        if (mismatch is null)
        {
            return;
        }

        var found = mismatch.Value;
        var leftText = left?.Type.Format() ?? DisplayType(node.Left, TypeOf) ?? found.Left;
        var rightText = right?.Type.Format() ?? DisplayType(node.Right, TypeOf) ?? found.Right;
        var position = found.Position is null ? "contained types" : found.Position + " types";
        var detail = found.Kinds
            ? $"`{found.Left}` and `{found.Right}` are different containers, and neither converts to the other. "
              + "Compare two values of one type."
            : ConversionLattice.Governs(found.Left, found.Right)
            ? $"Its {found.Position} equality `{found.Left} {node.Operator} {found.Right}` is not defined. "
              + $"Bring both {found.Position} values to one type first, then compare."
            : $"Its {position} `{found.Left}` and `{found.Right}` do not have one equality. "
              + $"Bring both {found.Position ?? "contained"} values to one type first, then compare.";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"`{leftText} {node.Operator} {rightText}` is not an equality this language defines. {detail}",
            DiagnosticSeverity.Error,
            node.Location));
        return;

        void AddNone(string other)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.MismatchedScalarEquality,
                $"`None` can compare only with an `Option` value. The other operand has type `{other}`.",
                DiagnosticSeverity.Error,
                node.Location));
        }
    }

    private static ContainerTypeMismatch? SyntacticMismatch(
        AstNode left,
        AstNode right,
        System.Func<AstNode, BoundType?> typeOf,
        string? position)
    {
        left = left is ExprStatement leftStatement ? leftStatement.Expression : left;
        right = right is ExprStatement rightStatement ? rightStatement.Expression : right;
        if (left is SomeExpr leftSome && right is SomeExpr rightSome)
            return SyntacticMismatch(leftSome.Value, rightSome.Value, typeOf, position ?? "payload");
        if (left is ListExpr leftList && right is ListExpr rightList)
        {
            foreach (var l in leftList.Elements)
                foreach (var r in rightList.Elements)
                    if (SyntacticMismatch(l, r, typeOf, position ?? "element") is { } mismatch)
                        return mismatch;
            return null;
        }
        if (IsComparisonConstant(left) != IsComparisonConstant(right))
            return null;
        var leftName = DisplayType(left, typeOf);
        var rightName = DisplayType(right, typeOf);
        if (leftName is null || rightName is null || leftName == rightName)
            return null;
        if (position is null && (IsContainerName(leftName) || IsContainerName(rightName)))
            return null;
        if (ConversionLattice.Governs(leftName, rightName)
            && ConversionLattice.EqualityAccepts(leftName, rightName))
        {
            return null;
        }
        return new ContainerTypeMismatch(leftName, rightName, position);

        static bool IsContainerName(string name) =>
            name.StartsWith("List<", StringComparison.Ordinal)
            || name.StartsWith("Option<", StringComparison.Ordinal)
            || name.StartsWith("Map<", StringComparison.Ordinal);
    }

    private static bool IsComparisonConstant(AstNode value) => value switch
    {
        ExprStatement statement => IsComparisonConstant(statement.Expression),
        SomeExpr some => IsComparisonConstant(some.Value),
        ListExpr list => list.Elements.All(IsComparisonConstant),
        CallExpr
        {
            Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] },
            Arguments: [var element, _],
        } => IsComparisonConstant(element),
        _ => NumericNarrowingAnalyzer.IsConstant(value),
    };

    private static string? DisplayType(AstNode value, System.Func<AstNode, BoundType?> typeOf)
    {
        value = value is ExprStatement statement ? statement.Expression : value;
        return value switch
        {
            LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
            LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
            LiteralExpr { Kind: LiteralKind.String } => "String",
            LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
            SomeExpr some when DisplayType(some.Value, typeOf) is { } payload => $"Option<{payload}>",
            ListExpr { Elements.Count: > 0 } list =>
                list.Elements.Select(element => DisplayType(element, typeOf)).FirstOrDefault(name => name is not null)
                    is { } element ? $"List<{element}>" : typeOf(value)?.Type.Format(),
            _ => typeOf(value)?.Type.Format(),
        };
    }

    private static string? NoneOutsideOption(
        AstNode value,
        BoundType target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ISet<string>? binders,
        ModuleAnalysis analysis)
    {
        value = value is ExprStatement statement ? statement.Expression : value;
        if (analysis.ResolveBaseType(target)?.Base is not { } resolved)
            return null;
        if (value is NoneExpr)
            return resolved.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }
                ? null
                : resolved.Type.Format();
        if (value is SomeExpr some
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            })
        {
            return NoneOutsideOption(some.Value, payload, scope, types, boundTypes, binders, analysis);
        }
        if (value is ListExpr list
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var element],
            })
        {
            foreach (var item in list.Elements)
                if (NoneOutsideOption(item, element, scope, types, boundTypes, binders, analysis) is { } mismatch)
                    return mismatch;
        }
        if (value is CallExpr
            {
                Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] },
                Arguments: [var repeated, _],
            }
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var repeatedElement],
            })
        {
            return NoneOutsideOption(
                repeated, repeatedElement, scope, types, boundTypes, binders, analysis);
        }
        if (value is IfExpr or MatchExpr or TableExpr)
        {
            foreach (var branch in BoundSites.BranchResults(value, scope, types, analysis))
            {
                if (NoneOutsideOption(
                        branch.Node, target, branch.Scope, branch.Types, branch.BoundTypes,
                        branch.Binders, analysis) is { } mismatch)
                {
                    return mismatch;
                }
            }
        }
        return null;
    }

    private static ContainerTypeMismatch? ContainerMismatch(
        BoundType left, BoundType right, ModuleAnalysis analysis, string? position = null,
        List<(BoundType Left, BoundType Right)>? seen = null, bool kindsOnly = false)
    {
        // One type has one equality; this also ends the walk through a
        // recursive alias (`type A: Option<A>`).
        if (ModuleAnalysis.SameType(left, right))
            return null;
        if (ConversionLattice.Siblings(left, right, analysis) is not null)
            return null;
        // A pair met again below itself ends the walk through two recursive
        // aliases (`type Pile: List<Result<Account, Pile>>`).
        seen ??= [];
        if (seen.Any(pair => ModuleAnalysis.SameType(pair.Left, left) && ModuleAnalysis.SameType(pair.Right, right)))
            return null;
        seen.Add((left, right));
        var l = analysis.ResolveBaseType(left)?.Base;
        var r = analysis.ResolveBaseType(right)?.Base;
        if (l is null || r is null)
            return null;
        if (l.Identity is BoundTypeIdentity.BuiltIn { Name: var leftName }
            && r.Identity is BoundTypeIdentity.BuiltIn { Name: var rightName })
        {
            if (leftName == rightName && l.TypeArguments.Count == r.TypeArguments.Count)
            {
                ContainerTypeMismatch? At(int argument, string part) => ContainerMismatch(
                    l.TypeArguments[argument], r.TypeArguments[argument], analysis, position ?? part, seen, kindsOnly);
                return (leftName, l.TypeArguments.Count) switch
                {
                    ("List", 1) => At(0, "element"),
                    ("Option", 1) => At(0, "payload"),
                    ("Map", 2) => At(0, "key") ?? At(1, "value"),
                    ("Result", 2) => At(0, "success") ?? At(1, "error"),
                    _ => null,
                };
            }
            // Two built-in containers of different kinds have no equality at
            // any depth: the host converts none to another (#1440).
            var kinds = leftName is "List" or "Option" or "Map" or "Result"
                && rightName is "List" or "Option" or "Map" or "Result";
            if (kindsOnly && !kinds)
                return null;
            if (ConversionLattice.Governs(leftName, rightName))
                return ConversionLattice.EqualityAccepts(leftName, rightName)
                    ? null
                    : new ContainerTypeMismatch(leftName, rightName, position);
            if (position is not null)
                return new ContainerTypeMismatch(l.Type.Format(), r.Type.Format(), position);
            if (kinds)
                return new ContainerTypeMismatch(leftName, rightName, null, Kinds: true);
        }
        return null;
    }

    private readonly record struct ContainerTypeMismatch(string Left, string Right, string? Position, bool Kinds = false);

    private static void CheckPair(
        string? left,
        string? right,
        string op,
        SourceLocation location,
        BoundType? leftDeclared,
        BoundType? rightDeclared,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (AliasMixingAnalyzer.OwnsDistinctAliasComparison(
            leftDeclared, rightDeclared, analysis))
            return;
        if (!ConversionLattice.Governs(left, right))
            return;
        if (ConversionLattice.EqualityAccepts(left!, right!))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"`{left} {op} {right}` is not an equality this language defines. "
            + TypeProse.Capitalised(TypeProse.EqualityRemedy(left!, right!)) + ".",
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>
    /// An equality of an aggregate, a container or a map's entry, with a
    /// governed scalar (#1143). The aggregate is named by its bound type
    /// (<see cref="ExpressionTypes.ArithmeticOperand"/>), because a name-keyed
    /// scope names no entry. Both sides must be determined, and a literal is
    /// the scalar it spells: it takes no aggregate's type. A rule that judges
    /// an aggregate operand cites this method.
    /// </summary>
    private static void CheckAggregate(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        // An arithmetic operand is typed by a guess when one of its own
        // operands has no type, and the arithmetic rules judge it. A
        // comparison or a logical operator gives a `Boolean`.
        if (IsArithmetic(node.Left) || IsArithmetic(node.Right)) return;
        var left = Operand(node.Left);
        var right = Operand(node.Right);
        if (left is null || right is null) return;
        var leftAggregate = ExpressionTypes.IsAggregateName(left);
        if (leftAggregate == ExpressionTypes.IsAggregateName(right)) return;
        var scalar = leftAggregate ? right : left;
        if (!ConversionLattice.Governs(scalar, scalar)) return;

        // The message names an alias the author wrote, such as `Money` or
        // `Tags`, not its base.
        left = AliasName(node.Left) ?? left;
        right = AliasName(node.Right) ?? right;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"{TypeProse.Operation(node.Operator, left, right)} is not an equality this language "
            + "defines. " + TypeProse.Capitalised(TypeProse.EqualityRemedy(left, right)) + ".",
            DiagnosticSeverity.Error,
            node.Location));

        string? AliasName(AstNode operand) =>
            ExpressionTypes.Read(
                operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is
            { Identity: BoundTypeIdentity.Declared } bound
            && ExpressionTypes.NameHere(bound, operand, analysis) is { } name
            && analysis.IsAliasName(name)
                ? name
                : null;

        static bool IsArithmetic(AstNode operand) =>
            operand is BinaryExpr { Operator: "+" or "-" or "*" or "/" or "%" };

        string? Operand(AstNode operand) => operand switch
        {
            LiteralExpr { Kind: LiteralKind.String } => "String",
            LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
            LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
            LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
            _ => ExpressionTypes.ArithmeticOperand(operand, site, analysis),
        };
    }

}
