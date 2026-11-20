using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces nominal isolation of constrained aliases (#374, the ratified
/// coercion lattice of §3.3): <c>==</c>/<c>!=</c> whose operands mix two
/// DISTINCT aliases (<see cref="DiagnosticCodes.DistinctAliasMixing"/>) or an
/// alias with its own base type (<see
/// cref="DiagnosticCodes.AliasBaseComparison"/>), and call arguments passing
/// one alias where a distinct alias is declared — the two verified hazards
/// where the emitted implicit conversions silently defeat (or, post-#371,
/// throw across) the nominal boundary. Alias→base widening stays implicit and
/// legal; base→alias narrowing at a call/construction stays the #371 seam's
/// concern; chain-related aliases (<c>type A: B</c> vs <c>B</c>) widen and are
/// never siblings.
///
/// <para>The pass CONSUMES the binder, never re-derives it: comparisons come
/// from <see cref="ExpressionRootEnumerator"/>, while call arguments use
/// <see cref="CodeRootEnumerator"/>. <see cref="ScalarEqualityAnalyzer"/>
/// also hands synthesized rows to <see cref="CheckComparison"/> according to
/// <see cref="ClaimRowComparison.DispatchesAliasOwner"/>. Scope/shadowing comes from
/// <see cref="BoundSites"/>, operand types from
/// <see cref="TypedModule"/>, and alias chains from
/// <see cref="ModuleAnalysis"/>. An operand the binder cannot type stays
/// silent.</para>
/// </summary>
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
            var sites = BoundSites.Collect(root, analysis,
                n => n is BinaryExpr { Operator: "==" or "!=" });
            foreach (var site in sites)
            {
                CheckComparison(
                    (BinaryExpr)site.Node, site.Scope, ExpressionTypes.SiteTypes.Of(site),
                    analysis, diagnostics);
            }
        }

        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = BoundSites.Collect(root, analysis, n => n is CallExpr);
            foreach (var site in sites)
                CheckArguments((CallExpr)site.Node, site.Scope, analysis, symbols, diagnostics);
        }

        return diagnostics;
    }

    private static BoundType? OperandType(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        analysis.Typed.TryGetType(node, out var type) ? type : ExpressionTypes.BoundTypeOf(node, scope, analysis);

    private static string DisplayName(BoundType type, AstNode site, ModuleAnalysis analysis)
    {
        var name = ExpressionTypes.NameHere(type, site, analysis)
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

    /// <summary>
    /// Classifies a typed <c>==</c>/<c>!=</c> against the §3.3 lattice: same
    /// declared type and base-only comparisons pass; two aliases pass only when
    /// chain-related (one widens to the other); two unrelated aliases are
    /// <c>TRULIC2093</c>; an alias against a type on its own chain — which,
    /// for a non-alias operand, is its primitive base — is <c>TRULIC2094</c>.
    /// Numeric aliases also keep this boundary against other raw numeric representations.
    /// Unrelated nonnumeric pairs remain the type checker's question.
    /// <para>
    /// The lattice also judges the elements of a built-in container, at any
    /// depth (#1151): the element of a <c>List</c>, the payload of an
    /// <c>Option</c>, and the key and value of a <c>Map</c>.
    /// <c>List&lt;Price&gt; == List&lt;Money&gt;</c> is <c>TRULIC2093</c>, as
    /// <c>Price == Money</c> is. <see cref="Walk.Compare"/> owns the outer
    /// boundary of an alias over a container. A list literal,
    /// <c>List.Repeat(…)</c> and a <c>Some(…)</c> take the type of the other
    /// operand, alias and all (#1104, #1140). Against a declared operand, each
    /// element they hold directly is converted to the declared element type
    /// (<see cref="JudgeConversion"/>). A declared container they hold is not
    /// converted, so its elements compare as declared operands do, and so do
    /// the elements of two of them on both sides.
    /// </para>
    /// </summary>
    internal static void CheckComparison(
        BinaryExpr comparison,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        bool landing = false)
    {
        if (scope is not TypedScope)
            scope = new TypedScope(scope, site.Types,
                site.BoundTypes ?? new Dictionary<string, BoundType>(), site.Binders ?? new HashSet<string>());

        CheckOperands(comparison, new ComparisonOperand(comparison.Left, scope, site),
            new ComparisonOperand(comparison.Right, scope, site), analysis, diagnostics, landing);
    }

    private sealed record ComparisonOperand(
        AstNode Node, IReadOnlyDictionary<string, string> Scope, ExpressionTypes.SiteTypes Site,
        bool IsBranchResult = false)
    {
        public IEnumerable<ComparisonOperand> Results(ModuleAnalysis analysis)
        {
            var leaves = ResultFlow.Leaves(Node).ToList();
            return BoundSites.CollectUnder(Node, Scope, Site.Types, Site.BoundTypes, analysis,
                    candidate => leaves.Any(leaf => ReferenceEquals(leaf, candidate)))
                .Select(result => new ComparisonOperand(result.Node, result.Scope, ExpressionTypes.SiteTypes.Of(result), IsBranchResult: true));
        }
    }

    private static void CheckOperands(
        BinaryExpr comparison, ComparisonOperand leftOperand, ComparisonOperand rightOperand,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing,
        bool expandResults = true, bool? siblingsOnly = null)
    {
        var onlySiblings = siblingsOnly ?? landing;
        if (expandResults && (ResultFlow.Branches(leftOperand.Node) || ResultFlow.Branches(rightOperand.Node)))
        {
            var lefts = ResultFlow.Branches(leftOperand.Node) ? leftOperand.Results(analysis) : [leftOperand];
            var rights = ResultFlow.Branches(rightOperand.Node) ? rightOperand.Results(analysis) : [rightOperand];
            foreach (var leftResult in lefts)
                foreach (var rightResult in rights)
                {
                    var before = diagnostics.Count;
                    CheckOperands(comparison, leftResult, rightResult, analysis, diagnostics, landing, siblingsOnly: true);
                    if (diagnostics.Count != before) return;
                }
            if (!onlySiblings)
                CheckOperands(comparison, leftOperand, rightOperand, analysis, diagnostics, landing,
                    expandResults: false, siblingsOnly: false);
            return;
        }
        if (landing && (leftOperand.IsBranchResult && analysis.Typed.HoleAt(leftOperand.Node) is not null
            || rightOperand.IsBranchResult && analysis.Typed.HoleAt(rightOperand.Node) is not null))
            return;
        comparison = comparison with { Left = leftOperand.Node, Right = rightOperand.Node };
        var payloadSite = comparison.Left is SomeExpr ? rightOperand : leftOperand;
        var scope = payloadSite.Scope;
        var site = payloadSite.Site;

        // `o == Some(0)` over an `Option<Adult>` is `a == 0` over an `Adult`
        // one envelope in (#970): the constant has not passed the alias's
        // check, and the conversion that would run it can throw, so a
        // constrained element is judged against its base as the bare spelling
        // is. An unconstrained element has no check to run, so its payload
        // takes the alias as a constant takes the other operand's type below.
        if (!onlySiblings && ExpressionTypes.SpelledOptionPayloadElement(comparison, scope, site, analysis) is { } payload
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
            && OperandType(comparison.Left, leftOperand.Scope, analysis) is { } left
            && OperandType(comparison.Right, rightOperand.Scope, analysis) is { } right
            && ContainerBoundary(left, right, analysis) is null
            && JudgeComparison(comparison, left, right, inside: false, analysis, diagnostics, onlySiblings))
        {
            return;
        }

        var leftSide = Side.Of(comparison.Left, leftOperand.Scope, analysis);
        var rightSide = Side.Of(comparison.Right, rightOperand.Scope, analysis);
        if (leftSide?.Head is null || rightSide?.Head is null) return;
        var walk = new Walk(comparison, analysis, diagnostics, landing, onlySiblings);
        if (leftForm != rightForm)
            walk.Convert(leftForm ? leftSide : rightSide, leftForm ? rightSide : leftSide, convertedIsLeft: leftForm);
        else
            walk.Compare(leftSide, rightSide, root: true);
    }

    /// <summary>
    /// The walk over two operands of one container kind, at any depth. It
    /// reports the first pair the lattice refuses and answers whether it did.
    /// A <c>List</c> literal holds one element for each item, and each is
    /// judged.
    /// </summary>
    private sealed class Walk(BinaryExpr comparison, ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing, bool siblingsOnly)
    {
        /// <summary>Two sides that take no type from each other.</summary>
        public bool Compare(Side left, Side right, bool root = false, bool? siblingResults = null)
        {
            var onlySiblings = siblingResults ?? siblingsOnly;
            if (landing && (left.Value is { } leftValue && analysis.Typed.HoleAt(leftValue) is not null
                || right.Value is { } rightValue && analysis.Typed.HoleAt(rightValue) is not null))
                return false;
            if (left.Alternatives is { } lefts)
            {
                if (lefts.Any(result => result is not null && Compare(result, right, root, siblingResults: true))) return true;
                return Compare(left with { Alternatives = null }, right, root, onlySiblings);
            }
            if (right.Alternatives is { } rights)
            {
                if (rights.Any(result => result is not null && Compare(left, result, root, siblingResults: true))) return true;
                return Compare(left, right with { Alternatives = null }, root, onlySiblings);
            }
            if (left.Type is { } leftType && right.Type is { } rightType
                && ContainerBoundary(leftType, rightType, analysis) is { } boundary)
            {
                if (Pairs(left, right, (x, y) => Compare(x, y, siblingResults: onlySiblings))) return true;
                if (onlySiblings) return false;
                ReportAliasBaseComparison(comparison, boundary.Alias, boundary.Other, inside: !root, onChain: ModuleAnalysis.SameType(boundary.Base, boundary.Other), analysis, diagnostics);
                return true;
            }
            if (!root && left.Type is { } l && right.Type is { } r
                && JudgeComparison(comparison, l, r, inside: true, analysis, diagnostics, onlySiblings))
                return true;
            return Pairs(left, right, (x, y) => Compare(x, y, siblingResults: onlySiblings));
        }

        /// <summary>
        /// A builder (<paramref name="form"/>) against a declared side. The
        /// builder takes the declared type, so each element it holds directly
        /// converts to the declared element type. A declared container inside
        /// the builder is not converted.
        /// </summary>
        public bool Convert(Side form, Side declared, bool convertedIsLeft, bool? siblingResults = null)
        {
            var onlySiblings = siblingResults ?? siblingsOnly;
            if (form.Alternatives is { } forms)
            {
                if (forms.Any(result => result is not null && Convert(result, declared, convertedIsLeft, siblingResults: true))) return true;
                return Convert(form with { Alternatives = null }, declared, convertedIsLeft, onlySiblings);
            }
            if (declared.Alternatives is { } declarations)
            {
                if (declarations.Any(result => result is not null && Convert(form, result, convertedIsLeft, siblingResults: true))) return true;
                return Convert(form, declared with { Alternatives = null }, convertedIsLeft, onlySiblings);
            }
            if (!form.Built)
            {
                if (form.Head is not null)
                    return convertedIsLeft ? Compare(form, declared, siblingResults: onlySiblings) : Compare(declared, form, siblingResults: onlySiblings);
                return form is { Type: { } source, Builder: { } builder } && declared is { Head: null, Type: { } target }
                    && (!landing || form.Value is { } value && analysis.Typed.HoleAt(value) is null)
                    && (!onlySiblings || OwnsDistinctAliasComparison(source, target, analysis))
                    && JudgeConversion(comparison, source, target, builder, analysis, diagnostics);
            }
            return Pairs(form, declared, (x, y) => Convert(x, y, convertedIsLeft, onlySiblings));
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

    /// <summary>
    /// One pair of declared names that meet at an equality, as operands or as
    /// elements of them. Reports a refusal and answers whether it did.
    /// </summary>
    private static bool JudgeComparison(
        BinaryExpr comparison, BoundType leftType, BoundType rightType, bool inside,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics, bool landing = false)
    {
        if (leftType.Identity == rightType.Identity) return false;
        var leftAlias = IsAlias(leftType, analysis);
        var rightAlias = IsAlias(rightType, analysis);
        if (!leftAlias && !rightAlias) return false;

        if (OwnsDistinctAliasComparison(leftType, rightType, analysis))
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
                Help = inside
                    ? "unwrap the contained alias chains to their raw bases before comparing the containers"
                    : "unwrap every alias layer on both operands before comparing the underlying values",
            });
            return true;
        }
        if (landing || leftAlias && rightAlias) return false;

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
            Help = inside
                ? "unwrap the contained alias values through every alias layer before comparing the containers"
                : IsComparisonContainer(otherType)
                ? "unwrap every layer of the container alias before comparing the containers"
                : "unwrap every alias layer before comparing the underlying values",
        });
    }

    /// <summary>
    /// An element of a list literal, <c>List.Repeat(…)</c> or <c>Some(…)</c>
    /// that takes the element type of a declared operand. Only a widening
    /// from one alias to an alias on its chain is legal. Two distinct aliases
    /// are <c>TRULIC2093</c>, as a call argument is (<see cref="CheckArguments"/>).
    /// A narrowing (a base or a wider alias to a narrower alias) runs the
    /// target's validation and can throw, and a widening to the base crosses
    /// the alias's boundary as <c>Price == Decimal</c> does: both are
    /// <c>TRULIC2094</c>.
    /// </summary>
    private static bool JudgeConversion(
        BinaryExpr comparison, BoundType sourceType, BoundType targetType, AstNode form,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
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
            _ when ListBuilders.IsRepeat(form) => "`List.Repeat(…)`",
            _ => "list value",
        };
        var because = $"because the {spelled} takes the type of the other operand";

        if (OwnsDistinctAliasComparison(sourceType, targetType, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — distinct constrained aliases never coerce to each other",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = BuilderValidationHelp(sourceAlias),
            });
            return true;
        }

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
                Help = BuilderValidationHelp(sourceAlias),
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
                Help = "unwrap every alias layer on the source value before building the operand",
            });
            return true;
        }
        return false;
    }

    private static string BuilderValidationHelp(bool sourceAlias) =>
        sourceAlias
            ? "use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias"
            : "use a value of the expected alias, or validate the source value for that alias";

    /// <summary>
    /// An operand as the lattice reads it: its declared <see cref="Type"/>,
    /// and the container kind (<see cref="Head"/>) and elements of its base,
    /// when the base is a built-in container. A list literal,
    /// <c>List.Repeat(…)</c> and <c>Some(…)</c> are <see cref="Built"/>: they
    /// have no name, and take the other operand's type. An element they hold
    /// directly carries its <see cref="Builder"/>. A constant takes the other
    /// operand's type (<see cref="NumericNarrowingAnalyzer.IsConstant"/>), so
    /// it is null, and so is an operand the binder cannot type.
    /// </summary>
    private sealed record Side(
        BoundType? Type, string? Head, IReadOnlyList<Side?> Elements, bool Built, AstNode? Builder = null,
        IReadOnlyList<Side?>? Alternatives = null, AstNode? Value = null)
    {
        public static Side? Of(AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
            Of(node, builder: null, scope, analysis);

        private static Side? Of(
            AstNode node, AstNode? builder, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
        {
            if (NumericNarrowingAnalyzer.IsConstant(node)) return null;
            if (ResultFlow.Parts(node, includeUnbranchedBuilders: true) is { } parts)
            {
                var typed = scope as TypedScope;
                var sites = BoundSites.CollectUnder(node, scope, typed?.Types ?? new Dictionary<string, TypeRef>(),
                    typed?.BoundTypes, analysis, candidate => parts.Any(part => ReferenceEquals(part.Node, candidate) || ReferenceEquals(part.SlotOwner, candidate)));
                Side? Read(ResultFlow.Part part)
                {
                    if (part.SlotOwner is { } owner
                        && sites.FirstOrDefault(site => ReferenceEquals(site.Node, owner)) is { Node: not null } ownerSite
                        && IntrinsicCallAnalyzer.RefusesArguments(ownerSite, analysis)) return null;
                    var site = sites.FirstOrDefault(site => ReferenceEquals(site.Node, part.Node));
                    return site.Node is null ? null : Of(part.Node, part.Builder ?? builder, site.Scope, analysis);
                }
                if (parts.Count > 0 && parts[0].Containers.Length > 0
                    && parts.All(part => part.Containers == parts[0].Containers))
                    return new Side(null, parts[0].Containers.TrimEnd('/'), parts.Select(Read).ToList(), Built: true);
                var whole = OperandType(node, scope, analysis);
                var original = whole is null ? new Side(null, null, [], Built: false)
                    : Element(whole, analysis, new HashSet<BoundTypeIdentity>()) with { Builder = builder, Value = node };
                if (parts.Count == 0) return new Side(null, original.Head, [], Built: true);
                var alternatives = parts.Select(part => part.Containers.Length == 0 ? Read(part)
                    : new Side(null, part.Containers.TrimEnd('/'), [Read(part)], Built: true)).ToList();
                return original with { Alternatives = alternatives,
                    Head = original.Head ?? alternatives.FirstOrDefault(side => side?.Head is not null)?.Head };
            }
            var bound = OperandType(node, scope, analysis);
            if (bound is not null
                && Container(bound, analysis, new HashSet<BoundTypeIdentity>()) is { } container)
                return new Side(bound, container.Head, container.Elements, Built: false, builder, Value: node);
            return bound is null ? null : new Side(bound, null, [], Built: false, builder, Value: node);
        }

        /// <summary>The container kind and elements of <paramref name="type"/>'s
        /// base, through an alias over a container. <paramref name="open"/> holds
        /// the declared types being read on this path: an alias that names
        /// itself (<c>type Pile: List&lt;Option&lt;Pile&gt;&gt;</c>) is read once,
        /// and where it recurs it is read by its name alone, as a type that is
        /// no container is.</summary>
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

    internal static bool OwnsDistinctAliasComparison(BoundType? left, BoundType? right, ModuleAnalysis analysis) =>
        left is not null && right is not null && left.Identity != right.Identity && IsAlias(left, analysis) && IsAlias(right, analysis)
        && !analysis.AliasChainContains(left, right) && !analysis.AliasChainContains(right, left);

    /// <summary>
    /// Flags a call argument whose declared type is a constrained alias bound
    /// to a parameter declared as a DISTINCT alias. Alias→base widening
    /// (alias argument, base parameter) stays implicit and legal; base→alias
    /// narrowing stays the #371 validating-conversion seam's concern; a
    /// chain-related pair widens. Non-function targets — variant constructors,
    /// intrinsics, unresolved names — are not argument-checked.
    /// </summary>
    private static void CheckArguments(
        CallExpr call,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        if (ResolveCallee(call.Target, analysis.FunctionsByName, symbols) is not { } callee
            || callee.Params.Count != call.Arguments.Count)
        {
            return;
        }

        for (var i = 0; i < call.Arguments.Count; i++)
        {
            // Bind the parameter where its declaration writes it; a same-named caller alias is another type.
            var param = callee.Params[i];
            if (OperandType(call.Arguments[i], scope, analysis) is not { } argBound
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
                call.Arguments[i].Location)
            {
                Help = "pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias",
            });
        }
    }

    /// <summary>Resolves a call target to its declaring function (the binder's
    /// module-local <see cref="ModuleAnalysis.FunctionsByName"/> first, then
    /// imported / alias-qualified through the symbol table). Non-function
    /// targets return <c>null</c> and are not argument-checked.
    /// <para>
    /// Resolution is by NAME and arity, which ADR-0030's shared call syntax
    /// makes an unsound question in general — a spelling a variant or error
    /// form also claims names no single declaration.
    /// <c>ModuleAnalysis.CallParameterSlots</c> is the owner that answers it
    /// from the declarations. This walk rides <c>CodeRootEnumerator</c>, so
    /// specification rows and transition heads are out of its reach and no
    /// wrong diagnostic has been produced from it; routing it through the owner
    /// belongs to #763 with the other surviving name-resolvers, not here.
    /// </para></summary>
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
