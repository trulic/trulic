using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;
using Advice = Trulic.Compiler.Analysis.AliasHelpPolicy.AliasAdvice;
using HelpPolicy = Trulic.Compiler.Analysis.AliasHelpPolicy.AliasHelpPolicyFunctions;

namespace Trulic.Compiler.Analysis;

public static class AliasMixingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, SymbolTable symbols)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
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
                if (node is BoundBinary { Operator: "==" or "!=" } binary)
                    CheckComparison(binary.Left, binary.Operator, binary.Right, binary.Location, hir, diagnostics);
            }
        }

        foreach (var field in EmittedExpectationFields(hir))
        {
            var fieldValue = UnwrapExpr(field.Value);
            if (hir.Facts.ComparisonSlotAt(fieldValue.Syntax) is not { } target)
                continue;

            var walk = new Walk("==", field.Location, hir, diagnostics, landing: false);
            foreach (var (resultNode, _, resultSlot) in ScalarEqualityAnalyzer.ResultsAtBound(field.Value, target, hir))
            {
                if (Side.Of(resultNode, hir, landing: false) is { } expected
                    && walk.Distinct(Side.Of(resultSlot, hir.Analysis), expected))
                    break;
            }
        }

        foreach (var root in CodeRoots(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundCall call)
                    CheckArguments(call, hir, diagnostics);
            }
        }

        return diagnostics;
    }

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

    private static string? NameHere(BoundType type, SourceLocation location, ModuleAnalysis analysis) =>
        HirReader.ScopeName(type) is { Length: > 0 } name
        && analysis.BindType(WrittenType.Simple(name, location)) is { } here
        && here.Identity == type.Identity
            ? name
            : null;

    private static string DisplayName(BoundType type, SourceLocation at, ModuleAnalysis analysis)
    {
        var name = NameHere(type, at, analysis)
            ?? (type.Identity is BoundTypeIdentity.Declared declared
                ? $"{declared.ModuleName}.{declared.Name}"
                : type.Name.Head);
        if (type.TypeArguments.Count == 0) return name;

        var arguments = type.TypeArguments.Select(argument => DisplayName(argument, at, analysis));
        return $"{name}<{string.Join(", ", arguments)}>";
    }

    private static bool IsListRepeat(BoundExpr operand) =>
        operand is BoundCall call
        && UnwrapExpr(call.Callee) is BoundPath { Parts: ["List", "Repeat"] };

    private static bool TakesTheOtherSide(BoundExpr operand) =>
        operand is BoundList or BoundSome || IsListRepeat(operand);

    private static bool IsConstantExpr(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundLiteral => true,
        BoundUnary { Operator: "-" } neg => IsConstantExpr(neg.Operand),
        BoundBinary { Operator: "+" or "-" or "*" } b => IsConstantExpr(b.Left) && IsConstantExpr(b.Right),
        _ => false,
    };

    private static bool HasChildSiblingRefusal(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.HasChildSiblingRefusal(expr.Syntax, hir.Analysis);

    private static bool HasJoinSiblingRefusal(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.JoinAt(expr.Syntax)?.RefusedSiblings == true;

    private static bool HasSiblingRefusalBelow(BoundExpr expr, BoundModule hir) =>
        !expr.Synthesized && hir.Facts.HasSiblingRefusalBelow(expr.Syntax, hir.Analysis);

    internal static void CheckComparison(
        BoundExpr leftExpr,
        string op,
        BoundExpr rightExpr,
        SourceLocation location,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        bool landing = false)
    {
        var analysis = hir.Analysis;
        var leftUnwrapped = UnwrapExpr(leftExpr);
        var rightUnwrapped = UnwrapExpr(rightExpr);
        if (HasChildSiblingRefusal(leftUnwrapped, hir) || HasChildSiblingRefusal(rightUnwrapped, hir)) return;
        if (HasJoinSiblingRefusal(leftUnwrapped, hir) || HasJoinSiblingRefusal(rightUnwrapped, hir)) return;

        if (!landing && ScalarEqualityAnalyzer.SpelledOptionPayloadElement(leftExpr, op, rightExpr, hir) is { } payload
            && analysis.AliasChecksOf(payload.Element).Count > 0
            && ScalarEqualityAnalyzer.OptionPayloadOutsideElementRange(leftExpr, op, rightExpr, hir) is null
            && analysis.ResolveBaseType(payload.Element)?.Base is { } payloadBase
            && JudgeComparison(
                op, location, payload.Element, payloadBase, inside: true,
                analysis, diagnostics))
        {
            return;
        }

        var leftForm = TakesTheOtherSide(leftUnwrapped);
        var rightForm = TakesTheOtherSide(rightUnwrapped);
        if (!leftForm && !rightForm
            && OperandType(leftUnwrapped, hir) is { } left
            && OperandType(rightUnwrapped, hir) is { } right
            && ContainerBoundary(left, right, analysis) is null
            && JudgeComparison(op, location, left, right, inside: false, analysis, diagnostics, landing))
        {
            return;
        }

        var leftSide = Side.Of(leftUnwrapped, hir, landing);
        var rightSide = Side.Of(rightUnwrapped, hir, landing);
        if (leftSide?.Head is null || rightSide?.Head is null) return;
        var walk = new Walk(op, location, hir, diagnostics, landing);
        if (leftForm != rightForm)
            walk.Convert(leftForm ? leftSide : rightSide, leftForm ? rightSide : leftSide, convertedIsLeft: leftForm);
        else
            walk.Compare(leftSide, rightSide, root: true);
    }

    private sealed class Walk(string op, SourceLocation location, BoundModule hir, List<Diagnostic> diagnostics, bool landing)
    {
        private readonly ModuleAnalysis _analysis = hir.Analysis;

        public bool Distinct(Side left, Side right, bool inside = false)
        {
            if (left.Type is { } l && right.Type is { } r
                && OwnsDistinctAliasComparison(l, r, _analysis))
            {
                return JudgeComparison(op, location, l, r, inside, _analysis, diagnostics);
            }
            return Pairs(left, right, (x, y) => Distinct(x, y, inside: true));
        }

        public bool Compare(Side left, Side right, bool root = false)
        {
            if (left.Type is { } leftType && right.Type is { } rightType
                && ContainerBoundary(leftType, rightType, _analysis) is { } boundary)
            {
                if (Pairs(left, right, (x, y) => Compare(x, y))) return true;
                if (landing) return false;
                ReportAliasBaseComparison(op, location, boundary.Alias, boundary.Other, inside: !root, onChain: ModuleAnalysis.SameType(boundary.Base, boundary.Other), _analysis, diagnostics);
                return true;
            }
            if (!root && left.Type is { } l && right.Type is { } r
                && JudgeComparison(op, location, l, r, inside: true, _analysis, diagnostics, landing))
                return true;
            return Pairs(left, right, (x, y) => Compare(x, y));
        }

        public bool Convert(Side form, Side declared, bool convertedIsLeft)
        {
            if (landing && form.Builder is { } owner && HasSiblingRefusalBelow(owner, hir)) return false;
            if (!form.Built)
            {
                if (form.Head is not null)
                    return convertedIsLeft ? Compare(form, declared) : Compare(declared, form);
                return form is { Type: { } source, Builder: { } builder } && declared is { Head: null, Type: { } target }
                    && (!landing || !HasSiblingRefusalBelow(builder, hir))
                    && JudgeConversion(op, location, source, target, builder, _analysis, diagnostics, landing);
            }
            return Pairs(form, declared, (x, y) => Convert(x, y, convertedIsLeft));
        }

        private static bool Pairs(Side left, Side right, Func<Side, Side, bool> judge)
        {
            if (left.Head is null || right.Head is null
                || !string.Equals(left.Head, right.Head, StringComparison.Ordinal))
                return false;
            if (left.Head == "List")
            {
                foreach (var l in left.Elements)
                    foreach (var r in right.Elements)
                        if (l is not null && r is not null && judge(l, r))
                            return true;
                return false;
            }
            if (left.Elements.Count != right.Elements.Count) return false;
            for (var i = 0; i < left.Elements.Count; i++)
                if (left.Elements[i] is { } l && right.Elements[i] is { } r && judge(l, r))
                    return true;
            return false;
        }
    }

    private static (BoundType Alias, BoundType Other, BoundType Base)? ContainerBoundary(
        BoundType left, BoundType right, ModuleAnalysis analysis)
    {
        var (alias, other) = IsComparisonContainer(left) ? (right, left) : (left, right);
        if (!IsComparisonContainer(other) || !IsAlias(alias, analysis)) return null;
        return analysis.ResolveBaseType(alias)?.Base is { } actualBase && other.Identity == actualBase.Identity
            ? (alias, other, actualBase)
            : null;
    }

    private static bool IsComparisonContainer(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name } && SymbolTable.BuiltInGenericArities.ContainsKey(name);

    private static bool MeetsAliasBase(BoundType alias, BoundType other, ModuleAnalysis analysis, out bool onChain)
    {
        onChain = analysis.AliasChainContains(alias, other);
        return onChain
            || (analysis.ResolveBaseType(alias)?.Base.Name.Head is { } a && ConversionLattice.IsNumeric(a)
                && analysis.ResolveBaseType(other)?.Base.Name.Head is { } b && ConversionLattice.IsNumeric(b));
    }

    private static bool JudgeComparison(
        string op, SourceLocation location, BoundType leftType, BoundType rightType, bool inside,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool siblingsOnly = false)
    {
        if (leftType.Identity == rightType.Identity) return false;
        var leftAlias = IsAlias(leftType, analysis);
        var rightAlias = IsAlias(rightType, analysis);
        if (!leftAlias && !rightAlias) return false;

        if (siblingsOnly ? ConversionLattice.Siblings(leftType, rightType, analysis) is not null
            : OwnsDistinctAliasComparison(leftType, rightType, analysis))
        {
            var left = DisplayName(leftType, location, analysis);
            var right = DisplayName(rightType, location, analysis);
            var where = inside ? " inside its operands" : "";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{op}` mixes distinct constrained aliases `{left}` and " +
                $"`{right}`{where} — sibling aliases are nominally distinct even when they share a base " +
                "type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error,
                location)
            {
                Help = SiblingHelp(leftType, rightType, inside, analysis),
            });
            return true;
        }
        if (siblingsOnly || leftAlias && rightAlias) return false;

        var (aliasType, otherType) = leftAlias ? (leftType, rightType) : (rightType, leftType);
        if (!MeetsAliasBase(aliasType, otherType, analysis, out var onChain))
            return false; // unrelated types — a plain type error, not an alias-coercion hazard

        ReportAliasBaseComparison(op, location, aliasType, otherType, inside, onChain, analysis, diagnostics);
        return true;
    }

    private static void ReportAliasBaseComparison(
        string op, SourceLocation location, BoundType aliasType, BoundType otherType, bool inside, bool onChain,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var alias = DisplayName(aliasType, location, analysis);
        var other = DisplayName(otherType, location, analysis);
        var where = inside ? " inside its operands" : "";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.AliasBaseComparison,
            $"operator `{op}` compares `{alias}` with " +
            $"{(onChain ? "its base type " : IsComparisonContainer(otherType) ? "" : "raw numeric type ")}`{other}`{where} — " +
            $"the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the " +
            "comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error,
            location)
        {
            Help = HelpPolicy.Text(HelpPolicy.BaseAdvice(inside, IsComparisonContainer(otherType)), ""),
        });
    }

    private static bool JudgeConversion(
        string op, SourceLocation location, BoundType sourceType, BoundType targetType, BoundExpr form,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing = false)
    {
        if (sourceType.Identity == targetType.Identity) return false;
        var source = DisplayName(sourceType, location, analysis);
        var target = DisplayName(targetType, location, analysis);
        var sourceAlias = IsAlias(sourceType, analysis);
        var targetAlias = IsAlias(targetType, analysis);
        if (!sourceAlias && !targetAlias) return false;
        var spelled = form switch
        {
            BoundSome => "`Some(…)`",
            BoundList => "list literal",
            _ => "`List.Repeat(…)`",
        };
        var because = $"because the {spelled} takes the type of the other operand";

        if (landing ? ConversionLattice.Siblings(sourceType, targetType, analysis) is not null
            : OwnsDistinctAliasComparison(sourceType, targetType, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{op}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — distinct constrained aliases never coerce to each other",
                DiagnosticSeverity.Error,
                location)
            {
                Help = ConversionHelp(sourceType, targetType, form.Location, analysis,
                    (_, converts) => HelpPolicy.BuilderAdvice(sourceAlias, converts)),
            });
            return true;
        }

        if (landing) return false;
        if (targetAlias && (sourceAlias
            ? analysis.AliasChainContains(targetType, sourceType)
            : MeetsAliasBase(targetType, sourceType, analysis, out _)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AliasBaseComparison,
                $"operator `{op}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — the `{source}` value has not passed `{target}`'s validation, so the " +
                "conversion can fail at run time",
                DiagnosticSeverity.Error,
                location)
            {
                Help = ConversionHelp(sourceType, targetType, form.Location, analysis,
                    (_, converts) => HelpPolicy.BuilderAdvice(sourceAlias, converts)),
            });
            return true;
        }

        if (sourceAlias && !targetAlias && MeetsAliasBase(sourceType, targetType, analysis, out var onChain))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AliasBaseComparison,
                $"operator `{op}` converts `{source}` to {(onChain ? "its base type" : "raw numeric type")} `{target}` inside " +
                $"its operands, {because} — the `{target}` values have not passed `{source}`'s " +
                "validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error,
                location)
            {
                Help = HelpPolicy.Text(Advice.UnwrapBuilderSource, ""),
            });
            return true;
        }
        return false;
    }

    /// <summary>The help of two sibling aliases at an equality. Unwrapping
    /// is offered where the raw values have an equality
    /// (<see cref="RawCompares"/>), and reaches the elements where the
    /// unwrapped values still meet an alias refusal or compare only with
    /// their elements unwrapped too.</summary>
    private static string SiblingHelp(BoundType left, BoundType right, bool inside, ModuleAnalysis analysis)
    {
        var comparable = RawCompares(left, right, inside, analysis);
        var (leftBase, rightBase) = (Base(left, analysis), Base(right, analysis));
        var elements = comparable
            && (AliasesBelow(leftBase, rightBase, analysis, [])
                || ConversionLattice.ComparisonJoin(left, right, analysis) is null && !Compares(leftBase, rightBase, inside, analysis));
        return HelpPolicy.Text(HelpPolicy.SiblingAdvice(inside, elements, comparable),
            comparable ? "" : RawPair(left, right, analysis, []));
    }

    /// <summary>Whether the values of <paramref name="left"/> and
    /// <paramref name="right"/>, with their alias chains unwrapped, and then
    /// with their elements unwrapped too, have an equality: a join of the two
    /// (<see cref="ConversionLattice.ComparisonJoin"/>), or, for two operands,
    /// the declared-pair rule's (<see cref="ScalarEqualityAnalyzer.DeclaredPairCompares"/>),
    /// where a case's value compares with its union written after it. Two
    /// elements compare in either order where one enters a case of the
    /// other's union as a stored element does (<see cref="ConversionLattice.ElementCase"/>).</summary>
    private static bool RawCompares(BoundType left, BoundType right, bool inside, ModuleAnalysis analysis) =>
        ConversionLattice.ComparisonJoin(left, right, analysis) is not null
        || Compares(Base(left, analysis), Base(right, analysis), inside, analysis)
        || Compares(Raw(left, analysis, []), Raw(right, analysis, []), inside, analysis);

    /// <summary>Whether <paramref name="left"/> and <paramref name="right"/>,
    /// as they are, compare by the rules <see cref="RawCompares"/> reads.</summary>
    private static bool Compares(BoundType left, BoundType right, bool inside, ModuleAnalysis analysis) =>
        ConversionLattice.ComparisonJoin(left, right, analysis) is not null
        || (inside
            ? ConversionLattice.ElementCase(left, right, analysis) is not null || ConversionLattice.ElementCase(right, left, analysis) is not null
            : ScalarEqualityAnalyzer.DeclaredPairCompares(left, right, analysis));

    private static BoundType Base(BoundType type, ModuleAnalysis analysis) => analysis.ResolveBaseType(type)?.Base ?? type;

    /// <summary>Whether two containers of one kind, element by element, meet
    /// a pair the lattice refuses: two distinct aliases, or an alias beside
    /// its own base. <paramref name="open"/> holds the pairs on this path, so
    /// an alias that names itself is read once.</summary>
    private static bool AliasesBelow(BoundType left, BoundType right, ModuleAnalysis analysis, HashSet<string> open)
    {
        if (!IsComparisonContainer(left) || !Equals(left.Identity, right.Identity)
            || left.TypeArguments.Count != right.TypeArguments.Count
            || !open.Add(left.Name.Format() + " | " + right.Name.Format()))
            return false;
        for (var i = 0; i < left.TypeArguments.Count; i++)
        {
            var (l, r) = (left.TypeArguments[i], right.TypeArguments[i]);
            if (OwnsDistinctAliasComparison(l, r, analysis)
                || IsAlias(l, analysis) != IsAlias(r, analysis)
                   && (IsAlias(l, analysis) ? MeetsAliasBase(l, r, analysis, out _) : MeetsAliasBase(r, l, analysis, out _))
                || AliasesBelow(Base(l, analysis), Base(r, analysis), analysis, open))
                return true;
        }
        return false;
    }

    /// <summary>The first two raw values of <paramref name="left"/> and
    /// <paramref name="right"/> that have no equality, in words: through
    /// containers of one kind, element by element. <paramref name="open"/>
    /// holds the pairs on this path; a pair that recurs is named as it
    /// stands.</summary>
    private static string RawPair(BoundType left, BoundType right, ModuleAnalysis analysis, HashSet<string> open)
    {
        var l = Base(left, analysis);
        var r = Base(right, analysis);
        if (IsComparisonContainer(l) && Equals(l.Identity, r.Identity) && l.TypeArguments.Count == r.TypeArguments.Count
            && open.Add(l.Name.Format() + " | " + r.Name.Format()))
            for (var i = 0; i < l.TypeArguments.Count; i++)
                if (!RawCompares(l.TypeArguments[i], r.TypeArguments[i], inside: true, analysis))
                    return RawPair(l.TypeArguments[i], r.TypeArguments[i], analysis, open);
        return $"{TypeProse.Describe(l.Name.Format())} and {TypeProse.Describe(r.Name.Format())}";
    }

    /// <summary><paramref name="type"/> with every alias layer unwrapped,
    /// down through the elements of its built-in containers.
    /// <paramref name="open"/> holds the types on this path, so an alias that
    /// names itself is unwrapped once.</summary>
    private static BoundType Raw(BoundType type, ModuleAnalysis analysis, HashSet<string> open)
    {
        var resolved = Base(type, analysis);
        if (!IsComparisonContainer(resolved))
            return resolved;
        if (!open.Add(resolved.Name.Format()))
            return type;
        var arguments = resolved.TypeArguments.Select(argument => Raw(argument, analysis, open)).ToList();
        open.Remove(resolved.Name.Format());
        return BoundType.Made(resolved.Name.Head, resolved.Identity, arguments, resolved.Location);
    }

    /// <summary>The help of a value converted to an alias it is not: the
    /// advice <paramref name="advise"/> gives where the source's raw value,
    /// its elements unwrapped too, lands at the target as a stored value does
    /// (<see cref="ConversionLattice.StoredLands"/>), so validating it can
    /// succeed, and where it does not. The advice also reads whether reaching
    /// that raw value unwraps alias elements of the source.</summary>
    private static string ConversionHelp(
        BoundType source, BoundType target, SourceLocation at, ModuleAnalysis analysis, Func<bool, bool, Advice> advise)
    {
        var raw = Raw(source, analysis, []);
        var converts = ConversionLattice.StoredLands(raw, target, analysis);
        var elements = raw.Name != Base(source, analysis).Name;
        return HelpPolicy.Text(advise(elements, converts), converts ? ""
            : $"{TypeProse.Describe(raw.Name.Format())} does not convert to `{DisplayName(target, at, analysis)}`");
    }

    private sealed record Side(
        BoundType? Type, string? Head, IReadOnlyList<Side?> Elements, bool Built, BoundExpr? Builder = null)
    {
        public static Side Of(BoundType type, ModuleAnalysis analysis) =>
            Element(type, analysis, new HashSet<BoundTypeIdentity>());

        public static Side? Of(BoundExpr node, BoundModule hir, bool landing) =>
            Of(node, builder: null, hir, landing);

        private static Side? Of(
            BoundExpr node, BoundExpr? builder, BoundModule hir, bool landing)
        {
            var unwrapped = UnwrapExpr(node);
            if (landing && HasSiblingRefusalBelow(unwrapped, hir) || IsConstantExpr(unwrapped)) return null;
            switch (unwrapped)
            {
                case BoundSome some:
                    return new Side(null, "Option", [Of(some.Value, some, hir, landing)], Built: true);
                case BoundList list:
                    return new Side(null, "List", list.Elements.Select(e => Of(e, list, hir, landing)).ToList(), Built: true);
                case BoundCall { Arguments.Length: > 0 } repeat when IsListRepeat(repeat):
                    return new Side(null, "List", [Of(repeat.Arguments[0], repeat, hir, landing)], Built: true);
            }
            var bound = OperandType(unwrapped, hir);
            if (bound is not null
                && Container(bound, hir.Analysis, new HashSet<BoundTypeIdentity>()) is { } container)
                return new Side(bound, container.Head, container.Elements, Built: false, builder);
            return bound is null ? null : new Side(bound, null, [], Built: false, builder);
        }

        private static (string Head, IReadOnlyList<Side?> Elements)? Container(
            BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> open)
        {
            if ((analysis.ResolveBaseType(type)?.Base ?? type) is not
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: > 0,
                } resolved
                || !IsComparisonContainer(resolved))
                return null;
            var declared = type.Identity is BoundTypeIdentity.Declared && open.Add(type.Identity);
            try
            {
                return (name, resolved.TypeArguments.Select(argument => Element(argument, analysis, open)).ToList());
            }
            finally
            {
                if (declared)
                    open.Remove(type.Identity);
            }
        }

        private static Side Element(BoundType type, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> open)
        {
            if (!open.Contains(type.Identity) && Container(type, analysis, open) is { } container)
                return new Side(type, container.Head, container.Elements, Built: false);
            return new Side(type, null, [], Built: false);
        }
    }

    private static bool IsAlias(BoundType type, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(type)?.Kind == TypeDeclarationKind.Alias;

    internal static bool CheckBoundSiblingComparison(
        string op, SourceLocation location, BoundType left, BoundType right,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics) =>
        ConversionLattice.Siblings(left, right, analysis) is { } pair
        && JudgeComparison(op, location, pair.Value, pair.Slot,
            inside: !ModuleAnalysis.SameType(left, pair.Value) || !ModuleAnalysis.SameType(right, pair.Slot),
            analysis, diagnostics);

    internal static bool OwnsDistinctAliasComparison(BoundType? left, BoundType? right, ModuleAnalysis analysis) =>
        left is not null && right is not null && left.Identity != right.Identity && IsAlias(left, analysis) && IsAlias(right, analysis)
        && !analysis.AliasChainContains(left, right) && !analysis.AliasChainContains(right, left);

    private static void CheckArguments(BoundCall call, BoundModule hir, List<Diagnostic> diagnostics)
    {
        if (call.Target is not BoundDeclarationSymbol target)
            return;
        var analysis = hir.Analysis;
        var arguments = call.AllArguments;

        if (string.Equals(target.Module, hir.Name, StringComparison.Ordinal)
            && hir.Declaration<BoundFunctionDecl>(target.Name) is { } local)
        {
            if (local.Parameters.Length != arguments.Length)
                return;
            for (var i = 0; i < arguments.Length; i++)
            {
                var param = local.Parameters[i];
                var arg = UnwrapExpr(arguments[i]);
                var paramBound = param.Type.Type ?? hir.BindWritten(param.Type);
                if (OperandType(arg, hir) is not { } argBound
                    || paramBound is null
                    || !OwnsDistinctAliasComparison(argBound, paramBound, analysis))
                    continue;
                ReportDistinctArgument(local.Name, i, param.Name, argBound, paramBound, arg.Location, call.Location, analysis, diagnostics);
            }
            return;
        }

        var foreign = analysis.ModuleNamed(target.Module) is { SyntaxTree: { } foreignTree }
            && ModuleSyntax.Of(foreignTree) is { } foreignSyntax
            ? foreignSyntax.Declarations
                .OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(fn => string.Equals(fn.Name, target.Name, StringComparison.Ordinal))
            : null;
        if (foreign is null || foreign.Params.Count != arguments.Length)
            return;

        for (var i = 0; i < arguments.Length; i++)
        {
            // Bind the parameter where its declaration writes it; a same-named caller alias is another type.
            var param = foreign.Params[i];
            var arg = UnwrapExpr(arguments[i]);
            if (param.Type is not { } paramWritten
                || OperandType(arg, hir) is not { } argBound
                || analysis.BindTypeIn(paramWritten, target.Module) is not { } paramBound
                || !OwnsDistinctAliasComparison(argBound, paramBound, analysis))
                continue;
            ReportDistinctArgument(foreign.Name ?? "", i, param.Name ?? "", argBound, paramBound, arg.Location, call.Location, analysis, diagnostics);
        }
    }

    private static void ReportDistinctArgument(
        string calleeName,
        int index,
        string paramName,
        BoundType argBound,
        BoundType paramBound,
        SourceLocation argLocation,
        SourceLocation callLocation,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var argType = DisplayName(argBound, callLocation, analysis);
        var paramType = DisplayName(paramBound, callLocation, analysis);

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DistinctAliasMixing,
            $"argument {index + 1} of `{calleeName}` has type `{argType}`, but parameter " +
            $"`{paramName}` is declared `{paramType}` — distinct constrained aliases never " +
            "coerce to each other",
            DiagnosticSeverity.Error,
            argLocation)
        {
            Help = ConversionHelp(argBound, paramBound, callLocation, analysis, HelpPolicy.ArgumentAdvice),
        });
    }

    // HIR root enumeration
    private static IEnumerable<BoundFieldInit> EmittedExpectationFields(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            var verifies = decl switch
            {
                BoundTypeAliasDecl alias => alias.Verify,
                BoundFunctionDecl fn => fn.Verify,
                BoundRecordDecl { Transitions: { } transitions } => transitions.Verify,
                BoundUnionDecl { Transitions: { } transitions } => transitions.Verify,
                _ => ImmutableArray<BoundVerify>.Empty,
            };
            foreach (var verify in verifies)
                foreach (var row in verify.Rows)
                    if (row.Expectation.PatternItems is { } items)
                        foreach (var item in items)
                            if (item.Field is { } field)
                                yield return field;
        }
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

    private static IEnumerable<BoundNode> ExpressionRoots(BoundModule hir)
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
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return root;
                    foreach (var forall in fn.Forall)
                        foreach (var root in ForallRoots(forall, wholeRecord: false))
                            yield return root;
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
                        foreach (var root in TransitionExpressionRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return field.Value;
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return root;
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
                            foreach (var root in RowRoots(row, wholeRecord: false))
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

    private static IEnumerable<BoundNode> TransitionExpressionRoots(BoundTransitions transitions)
    {
        foreach (var root in TransitionCodeRoots(transitions))
            yield return root;

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return root;

        foreach (var forall in transitions.Forall)
            foreach (var root in ForallRoots(forall, transitions.WholeRecord))
                yield return root;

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
            foreach (var root in RowRoots(row, wholeRecord))
                yield return root;
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord)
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
        if (expected.TaggedWith is { } tags)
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
