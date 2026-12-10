using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Advice = Trulic.Compiler.Analysis.AliasHelpPolicy.AliasAdvice;
using HelpPolicy = Trulic.Compiler.Analysis.AliasHelpPolicy.AliasHelpPolicyFunctions;

namespace Trulic.Compiler.Analysis;

public static class AliasMixingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, SymbolTable symbols)
        => Analyze(module, symbols, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (symbols is null) throw new System.ArgumentNullException(nameof(symbols));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = HirReader.After.Collect(root, analysis,
                n => n is BinaryExpr { Operator: "==" or "!=" });
            foreach (var site in sites)
            {
                CheckComparison(
                    (BinaryExpr)site.Node, site.Scope, HirReader.SiteTypes.Of(site),
                    analysis, diagnostics);
            }
        }
        foreach (var declaration in module.Declarations)
        foreach (var root in ExpressionRootEnumerator.EmittedSpecificationRoots(declaration))
        {
            if (root is not { Expectation: true, Node: FieldAssignment field }
                || analysis.Facts.ComparisonSlotAt(field.Value) is not { } target)
                continue;

            var comparison = new BinaryExpr(field, "==", field.Value, field.Location);
            var walk = new Walk(comparison, analysis, diagnostics, landing: false);
            foreach (var result in analysis.Facts.ResultsAt(field.Value, target, analysis))
            {
                if (Side.Of(result.Node, root.Scope, analysis, landing: false) is { } expected
                    && walk.Distinct(Side.Of(result.Slot, analysis), expected))
                    break;
            }
        }

        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = HirReader.After.Collect(root, analysis, n => n is CallExpr);
            foreach (var site in sites)
                CheckArguments((CallExpr)site.Node, site.Scope, analysis, symbols, diagnostics);
        }

        return diagnostics;
    }

    private static BoundType? OperandType(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        analysis.Facts.TryGetType(node, out var type) ? type : HirReader.After.BoundTypeOf(node, scope, analysis);

    private static string DisplayName(BoundType type, AstNode site, ModuleAnalysis analysis)
    {
        var name = HirReader.NameHere(type, site, analysis)
            ?? (type.Identity is BoundTypeIdentity.Declared declared
                ? $"{declared.ModuleName}.{declared.Name}"
                : type.Type.Name);
        if (type.TypeArguments.Count == 0) return name;

        var arguments = type.TypeArguments.Select(argument => DisplayName(argument, site, analysis));
        return $"{name}<{string.Join(", ", arguments)}>";
    }

    private static bool TakesTheOtherSide(AstNode operand) =>
        operand is ListExpr or SomeExpr
            or CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] } };

    internal static void CheckComparison(
        BinaryExpr comparison,
        IReadOnlyDictionary<string, string> scope,
        HirReader.SiteTypes site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        bool landing = false)
    {
        if (analysis.Facts.HasChildSiblingRefusal(comparison.Left, analysis) || analysis.Facts.HasChildSiblingRefusal(comparison.Right, analysis)) return;
        if (analysis.Facts.JoinAt(comparison.Left)?.RefusedSiblings == true || analysis.Facts.JoinAt(comparison.Right)?.RefusedSiblings == true) return;
        if (scope is not TypedScope)
            scope = new TypedScope(scope, site.Types,
                site.BoundTypes ?? new Dictionary<string, BoundType>(), site.Binders ?? new HashSet<string>());

        if (!landing && HirReader.After.SpelledOptionPayloadElement(comparison, scope, site, analysis) is { } payload
            && analysis.AliasChecksOf(payload.Element).Count > 0
            && ScalarEqualityAnalyzer.OptionPayloadOutsideElementRange(
                comparison, scope, site, analysis) is null
            && analysis.ResolveBaseType(payload.Element)?.Base is { } payloadBase
            && JudgeComparison(
                comparison, payload.Element, payloadBase, inside: true,
                analysis, diagnostics))
        {
            return;
        }

        var leftForm = TakesTheOtherSide(comparison.Left);
        var rightForm = TakesTheOtherSide(comparison.Right);
        if (!leftForm && !rightForm
            && OperandType(comparison.Left, scope, analysis) is { } left
            && OperandType(comparison.Right, scope, analysis) is { } right
            && ContainerBoundary(left, right, analysis) is null
            && JudgeComparison(comparison, left, right, inside: false, analysis, diagnostics, landing))
        {
            return;
        }

        var leftSide = Side.Of(comparison.Left, scope, analysis, landing);
        var rightSide = Side.Of(comparison.Right, scope, analysis, landing);
        if (leftSide?.Head is null || rightSide?.Head is null) return;
        var walk = new Walk(comparison, analysis, diagnostics, landing);
        if (leftForm != rightForm)
            walk.Convert(leftForm ? leftSide : rightSide, leftForm ? rightSide : leftSide, convertedIsLeft: leftForm);
        else
            walk.Compare(leftSide, rightSide, root: true);
    }

    private sealed class Walk(BinaryExpr comparison, ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing)
    {
        public bool Distinct(Side left, Side right, bool inside = false)
        {
            if (left.Type is { } l && right.Type is { } r
                && OwnsDistinctAliasComparison(l, r, analysis))
            {
                return JudgeComparison(comparison, l, r, inside, analysis, diagnostics);
            }
            return Pairs(left, right, (x, y) => Distinct(x, y, inside: true));
        }

        public bool Compare(Side left, Side right, bool root = false)
        {
            if (left.Type is { } leftType && right.Type is { } rightType
                && ContainerBoundary(leftType, rightType, analysis) is { } boundary)
            {
                if (Pairs(left, right, (x, y) => Compare(x, y))) return true;
                if (landing) return false;
                ReportAliasBaseComparison(comparison, boundary.Alias, boundary.Other, inside: !root, onChain: ModuleAnalysis.SameType(boundary.Base, boundary.Other), analysis, diagnostics);
                return true;
            }
            if (!root && left.Type is { } l && right.Type is { } r
                && JudgeComparison(comparison, l, r, inside: true, analysis, diagnostics, landing))
                return true;
            return Pairs(left, right, (x, y) => Compare(x, y));
        }

        public bool Convert(Side form, Side declared, bool convertedIsLeft)
        {
            if (landing && form.Builder is { } owner && analysis.Facts.HasSiblingRefusalBelow(owner, analysis)) return false;
            if (!form.Built)
            {
                if (form.Head is not null)
                    return convertedIsLeft ? Compare(form, declared) : Compare(declared, form);
                return form is { Type: { } source, Builder: { } builder } && declared is { Head: null, Type: { } target }
                    && (!landing || !analysis.Facts.HasSiblingRefusalBelow(builder, analysis))
                    && JudgeConversion(comparison, source, target, builder, analysis, diagnostics, landing);
            }
            return Pairs(form, declared, (x, y) => Convert(x, y, convertedIsLeft));
        }

        private static bool Pairs(Side left, Side right, System.Func<Side, Side, bool> judge)
        {
            if (left.Head is null || right.Head is null
                || !string.Equals(left.Head, right.Head, System.StringComparison.Ordinal))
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
            || (analysis.ResolveBaseType(alias)?.Base.Type.Name is { } a && ConversionLattice.IsNumeric(a)
                && analysis.ResolveBaseType(other)?.Base.Type.Name is { } b && ConversionLattice.IsNumeric(b));
    }

    private static bool JudgeComparison(
        BinaryExpr comparison, BoundType leftType, BoundType rightType, bool inside,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool siblingsOnly = false)
    {
        if (leftType.Identity == rightType.Identity) return false;
        var leftAlias = IsAlias(leftType, analysis);
        var rightAlias = IsAlias(rightType, analysis);
        if (!leftAlias && !rightAlias) return false;

        if (siblingsOnly ? ConversionLattice.Siblings(leftType, rightType, analysis) is not null
            : OwnsDistinctAliasComparison(leftType, rightType, analysis))
        {
            var left = DisplayName(leftType, comparison, analysis);
            var right = DisplayName(rightType, comparison, analysis);
            var where = inside ? " inside its operands" : "";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` mixes distinct constrained aliases `{left}` and " +
                $"`{right}`{where} — sibling aliases are nominally distinct even when they share a base " +
                "type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = SiblingHelp(leftType, rightType, inside, analysis),
            });
            return true;
        }
        if (siblingsOnly || leftAlias && rightAlias) return false;

        var (aliasType, otherType) = leftAlias ? (leftType, rightType) : (rightType, leftType);
        if (!MeetsAliasBase(aliasType, otherType, analysis, out var onChain))
            return false; // unrelated types — a plain type error, not an alias-coercion hazard

        ReportAliasBaseComparison(comparison, aliasType, otherType, inside, onChain, analysis, diagnostics);
        return true;
    }

    private static void ReportAliasBaseComparison(
        BinaryExpr comparison, BoundType aliasType, BoundType otherType, bool inside, bool onChain,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var alias = DisplayName(aliasType, comparison, analysis);
        var other = DisplayName(otherType, comparison, analysis);
        var where = inside ? " inside its operands" : "";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.AliasBaseComparison,
            $"operator `{comparison.Operator}` compares `{alias}` with " +
            $"{(onChain ? "its base type " : IsComparisonContainer(otherType) ? "" : "raw numeric type ")}`{other}`{where} — " +
            $"the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the " +
            "comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error,
            comparison.Location)
        {
            Help = HelpPolicy.Text(HelpPolicy.BaseAdvice(inside, IsComparisonContainer(otherType)), ""),
        });
    }

    private static bool JudgeConversion(
        BinaryExpr comparison, BoundType sourceType, BoundType targetType, AstNode form,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing = false)
    {
        if (sourceType.Identity == targetType.Identity) return false;
        var source = DisplayName(sourceType, comparison, analysis);
        var target = DisplayName(targetType, comparison, analysis);
        var sourceAlias = IsAlias(sourceType, analysis);
        var targetAlias = IsAlias(targetType, analysis);
        if (!sourceAlias && !targetAlias) return false;
        var spelled = form switch
        {
            SomeExpr => "`Some(…)`",
            ListExpr => "list literal",
            _ => "`List.Repeat(…)`",
        };
        var because = $"because the {spelled} takes the type of the other operand";

        if (landing ? ConversionLattice.Siblings(sourceType, targetType, analysis) is not null
            : OwnsDistinctAliasComparison(sourceType, targetType, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — distinct constrained aliases never coerce to each other",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = ConversionHelp(sourceType, targetType, form, analysis,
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
                $"operator `{comparison.Operator}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — the `{source}` value has not passed `{target}`'s validation, so the " +
                "conversion can fail at run time",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = ConversionHelp(sourceType, targetType, form, analysis,
                    (_, converts) => HelpPolicy.BuilderAdvice(sourceAlias, converts)),
            });
            return true;
        }

        if (sourceAlias && !targetAlias && MeetsAliasBase(sourceType, targetType, analysis, out var onChain))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AliasBaseComparison,
                $"operator `{comparison.Operator}` converts `{source}` to {(onChain ? "its base type" : "raw numeric type")} `{target}` inside " +
                $"its operands, {because} — the `{target}` values have not passed `{source}`'s " +
                "validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error,
                comparison.Location)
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
            || !open.Add(left.Type.Format() + " | " + right.Type.Format()))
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
            && open.Add(l.Type.Format() + " | " + r.Type.Format()))
            for (var i = 0; i < l.TypeArguments.Count; i++)
                if (!RawCompares(l.TypeArguments[i], r.TypeArguments[i], inside: true, analysis))
                    return RawPair(l.TypeArguments[i], r.TypeArguments[i], analysis, open);
        return $"{TypeProse.Describe(l.Type.Format())} and {TypeProse.Describe(r.Type.Format())}";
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
        if (!open.Add(resolved.Type.Format()))
            return type;
        var arguments = resolved.TypeArguments.Select(argument => Raw(argument, analysis, open)).ToList();
        open.Remove(resolved.Type.Format());
        return new BoundType(
            new TypeRef(resolved.Type.Name, [.. arguments.Select(argument => argument.Type)], resolved.Type.Location),
            resolved.Identity, arguments);
    }

    /// <summary>The help of a value converted to an alias it is not: the
    /// advice <paramref name="advise"/> gives where the source's raw value,
    /// its elements unwrapped too, lands at the target as a stored value does
    /// (<see cref="ConversionLattice.StoredLands"/>), so validating it can
    /// succeed, and where it does not. The advice also reads whether reaching
    /// that raw value unwraps alias elements of the source.</summary>
    private static string ConversionHelp(
        BoundType source, BoundType target, AstNode site, ModuleAnalysis analysis, System.Func<bool, bool, Advice> advise)
    {
        var raw = Raw(source, analysis, []);
        var converts = ConversionLattice.StoredLands(raw, target, analysis);
        var elements = !string.Equals(raw.Type.Format(), Base(source, analysis).Type.Format(), System.StringComparison.Ordinal);
        return HelpPolicy.Text(advise(elements, converts), converts ? ""
            : $"{TypeProse.Describe(raw.Type.Format())} does not convert to `{DisplayName(target, site, analysis)}`");
    }

    private sealed record Side(
        BoundType? Type, string? Head, IReadOnlyList<Side?> Elements, bool Built, AstNode? Builder = null)
    {
        public static Side Of(BoundType type, ModuleAnalysis analysis) =>
            Element(type, analysis, new HashSet<BoundTypeIdentity>());

        public static Side? Of(AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, bool landing) =>
            Of(node, builder: null, scope, analysis, landing);

        private static Side? Of(
            AstNode node, AstNode? builder, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, bool landing)
        {
            if (landing && analysis.Facts.HasSiblingRefusalBelow(node, analysis) || NumericNarrowingAnalyzer.IsConstant(node)) return null;
            switch (node)
            {
                case SomeExpr some:
                    return new Side(null, "Option", [Of(some.Value, some, scope, analysis, landing)], Built: true);
                case ListExpr list:
                    return new Side(null, "List", list.Elements.Select(e => Of(e, list, scope, analysis, landing)).ToList(), Built: true);
                case CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments.Count: > 0 } repeat:
                    return new Side(null, "List", [Of(repeat.Arguments[0], repeat, scope, analysis, landing)], Built: true);
            }
            var bound = OperandType(node, scope, analysis);
            if (bound is not null
                && Container(bound, analysis, new HashSet<BoundTypeIdentity>()) is { } container)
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
        analysis.DeclarationOf(type)?.Declaration is TypeAliasDecl;

    internal static bool CheckBoundSiblingComparison(BinaryExpr comparison, BoundType left, BoundType right,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics) =>
        ConversionLattice.Siblings(left, right, analysis) is { } pair
        && JudgeComparison(comparison, pair.Value, pair.Slot,
            inside: !ModuleAnalysis.SameType(left, pair.Value) || !ModuleAnalysis.SameType(right, pair.Slot),
            analysis, diagnostics);

    internal static bool OwnsDistinctAliasComparison(BoundType? left, BoundType? right, ModuleAnalysis analysis) =>
        left is not null && right is not null && left.Identity != right.Identity && IsAlias(left, analysis) && IsAlias(right, analysis)
        && !analysis.AliasChainContains(left, right) && !analysis.AliasChainContains(right, left);

    private static void CheckArguments(
        CallExpr call,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        // A receiver call such as `m.Add(f)` passes its receiver as the first argument.
        var (callee, arguments) = analysis.ReceiverCallOf(call) is { } receiverCall
            ? (analysis.FunctionOf(receiverCall.Function), (IReadOnlyList<AstNode>)[receiverCall.Receiver, .. call.Arguments])
            : (ResolveCallee(call.Target, analysis.FunctionsByName, symbols), call.Arguments);
        if (callee is null || callee.Params.Count != arguments.Count)
            return;

        for (var i = 0; i < arguments.Count; i++)
        {
            // Bind the parameter where its declaration writes it; a same-named caller alias is another type.
            var param = callee.Params[i];
            if (OperandType(arguments[i], scope, analysis) is not { } argBound
                || analysis.BindType(param.Type) is not { } paramBound
                || !OwnsDistinctAliasComparison(argBound, paramBound, analysis))
                continue;
            var argType = DisplayName(argBound, call, analysis);
            var paramType = DisplayName(paramBound, call, analysis);

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"argument {i + 1} of `{callee.Name}` has type `{argType}`, but parameter " +
                $"`{param.Name}` is declared `{paramType}` — distinct constrained aliases never " +
                "coerce to each other",
                DiagnosticSeverity.Error,
                arguments[i].Location)
            {
                Help = ConversionHelp(argBound, paramBound, call, analysis, HelpPolicy.ArgumentAdvice),
            });
        }
    }

    private static FunctionDecl? ResolveCallee(
        AstNode target,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        SymbolTable symbols)
    {
        switch (target)
        {
            case IdentifierExpr id:
                if (functions.TryGetValue(id.Name, out var local))
                    return local;
                return symbols.ResolveFunction(id.Name)?.Declaration as FunctionDecl;

            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
            {
                var name = qid.Parts[^1];
                var qualifier = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
                if (symbols.ResolveFunction(qualifier + "." + name)?.Declaration is FunctionDecl direct)
                    return direct;
                var last = qid.Parts[^2];
                return symbols.ResolveFunction(last + "." + name)?.Declaration as FunctionDecl;
            }

            default:
                return null;
        }
    }
}
