using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Naming.TypeMappingPolicy;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal sealed record OrderabilityResult(bool IsOrderable, string? Reason)
{
    public static readonly OrderabilityResult Orderable = new(true, null);
}

internal static class Orderability
{
    public static OrderabilityResult Of(BoundType type, ModuleAnalysis analysis) =>
        Of(type, analysis, analysis.VariantInjectionScope(),
            new HashSet<string>(StringComparer.Ordinal), classifyArguments: false);

    private static OrderabilityResult Of(
        BoundType type, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope,
        HashSet<string> visiting, bool classifyArguments)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter unresolvedParameter)
            return new(false, $"type parameter `{unresolvedParameter.Name}` has no ordering constraint");
        var resolved = analysis.ResolveBaseType(type)?.Base;
        if (resolved is null)
            return new(false, $"`{type.Name.Format()}` cannot be resolved");
        if (resolved.Identity is BoundTypeIdentity.BuiltIn builtIn)
        {
            return TypeMappingPolicyFunctions.IsOrderable(builtIn.Name)
                ? OrderabilityResult.Orderable
                : new(false, builtIn.Name == MapEntry.TypeName
                    ? "an entry is not orderable"
                    : $"`{builtIn.Name}` is not orderable");
        }
        var visitKey = VisitKey(resolved, analysis, injectionScope, classifyArguments);
        if (!visiting.Add(visitKey))
            return OrderabilityResult.Orderable;
        var declaration = analysis.DeclarationOf(resolved);
        if (declaration is null)
            return new(false, $"`{resolved.Name.Format()}` cannot be resolved");
        var result = declaration.Declaration switch
        {
            ShapeDeclarationSyntax shape => Fields(shape.Fields, shape.TypeParams, "field", resolved, analysis, injectionScope, visiting, classifyArguments),
            UnionDeclarationSyntax or ErrorDeclarationSyntax => analysis.VariantDomainOf(resolved, injectionScope) is { } domain
                ? Variants(domain.EffectiveVariants, domain.TypeParameters, resolved, analysis, injectionScope, visiting, classifyArguments)
                : new(false, $"`{resolved.Name.Format()}` has no variant domain"),
            EnumDeclarationSyntax => new(false, $"enum `{resolved.Name.Format()}` is not orderable"),
            EntityDeclarationSyntax => new(false, $"entity `{resolved.Name.Format()}` is not orderable"),
            TraitDeclarationSyntax => new(false, $"trait `{resolved.Name.Format()}` is not orderable"),
            _ => new(false, $"`{resolved.Name.Format()}` is not orderable"),
        };
        visiting.Remove(visitKey);
        return result;
    }

    private static string VisitKey(
        BoundType type, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, bool classifyArguments)
    {
        var arguments = classifyArguments
            ? type.TypeArguments.Select(a => a.Identity.ToString())
            : type.TypeArguments.Select(a =>
                Of(a, analysis, injectionScope, new HashSet<string>(StringComparer.Ordinal), classifyArguments: true).IsOrderable
                    ? "orderable" : "unorderable");
        return $"{type.Identity}|{string.Join(",", arguments)}";
    }

    private static OrderabilityResult Variants(
        IReadOnlyList<VariantCase> variants, IReadOnlyList<string> typeParameters, BoundType owner,
        ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, HashSet<string> visiting, bool classifyArguments)
    {
        foreach (var variant in variants)
        {
            var result = Fields(variant.Fields, typeParameters, $"variant `{variant.Name}` field", owner,
                analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable) return result;
        }
        return OrderabilityResult.Orderable;
    }

    private static OrderabilityResult Fields(
        IReadOnlyList<FieldDeclarationSyntax> fields, IReadOnlyList<string> typeParameters, string label, BoundType owner,
        ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, HashSet<string> visiting, bool classifyArguments)
    {
        var substitutions = typeParameters
            .Select((name, index) => (name, type: index < owner.TypeArguments.Count ? owner.TypeArguments[index] : null))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var fieldName = field.Name ?? "";
            if (field.Type is not { } written)
                return new(false, $"{label} `{fieldName}` has unresolved type ``");
            var bound = analysis.BindType(written);
            if (bound is null)
                return new(false, $"{label} `{fieldName}` has unresolved type `{written.Format()}`");
            bound = Substitute(bound, substitutions);
            var result = Of(bound, analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable)
                return new(false, $"{label} `{fieldName}` has type `{bound.Name.Format()}`, and {result.Reason}");
        }
        return OrderabilityResult.Orderable;
    }

    private static OrderabilityResult Fields(
        IReadOnlyList<VariantField> fields, IReadOnlyList<string> typeParameters, string label, BoundType owner,
        ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, HashSet<string> visiting, bool classifyArguments)
    {
        var substitutions = typeParameters
            .Select((name, index) => (name, type: index < owner.TypeArguments.Count ? owner.TypeArguments[index] : null))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var bound = analysis.BindType(field.Type);
            if (bound is null)
                return new(false, $"{label} `{field.Name}` has unresolved type `{field.Type.Format()}`");
            bound = Substitute(bound, substitutions);
            var result = Of(bound, analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable)
                return new(false, $"{label} `{field.Name}` has type `{bound.Name.Format()}`, and {result.Reason}");
        }
        return OrderabilityResult.Orderable;
    }

    private static BoundType Substitute(BoundType type, IReadOnlyDictionary<string, BoundType?> substitutions)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter parameter
            && substitutions.TryGetValue(parameter.Name, out var replacement) && replacement is not null)
            return replacement;
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments.Select(a => Substitute(a, substitutions)).ToList();
        return BoundTypeOrigins.Derived(BoundType.Made(type.Name.Head, type.Identity, arguments, type.Location), type);
    }
}

/// <summary>
/// Unified single-pass analyzer for arithmetic, temporal arithmetic, implicit rendering,
/// ordering/orderability, verify-row comparisons, and trait operand equality.
/// </summary>
internal static class OperatorAnalyzer
{
    private static readonly HashSet<string> ArithmeticAndOrderingOps =
        new(StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    private static readonly HashSet<string> StringLiteralScalars =
        new(HostTypeMapping.StringLiteralScalarNames, StringComparer.Ordinal);

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable? table, ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        return Analyze(HirBinder.BindOver(module, analysis), checkTraitEquality: table is not null);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir) =>
        Analyze(hir, checkTraitEquality: true);

    private static List<Diagnostic> Analyze(BoundModule hir, bool checkTraitEquality)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        var diagnostics = new List<Diagnostic>();
        CheckMapTypes(hir, diagnostics);
        CheckSorts(hir, diagnostics);
        CheckExpressions(hir, diagnostics);
        CheckClaimRowComparisons(hir, diagnostics);
        if (checkTraitEquality)
            CheckTraitEquality(hir, diagnostics);
        return diagnostics;
    }

    private static void CheckExpressions(BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRoots(hir, includeForallAndTags: true))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                switch (node)
                {
                    case BoundBinary binary when ArithmeticAndOrderingOps.Contains(binary.Operator):
                    {
                        var op = binary.Operator;
                        var (left, right) = ArithmeticOperands(binary, hir);
                        if (op == "+")
                            CheckImplicitRendering(binary.Location, left, right, diagnostics);
                        CheckTemporalPair(op, left, right, binary.Location, diagnostics);
                        CheckScalarPair(op, left, right, binary.Location, diagnostics);
                        if (HirReader.IsOrderingOperator(op)
                            && RelationRefusal(binary.Left, op, binary.Right, binary.Location, binary.End, hir) is { } refusal)
                        {
                            diagnostics.Add(refusal);
                        }
                        break;
                    }
                    case BoundUnary { Operator: "-" } unary:
                        CheckTemporalNegation(unary, hir, diagnostics);
                        CheckScalarNegation(unary, hir, diagnostics);
                        break;
                    case BoundRounded rounded:
                        CheckTemporalRounded(rounded, hir, diagnostics);
                        CheckScalarRounded(rounded, hir, diagnostics);
                        break;
                }
            }
        }
    }

    private static void CheckImplicitRendering(
        SourceLocation location, string? left, string? right, List<Diagnostic> diagnostics)
    {
        if (left is null || right is null) return;
        var leftIsText = string.Equals(left, "String", StringComparison.Ordinal);
        var rightIsText = string.Equals(right, "String", StringComparison.Ordinal);
        if (leftIsText == rightIsText) return;
        var rendered = leftIsText ? right : left;
        var operation = MapEntry.DescribeName(rendered) is { } entry
            ? $"`+` over a `String` and {entry} renders it"
            : $"`String + {rendered}` renders the `{rendered}`";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ImplicitRendering,
            $"{operation} with a format the domain never chose. " +
            "The emitted concatenation calls the host's `ToString()` under the ambient culture, so " +
            "one value produces different text on different machines. Concatenate `String` with " +
            "`String`, and state the format where the text is built.",
            DiagnosticSeverity.Error,
            location));
    }

    private static void CheckClaimRowComparisons(BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var fn in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            var successType = hir.SuccessTypeOf(fn);
            foreach (var block in fn.Verify)
                CheckRows(block.Rows, successType, hir, diagnostics);
            foreach (var block in fn.Forall)
                CheckRows(block.Rows, successType, hir, diagnostics);
        }
    }

    private static void CheckRows(
        ImmutableArray<BoundVerifyRow> rows, BoundType? successType, BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var row in rows)
        {
            var expected = row.Expectation;
            if (!HirReader.IsOrderingOperator(expected.Comparison)) continue;
            if (expected.Equality is not { } rightExpr) continue;
            var leftExpr = new BoundIt(Synthesis.NoSyntax, successType, null)
            {
                Synthesized = true,
                SynthesizedAt = row.Location,
            };
            var (left, right) = OperandBaseTypes(leftExpr, expected.Comparison, rightExpr, hir);
            CheckTemporalPair(expected.Comparison, left, right, row.Location, diagnostics);
            CheckScalarPair(expected.Comparison, left, right, row.Location, diagnostics);
            if (RelationRefusal(leftExpr, expected.Comparison, rightExpr, row.Location, end: null, hir) is { } refusal)
                diagnostics.Add(refusal);
        }
    }

    private static void CheckTraitEquality(BoundModule hir, List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        foreach (var root in CodeRoots(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is not BoundBinary { Operator: "==" or "!=" } binary) continue;
                var trait = TypedTrait(binary.Left, analysis) ?? TypedTrait(binary.Right, analysis);
                if (trait is not null)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitOperandEquality, TraitMessage(binary.Operator, trait), DiagnosticSeverity.Error, binary.Location));
            }
        }
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl func:
                    if (hir.SuccessTypeOf(func) is { } successType
                        && analysis.DeclarationOf(successType)?.Kind == TypeDeclarationKind.Trait)
                    {
                        var success = func.SuccessType.Head;
                        foreach (var block in func.Verify) CheckTraitAssertions(success, block.Rows, diagnostics);
                        foreach (var block in func.Forall) CheckTraitAssertions(success, block.Rows, diagnostics);
                    }
                    break;
                case BoundTypeAliasDecl alias:
                    if (alias.Base.Type is { } baseType
                        && analysis.DeclarationOf(baseType)?.Kind == TypeDeclarationKind.Trait)
                    {
                        foreach (var block in alias.Verify) CheckTraitAssertions(alias.Base.Head, block.Rows, diagnostics);
                    }
                    break;
            }
        }
    }

    private static void CheckTraitAssertions(
        string successType, ImmutableArray<BoundVerifyRow> rows, List<Diagnostic> diagnostics)
    {
        foreach (var row in rows)
        {
            var expected = row.Expectation;
            if (expected.Equality is null || expected.Comparison is not ("==" or "!=")) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TraitOperandEquality, TraitMessage(expected.Comparison, successType), DiagnosticSeverity.Error, row.Location));
        }
    }

    private static string TraitMessage(string op, string trait) =>
        $"operator `{op}` is not defined on trait-typed operand (trait `{trait}`) — " +
        "a trait is a structural view with no declared equality, so `==`/`!=` would fall back to " +
        "reference equality. Compare the implementing declaration (the shape or entity) instead";

    private static string? TypedTrait(BoundExpr operand, ModuleAnalysis analysis) =>
        UnwrapExpr(operand).Type is { } type
        && analysis.ResolvedDeclarationOf(type)?.Declaration is TraitDeclarationSyntax trait ? trait.Name : null;

    // Scalar arithmetic
    private static void CheckScalarPair(string op, string? left, string? right, SourceLocation location, List<Diagnostic> diagnostics)
    {
        if (HirReader.ClassifyScalarArithmetic(op, left, right) is { Governed: true, Result: null })
            diagnostics.Add(RefuseScalar(TypeProse.Operation(op, left!, right!), ScalarRemedy(op, left!, right!), location));
        if (!HirReader.IsOrderingOperator(op) || (left is not null && right is not null)) return;
        var known = left ?? right;
        if (known is not null && HirReader.ClassifyScalarArithmetic(op, known, known) is { Governed: true, Result: null })
            diagnostics.Add(RefuseScalar($"`{op}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", ScalarRemedy(op, known, known), location));
    }

    private static void CheckScalarNegation(BoundUnary node, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var operand = ArithmeticOperand(node.Operand, hir);
        if (!HirReader.IsGovernedNonNumeric(operand)) return;
        diagnostics.Add(RefuseScalar(
            TypeProse.Negation(operand!),
            HirReader.IsAggregateName(operand)
                ? $"`-` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no sign to flip",
            node.Location));
    }

    private static void CheckScalarRounded(BoundRounded node, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var operand = ArithmeticOperand(node.Operand, hir);
        if (HirReader.IsGovernedNonNumeric(operand)
            || (operand is not null && !ConversionLattice.IsNumeric(operand) && !Rounding.IsWholeNumberBase(operand)
                && !TemporalArithmetic.IsTemporalBase(operand)))
        {
            diagnostics.Add(RefuseScalar(
                $"`{RoundingSuffix(node)}` over {TypeProse.Describe(operand!)}",
                HirReader.IsAggregateName(operand)
                    ? $"`rounded` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                    : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no value to round",
                node.Location));
        }
    }

    private static string RoundingSuffix(BoundRounded rounded) =>
        rounded.Increment is not null && UnwrapExpr(rounded.Increment) is BoundLiteral literal
            ? $"rounded {rounded.Mode} by {literal.Value}"
            : $"rounded {rounded.Mode} to {rounded.DecimalPlaces}";

    private static Diagnostic RefuseScalar(string operation, string remedy, SourceLocation location) =>
        new(DiagnosticCodes.UndefinedScalarArithmetic, $"{operation} is not an operation this language defines. {remedy}.", DiagnosticSeverity.Error, location);

    private static string ScalarRemedy(string op, string left, string right)
    {
        if (HirReader.IsAggregateName(left) || HirReader.IsAggregateName(right))
            return $"`{op}` takes scalar operands, and {MapEntry.SpellName(HirReader.IsAggregateName(left) ? left : right)} is not one";
        var leftNumber = ConversionLattice.IsNumeric(left);
        var rightNumber = ConversionLattice.IsNumeric(right);
        if (left == "String" && right == "String")
            return $"Two `String` values join with `+` and order against each other; this language defines no `{op}` over them";
        if (leftNumber != rightNumber)
        {
            var (number, other) = leftNumber ? (left, right) : (right, left);
            return $"{TypeProse.DescribeCapitalised(other)} is not a quantity, so it does not combine with {TypeProse.Describe(number)}. {Carries(other)}";
        }
        return string.Equals(left, right, StringComparison.Ordinal)
            ? $"{TypeProse.DescribeCapitalised(left)} is not a quantity. {Carries(left)}"
            : $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} are not quantities, and this language defines no operator between them";
    }

    private static string Carries(string name) => name switch
    {
        "String" => "A `String` joins with another `String` through `+`, orders against one, and compares with `==` and `!=`",
        "Uuid" => "A `Uuid` is an identifier: it compares with `==` and `!=`, and an identifier has no order",
        _ => $"{TypeProse.DescribeCapitalised(name)} compares with `==` and `!=` and nothing else",
    };

    // Temporal arithmetic
    private static void CheckTemporalPair(
        string op, string? left, string? right, SourceLocation location, List<Diagnostic> diagnostics)
    {
        var fit = TemporalArithmetic.Classify(op, left, right);
        if (!fit.IsTemporal || fit.Result is not null)
        {
            if (!HirReader.IsOrderingOperator(op) || (left is not null && right is not null)) return;
            var known = left ?? right;
            if (known is not null && TemporalArithmetic.Classify(op, known, known) is { IsTemporal: true, Result: null })
                diagnostics.Add(RefuseTemporal($"`{op}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", TemporalRemedy(op, known, known), location));
            return;
        }
        diagnostics.Add(RefuseTemporal(TypeProse.Operation(op, left!, right!), TemporalRemedy(op, left!, right!), location));
    }

    private static void CheckTemporalNegation(BoundUnary node, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var operand = BaseTypeOf(node.Operand, hir);
        if (!TemporalArithmetic.IsTemporalBase(operand)) return;
        var remedy = operand switch
        {
            "Instant" => "an instant has no negation. Subtract two instants for the window between them",
            "Duration" => "a window is not signed here. Subtract the shorter `Duration` from the longer one",
            "Date" => "a `Date` is a calendar label rather than a quantity, so it has no sign to flip. Count days between two `Date` values with `a.daysUntil(b)`",
            _ => $"a `{operand}` is a calendar label rather than a quantity, so it has no sign to flip. Subtract two `Instant` values for the window between two points on the timeline",
        };
        diagnostics.Add(RefuseTemporal($"`-{operand}`", remedy, node.Location));
    }

    private static void CheckTemporalRounded(BoundRounded node, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var operand = BaseTypeOf(node.Operand, hir);
        if (!TemporalArithmetic.IsTemporalBase(operand)) return;
        diagnostics.Add(RefuseTemporal($"`{RoundingSuffix(node)}` over a `{operand}`", $"a `{operand}` is not a number, so it has no decimal places to round", node.Location));
    }

    private static Diagnostic RefuseTemporal(string operation, string remedy, SourceLocation location) =>
        new(DiagnosticCodes.UndefinedTemporalArithmetic, $"{operation} is not an operation this language defines. {TypeProse.Capitalised(remedy)}.", DiagnosticSeverity.Error, location);

    private const string CalendarShiftAdvice =
        "a `CalendarDuration`, and it shifts through a member rather than an operator because "
        + "\"31 January plus one month\" is a policy: write `a.plus(span)` to refuse the day the "
        + "shifted month does not have, or `a.plusClamping(span)` to take it back to the last day it does";

    private static bool IsCivil(string baseType) => baseType is "Date" or "Time" or "LocalDateTime";

    private static string TemporalRemedy(string op, string left, string right) => (op, left, right) switch
    {
        ("+", "Duration", "Instant") => "An instant carries the window, not the other way round — write `Instant + Duration`",
        ("-", "Duration", "Instant") => "Subtracting an instant from a window denotes nothing — write `Instant - Duration` for the earlier instant, or `Instant - Instant` for the window between two",
        ("+" or "-", "Instant", "Instant") => "Two instants subtract to the `Duration` between them; they do not add",
        ("-", "Date", "Date") => "Two calendar days count the days between them — write `a.daysUntil(b)` for the count, which is total and exact",
        ("-", "Time", "Time") => "A `Time` is a clock reading with no date, so the window between two of them is not a fixed number of ticks. Subtract two `Instant` values for the window between them",
        ("-", "LocalDateTime", "LocalDateTime") => "A `LocalDateTime` carries no zone, so the window between two of them depends on a zone nobody wrote. Subtract two `Instant` values for the window between them",
        ("+" or "-", "Date" or "LocalDateTime", "CalendarDuration") => TypeProse.DescribeCapitalised(left) + " shifts by " + CalendarShiftAdvice,
        ("+" or "-", "CalendarDuration", "Date" or "LocalDateTime") => "The label carries the shift, not the other way round — a `" + right + "` shifts by " + CalendarShiftAdvice,
        ("<" or "<=" or ">" or ">=", "CalendarDuration", "CalendarDuration") => "One month and thirty days agree on no date, so two `CalendarDuration` values do not order. No comparison of two spans holds for every label they shift",
        ("+" or "-" or "*" or "/" or "%", _, _) when left is "CalendarDuration" || right is "CalendarDuration" => CalendarSpanRemedy(op, left, right),
        ("*" or "/" or "%", _, _) when IsCivil(left) || IsCivil(right) => $"{TypeProse.DescribeCapitalised(IsCivil(left) ? left : right)} is a position rather than a quantity, and a position does not scale. Scale a `Duration` by a whole count instead",
        ("+" or "-", _, _) when IsCivil(left) || IsCivil(right) => CivilShiftRemedy(IsCivil(left) ? left : right, IsCivil(left) ? right : left),
        ("*", "Duration", _) or ("*", _, "Duration") => "A window scales by a whole count — write `Duration * Integer`, or `Integer * Duration`",
        ("*" or "/" or "%", "Instant", _) or ("*" or "/" or "%", _, "Instant") => "An instant is a point on the timeline and it does not scale. Subtract two instants for the window between them",
        ("/" or "%", _, _) => "Dividing a window needs a rounding rule this language does not define. Multiply a window by a whole count instead",
        ("<" or "<=" or ">" or ">=", _, _) => TemporalComparisonRemedy(left, right),
        _ => "The defined operations are `Instant + Duration`, `Instant - Duration`, `Duration + Duration`, `Duration - Duration`, `Instant - Instant` and `Duration * Integer`",
    };

    private static string CalendarSpanRemedy(string op, string left, string right)
    {
        var other = string.Equals(left, "CalendarDuration", StringComparison.Ordinal) ? right : left;
        if (string.Equals(other, "Time", StringComparison.Ordinal))
            return "A `Time` is a clock reading with no calendar, so a `CalendarDuration` does not shift it. A `Date` and a `LocalDateTime` carry the calendar a span moves";
        if (op is "*" or "/" or "%")
            return "A calendar span does not scale, because a month is not a fixed number of days. State the span you mean with `CalendarDuration.Months(n)`, or with `CalendarDuration.Of(years, months, days)`";
        if (string.Equals(other, "CalendarDuration", StringComparison.Ordinal))
            return "Two calendar spans do not combine: one month and thirty days agree on no date. State the span you mean with `CalendarDuration.Of(years, months, days)`";
        return $"A `CalendarDuration` is a span of calendar months and days, and {TypeProse.Describe(other)} is not something it combines with. A span shifts a calendar label, through `a.plus(span)` or `a.plusClamping(span)`";
    }

    private static string CivilShiftRemedy(string civil, string other)
    {
        if (string.Equals(other, "Duration", StringComparison.Ordinal))
        {
            return civil switch
            {
                "LocalDateTime" => "A `LocalDateTime` is not on the timeline, so an exact window does not shift it. Convert the label with `.at(zone)` — or `.atEarlier(zone)` / `.atLater(zone)` — and add the `Duration` to that `Instant`. Month and day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`",
                "Date" => "A `Date` is not on the timeline, so an exact window does not shift it. Add the `Duration` to an `Instant` instead — this language defines no conversion up from a `Date`. Month and day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`",
                _ => $"{TypeProse.DescribeCapitalised(civil)} is not on the timeline, so an exact window does not shift it. Add the `Duration` to an `Instant` instead — this language defines no conversion up from a `{civil}`",
            };
        }
        if (IsCivil(other) || string.Equals(other, "Instant", StringComparison.Ordinal))
            return $"{TypeProse.DescribeCapitalised(civil)} and {TypeProse.Describe(other)} are positions rather than quantities, and this language defines no arithmetic over two of them. Subtract two `Instant` values for the window between two points on the timeline";
        if (ConversionLattice.IsNumeric(other))
        {
            return string.Equals(civil, "Date", StringComparison.Ordinal)
                ? "A `Date` does not shift by a bare number — \"31 January plus one month\" has no day count. Count days between two `Date` values with `a.daysUntil(b)`; shifting one is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`"
                : $"{TypeProse.DescribeCapitalised(civil)} does not shift by a bare number, and this language defines no operation over the two";
        }
        return $"{TypeProse.DescribeCapitalised(civil)} is a calendar label and {TypeProse.Describe(other)} is not a quantity it shifts by. This language defines no operation over the two";
    }

    private static string TemporalComparisonRemedy(string left, string right)
    {
        var leftTemporal = TemporalArithmetic.IsTemporalBase(left);
        if (leftTemporal && TemporalArithmetic.IsTemporalBase(right))
            return $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} are not on one scale. Compare two `{left}` values, or two `{right}` values";
        var (temporal, other) = leftTemporal ? (left, right) : (right, left);
        return $"{TypeProse.DescribeCapitalised(temporal)} and {TypeProse.Describe(other)} are not on one scale. Compare two `{temporal}` values";
    }

    // Orderability
    private static Diagnostic? RelationRefusal(
        BoundExpr leftExpr, string op, BoundExpr rightExpr, SourceLocation location, SourceLocation? end, BoundModule hir)
    {
        var analysis = hir.Analysis;
        if (JudgeOptionOrdering(leftExpr, rightExpr, hir) is { } judgement)
        {
            return judgement.Reason is { } reason
                ? SpanDiag(DiagnosticCodes.NonScalarRelationalOperand,
                    $"`{op}` orders two `Option` values only when they hold one payload type that orders. {TypeProse.Capitalised(judgement.Left)} and {judgement.Right} do not: {reason}.",
                    location, end)
                : null;
        }
        var left = OperandType(leftExpr, hir);
        var right = OperandType(rightExpr, hir);
        if (left is null || right is null) return null;
        if (IsScalar(left, analysis) && IsScalar(right, analysis)) return null;
        return SpanDiag(DiagnosticCodes.NonScalarRelationalOperand,
            $"`{op}` requires scalar operands. {TypeProse.Capitalised(MapEntry.Spell(left))} and {MapEntry.Spell(right)} are not a scalar pair.",
            location, end);
    }

    private static OptionOrdering.Judgement? JudgeOptionOrdering(
        BoundExpr left, BoundExpr right, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var leftUnwrapped = UnwrapExpr(left);
        var rightUnwrapped = UnwrapExpr(right);
        var leftType = OperandType(leftUnwrapped, hir);
        var rightType = OperandType(rightUnwrapped, hir);
        var leftConstant = leftType is null && IsOptionConstant(leftUnwrapped);
        var rightConstant = rightType is null && IsOptionConstant(rightUnwrapped);
        if (!leftConstant && !rightConstant && !OptionOrdering.IsOption(leftType, analysis) && !OptionOrdering.IsOption(rightType, analysis))
            return null;

        if (leftConstant && rightConstant)
        {
            leftType = OptionConstantType(leftUnwrapped, hir);
            rightType = OptionConstantType(rightUnwrapped, hir);
            if (leftType is null && rightType is null)
                return Refuse("neither operand has a payload type");
            leftConstant = leftType is null;
            rightConstant = rightType is null;
        }

        if (leftConstant || rightConstant)
        {
            var typed = leftConstant ? rightType : leftType;
            var constant = leftConstant ? leftUnwrapped : rightUnwrapped;
            if (typed is null)
                return Refuse("neither operand has a payload type");
            if (!OptionOrdering.IsOption(typed, analysis))
                return Refuse("an `Option` orders only against an `Option`");
            if (!OptionConstantFits(constant, typed, hir))
                return Refuse($"`{constant.Spelling}` does not fit `{typed.Name.Format()}`");
            leftType ??= typed;
            rightType ??= typed;
        }

        if (leftType is null || rightType is null)
            return null;
        var reason = OptionOrderRefusal(leftType, rightType, analysis);
        return new OptionOrdering.Judgement(
            reason is null ? leftType : null,
            SpellOptionOperand(leftUnwrapped, leftType),
            SpellOptionOperand(rightUnwrapped, rightType),
            reason);

        OptionOrdering.Judgement Refuse(string why) =>
            new(null, SpellOptionOperand(leftUnwrapped, leftType), SpellOptionOperand(rightUnwrapped, rightType), why);
    }

    private static string SpellOptionOperand(BoundExpr node, BoundType? type) =>
        type is not null && !IsOptionConstant(node)
            ? MapEntry.Spell(type)
            : $"`{node.Spelling}`";

    private static string? OptionOrderRefusal(BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        var leftPayload = OptionPayload(left, analysis);
        var rightPayload = OptionPayload(right, analysis);
        if (leftPayload is null || rightPayload is null)
            return "an `Option` orders only against an `Option`";
        if (!ModuleAnalysis.SameType(leftPayload, rightPayload))
            return "the payload types differ";
        if (OptionPayload(leftPayload, analysis) is not null)
            return OptionOrderRefusal(leftPayload, rightPayload, analysis);
        return HirReader.Orders(leftPayload, analysis)
            ? null
            : $"{MapEntry.Spell(leftPayload)} has no order";
    }

    private static bool OptionConstantFits(BoundExpr node, BoundType option, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var unwrapped = UnwrapExpr(node);
        if (unwrapped is BoundNone) return true;
        if (unwrapped is not BoundSome some || OptionPayload(option, analysis) is not { } payload) return false;
        var inner = UnwrapExpr(some.Value);
        if (inner is BoundSome or BoundNone)
            return OptionOrdering.IsOption(payload, analysis) && OptionConstantFits(inner, payload, hir);
        if (!IsConstantExpr(inner))
            return OperandType(inner, hir) is { } valueType && ModuleAnalysis.SameType(valueType, payload);
        return analysis.ResolveBaseType(payload)?.Base is
               {
                   Identity: BoundTypeIdentity.BuiltIn { Name: var name },
                   TypeArguments.Count: 0,
               }
               && ConstantSpellsSlot(inner, name, bare: true);
    }

    private static BoundType? OptionPayload(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;

    private static bool IsOptionConstant(BoundExpr node) => node is BoundSome or BoundNone;

    private static BoundType? OptionConstantType(BoundExpr node, BoundModule hir)
    {
        if (node is not BoundSome some)
            return null;
        var inner = UnwrapExpr(some.Value);
        var payload = inner is BoundSome or BoundNone
            ? OptionConstantType(inner, hir)
            : OperandType(inner, hir);
        return payload is null ? null : hir.Analysis.BuiltInType("Option", [payload], some.Location);
    }

    private static bool IsConstantExpr(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundLiteral => true,
        BoundUnary { Operator: "-" } neg => IsConstantExpr(neg.Operand),
        BoundBinary { Operator: "+" or "-" or "*" } b => IsConstantExpr(b.Left) && IsConstantExpr(b.Right),
        _ => false,
    };

    private static bool ConstantSpellsSlot(BoundExpr expr, string slotBase, bool bare) => UnwrapExpr(expr) switch
    {
        BoundLiteral { Kind: LiteralKind.String } =>
            string.Equals(slotBase, "String", StringComparison.Ordinal)
            || (bare && StringLiteralScalars.Contains(slotBase)),
        BoundLiteral { Kind: LiteralKind.Integer } => ConversionLattice.IsNumeric(slotBase),
        BoundLiteral { Kind: LiteralKind.Decimal } => slotBase is "Decimal" or "Rational",
        BoundLiteral { Kind: LiteralKind.Boolean } => string.Equals(slotBase, "Boolean", StringComparison.Ordinal),
        BoundUnary { Operator: "-" } neg => ConstantSpellsSlot(neg.Operand, slotBase, bare: false),
        BoundBinary { Operator: "+" or "-" or "*" } b =>
            ConstantSpellsSlot(b.Left, slotBase, bare: false)
            && ConstantSpellsSlot(b.Right, slotBase, bare: false),
        _ => false,
    };

    private static void CheckMapTypes(BoundModule hir, List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        foreach (var type in DeclaredTypes(hir))
            foreach (var nested in SelfAndArguments(type))
                Check(nested);
        foreach (var root in ExpressionRoots(hir, includeForallAndTags: false))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                var written = node switch
                {
                    BoundRecord record => record.Written,
                    BoundMap map => map.Written,
                    _ => null,
                };
                if (written is null) continue;
                foreach (var nested in SelfAndArguments(written))
                    Check(nested);
            }
        }

        void Check(BoundTypeRef nested)
        {
            if (nested.Head != "Map" || nested.Arity != 2) return;
            var keyRef = nested.Arguments[0];
            var key = keyRef.Type ?? hir.BindWritten(keyRef);
            if (key is null) return;
            var result = Orderability.Of(key, analysis);
            if (result.IsOrderable) return;
            diagnostics.Add(SpanDiag(DiagnosticCodes.UnorderableKey,
                $"Map key `{keyRef.Spelling}` is not orderable: {result.Reason}.", keyRef.Location, keyRef.End));
        }
    }

    private static void CheckSorts(BoundModule hir, List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        foreach (var root in ExpressionRoots(hir, includeForallAndTags: false))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is not BoundCall { Arguments.Length: 1 } call)
                    continue;
                if (call.Target is BoundDeclarationSymbol or BoundVariantSymbol)
                    continue;
                if (UnwrapExpr(call.Arguments[0]) is not BoundLambda selector)
                    continue;
                if (!TrySortMember(call, hir, out var memberName, out var receiverType))
                    continue;
                if (receiverType is null || analysis.DeclaresMember(receiverType, memberName))
                    continue;
                if (IntrinsicCallSignatures.CollectionOperation(memberName) is not { } collection
                    || IntrinsicCallSignatures.ResolveCollectionReceiver(collection, receiverType, analysis)?.Element is null)
                    continue;
                if (OperandType(selector.Body, hir) is not { } key)
                    continue;
                var result = Orderability.Of(key, analysis);
                if (result.IsOrderable) continue;
                var label = memberName == "sort" ? "sort key" : $"`{memberName}` key";
                diagnostics.Add(SpanDiag(DiagnosticCodes.UnorderableKey,
                    MapEntry.Describe(key) is { } entry
                        ? $"The {label} is {entry}, and {result.Reason}."
                        : memberName == "sort"
                            ? $"Sort key `{key.Name.Format()}` is not orderable: {result.Reason}."
                            : $"{label} `{key.Name.Format()}` is not orderable: {result.Reason}.",
                    selector.Location, selector.End));
            }
        }
    }

    private static bool TrySortMember(
        BoundCall call, BoundModule hir, out string memberName, out BoundType? receiverType)
    {
        memberName = string.Empty;
        receiverType = null;
        var callee = UnwrapExpr(call.Callee);
        switch (callee)
        {
            case BoundMemberAccess { Member: "sort" or "min" or "max" } member:
                memberName = member.Member;
                receiverType = call.ReceiverType ?? OperandType(member.Object, hir);
                return true;
            case BoundPath { Parts.Length: >= 2 } path
                when path.Parts[path.Parts.Length - 1] is "sort" or "min" or "max":
                if (path.Parts.Length == 2 && path.Parts[0] == "self" && !HasSelfInScope(call, hir))
                    return false;
                memberName = path.Parts[path.Parts.Length - 1];
                receiverType = call.ReceiverType ?? hir.PathPrefixTypeOf(path, path.Parts.Length - 1);
                return true;
            case BoundFieldReference { WrittenWithSelf: true, Name: "sort" or "min" or "max" } selfField
                when HasSelfInScope(call, hir):
                memberName = selfField.Name;
                receiverType = call.ReceiverType ?? NamedInScope(call, "self", hir);
                return true;
            case BoundReference { SelfObject: not null, Name: "sort" or "min" or "max" } selfRef
                when HasSelfInScope(call, hir):
                memberName = selfRef.Name;
                receiverType = call.ReceiverType ?? NamedInScope(call, "self", hir);
                return true;
            default:
                return false;
        }
    }

    private static bool HasSelfInScope(BoundNode at, BoundModule hir) =>
        hir.ScopeAt(at) is { } scope
        && (scope.Types.ContainsKey("self") || scope.BoundTypes.ContainsKey("self") || scope.Binders.Contains("self"));

    private static BoundType? NamedInScope(BoundNode at, string name, BoundModule hir) =>
        hir.ScopeAt(at) is not { } scope ? null
        : scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? hir.Analysis.BindType(written)
        : null;

    private static bool IsScalar(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && !HirReader.IsAggregateBuiltIn(type, analysis)
        && builtIn.Name != "ExternFault";

    private static Diagnostic SpanDiag(string code, string message, SourceLocation location, SourceLocation? end) =>
        new(code, message, DiagnosticSeverity.Error, location)
        {
            Length = end is { } endLoc && endLoc.Line == location.Line
                ? Math.Max(1, endLoc.Column - location.Column) : 1,
        };

    private static IEnumerable<BoundTypeRef> SelfAndArguments(BoundTypeRef type)
    {
        yield return type;
        foreach (var argument in type.Arguments)
            foreach (var nested in SelfAndArguments(argument))
                yield return nested;
    }

    private static IEnumerable<BoundTypeRef> DeclaredTypes(BoundModule hir)
    {
        foreach (var declaration in hir.Declarations)
        {
            switch (declaration)
            {
                case BoundTypeAliasDecl alias:
                    yield return alias.Base;
                    break;
                case BoundRecordDecl record:
                    foreach (var type in RecordDeclaredTypes(record.Fields, record.Traits, record.Transitions))
                        yield return type;
                    break;
                case BoundUnionDecl union:
                    foreach (var variant in union.Variants)
                        foreach (var field in variant.Fields)
                            yield return field.Type;
                    foreach (var type in RecordDeclaredTypes([], [], union.Transitions))
                        yield return type;
                    break;
                case BoundErrorDecl error:
                    foreach (var variant in hir.EffectiveVariantsOf(error))
                        foreach (var field in variant.Fields)
                            yield return field.Type;
                    break;
                case BoundTraitDecl trait:
                    foreach (var field in trait.Fields) yield return field.Type;
                    break;
                case BoundTagDecl tag:
                    foreach (var field in tag.Fields) yield return field.Type;
                    break;
                case BoundFunctionDecl function:
                    foreach (var parameter in function.Parameters) yield return parameter.Type;
                    yield return function.ReturnType;
                    foreach (var rejects in function.Rejects) yield return rejects;
                    foreach (var forall in function.Forall)
                        foreach (var binding in forall.Bindings)
                            if (binding.WrittenType is { } writtenType)
                                yield return writtenType.Type is not null
                                    ? writtenType
                                    : writtenType with { Type = hir.BindWritten(writtenType) };
                    break;
            }
        }
    }

    private static IEnumerable<BoundTypeRef> RecordDeclaredTypes(
        ImmutableArray<BoundField> fields, ImmutableArray<BoundTypeRef> traits, BoundTransitions? transitions)
    {
        foreach (var field in fields) yield return field.Type;
        foreach (var trait in traits) yield return trait;
        if (transitions is null) yield break;
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Parameters)
                yield return parameter.Type;
    }

    // HIR typing and root helpers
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

    private static string? AggregateOperand(BoundExpr operand, BoundModule hir) =>
        OperandType(operand, hir) is { } bound
            ? HirReader.AggregateName(bound, hir.Analysis)
            : null;

    private static string? ArithmeticOperand(BoundExpr operand, BoundModule hir) =>
        AggregateOperand(operand, hir) ?? BaseTypeOf(operand, hir);

    private static (string? Left, string? Right) ArithmeticOperands(BoundBinary node, BoundModule hir)
    {
        var (left, right) = OperandBaseTypes(node.Left, node.Operator, node.Right, hir);
        return (AggregateOperand(node.Left, hir) ?? left,
            AggregateOperand(node.Right, hir) ?? right);
    }

    private static (string? Left, string? Right) OperandBaseTypes(
        BoundExpr leftExpr, string op, BoundExpr rightExpr, BoundModule hir)
    {
        var left = BaseTypeOf(leftExpr, hir);
        var right = BaseTypeOf(rightExpr, hir);
        if (!ScalarLiteralOperands.IsTargetTypingOperator(op))
            return (left, right);

        if (AsStringLiteral(leftExpr) is not null && AsStringLiteral(rightExpr) is null)
            return (TargetTypedString(right) ?? left, right);
        if (AsStringLiteral(rightExpr) is not null && AsStringLiteral(leftExpr) is null)
            return (left, TargetTypedString(left) ?? right);

        if (AsNumericLiteral(leftExpr) is { } leftNum && AsNumericLiteral(rightExpr) is null)
            return (TargetTypedNumeric(leftNum, right) ?? left, right);
        if (AsNumericLiteral(rightExpr) is { } rightNum && AsNumericLiteral(leftExpr) is null)
            return (left, TargetTypedNumeric(rightNum, left) ?? right);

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

    private static string? TargetTypedNumeric(BoundLiteral literal, string? otherBase)
    {
        var ownBase = LiteralShapes.DefaultLiteralTypeName(literal.Kind) ?? "";
        return otherBase is not null && ConversionLattice.IsNumeric(otherBase)
               && ConversionLattice.NumericJoin(ownBase, otherBase) is { } common
            ? common
            : null;
    }

    private static IEnumerable<BoundNode> CodeRoots(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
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
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionCodeRoots(recordTransitions))
                            yield return root;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionCodeRoots(unionTransitions))
                        yield return root;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> ExpressionRoots(BoundModule hir, bool includeForallAndTags)
    {
        foreach (var decl in hir.Declarations)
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
                            foreach (var root in RowRoots(row, wholeRecord: false, includeForallAndTags))
                                yield return root;
                    if (includeForallAndTags)
                    {
                        foreach (var forall in fn.Forall)
                            foreach (var root in ForallRoots(forall, wholeRecord: false))
                                yield return root;
                    }
                    foreach (var param in fn.Parameters)
                        foreach (var root in TagRoots(param.Tags))
                            yield return root;
                    break;

                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionExpressionRoots(recordTransitions, includeForallAndTags))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return field.Value;
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return root;
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionExpressionRoots(unionTransitions, includeForallAndTags))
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
                            foreach (var root in RowRoots(row, wholeRecord: false, includeForallAndTags))
                                yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionCodeRoots(BoundTransitions transitions)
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
    }

    private static IEnumerable<BoundNode> TransitionExpressionRoots(
        BoundTransitions transitions, bool includeForallAndTags)
    {
        foreach (var root in TransitionCodeRoots(transitions))
            yield return root;

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord, includeForallAndTags))
                    yield return root;

        if (includeForallAndTags)
        {
            foreach (var forall in transitions.Forall)
                foreach (var root in ForallRoots(forall, transitions.WholeRecord))
                    yield return root;
        }

        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Parameters)
                foreach (var root in TagRoots(param.Tags))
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
        foreach (var update in arrow.Updates)
            yield return update.Value;
    }

    private static IEnumerable<BoundNode> ForallRoots(BoundForall forall, bool wholeRecord)
    {
        if (forall.Where is { } where)
            yield return where;
        foreach (var row in forall.Rows)
            foreach (var root in RowRoots(row, wholeRecord, includeTags: true))
                yield return root;
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord, bool includeTags)
    {
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            if (skipFromState && i == 1)
                continue;
            yield return row.Inputs[i].Value;
        }

        var expected = row.Expectation;
        if (expected.Equality is { } eq)
            yield return eq;
        if (expected.Rejects is { } rej)
            yield return rej;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    yield return field;
                if (item.Predicate is { } predicate)
                    yield return predicate;
            }
        }
        if (includeTags && expected.TaggedWith is { } tags)
            foreach (var root in TagRoots(tags))
                yield return root;
    }

    private static IEnumerable<BoundNode> TagRoots(IEnumerable<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
    }
}
