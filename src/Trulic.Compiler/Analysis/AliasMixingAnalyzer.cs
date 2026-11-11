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
/// <see cref="ExpressionTypes.TypeNameOf"/>, and alias chains from
/// <see cref="ModuleAnalysis"/>. An operand the binder cannot type — a call
/// result, a lambda parameter, an explicit <c>.Value</c> unwrap — stays
/// SILENT (honest refusal, no false positives); the full expression-level
/// type checker remains future work.</para>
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
    /// <c>Price == Money</c> is. An alias over a container is read through its
    /// base, after its own name is judged. A list literal,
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
        List<Diagnostic> diagnostics)
    {
        // `o == Some(0)` over an `Option<Adult>` is `a == 0` over an `Adult`
        // one envelope in (#970): the constant has not passed the alias's
        // check, and the conversion that would run it can throw, so a
        // constrained element is judged against its base as the bare spelling
        // is. An unconstrained element has no check to run, so its payload
        // takes the alias as a constant takes the other operand's type below.
        if (ExpressionTypes.SpelledOptionPayloadElement(comparison, scope, site, analysis) is { } payload
            && analysis.AliasChecksOf(payload.Element).Count > 0
            && ScalarEqualityAnalyzer.OptionPayloadOutsideElementRange(
                comparison, scope, site, analysis) is null
            && JudgeComparison(
                comparison, payload.Element.Type.Name, payload.ElementBase, inside: false,
                analysis, diagnostics))
        {
            return;
        }

        var leftForm = TakesTheOtherSide(comparison.Left);
        var rightForm = TakesTheOtherSide(comparison.Right);
        if (!leftForm && !rightForm
            && ExpressionTypes.TypeNameOf(comparison.Left, scope, analysis) is { } left
            && ExpressionTypes.TypeNameOf(comparison.Right, scope, analysis) is { } right
            && !string.Equals(left, right, System.StringComparison.Ordinal)
            && (analysis.IsAliasName(left) || analysis.IsAliasName(right)))
        {
            JudgeComparison(comparison, left, right, inside: false, analysis, diagnostics);
            return;
        }

        var leftSide = Side.Of(comparison.Left, scope, analysis);
        var rightSide = Side.Of(comparison.Right, scope, analysis);
        if (leftSide?.Head is null || rightSide?.Head is null) return;
        var walk = new Walk(comparison, analysis, diagnostics);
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
    private sealed class Walk(BinaryExpr comparison, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        /// <summary>Two sides that take no type from each other.</summary>
        public bool Compare(Side left, Side right, bool root = false)
        {
            if (!root && left.Name is { } l && right.Name is { } r
                && JudgeComparison(comparison, l, r, inside: true, analysis, diagnostics))
                return true;
            return Pairs(left, right, (x, y) => Compare(x, y));
        }

        /// <summary>
        /// A builder (<paramref name="form"/>) against a declared side. The
        /// builder takes the declared type, so each element it holds directly
        /// converts to the declared element type. A declared container inside
        /// the builder is not converted.
        /// </summary>
        public bool Convert(Side form, Side declared, bool convertedIsLeft)
        {
            if (!form.Built)
            {
                if (form.Head is not null)
                    return convertedIsLeft ? Compare(form, declared) : Compare(declared, form);
                return form is { Name: { } source, Builder: { } builder } && declared is { Head: null, Name: { } target }
                    && JudgeConversion(comparison, source, target, builder, analysis, diagnostics);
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

    private static bool NumericRepresentationsMeet(string left, string right, ModuleAnalysis analysis) =>
        analysis.BaseTypeName(left) is { } l && Binding.ConversionLattice.IsNumeric(l)
        && analysis.BaseTypeName(right) is { } r && Binding.ConversionLattice.IsNumeric(r);

    /// <summary>
    /// One pair of declared names that meet at an equality, as operands or as
    /// elements of them. Reports a refusal and answers whether it did.
    /// </summary>
    private static bool JudgeComparison(
        BinaryExpr comparison, string left, string right, bool inside,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (string.Equals(left, right, System.StringComparison.Ordinal)) return false;
        var leftAlias = analysis.IsAliasName(left);
        var rightAlias = analysis.IsAliasName(right);
        if (!leftAlias && !rightAlias) return false;
        var where = inside ? " inside its operands" : "";

        if (OwnsDistinctAliasComparison(left, right, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` mixes distinct constrained aliases `{left}` and " +
                $"`{right}`{where} — sibling aliases are nominally distinct even when they share a base " +
                "type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = "unwrap both operands explicitly (`.Value`) if the underlying values are " +
                       "really meant to be compared",
            });
            return true;
        }
        if (leftAlias && rightAlias) return false;

        var (alias, other) = leftAlias ? (left, right) : (right, left);
        var onChain = analysis.AliasChainContains(alias, other);
        if (!onChain && !NumericRepresentationsMeet(alias, other, analysis))
            return false; // unrelated types — a plain type error, not an alias-coercion hazard

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.AliasBaseComparison,
            $"operator `{comparison.Operator}` compares `{alias}` with " +
            $"{(onChain ? "its base type" : "raw numeric type")} `{other}`{where} — " +
            $"the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the " +
            "comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error,
            comparison.Location)
        {
            Help = onChain
                ? $"unwrap the alias explicitly (`.Value`) to compare raw `{other}` values, or " +
                  $"widen it first through a `{other}`-annotated `let`"
                : "unwrap the alias explicitly (`.Value`) to compare the numeric values",
        });
        return true;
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
        BinaryExpr comparison, string source, string target, AstNode form,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (string.Equals(source, target, System.StringComparison.Ordinal)) return false;
        var sourceAlias = analysis.IsAliasName(source);
        var targetAlias = analysis.IsAliasName(target);
        if (!sourceAlias && !targetAlias) return false;
        var spelled = form switch
        {
            SomeExpr => "`Some(…)`",
            ListExpr => "list literal",
            _ => "`List.Repeat(…)`",
        };
        var because = $"because the {spelled} takes the type of the other operand";

        if (OwnsDistinctAliasComparison(source, target, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — distinct constrained aliases never coerce to each other",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = $"build the operand from a `{target}` value, or unwrap explicitly (`.Value`) and " +
                       $"re-validate through `{target}`",
            });
            return true;
        }

        if (targetAlias && (analysis.AliasChainContains(target, source) || !sourceAlias && NumericRepresentationsMeet(target, source, analysis)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AliasBaseComparison,
                $"operator `{comparison.Operator}` converts `{source}` to `{target}` inside its operands, " +
                $"{because} — the `{source}` value has not passed `{target}`'s validation, so the " +
                "conversion can fail at run time",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = $"build the operand from a `{target}` value, or unwrap the other operand explicitly " +
                       $"(`.Value`) to compare raw `{source}` values",
            });
            return true;
        }

        if (sourceAlias && !targetAlias && (analysis.AliasChainContains(source, target) || NumericRepresentationsMeet(source, target, analysis)))
        {
            var onChain = analysis.AliasChainContains(source, target);
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AliasBaseComparison,
                $"operator `{comparison.Operator}` converts `{source}` to {(onChain ? "its base type" : "raw numeric type")} `{target}` inside " +
                $"its operands, {because} — the `{target}` values have not passed `{source}`'s " +
                "validation, so the comparison crosses the alias's nominal boundary",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = onChain
                    ? $"unwrap the alias explicitly (`.Value`) to compare raw `{target}` values"
                    : "unwrap the alias explicitly (`.Value`) to compare the numeric values",
            });
            return true;
        }
        return false;
    }

    /// <summary>
    /// An operand as the lattice reads it: its declared <see cref="Name"/>,
    /// and the container kind (<see cref="Head"/>) and elements of its base,
    /// when the base is a built-in container. A list literal,
    /// <c>List.Repeat(…)</c> and <c>Some(…)</c> are <see cref="Built"/>: they
    /// have no name, and take the other operand's type. An element they hold
    /// directly carries its <see cref="Builder"/>. A constant takes the other
    /// operand's type (<see cref="NumericNarrowingAnalyzer.IsConstant"/>), so
    /// it is null, and so is an operand the binder cannot type.
    /// </summary>
    private sealed record Side(
        string? Name, string? Head, IReadOnlyList<Side?> Elements, bool Built, AstNode? Builder = null)
    {
        public static Side? Of(AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
            Of(node, builder: null, scope, analysis);

        private static Side? Of(
            AstNode node, AstNode? builder, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
        {
            if (NumericNarrowingAnalyzer.IsConstant(node)) return null;
            switch (node)
            {
                case SomeExpr some:
                    return new Side(null, "Option", [Of(some.Value, some, scope, analysis)], Built: true);
                case ListExpr list:
                    return new Side(null, "List", list.Elements.Select(e => Of(e, list, scope, analysis)).ToList(), Built: true);
                case CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments.Count: > 0 } repeat:
                    return new Side(null, "List", [Of(repeat.Arguments[0], repeat, scope, analysis)], Built: true);
            }
            var name = ExpressionTypes.TypeNameOf(node, scope, analysis);
            if (ExpressionTypes.BoundTypeOf(node, scope, analysis) is { } bound
                && Container(bound, node, analysis, new HashSet<BoundTypeIdentity>()) is { } container)
                return new Side(name, container.Head, container.Elements, Built: false, builder);
            return name is null ? null : new Side(name, null, [], Built: false, builder);
        }

        /// <summary>The container kind and elements of <paramref name="type"/>'s
        /// base, through an alias over a container. <paramref name="open"/> holds
        /// the declared types being read on this path: an alias that names
        /// itself (<c>type Pile: List&lt;Option&lt;Pile&gt;&gt;</c>) is read once,
        /// and where it recurs it is read by its name alone, as a type that is
        /// no container is.</summary>
        private static (string Head, IReadOnlyList<Side?> Elements)? Container(
            BoundType type, AstNode node, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> open)
        {
            if ((analysis.ResolveBaseType(type)?.Base ?? type) is not
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: > 0,
                } resolved
                || !SymbolTable.BuiltInGenericArities.ContainsKey(name))
                return null;
            var declared = type.Identity is BoundTypeIdentity.Declared && open.Add(type.Identity);
            try
            {
                return (name, resolved.TypeArguments.Select(argument => Element(argument, node, analysis, open)).ToList());
            }
            finally
            {
                if (declared)
                    open.Remove(type.Identity);
            }
        }

        private static Side? Element(BoundType type, AstNode node, ModuleAnalysis analysis, HashSet<BoundTypeIdentity> open)
        {
            var name = ExpressionTypes.NameHere(type, node, analysis);
            if (!open.Contains(type.Identity) && Container(type, node, analysis, open) is { } container)
                return new Side(name, container.Head, container.Elements, Built: false);
            return name is null ? null : new Side(name, null, [], Built: false);
        }
    }

    internal static bool OwnsDistinctAliasComparison(
        string? left, string? right, ModuleAnalysis analysis)
    {
        if (left is null || right is null) return false;
        if (string.Equals(left, right, System.StringComparison.Ordinal)) return false;
        if (!analysis.IsAliasName(left) || !analysis.IsAliasName(right)) return false;
        return !analysis.AliasChainContains(left, right)
            && !analysis.AliasChainContains(right, left);
    }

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
            var argType = ExpressionTypes.TypeNameOf(call.Arguments[i], scope, analysis);
            if (argType is null) continue;
            var param = callee.Params[i];
            var paramType = param.Type.Name;
            // The parameter's type is the one the callee's declaration writes,
            // bound where it is written: an imported callee's `Years` is its
            // module's, never this module's alias of that name (Codex round 3
            // on #1286). The argument's name is read here.
            if (analysis.BindType(param.Type) is { } paramBound
                && analysis.BindTypeName(argType) is { } argBound)
            {
                if (paramBound.Identity == argBound.Identity) continue;
                if (analysis.DeclarationOf(argBound)?.Declaration is not TypeAliasDecl
                    || analysis.DeclarationOf(paramBound)?.Declaration is not TypeAliasDecl) continue;
                if (analysis.AliasChainContains(argBound, paramBound)
                    || analysis.AliasChainContains(paramBound, argBound))
                {
                    continue; // chain-related: widening, not a sibling mix
                }
            }
            else
            {
                if (string.Equals(argType, paramType, System.StringComparison.Ordinal)) continue;
                if (!analysis.IsAliasName(argType) || !analysis.IsAliasName(paramType)) continue;
                if (analysis.AliasChainContains(argType, paramType)
                    || analysis.AliasChainContains(paramType, argType))
                {
                    continue; // chain-related: widening, not a sibling mix
                }
            }

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"argument {i + 1} of `{callee.Name}` has type `{argType}`, but parameter " +
                $"`{param.Name}` is declared `{paramType}` — distinct constrained aliases never " +
                "coerce to each other",
                DiagnosticSeverity.Error,
                call.Arguments[i].Location)
            {
                Help = $"pass a `{paramType}` value, or unwrap explicitly (`.Value`) and " +
                       $"re-validate through `{paramType}` at the boundary",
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
