using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class ScalarEqualityAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(StringComparer.Ordinal) { "==", "!=" };

    private static readonly char[] ContainerSeparator = ['/'];

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        return Analyze(HirBinder.Bind(module, allModules));
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();

        foreach (var root in ExpressionRoots(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundBinary binary
                    && Operators.Contains(binary.Operator)
                    && !NumberBesideARoundedOrDividedValue(binary.Left, binary.Right, hir))
                {
                    var before = diagnostics.Count;
                    CheckBinary(binary.Left, binary.Operator, binary.Right, binary.Location, hir, diagnostics);
                    if (diagnostics.Count == before)
                        CheckAggregate(binary.Left, binary.Operator, binary.Right, binary.Location, hir, diagnostics);
                }
            }
        }

        foreach (var fn in hir.TargetDeclarationsOf<BoundFunctionDecl>())
        {
            var successType = hir.SuccessTypeOf(fn);
            foreach (var block in fn.Verify)
                CheckAssertions(block.Rows, successType, forall: false, hir, diagnostics, functionResult: true);
            foreach (var block in fn.Forall)
                CheckAssertions(block.Rows, successType, forall: true, hir, diagnostics);
        }

        foreach (var (row, query) in hir.Observations())
            CheckAssertions([row], hir.SuccessTypeOf(query), forall: false, hir, diagnostics, functionResult: true);

        foreach (var alias in hir.TargetDeclarationsOf<BoundTypeAliasDecl>())
        {
            var baseType = alias.Base.Type;
            foreach (var block in alias.Verify)
                CheckAssertions(block.Rows, baseType, forall: false, hir, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckAssertions(
        ImmutableArray<BoundVerifyRow> rows,
        BoundType? subjectType,
        bool forall,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        bool functionResult = false)
    {
        foreach (var row in rows)
        {
            var expected = row.Expectation;
            if (subjectType is not null)
                CheckExpectedFields(expected, subjectType, forall, hir, diagnostics);
            if (!Operators.Contains(expected.Comparison))
                continue;
            if (expected.Equality is not { } equality)
                continue;
            if (functionResult && expected.Comparison == "=="
                && ConversionOf(equality) is BoundConversionKind.ToCase or BoundConversionKind.Path(_, BoundConversionKind.ToCase))
                continue;
            var leftExpr = new BoundIt(Synthesis.NoSyntax, subjectType, null)
            {
                Synthesized = true,
                SynthesizedAt = row.Location,
            };
            var before = diagnostics.Count;
            CheckBinary(
                leftExpr, expected.Comparison, equality, row.Location, hir, diagnostics,
                checkAliasOwner: DispatchesAliasOwner(equality, hir.Analysis),
                landing: !forall, row: true);
            if (diagnostics.Count == before)
                CheckAggregate(leftExpr, expected.Comparison, equality, row.Location, hir, diagnostics);
        }
    }

    /// <summary>Judges each <c>Field: value</c> of an <c>is { … }</c> row as the equality it runs. The typing already
    /// reported a value that has a hole.</summary>
    private static void CheckExpectedFields(
        BoundExpectation expected, BoundType subject, bool forall, BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var item in expected.PatternItems ?? [])
        {
            if (item.Field is not { Path.Length: > 0 } field
                || hir.Facts.HoleAt(UnwrapExpr(field.Value).Syntax) is not null
                || HirTyping.ExpectedFieldType(subject, field.Path, field.Location, hir.Analysis) is not { } type)
                continue;
            var member = new BoundIt(Synthesis.NoSyntax, type, null) { Synthesized = true, SynthesizedAt = field.Location };
            CheckBinary(member, "==", field.Value, field.Value.Location, hir, diagnostics, landing: !forall, row: true);
        }
    }

    private static BoundConversionKind? ConversionOf(BoundExpr expr)
    {
        for (var current = expr; ;)
        {
            switch (current)
            {
                case BoundConversion conversion:
                    return conversion.Conversion;
                case BoundLanding landing:
                    current = landing.Operand;
                    break;
                default:
                    return null;
            }
        }
    }

    private static bool DispatchesAliasOwner(BoundExpr equality, ModuleAnalysis analysis)
    {
        var unwrapped = UnwrapExpr(equality);
        if (IsTargetTypedLiteral(unwrapped))
            return false;
        if (unwrapped is BoundSome some && IsTargetTypedLiteral(UnwrapExpr(some.Value)))
            return false;
        if (unwrapped is BoundCall call && IsScalarLiteralConstructor(call, analysis))
            return false;
        return true;
    }

    private static bool IsTargetTypedLiteral(BoundExpr value) =>
        value is BoundLiteral
        || value is BoundUnary { Operator: "-" } neg
           && UnwrapExpr(neg.Operand) is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal };

    private static bool IsScalarLiteralConstructor(BoundCall call, ModuleAnalysis analysis) =>
        call.Arguments.Length == 1
        && UnwrapExpr(call.Callee) is BoundReference { SelfObject: null, Name: var name }
           and not BoundFieldReference { WrittenWithSelf: true }
        && ScalarLiteralConstructors.Names.Contains(name)
        && !analysis.DeclarationClaimsBuiltInName(name)
        && UnwrapExpr(call.Arguments[0]) is BoundLiteral { Kind: LiteralKind.String };

    private static bool NumberBesideARoundedOrDividedValue(
        BoundExpr left, BoundExpr right, BoundModule hir)
    {
        return (HoldsDivisionOrRounding(left) || HoldsDivisionOrRounding(right))
            && EachResultIsANumber(left) && EachResultIsANumber(right);

        bool EachResultIsANumber(BoundExpr operand) =>
            BranchLeaves(operand).All(leaf =>
                HirReader.BuiltInBaseName(OperandType(leaf, hir), hir.Analysis) is not { } baseType
                || IsNumber(baseType));
    }

    private static bool HoldsDivisionOrRounding(BoundExpr value) =>
        BranchLeaves(value).Any(HasDivisionOrRounding);

    private static bool HasDivisionOrRounding(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundRounded or BoundBinary { Operator: "/" } => true,
        BoundBinary { Operator: "+" or "-" or "*" } binary =>
            HasDivisionOrRounding(binary.Left) || HasDivisionOrRounding(binary.Right),
        BoundUnary { Operator: "-" } negation => HasDivisionOrRounding(negation.Operand),
        _ => false,
    };

    private static bool IsNumber(string baseType) => ConversionLattice.IsNumeric(baseType);

    private static void CheckBinary(
        BoundExpr leftExpr,
        string op,
        BoundExpr rightExpr,
        SourceLocation location,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        bool checkAliasOwner = false,
        bool landing = false,
        bool row = false)
    {
        var analysis = hir.Analysis;
        var leftUnwrapped = UnwrapExpr(leftExpr);
        var rightUnwrapped = UnwrapExpr(rightExpr);
        if (HasChildSiblingRefusal(leftUnwrapped, hir) || HasChildSiblingRefusal(rightUnwrapped, hir)) return;
        if (HasJoinOrDisagreementSiblingRefusal(leftUnwrapped, hir)
            || HasJoinOrDisagreementSiblingRefusal(rightUnwrapped, hir))
            return;
        if (NumberBesideARoundedOrDividedValue(leftExpr, rightExpr, hir))
            return;
        var (left, right) = OperandBaseTypes(leftExpr, op, rightExpr, hir);
        if (OptionPayloadOutsideElementRange(leftExpr, op, rightExpr, hir) is { } outside)
        {
            var article = TypeProse.ArticleFor(outside.ElementBase) ?? "a";
            var holds = string.Equals(outside.Element, outside.ElementBase, StringComparison.Ordinal)
                ? $"{article} `{outside.ElementBase}` holds {outside.Range}"
                : $"`{outside.Element}` is {article} `{outside.ElementBase}`, which holds {outside.Range}";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.OptionPayloadOutsideElementRange,
                $"`{Spelling(outside.Payload, outside.Depth)}` is compared with "
                + $"`{outside.Compared}`; {holds}, so the payload cannot fill it. "
                + "Write a payload in that range.",
                DiagnosticSeverity.Error,
                location));
            return;
        }
        var leftDeclared = OperandType(leftUnwrapped, hir);
        var rightDeclared = OperandType(rightUnwrapped, hir);
        if (leftDeclared is not null && rightDeclared is not null
            && ConversionLattice.ParameterClash(leftDeclared, rightDeclared, analysis) is { } parameter)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"`{leftDeclared.Name.Format()} {op} {rightDeclared.Name.Format()}` is not an equality this language defines: "
                + $"`{parameter.Name.Format()}` is a type parameter, and no other type converts to it. Compare two values of one type.",
                DiagnosticSeverity.Error,
                location));
            return;
        }
        if (AliasMixingAnalyzer.OwnsDistinctAliasComparison(leftDeclared, rightDeclared, analysis))
        {
            if (checkAliasOwner)
                AliasMixingAnalyzer.CheckComparison(leftExpr, op, rightExpr, location, hir, diagnostics);
            return;
        }
        if (leftDeclared is not null && rightDeclared is not null
            && ConversionLattice.Siblings(leftDeclared, rightDeclared, analysis) is not null)
        {
            if (checkAliasOwner)
                AliasMixingAnalyzer.CheckComparison(leftExpr, op, rightExpr, location, hir, diagnostics, landing);
            return;
        }
        var beforeAlias = diagnostics.Count;
        if (checkAliasOwner)
            AliasMixingAnalyzer.CheckComparison(leftExpr, op, rightExpr, location, hir, diagnostics, landing);
        if (diagnostics.Count != beforeAlias)
            return;
        var before = diagnostics.Count;
        CheckPair(
            left, right, op, location,
            leftDeclared, rightDeclared, analysis, diagnostics);
        if (diagnostics.Count == before)
            CheckContainerPair(leftExpr, op, rightExpr, location, hir, diagnostics, row);
        if (diagnostics.Count == before)
            CheckDeclaredPair(leftExpr, op, rightExpr, location, hir, diagnostics, row);
    }

    private static void CheckDeclaredPair(
        BoundExpr leftExpr,
        string op,
        BoundExpr rightExpr,
        SourceLocation location,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        bool row)
    {
        var analysis = hir.Analysis;
        var leftUnwrapped = UnwrapExpr(leftExpr);
        var rightUnwrapped = UnwrapExpr(rightExpr);
        var left = OperandType(leftUnwrapped, hir);
        var right = OperandType(rightUnwrapped, hir);
        if (left is not null && right is not null)
        {
            if (row && ReportIfExpectedInstanceDoesNotLand(left, right, rightUnwrapped.Location, analysis, diagnostics))
                return;
            var built = Builds(leftUnwrapped) || Builds(rightUnwrapped);
            if (!built && !row)
            {
                var trait = ConversionLattice.IsStoredTraitBesideItsShape(left, right, analysis) ? leftUnwrapped
                    : ConversionLattice.IsStoredTraitBesideItsShape(right, left, analysis) ? rightUnwrapped
                    : null;
                if (trait is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DeclaredTypeMismatch,
                        $"`{left.Name.Format()} {op} {right.Name.Format()}` is not an equality this language defines: "
                        + "a stored container of a shape and one of its trait have different element types. "
                        + "Compare two values of one type.",
                        DiagnosticSeverity.Error,
                        trait.Location));
                    return;
                }
            }
            if (!ForeignBareVariant(leftUnwrapped, right, analysis) && !ForeignBareVariant(rightUnwrapped, left, analysis))
                ReportIfDeclarationsDiffer(left, right, op, location, analysis, diagnostics, built);
            return;
        }
        if ((left ?? right) is not { } typed)
        {
            if (HasDisagreementsBelow(leftUnwrapped, hir) || HasDisagreementsBelow(rightUnwrapped, hir))
                return;
            var lefts = Wholes(leftUnwrapped, hir).Select(l => l.Whole).ToList();
            foreach (var (result, whole) in Wholes(rightUnwrapped, hir))
            {
                if (lefts.FirstOrDefault(l =>
                        ConversionLattice.Judge(l, whole, analysis) is { ValueIsATrait: false }) is { } other)
                {
                    ReportIfDeclarationsDiffer(other, whole, op, result.Location, analysis, diagnostics);
                }
            }
            return;
        }
        var operand = left is null ? leftUnwrapped : rightUnwrapped;
        foreach (var (resultNode, resultType, resultSlot) in ResultsAtBound(operand, typed, hir))
        {
            if (HasSiblingRefusalBelow(resultNode, hir)) continue;
            if (resultType is null || ReferenceEquals(resultNode, operand))
                continue;
            var (leftType, rightType) = left is null ? (resultType, resultSlot) : (resultSlot, resultType);
            if (AliasMixingAnalyzer.CheckBoundSiblingComparison(op, location, leftType, rightType, analysis, diagnostics))
                return;
            var before = diagnostics.Count;
            ReportIfDeclarationsDiffer(leftType, rightType, op, resultNode.Location, analysis, diagnostics);
            if (diagnostics.Count == before)
                ReportIfScalarKindsDiffer(leftType, rightType, op, resultNode.Location, analysis, diagnostics);
        }
    }

    private static IEnumerable<(BoundExpr Node, BoundType Whole)> Wholes(BoundExpr operand, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var gathered = new List<(BoundExpr Node, string Containers)>();
        GatherResults(operand, "", gathered);
        foreach (var (node, containers) in gathered)
        {
            if (OperandType(node, hir) is not { } type)
                continue;
            var layers = containers.Split(ContainerSeparator, StringSplitOptions.RemoveEmptyEntries);
            for (var i = layers.Length - 1; i >= 0; i--)
                type = analysis.BuiltInType(layers[i], [type], type.Location);
            yield return (node, type);
        }
    }

    private static void GatherResults(
        BoundExpr value, string containers, List<(BoundExpr Node, string Containers)> into)
    {
        var unwrapped = UnwrapExpr(value);
        if (IsBranching(unwrapped))
        {
            foreach (var leaf in BranchLeaves(unwrapped))
                GatherResults(leaf, containers, into);
            return;
        }
        if (BranchesBelow(unwrapped))
        {
            if (unwrapped is BoundSome some)
            {
                GatherResults(some.Value, containers + "Option/", into);
                return;
            }
            if (unwrapped is BoundList literal)
            {
                foreach (var element in literal.Elements)
                    GatherResults(element, containers + "List/", into);
                return;
            }
            if (AddedToList(unwrapped) is var (receiver, added))
            {
                GatherResults(receiver, containers, into);
                if (BranchesBelow(receiver))
                    GatherResults(added, containers + "List/", into);
                return;
            }
            if (unwrapped is BoundCall { Arguments: [var repeated, _] } && IsListRepeat(unwrapped))
            {
                GatherResults(repeated, containers + "List/", into);
                return;
            }
            if (ElementCallbackBody(unwrapped) is { } body)
            {
                GatherResults(body, containers + "List/", into);
                return;
            }
        }
        into.Add((unwrapped, containers));
    }

    internal static List<(BoundExpr Node, BoundType? Type, BoundType Slot)> ResultsAtBound(
        BoundExpr value, BoundType slot, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var results = new List<(BoundExpr Node, BoundType? Type, BoundType Slot)>();
        Gather(value, slot);
        return results;

        void Gather(BoundExpr part, BoundType partSlot)
        {
            var unwrapped = UnwrapExpr(part);
            if (IsBranching(unwrapped))
            {
                foreach (var leaf in BranchLeaves(unwrapped))
                    Gather(leaf, partSlot);
                return;
            }
            if (BranchesBelow(unwrapped) && analysis.ResolveBaseType(partSlot)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var container }, TypeArguments: [var argument] })
            {
                if (container == "Option" && unwrapped is BoundSome some)
                {
                    Gather(some.Value, argument);
                    return;
                }
                if (container == "List" && BuildsList(unwrapped))
                {
                    if (unwrapped is BoundList literal)
                        foreach (var item in literal.Elements)
                            Gather(item, argument);
                    else if (AddedToList(unwrapped) is var (receiver, added))
                    {
                        Gather(receiver, partSlot);
                        Gather(added, argument);
                    }
                    else if (unwrapped is BoundCall { Arguments: [var repeated, _] })
                        Gather(repeated, argument);
                    return;
                }
                if (container == "List" && ElementCallbackBody(unwrapped) is { } body)
                {
                    Gather(body, argument);
                    return;
                }
            }
            results.Add((unwrapped, OperandType(unwrapped, hir), partSlot));
        }
    }

    private static bool IsBranching(BoundExpr expr) =>
        expr is BoundConditional or BoundMatch or BoundTable or BoundBlock;

    private static bool BranchesBelow(BoundExpr expr)
    {
        var unwrapped = UnwrapExpr(expr);
        if (IsBranching(unwrapped)) return true;
        if (unwrapped is BoundSome some) return BranchesBelow(some.Value);
        if (unwrapped is BoundList list) return list.Elements.Any(BranchesBelow);
        if (AddedToList(unwrapped) is var (receiver, item)) return BranchesBelow(receiver) || BranchesBelow(item);
        if (unwrapped is BoundCall { Arguments: [var repeated, _] } && IsListRepeat(unwrapped))
            return BranchesBelow(repeated);
        if (ElementCallbackBody(unwrapped) is { } body) return BranchesBelow(body);
        return false;
    }

    private static IEnumerable<BoundExpr> BranchLeaves(BoundExpr value)
    {
        var unwrapped = UnwrapExpr(value);
        switch (unwrapped)
        {
            case BoundConditional conditional:
                foreach (var leaf in BranchLeaves(conditional.Then)) yield return leaf;
                foreach (var leaf in BranchLeaves(conditional.Else)) yield return leaf;
                yield break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in BranchLeaves(arm.Body))
                        yield return leaf;
                yield break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var leaf in BranchLeaves(row.Result))
                        yield return leaf;
                yield break;
            case BoundBlock { Result: { } result }:
                foreach (var leaf in BranchLeaves(result)) yield return leaf;
                yield break;
            case BoundBlock:
                yield break;
            default:
                yield return unwrapped;
                yield break;
        }
    }

    private static bool IsListRepeat(BoundExpr expr) =>
        expr is BoundCall { Arguments.Length: 2 } call
        && UnwrapExpr(call.Callee) is BoundPath { Parts: ["List", "Repeat"] };

    private static (BoundExpr Receiver, BoundExpr Item)? AddedToList(BoundExpr expr) =>
        expr is BoundCall { Arguments: [var item] } call
        && UnwrapExpr(call.Callee) is BoundMemberAccess { Object: var receiver, Member: "add" }
        && BranchLeaves(receiver).Any(BuildsList)
            ? (receiver, item)
            : null;

    private static bool BuildsList(BoundExpr expr) =>
        expr is BoundList || IsListRepeat(expr) || AddedToList(expr) is not null;

    private static BoundExpr? ElementCallbackBody(BoundExpr expr)
    {
        if (expr is not BoundCall call)
            return null;
        var member = UnwrapExpr(call.Callee) switch
        {
            BoundMemberAccess access => access.Member,
            BoundPath { Parts.Length: >= 2 } path => path.Parts[path.Parts.Length - 1],
            _ => null,
        };
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            && index >= 0 && index < call.Arguments.Length
            && UnwrapExpr(call.Arguments[index]) is BoundLambda lambda
                ? lambda.Body
                : null;
    }

    private static void ReportIfScalarKindsDiffer(
        BoundType left, BoundType right, string op, SourceLocation location,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var (leftBase, rightBase) =
            (HirReader.BuiltInBaseName(left, analysis), HirReader.BuiltInBaseName(right, analysis));
        if (leftBase is null || rightBase is null || (IsNumber(leftBase) && IsNumber(rightBase)))
            return;
        CheckPair(leftBase, rightBase, op, location, null, null, analysis, diagnostics);
    }

    private static bool ForeignBareVariant(BoundExpr operand, BoundType other, ModuleAnalysis analysis) =>
        (operand is BoundCall call ? UnwrapExpr(call.Callee) : operand) is BoundReference
        {
            SelfObject: null,
            Symbol: BoundVariantSymbol variant,
        } and not BoundFieldReference { WrittenWithSelf: true }
        && analysis.VariantDomainOf(other, analysis.VariantInjectionScope()) is { } domain
        && !domain.Declares(variant.Name);

    private static bool Builds(BoundExpr operand) =>
        operand is BoundSome or BoundNone
        || BuildsList(operand)
        || operand is BoundMap
        || operand is BoundRecord { Written.Head: "Map" or "Set" or "List" };

    /// <summary>Whether two stored values of <paramref name="left"/> and
    /// <paramref name="right"/>, two declared types other than traits, in that
    /// order, form an equality the declared-pair rule accepts
    /// (<see cref="ReportIfDeclarationsDiffer"/>). A union and a value of one of
    /// its cases do not, in either order. Built-in values and traits
    /// are other rules' to judge, so they answer false here.</summary>
    internal static bool DeclaredPairCompares(BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        static bool Declared(BoundType type, ModuleAnalysis analysis) =>
            ConversionLattice.IsDeclaredKind(type, analysis)
            && analysis.DeclarationOf(type)?.Kind != TypeDeclarationKind.Trait;
        if (!Declared(left, analysis) || !Declared(right, analysis) || ConversionLattice.Siblings(left, right, analysis) is not null)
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
        var (leftText, rightText) = (left.Name.Format(), right.Name.Format());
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
                    + $"`{leftClash.Value.Name.Format()}` where the other holds `{leftClash.Slot.Name.Format()}`, and "
                    + TypeProse.ElementReason(rightClash.Union ? rightClash : leftClash, analysis) + ". Compare two values of one type.",
                    DiagnosticSeverity.Error,
                    location));
            }
            return;
        }
        // AliasMixingAnalyzer owns the refusal of sibling aliases.
        if (mismatch.Kind == ConversionLattice.Misfit.SiblingAliases)
            return;
        var (code, remedy) = mismatch.Kind == ConversionLattice.Misfit.TypeArguments
            ? (DiagnosticCodes.GenericTypeArgumentMismatch, "Compare two values of one instantiation.")
            : (DiagnosticCodes.DeclaredTypeMismatch, "Compare two values of one type.");
        diagnostics.Add(new Diagnostic(
            code,
            $"`{leftText} {op} {rightText}` is not an equality this language defines: "
            + (CaseNotCompared(right, left, analysis) ?? TypeProse.Reason(mismatch, "their")) + ". " + remedy,
            DiagnosticSeverity.Error,
            location));
    }

    private static bool ReportIfExpectedInstanceDoesNotLand(
        BoundType result, BoundType expected, SourceLocation valueLocation, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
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
            valueLocation));
        return true;
    }

    private static string? CaseNotCompared(BoundType value, BoundType union, ModuleAnalysis analysis)
    {
        if (ModuleAnalysis.SameType(value, union)
            || ConversionLattice.TypeCaseFit(value, union, analysis) is not { } fit)
            return null;
        var unionName = (analysis.ResolveBaseType(union)?.Base ?? union).Name.Head;
        if (fit.Fit is ConversionLatticePolicy.CaseFit.Variants.Ambiguous)
        {
            var names = fit.Cases.Select(c => $"`{c.Case}`").ToList();
            return $"`{value.Name.Format()}` converts to {names.Count} cases of `{unionName}`, "
                + $"{string.Join(", ", names.Take(names.Count - 1))} and {names[names.Count - 1]}, and is the type of none of them, "
                + "so nothing picks one";
        }
        return fit switch
        {
            { Fit: ConversionLatticePolicy.CaseFit.Variants.Converted, Cases: [{ Step: Conversion.ToTrait } traitCase] } =>
                $"`{value.Name.Format()}` fills the `{traitCase.Case}` case of `{unionName}` only through its trait, "
                + "and an equality converts neither operand",
            { Fit: not ConversionLatticePolicy.CaseFit.Variants.NoCase, Cases: [var only, ..] }
                when ConversionLattice.IsDeclaredKind(analysis.ResolveBaseType(value)?.Base ?? value, analysis) =>
                $"`{value.Name.Format()}` fills the `{only.Case}` case of `{unionName}`, "
                + "and an equality converts neither operand",
            _ => null,
        };
    }

    private static bool DeclaredBesideBuiltIn(BoundType declared, BoundType builtIn, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(declared)?.Base is { } declaredBase
        && ConversionLattice.IsDeclaredKind(declaredBase, analysis)
        && analysis.DeclarationOf(declaredBase)?.Kind != TypeDeclarationKind.Trait
        && analysis.ResolveBaseType(builtIn)?.Base is { } builtInBase
        && ConversionLattice.IsJudgedBuiltIn(builtInBase);

    private readonly record struct OptionPayload(
        BoundLiteral Literal,
        BoundExpr Payload,
        int Depth,
        BoundType Compared,
        BoundType Element,
        string ElementBase,
        bool Spells,
        bool OnLeft);

    internal static (BoundType Element, string ElementBase)? SpelledOptionPayloadElement(
        BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir) =>
        OptionPayloadLiteral(leftExpr, op, rightExpr, hir) is { } payload
        && (payload.Spells
            || string.Equals(OwnBase(payload.Literal), payload.ElementBase, StringComparison.Ordinal))
            ? (payload.Element, payload.ElementBase)
            : null;

    internal static (BoundExpr Payload, int Depth, string Compared, string Element, string ElementBase, string Range)?
        OptionPayloadOutsideElementRange(
            BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir) =>
        OptionPayloadLiteral(leftExpr, op, rightExpr, hir) is { } payload && payload.Literal.Kind != LiteralKind.String
            ? LiteralOutsideHostRepresentation(payload.ElementBase, payload.Payload, out var range)
                ? (payload.Payload, payload.Depth, payload.Compared.Name.Format(),
                    payload.Element.Name.Head, payload.ElementBase, range)
                : null
            : FoldedPayloadOutsideElementRange(leftExpr, op, rightExpr, hir);

    private static OptionPayload? OptionPayloadLiteral(
        BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir)
    {
        if (!ScalarLiteralOperands.IsTargetTypingOperator(op)) return null;
        if (SomePayload(leftExpr) is { } left && SomePayload(rightExpr) is null)
            return Against(left, rightExpr, onLeft: true);
        if (SomePayload(rightExpr) is { } right && SomePayload(leftExpr) is null)
            return Against(right, leftExpr, onLeft: false);
        return null;

        OptionPayload? Against((BoundLiteral Literal, BoundExpr Payload, int Depth) some, BoundExpr other, bool onLeft)
        {
            if (OperandType(other, hir) is not { } bound)
                return null;
            var analysis = hir.Analysis;
            var element = bound;
            for (var layer = 0; layer < some.Depth; layer++)
            {
                if (analysis.ResolveBaseType(element)?.Base is not
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                        TypeArguments.Count: 1,
                    } option)
                {
                    return null;
                }
                element = option.TypeArguments[0];
            }
            if (analysis.ResolveBaseType(element)?.Base.Name.Head is not { } elementBase)
                return null;
            return new OptionPayload(
                some.Literal, some.Payload, some.Depth, bound, element, elementBase,
                LiteralSpellsBase(some.Literal.Kind, elementBase), onLeft);
        }
    }

    private static (BoundLiteral Literal, BoundExpr Payload, int Depth)? SomePayload(BoundExpr expr)
    {
        if (UnwrapExpr(expr) is not BoundSome some) return null;
        var value = UnwrapExpr(some.Value);
        if (value is BoundSome)
            return SomePayload(value) is { } inner
                ? (inner.Literal, inner.Payload, inner.Depth + 1)
                : null;
        var literal = AsNumericLiteral(value)
            ?? AsStringLiteral(value)
            ?? (value switch
            {
                BoundLiteral { Kind: LiteralKind.HexByte } hex => hex,
                BoundUnary { Operator: "-" } neg
                    when UnwrapExpr(neg.Operand) is BoundLiteral { Kind: LiteralKind.HexByte } hex => hex,
                _ => null,
            });
        return literal is null ? null : (literal, value, 1);
    }

    private static string OwnBase(BoundLiteral literal) =>
        LiteralShapes.DefaultLiteralTypeName(literal.Kind) ?? "";

    private static bool LiteralSpellsBase(LiteralKind kind, string slotBase) => kind switch
    {
        LiteralKind.String => ScalarLiteralConstructors.Names.Contains(slotBase),
        LiteralKind.Integer or LiteralKind.HexByte => ConversionLattice.IsNumeric(slotBase),
        LiteralKind.Decimal => slotBase is "Decimal" or "Rational",
        _ => false,
    };

    private static bool LiteralOutsideHostRepresentation(string terminal, BoundExpr pattern, out string range)
    {
        range = string.Empty;
        var described = string.Empty;

        var node = UnwrapExpr(pattern);
        var negative = false;
        if (node is BoundUnary { Operator: "-" or "+" } u && UnwrapExpr(u.Operand) is BoundLiteral)
        {
            negative = u.Operator == "-";
            node = UnwrapExpr(u.Operand);
        }

        if (node is not BoundLiteral lit || lit.Value is not { Length: > 0 } raw)
            return false;

        switch (Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(terminal))
        {
            case "long":
            {
                var outside = OutsideIntegerBounds(long.MinValue, long.MaxValue);
                range = described;
                return outside;
            }
            case "decimal":
                described = "values with a coefficient below 2^96 and a scale from 0 to 28";
                range = described;
                if (lit.Kind == LiteralKind.Decimal)
                {
                    try { _ = Trulic.Runtime.Rational.ParseExact(raw).ToDecimalExact(); return false; }
                    catch (InvalidOperationException) { return true; }
                    catch (OverflowException) { return true; }
                }
                return OutsideIntegerBounds(
                    new BigInteger(decimal.MinValue), new BigInteger(decimal.MaxValue));
            default:
                return false;
        }

        bool OutsideIntegerBounds(BigInteger lo, BigInteger hi)
        {
            if (described.Length == 0)
                described = $"{lo} to {hi}";
            if (IntegerLiteralValue(lit.Kind, negative, raw) is not { } value)
                return false;
            return value < lo || value > hi;
        }
    }

    private static BigInteger? IntegerLiteralValue(LiteralKind kind, bool negative, string raw)
    {
        BigInteger value;
        if (kind == LiteralKind.HexByte)
        {
            var sign = negative ? -1 : 1;
            if (raw.StartsWith("-", StringComparison.Ordinal))
            {
                sign = -sign;
                raw = raw.Substring(1);
            }
            if (!raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse(
                    "0" + raw.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return null;

            return sign < 0 ? -value : value;
        }
        if (kind == LiteralKind.Integer)
        {
            if (!BigInteger.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return null;
            return negative ? -value : value;
        }
        return null;
    }

    private static (BoundExpr Payload, int Depth, string Compared, string Element, string ElementBase, string Range)?
        FoldedPayloadOutsideElementRange(
            BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir)
    {
        if (!ScalarLiteralOperands.IsTargetTypingOperator(op))
            return null;
        var leftUnwrapped = UnwrapExpr(leftExpr);
        var rightUnwrapped = UnwrapExpr(rightExpr);
        var (some, other) = ArithmeticPayload(leftUnwrapped) is not null && rightUnwrapped is not BoundSome
            ? (leftUnwrapped, rightUnwrapped)
            : ArithmeticPayload(rightUnwrapped) is not null && leftUnwrapped is not BoundSome
                ? (rightUnwrapped, leftUnwrapped)
                : ((BoundExpr?)null, (BoundExpr?)null);
        if (some is null || other is null
            || ArithmeticPayload(some) is not var (payload, depth)
            || FoldWholeNumber(payload) is not { } value
            || OperandType(other, hir) is not { } compared)
        {
            return null;
        }
        var analysis = hir.Analysis;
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
        if (analysis.ResolveBaseType(element)?.Base.Name.Head is not { } elementBase)
            return null;
        (BigInteger Lo, BigInteger Hi)? bounds =
            Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(elementBase) switch
            {
                "long" => (long.MinValue, long.MaxValue),
                "decimal" => (new BigInteger(decimal.MinValue),
                    new BigInteger(decimal.MaxValue)),
                _ => null,
            };
        return bounds is var (lo, hi) && (value < lo || value > hi)
            ? (payload, depth, compared.Name.Format(), element.Name.Head, elementBase, $"{lo} to {hi}")
            : null;

        static (BoundExpr Payload, int Depth)? ArithmeticPayload(BoundExpr operand)
        {
            if (UnwrapExpr(operand) is not BoundSome some)
                return null;
            var inner = UnwrapExpr(some.Value);
            return inner is BoundSome
                ? ArithmeticPayload(inner) is var (nested, depth) ? (nested, depth + 1) : null
                : IsWholeNumberArithmetic(inner) ? (inner, 1) : null;
        }
    }

    private static bool TryWholeNumberLiteral(BoundExpr expr, out BigInteger value)
    {
        value = default;
        var unwrapped = UnwrapExpr(expr);
        if (unwrapped is BoundUnary { Operator: "-" } negative
            && UnwrapExpr(negative.Operand) is BoundLiteral literalOperand
            && TryWholeNumberLiteral(literalOperand, out var magnitude))
        {
            value = -magnitude;
            return true;
        }
        if (unwrapped is BoundLiteral { Kind: LiteralKind.HexByte, Value: var hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            if (hexMagnitude.Length < 3 || !hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            if (hex.StartsWith("-", StringComparison.Ordinal)) value = -value;
            return true;
        }
        return unwrapped is BoundLiteral { Kind: LiteralKind.Integer, Value: var raw }
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static BigInteger? FoldWholeNumber(BoundExpr expr)
    {
        var unwrapped = UnwrapExpr(expr);
        if (TryWholeNumberLiteral(unwrapped, out var literal))
            return literal;
        return unwrapped switch
        {
            BoundUnary { Operator: "-" } neg => -FoldWholeNumber(neg.Operand),
            BoundBinary { Operator: "+" or "-" or "*" } binary
                when FoldWholeNumber(binary.Left) is { } left && FoldWholeNumber(binary.Right) is { } right
                => binary.Operator switch
                {
                    "+" => left + right,
                    "-" => left - right,
                    _ => left * right,
                },
            _ => null,
        };
    }

    private static bool IsWholeNumberArithmetic(BoundExpr expr) =>
        FoldWholeNumber(expr) is not null
        && UnwrapExpr(expr) switch
        {
            BoundBinary => true,
            BoundUnary unary => UnwrapExpr(unary.Operand) is not BoundLiteral,
            _ => false,
        };

    private static string Spelling(BoundExpr payload, int depth)
    {
        var unwrapped = UnwrapExpr(payload);
        var inner = unwrapped switch
        {
            BoundUnary u when UnwrapExpr(u.Operand) is BoundLiteral lit => u.Operator + lit.Value,
            BoundLiteral lit => lit.Value,
            _ => unwrapped.Spelling,
        };
        for (var layer = 0; layer < depth; layer++)
            inner = $"Some({inner})";
        return inner;
    }

    private static void CheckContainerPair(
        BoundExpr leftExpr,
        string op,
        BoundExpr rightExpr,
        SourceLocation location,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        bool row)
    {
        var analysis = hir.Analysis;
        var left = OperandType(leftExpr, hir);
        var right = OperandType(rightExpr, hir);
        if (left is not null && NoneOutsideOption(rightExpr, left, hir) is { } leftNone)
        {
            AddNone(leftNone);
            return;
        }
        if (right is not null && NoneOutsideOption(leftExpr, right, hir) is { } rightNone)
        {
            AddNone(rightNone);
            return;
        }
        var constant = IsComparisonConstant(leftExpr) != IsComparisonConstant(rightExpr);
        if (constant && (left is null || right is null || HasRefusedLiteral(leftExpr, hir) || HasRefusedLiteral(rightExpr, hir)))
            return;
        var mismatch = left is not null && right is not null
            ? ContainerMismatch(left, right, analysis, literals: constant)
            : SyntacticMismatch(leftExpr, rightExpr, hir, position: null);
        if (mismatch is null)
            return;

        var found = mismatch.Value;
        var leftText = left?.Name.Format() ?? DisplayType(leftExpr, hir) ?? found.Left;
        var rightText = right?.Name.Format() ?? DisplayType(rightExpr, hir) ?? found.Right;
        var position = found.Position is null ? "contained types" : found.Position + " types";
        var detail = found.Kinds
            ? $"`{found.Left}` and `{found.Right}` are different containers, and neither converts to the other. "
              + "Compare two values of one type."
            : ConversionLattice.Governs(found.Left, found.Right)
            ? $"Its {found.Position} equality `{found.Left} {op} {found.Right}` is not defined. "
              + $"Bring both {found.Position} values to one type first, then compare."
            : $"Its {position} `{found.Left}` and `{found.Right}` do not have one equality. "
              + $"Bring both {found.Position ?? "contained"} values to one type first, then compare.";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"`{leftText} {op} {rightText}` is not an equality this language defines. {detail}",
            DiagnosticSeverity.Error,
            location));
        return;

        void AddNone(string other)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.MismatchedScalarEquality,
                $"`None` can compare only with an `Option` value. The other operand has type `{other}`.",
                DiagnosticSeverity.Error,
                location));
        }
    }

    private static bool HasRefusedLiteral(BoundExpr value, BoundModule hir) =>
        HirWalk.DescendantsAndSelf(value).Any(node => !node.Synthesized && hir.Facts.HoleAt(node.Syntax) is not null);

    private static ContainerTypeMismatch? SyntacticMismatch(
        BoundExpr left,
        BoundExpr right,
        BoundModule hir,
        string? position)
    {
        left = UnwrapExpr(left);
        right = UnwrapExpr(right);
        if (left is BoundSome leftSome && right is BoundSome rightSome)
            return SyntacticMismatch(leftSome.Value, rightSome.Value, hir, position ?? "payload");
        if (left is BoundList leftList && right is BoundList rightList)
        {
            foreach (var l in leftList.Elements)
                foreach (var r in rightList.Elements)
                    if (SyntacticMismatch(l, r, hir, position ?? "element") is { } mismatch)
                        return mismatch;
            return null;
        }
        if (IsComparisonConstant(left) != IsComparisonConstant(right))
            return null;
        var leftName = DisplayType(left, hir);
        var rightName = DisplayType(right, hir);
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

    private static bool IsComparisonConstant(BoundExpr value) => UnwrapExpr(value) switch
    {
        BoundSome some => IsComparisonConstant(some.Value),
        BoundList list => list.Elements.All(IsComparisonConstant),
        BoundCall { Arguments: [var element, _] } call when IsListRepeat(call) => IsComparisonConstant(element),
        var other => IsConstantExpr(other),
    };

    private static bool IsConstantExpr(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundLiteral => true,
        BoundUnary { Operator: "-" } neg => IsConstantExpr(neg.Operand),
        BoundBinary { Operator: "+" or "-" or "*" } b => IsConstantExpr(b.Left) && IsConstantExpr(b.Right),
        _ => false,
    };

    private static string? DisplayType(BoundExpr value, BoundModule hir)
    {
        var unwrapped = UnwrapExpr(value);
        return unwrapped switch
        {
            BoundLiteral { Kind: LiteralKind.Integer } => "Integer",
            BoundLiteral { Kind: LiteralKind.Decimal } => "Decimal",
            BoundLiteral { Kind: LiteralKind.String } => "String",
            BoundLiteral { Kind: LiteralKind.Boolean } => "Boolean",
            BoundSome some when DisplayType(some.Value, hir) is { } payload => $"Option<{payload}>",
            BoundList { Elements.Length: > 0 } list =>
                list.Elements.Select(element => DisplayType(element, hir)).FirstOrDefault(name => name is not null)
                    is { } element ? $"List<{element}>" : OperandType(unwrapped, hir)?.Name.Format(),
            _ => OperandType(unwrapped, hir)?.Name.Format(),
        };
    }

    private static string? NoneOutsideOption(BoundExpr value, BoundType target, BoundModule hir)
    {
        value = UnwrapExpr(value);
        if (hir.Analysis.ResolveBaseType(target)?.Base is not { } resolved)
            return null;
        if (value is BoundNone)
            return resolved.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }
                ? null
                : resolved.Name.Format();
        if (value is BoundSome some
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            })
        {
            return NoneOutsideOption(some.Value, payload, hir);
        }
        if (value is BoundList list
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var element],
            })
        {
            foreach (var item in list.Elements)
                if (NoneOutsideOption(item, element, hir) is { } mismatch)
                    return mismatch;
        }
        if (value is BoundCall { Arguments: [var repeated, _] } repeat
            && IsListRepeat(repeat)
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var repeatedElement],
            })
        {
            return NoneOutsideOption(repeated, repeatedElement, hir);
        }
        if (value is BoundConditional or BoundMatch or BoundTable)
        {
            foreach (var leaf in BranchLeaves(value))
            {
                if (NoneOutsideOption(leaf, target, hir) is { } mismatch)
                    return mismatch;
            }
        }
        return null;
    }

    private static ContainerTypeMismatch? ContainerMismatch(
        BoundType left, BoundType right, ModuleAnalysis analysis, string? position = null,
        List<(BoundType Left, BoundType Right)>? seen = null, bool literals = false)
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
                    l.TypeArguments[argument], r.TypeArguments[argument], analysis, position ?? part, seen, literals);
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
            if (literals && !kinds && (position is null || LiteralSpells(leftName, rightName) || LiteralSpells(rightName, leftName)))
                return null;
            if (ConversionLattice.Governs(leftName, rightName))
                return ConversionLattice.EqualityAccepts(leftName, rightName)
                    ? null
                    : new ContainerTypeMismatch(leftName, rightName, position);
            if (position is not null)
                return new ContainerTypeMismatch(l.Name.Format(), r.Name.Format(), position);
            if (kinds)
                return new ContainerTypeMismatch(leftName, rightName, null, Kinds: true);
        }
        return null;
    }

    /// <summary>Whether a literal of type <paramref name="literal"/> can take the type <paramref name="slot"/>. What
    /// another analyzer says about its value stays there.</summary>
    private static bool LiteralSpells(string literal, string slot) =>
        ConversionLattice.IsNumeric(literal) && ConversionLattice.IsNumeric(slot)
        || literal == "String" && ScalarLiteralConstructors.Names.Contains(slot);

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
        BoundExpr leftExpr, string op, BoundExpr rightExpr, SourceLocation location, BoundModule hir,
        List<Diagnostic> diagnostics)
    {
        leftExpr = UnwrapExpr(leftExpr);
        rightExpr = UnwrapExpr(rightExpr);
        var left = Operand(leftExpr);
        var right = Operand(rightExpr);
        if (left is null || right is null) return;
        var leftAggregate = HirReader.IsAggregateName(left);
        if (leftAggregate == HirReader.IsAggregateName(right)) return;
        var scalar = leftAggregate ? right : left;
        if (!ConversionLattice.Governs(scalar, scalar)) return;

        left = AliasName(leftExpr) ?? left;
        right = AliasName(rightExpr) ?? right;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"{TypeProse.Operation(op, left, right)} is not an equality this language "
            + "defines. " + TypeProse.Capitalised(TypeProse.EqualityRemedy(left, right)) + ".",
            DiagnosticSeverity.Error,
            location));

        string? AliasName(BoundExpr operand) =>
            OperandType(operand, hir) is { Identity: BoundTypeIdentity.Declared } bound
            && NameHere(bound, operand.Location, hir.Analysis) is { } name
            && hir.Analysis.IsAliasName(name)
                ? name
                : null;

        string? Operand(BoundExpr operand) => operand switch
        {
            BoundLiteral { Kind: LiteralKind.String } => "String",
            BoundLiteral { Kind: LiteralKind.Integer } => "Integer",
            BoundLiteral { Kind: LiteralKind.Decimal } => "Decimal",
            BoundLiteral { Kind: LiteralKind.Boolean } => "Boolean",
            _ => ArithmeticOperand(operand, hir),
        };
    }

    // HIR typing, fact, and root helpers
    private static BoundExpr UnwrapExpr(BoundExpr expr)
    {
        while (true)
        {
            expr = HirBinder.Unwrap(expr);
            if (expr is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner })
                expr = inner;
            else
                return expr;
        }
    }

    private static BoundType? OperandType(BoundExpr expr, BoundModule hir)
    {
        var unwrapped = UnwrapExpr(expr);
        if (unwrapped.Type is { } direct)
            return direct;
        if (unwrapped is BoundFieldReference { WrittenWithSelf: true, Name: var fieldName })
            return SelfFieldType([fieldName], unwrapped, hir);
        if (unwrapped is BoundPath { Parts.Length: >= 2 } selfPath && selfPath.Parts[0] == "self")
            return SelfFieldType([.. selfPath.Parts.Skip(1)], unwrapped, hir);
        if (unwrapped is BoundMemberAccess member && OperandType(member.Object, hir) is { } objectType)
            return hir.MemberTypeOf(objectType, member.Member);
        return null;
    }

    private static BoundType? SelfFieldType(IReadOnlyList<string> path, BoundNode at, BoundModule hir)
    {
        var scope = hir.ScopeAt(at);
        if (scope is null || scope.Types.ContainsKey("self") || scope.BoundTypes.ContainsKey("self"))
            return null;
        var current = scope.BoundTypes.TryGetValue(path[0], out var bound) ? bound
            : scope.Types.TryGetValue(path[0], out var written) ? hir.Analysis.BindType(written)
            : null;
        for (var i = 1; i < path.Count && current is not null; i++)
            current = hir.MemberTypeOf(current, path[i]);
        return current;
    }

    private static string? BaseTypeOf(BoundExpr expr, BoundModule hir)
    {
        var unwrapped = UnwrapExpr(expr);
        if (OperandType(unwrapped, hir) is not { } bound
            || hir.Analysis.ResolveBaseType(bound)?.Base is not { } baseType)
            return null;
        return NameHere(baseType, unwrapped.Location, hir.Analysis);
    }

    private static string? NameHere(BoundType type, SourceLocation location, ModuleAnalysis analysis) =>
        HirReader.ScopeName(type) is { Length: > 0 } name
        && analysis.BindType(WrittenType.Simple(name, location)) is { } here
        && here.Identity == type.Identity
            ? name
            : null;

    private static string? ArithmeticOperand(BoundExpr operand, BoundModule hir) =>
        (OperandType(operand, hir) is { } bound ? HirReader.AggregateName(bound, hir.Analysis) : null)
        ?? BaseTypeOf(operand, hir);

    private static (string? Left, string? Right) OperandBaseTypes(
        BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir)
    {
        var left = BaseTypeOf(leftExpr, hir);
        var right = BaseTypeOf(rightExpr, hir);
        if (!ScalarLiteralOperands.IsTargetTypingOperator(op))
            return (left, right);

        if (AsStringLiteral(leftExpr) is not null && AsStringLiteral(rightExpr) is null
            && TargetTypedString(right) is { } leftStrType)
            return (leftStrType, right);
        if (AsStringLiteral(rightExpr) is not null && AsStringLiteral(leftExpr) is null
            && TargetTypedString(left) is { } rightStrType)
            return (left, rightStrType);

        if (AsNumericLiteral(leftExpr) is { } leftNum && AsNumericLiteral(rightExpr) is null
            && TargetTypedNumeric(leftNum, right) is { } leftNumType)
            return (leftNumType, right);
        if (AsNumericLiteral(rightExpr) is { } rightNum && AsNumericLiteral(leftExpr) is null
            && TargetTypedNumeric(rightNum, left) is { } rightNumType)
            return (left, rightNumType);

        if (OptionPayloadLiteral(leftExpr, op, rightExpr, hir) is { } payload)
        {
            var literalBase = payload.Spells ? payload.ElementBase : OwnBase(payload.Literal);
            return payload.OnLeft
                ? (literalBase, payload.ElementBase)
                : (payload.ElementBase, literalBase);
        }

        return (left, right);
    }

    private static BoundLiteral? AsStringLiteral(BoundExpr expr) =>
        UnwrapExpr(expr) is BoundLiteral { Kind: LiteralKind.String } lit ? lit : null;

    private static BoundLiteral? AsNumericLiteral(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit => lit,
        BoundUnary { Operator: "-" } neg
            when UnwrapExpr(neg.Operand) is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit => lit,
        _ => null,
    };

    private static string? TargetTypedString(string? otherBase) =>
        otherBase is not null && ScalarLiteralConstructors.Names.Contains(otherBase) ? otherBase : null;

    private static string? TargetTypedNumeric(BoundLiteral literal, string? otherBase) =>
        otherBase is not null && ConversionLattice.IsNumeric(otherBase)
        && ConversionLattice.NumericJoin(OwnBase(literal), otherBase) is { } common
            ? common
            : null;

    private static bool HasChildSiblingRefusal(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.HasChildSiblingRefusal(expr.Syntax, hir.Analysis);

    private static bool HasSiblingRefusalBelow(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.HasSiblingRefusalBelow(expr.Syntax, hir.Analysis);

    private static bool HasDisagreementsBelow(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.DisagreementsBelow(expr.Syntax).Count > 0;

    private static bool HasJoinOrDisagreementSiblingRefusal(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized
        && (hir.Facts.JoinAt(expr.Syntax)?.RefusedSiblings == true
            || hir.Facts.DisagreementsBelow(expr.Syntax).Any(
                disagreement => hir.Facts.JoinAt(disagreement.Branch)?.RefusedSiblings == true));

    private static IEnumerable<BoundNode> ExpressionRoots(BoundModule hir)
    {
        foreach (var root in hir.DeclarationTagArguments())
            yield return root;
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body)
                        yield return body;
                    foreach (var check in fn.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in row.Roots(wholeRecord: false))
                                yield return root;
                    foreach (var forall in fn.Forall)
                        foreach (var root in ForallRoots(forall, wholeRecord: false))
                            yield return root;
                    break;

                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionExpressionRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return field.Value;
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionExpressionRoots(unionTransitions))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in row.Roots(wholeRecord: false))
                                yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionExpressionRoots(BoundTransitions transitions)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return field.Value;

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return root;
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return root;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return root;
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return otherwise;
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in row.Roots(transitions.WholeRecord))
                    yield return root;

        foreach (var forall in transitions.Forall)
            foreach (var root in ForallRoots(forall, transitions.WholeRecord))
                yield return root;
    }

    private static IEnumerable<BoundNode> ArrowRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard)
            yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target)
            yield return target;
        foreach (var value in arrow.WrittenValues) yield return value;
    }

    private static IEnumerable<BoundNode> ForallRoots(BoundForall forall, bool wholeRecord)
    {
        if (forall.Where is { } where)
            yield return where;
        foreach (var row in forall.Rows)
            foreach (var root in row.Roots(wholeRecord))
                yield return root;
    }

}
