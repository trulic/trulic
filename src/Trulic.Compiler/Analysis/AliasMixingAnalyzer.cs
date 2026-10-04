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
/// <see cref="ExpressionTypes.ResolveDeclaredType"/>, and alias chains from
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

        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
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

        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            var sites = BoundSites.Collect(root, analysis, n => n is CallExpr);
            foreach (var site in sites)
                CheckArguments((CallExpr)site.Node, site.Scope, analysis, symbols, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// Classifies a typed <c>==</c>/<c>!=</c> against the §3.3 lattice: same
    /// declared type and base-only comparisons pass; two aliases pass only when
    /// chain-related (one widens to the other); two unrelated aliases are
    /// <c>TRULIC2093</c>; an alias against a type on its own chain — which,
    /// for a non-alias operand, is its primitive base — is <c>TRULIC2094</c>.
    /// An alias against an UNRELATED non-alias type is left to the future full
    /// type checker: it is a plain type error, not an alias-coercion hazard.
    /// </summary>
    internal static void CheckComparison(
        BinaryExpr comparison,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // `o == Some(0)` over an `Option<Age>` is `a == 0` over an `Age` one
        // envelope in (#970): the payload has not passed the alias's
        // validation either, so the same refusal answers both spellings.
        if (ExpressionTypes.OptionPayloadElement(comparison, scope, site, analysis) is { } payload
            && analysis.IsAliasName(payload.Element.Type.Name))
        {
            diagnostics.Add(AliasBaseComparison(
                comparison, payload.Element.Type.Name, PayloadBase(payload.Literal)));
            return;
        }

        var left = ExpressionTypes.ResolveDeclaredType(comparison.Left, scope, analysis);
        var right = ExpressionTypes.ResolveDeclaredType(comparison.Right, scope, analysis);
        if (left is null || right is null) return;
        if (string.Equals(left, right, System.StringComparison.Ordinal)) return;

        var leftAlias = analysis.IsAliasName(left);
        var rightAlias = analysis.IsAliasName(right);
        if (!leftAlias && !rightAlias) return;

        if (OwnsDistinctAliasComparison(left, right, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DistinctAliasMixing,
                $"operator `{comparison.Operator}` mixes distinct constrained aliases `{left}` and " +
                $"`{right}` — sibling aliases are nominally distinct even when they share a base " +
                "type, so comparing them defeats the distinction the aliases exist to create",
                DiagnosticSeverity.Error,
                comparison.Location)
            {
                Help = "unwrap both operands explicitly (`.Value`) if the underlying values are " +
                       "really meant to be compared",
            });
            return;
        }
        if (leftAlias && rightAlias) return;

        var (alias, other) = leftAlias ? (left, right) : (right, left);
        if (!analysis.AliasChainContains(alias, other))
            return; // unrelated types — a plain type error, not an alias-coercion hazard

        diagnostics.Add(AliasBaseComparison(comparison, alias, other));
    }

    private static Diagnostic AliasBaseComparison(BinaryExpr comparison, string alias, string other) =>
        new(
            DiagnosticCodes.AliasBaseComparison,
            $"operator `{comparison.Operator}` compares `{alias}` with its base type `{other}` — " +
            $"the base operand has not passed `{alias}`'s validation, so the comparison crosses " +
            "the alias's nominal boundary",
            DiagnosticSeverity.Error,
            comparison.Location)
        {
            Help = $"unwrap the alias explicitly (`.Value`) to compare raw `{other}` values, or " +
                   $"widen it first through a `{other}`-annotated `let`",
        };

    /// <summary>The base a payload literal denotes on its own.</summary>
    private static string PayloadBase(LiteralExpr literal) => literal.Kind switch
    {
        LiteralKind.String => "String",
        LiteralKind.Decimal => "Decimal",
        _ => "Integer",
    };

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
            var argType = ExpressionTypes.ResolveDeclaredType(call.Arguments[i], scope, analysis);
            if (argType is null) continue;
            var param = callee.Params[i];
            var paramType = param.Type.Name;
            if (string.Equals(argType, paramType, System.StringComparison.Ordinal)) continue;
            if (!analysis.IsAliasName(argType) || !analysis.IsAliasName(paramType)) continue;
            if (analysis.AliasChainContains(argType, paramType)
                || analysis.AliasChainContains(paramType, argType))
            {
                continue; // chain-related: widening, not a sibling mix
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
