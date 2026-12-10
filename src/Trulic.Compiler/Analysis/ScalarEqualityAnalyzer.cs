using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ScalarEqualityAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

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
        var (left, right) = ExpressionTypes.OperandBaseTypes(
            node, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (OptionPayloadOutsideElementRange(node, scope, site, analysis) is { } outside)
        {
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

    private static IEnumerable<(AstNode Node, BoundType Whole)> Wholes(AstNode operand, ModuleAnalysis analysis) =>
        ResultFlow.Results(operand)
            .Select(result => (result, Type: analysis.Typed.TypeOf(result.Node)))
            .Where(entry => entry.Type is not null)
            .Select(entry => (entry.result.Node, entry.result.Whole(entry.Type!, analysis)));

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

    private static bool ForeignBareVariant(AstNode operand, BoundType other, ModuleAnalysis analysis) =>
        (operand is CallExpr { Target: IdentifierExpr target } ? target : operand) is IdentifierExpr name
        && analysis.Typed.SymbolOf(name) is Symbol.Variant variant
        && analysis.VariantDomainOf(other, analysis.VariantInjectionScope()) is { } domain
        && !domain.Declares(variant.Name);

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
        Func<BoundType, BoundType, ModuleAnalysis, bool> compares =
            built ? ConversionLattice.BuiltLands : ConversionLattice.StoredCompares;
        var (leftText, rightText) = (left.Type.Format(), right.Type.Format());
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
        if (ConversionLattice.Judge(left, right, analysis) is not { ValueIsATrait: false } mismatch
            || ConversionLattice.IsStoredContainer(left, analysis) && ConversionLattice.IsStoredContainer(right, analysis)
               && compares(right, left, analysis))
        {
            if (DeclaredBesideBuiltIn(left, right, analysis) || DeclaredBesideBuiltIn(right, left, analysis))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DeclaredTypeMismatch,
                    $"`{leftText} {op} {rightText}` is not an equality this language defines: one is a declared "
                    + "type and the other is built in, and neither converts to the other. Compare two values of one type.",
                    DiagnosticSeverity.Error,
                    location));
            }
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

    private static bool DeclaredBesideBuiltIn(BoundType declared, BoundType builtIn, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(declared)?.Base is { } declaredBase
        && ConversionLattice.IsDeclaredKind(declaredBase, analysis)
        && analysis.DeclarationOf(declaredBase)?.Declaration is not TraitDecl
        && analysis.ResolveBaseType(builtIn)?.Base is { } builtInBase
        && ConversionLattice.IsJudgedBuiltIn(builtInBase);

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
            Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(elementBase) switch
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

    private static string Spelling(AstNode payload, int depth)
    {
        var inner = payload switch
        {
            UnaryExpr { Operand: LiteralExpr lit } u => u.Operator + lit.RawValue,
            LiteralExpr lit => lit.RawValue,
            _ => Syntax.TrulicExpressionFormatter.Format(payload),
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
        if (ModuleAnalysis.SameType(left, right))
            return null;
        if (ConversionLattice.Siblings(left, right, analysis) is not null)
            return null;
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

    private static void CheckAggregate(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (IsArithmetic(node.Left) || IsArithmetic(node.Right)) return;
        var left = Operand(node.Left);
        var right = Operand(node.Right);
        if (left is null || right is null) return;
        var leftAggregate = ExpressionTypes.IsAggregateName(left);
        if (leftAggregate == ExpressionTypes.IsAggregateName(right)) return;
        var scalar = leftAggregate ? right : left;
        if (!ConversionLattice.Governs(scalar, scalar)) return;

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
