using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>Reports a binding that has no effect: a <c>let</c>, a parameter or a pattern binder that nothing reads,
/// or that only another binding with no effect reads. Only a pattern binder that could be a misspelled case is an
/// error (ADR-0057). A name that starts with <c>_</c> opts out. Also reports a <c>let</c> that binds a name the
/// binder already has in scope.</summary>
internal static class BindingUseAnalyzer
{
    /// <param name="errorsAt">The locations that already carry an error or an unreachable arm; a binding there, or
    /// in a pattern there, gets no second report.</param>
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir, HashSet<SourceLocation> errorsAt)
    {
        var scope = hir.Analysis.VariantInjectionScope();
        foreach (var decl in hir.Declarations)
        {
            if (decl is BoundProjectionDecl) continue;
            foreach (var diagnostic in Analyze(decl, hir, scope, errorsAt))
                yield return diagnostic;
        }
    }

    private static IEnumerable<Diagnostic> Analyze(
        BoundDecl decl, BoundModule hir, VariantDomains.InjectionScope scope, HashSet<SourceLocation> skip)
    {
        var bindings = new Dictionary<object, Binding>();
        var reads = new List<(object Key, object? Reader)>();
        var lets = new List<LetStatementSyntax>();
        Collect(decl, reader: null, refused: false, hir.Facts, skip, bindings, reads, lets);
        if (decl is BoundFunctionDecl { IsExtern: false, Body: not null } function)
            foreach (var parameter in function.Parameters)
                if (!parameter.Synthesized && parameter.WrittenSyntax?.NameToken is { } name && !OptsOut(parameter.Name))
                    Declare(bindings, ParameterKey(parameter.Name), new Binding(BindingKind.Parameter, parameter.Name, name.Location, Pattern: null));

        var reported = new HashSet<SourceLocation>(skip);
        foreach (var let in lets)
            if (hir.Facts.RebindingOf(let.Node) is { } prior && let.NameToken is { } name && reported.Add(name.Location))
                yield return new Diagnostic(DiagnosticCodes.RepeatedBinding,
                    $"`{name.Value}` is already bound by {Describe(prior)}; a `let` cannot bind a name that is in scope, so give this value its own name",
                    DiagnosticSeverity.Error, name.Location) { Length = name.Value.Length };

        // A read counts only when its reader has an effect; a read inside the value of an unused `let` does not.
        var dead = new HashSet<object>();
        while (bindings.Keys.Where(k => !dead.Contains(k)).ToList() is var alive && alive.Count > 0)
        {
            var live = new HashSet<object>(reads.Where(r => r.Reader is null || !dead.Contains(r.Reader)).Select(r => r.Key));
            var added = alive.Where(k => !live.Contains(k)).ToList();
            if (added.Count == 0) break;
            dead.UnionWith(added);
        }

        foreach (var pair in bindings.OrderBy(b => b.Value.Location.Line).ThenBy(b => b.Value.Location.Column))
        {
            var (key, binding) = (pair.Key, pair.Value);
            if (!dead.Contains(key) || reported.Contains(binding.Location)) continue;
            var readers = reads.Where(r => Equals(r.Key, key) && r.Reader is not null && bindings.ContainsKey(r.Reader))
                .Select(r => bindings[r.Reader!].Name).Distinct(StringComparer.Ordinal).ToList();
            yield return Report(binding, readers, hir.Analysis, scope);
        }
    }

    private static Diagnostic Report(Binding binding, List<string> readers, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        var read = readers.Count == 0
            ? $"`{binding.Name}` is never read"
            : $"`{binding.Name}` is read only by {string.Join(" and ", readers.Select(r => $"`{r}`"))}, which has no effect";
        switch (binding.Kind)
        {
            case BindingKind.Let:
                return new Diagnostic(DiagnosticCodes.UnusedBinding,
                    $"{read}; remove the `let`, or name it `_{binding.Name}` to keep it", DiagnosticSeverity.Warning, binding.Location)
                    { Length = binding.Name.Length };
            case BindingKind.Parameter:
                return new Diagnostic(DiagnosticCodes.UnusedParameter,
                    $"{read}; remove the parameter, or name it `_{binding.Name}` to keep it", DiagnosticSeverity.Warning, binding.Location)
                    { Length = binding.Name.Length };
        }
        // A binder after a case, or over a slot with no cases, cannot be a misspelled case, so it changes no match.
        var slot = binding.Pattern?.Slot;
        if (binding.AfterCase || slot is null || !SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope).Any())
            return new Diagnostic(DiagnosticCodes.UnusedBinding,
                binding.AfterCase
                    ? $"{read}; the pattern before it matches without a name, so remove `{binding.Name}`"
                    : $"{read}; write `_` to match without a name",
                DiagnosticSeverity.Warning, binding.Location)
            {
                Length = binding.Name.Length,
                Fix = binding.AfterCase ? null : SurfaceRulesAnalyzer.WriteOver(binding.Pattern!, "_"),
            };
        var near = NearestCase(binding.Name, slot, analysis, scope);
        var message = near is { } found
            ? $"{read}, so it matches every `{slot.Name.Format()}`; did you mean the {MatchPatternPolicyFunctions.CaseNoun(found.Owner)} `{found.Name}`? Write `_` to match any value"
            : $"{read}, so it matches every `{slot.Name.Format()}`; write a case, or `_` to match any value";
        return new Diagnostic(DiagnosticCodes.UnusedPatternBinder, message, DiagnosticSeverity.Error, binding.Location)
        {
            Length = binding.Name.Length,
            Fix = SurfaceRulesAnalyzer.WriteOver(binding.Pattern!, near?.Name ?? "_"),
        };
    }

    private static (CaseOwner Owner, string Name)? NearestCase(
        string binder, BoundType slot, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        (CaseOwner Owner, string Name, int Distance)? best = null;
        foreach (var (owner, name, spelled) in SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope))
        {
            var distance = EditDistance(binder, spelled);
            if (MatchPatternPolicyFunctions.IsNearCase(distance, spelled.Length) && (best is null || distance < best.Value.Distance))
                best = (owner, name, distance);
        }
        return best is { } b ? (b.Owner, b.Name) : null;
    }

    /// <summary>The optimal string alignment distance between two names, ignoring case: a swap of two adjacent
    /// letters counts as one edit.</summary>
    private static int EditDistance(string a, string b)
    {
        a = a.ToUpperInvariant();
        b = b.ToUpperInvariant();
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    private static string Describe(Symbol prior) => prior switch
    {
        Symbol.Parameter parameter => $"the parameter `{parameter.Name}`",
        Symbol.Let let => $"the `let` at {At(let.Statement.NameToken?.Location ?? let.Statement.Location)}",
        Symbol.LambdaParam lambda => $"the lambda at {At(lambda.Lambda.Location)}",
        Symbol.ArmBinder binder => $"the pattern at {At(binder.Binder.Location)}",
        Symbol.ForallBinder forall => $"the `forall` binding at {At(forall.Binding.Location)}",
        _ => "a binding in scope",
    };

    private static string At(SourceLocation location) => $"{location.Line}:{location.Column}";

    private static void Collect(
        BoundNode node, object? reader, bool refused, BoundFacts facts, HashSet<SourceLocation> errorsAt,
        Dictionary<object, Binding> bindings, List<(object, object?)> reads, List<LetStatementSyntax> lets)
    {
        // A binder under a reported pattern, or with no type, already has a report that explains it.
        refused |= node is BoundPattern && errorsAt.Contains(node.Location);
        switch (node)
        {
            case BoundLet { WrittenSyntax: { NameToken: { } name } written } let:
                lets.Add(written);
                if (!OptsOut(let.Name))
                    Declare(bindings, written, new Binding(BindingKind.Let, let.Name, name.Location, Pattern: null));
                Collect(let.Value, written, refused, facts, errorsAt, bindings, reads, lets);
                return;
            case BoundAsPattern { Inner: not BoundWildcardPattern, Binder: { Symbol: BoundPatternBinderSymbol symbol } binder }
                when Reported(binder, symbol, refused, facts):
                Declare(bindings, symbol.Binder, new Binding(BindingKind.PatternBinder, binder.Name, binder.Location, binder, AfterCase: true));
                break;
            case BoundBinderPattern { Symbol: BoundPatternBinderSymbol symbol } binder when Reported(binder, symbol, refused, facts):
                Declare(bindings, symbol.Binder, new Binding(BindingKind.PatternBinder, binder.Name, binder.Location, binder));
                break;
            case BoundReference { Symbol: { } symbol } reference:
                if ((facts.RootBinderOf(reference.Syntax) ?? KeyOf(symbol)) is { } key)
                    reads.Add((key, reader));
                break;
        }
        foreach (var child in HirWalk.Children(node))
            Collect(child, reader, refused, facts, errorsAt, bindings, reads, lets);
    }

    private static bool Reported(BoundBinderPattern binder, BoundPatternBinderSymbol symbol, bool refused, BoundFacts facts) =>
        !refused && !OptsOut(binder.Name) && binder.Type is not null && !facts.FollowsARefusedPattern(symbol.Binder);

    private static void Declare(Dictionary<object, Binding> bindings, object key, Binding binding)
    {
        if (!bindings.ContainsKey(key))
            bindings[key] = binding;
    }

    private static object? KeyOf(BoundSymbol symbol) => symbol switch
    {
        BoundLocalSymbol local => local.Declaration,
        BoundParameterSymbol parameter => ParameterKey(parameter.Name),
        BoundPatternBinderSymbol binder => binder.Binder,
        _ => null,
    };

    private static string ParameterKey(string name) => "param:" + name;

    private static bool OptsOut(string name) => name.Length == 0 || name[0] == '_';

    private enum BindingKind { Let, Parameter, PatternBinder }

    /// <param name="AfterCase">The binder follows a case, as in <c>Paid p</c>, so the case does the matching.</param>
    private sealed record Binding(BindingKind Kind, string Name, SourceLocation Location, BoundBinderPattern? Pattern, bool AfterCase = false);
}
