using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>Reports a binding that has no effect: a <c>let</c>, a parameter or a pattern binder that nothing reads,
/// or that only another binding with no effect reads. Only a pattern binder that could be a misspelled case is an
/// error (ADR-0057). A name that starts with <c>_</c> opts out. Also reports a pattern binder that spells a case of
/// its position, and a <c>let</c> that binds a name the binder already has in scope.</summary>
internal static class BindingUseAnalyzer
{
    /// <param name="errorsAt">The locations that already carry an error, or an arm or a row that cannot match; a
    /// binding in a pattern, arm or row there gets no second report.</param>
    /// <param name="errors">The locations of the errors alone. A repeated <c>let</c> is an error of its own, so it
    /// stands down only under another error.</param>
    /// <param name="unreachableIn">The locations of the arms and rows that cannot match, by module.</param>
    internal static IEnumerable<Diagnostic> Analyze(
        BoundModule hir, HashSet<SourceLocation> errorsAt, HashSet<SourceLocation> errors, ModuleAnalysisSet analyses,
        Func<string, HashSet<SourceLocation>> unreachableIn)
    {
        var scope = hir.Analysis.VariantInjectionScope();
        var unreachable = new HashSet<SourceLocation>(errorsAt.Where(location => !errors.Contains(location)));
        var hasEffect = LetEffects(hir, analyses.TryFor, unreachable, unreachableIn);
        foreach (var decl in hir.TargetDeclarations)
        {
            if (decl is BoundProjectionDecl or BoundConstDecl) continue;
            foreach (var diagnostic in Analyze(decl, hir, scope, errorsAt, errors, hasEffect))
                yield return diagnostic;
        }
    }

    internal static Func<BoundLet, bool> LetEffects(BoundModule hir, Func<ParsedModule, ModuleAnalysis?> analysisOf,
        HashSet<SourceLocation> unreachable, Func<string, HashSet<SourceLocation>> unreachableIn) =>
        Effects(hir, analysisOf, unreachable, unreachableIn, includeEmits: true, includeStoredElements: false);

    internal static Func<BoundNode, bool> CanReject(BoundModule hir, Func<ParsedModule, ModuleAnalysis?> analysisOf) =>
        Effects(hir, analysisOf, [], _ => [], includeEmits: false, includeStoredElements: true);

    private static Func<BoundNode, bool> Effects(BoundModule hir, Func<ParsedModule, ModuleAnalysis?> analysisOf,
        HashSet<SourceLocation> unreachable, Func<string, HashSet<SourceLocation>> unreachableIn,
        bool includeEmits, bool includeStoredElements)
    {
        var conversions = new Lazy<TemporalRejectionSites.Sites>(() => TemporalRejectionSites.Collect(hir.Analysis.Module, hir.Analysis));
        var failing = new FailingCalls(hir.Analysis, analysisOf, unreachableIn);
        // An arm or a row that cannot match never runs, so what it holds is no effect.
        return HasEffect;
        bool HasEffect(BoundNode root)
        {
            var nodes = Reachable(root, unreachable).ToList();
            var dead = new HashSet<SyntaxNode>(Reachable(root, null).OfType<BoundNode>()
                .Where(node => node is BoundMatchArm or BoundTableRow && unreachable.Contains(node.Location)).Select(node => node.Syntax));
            var handled = new HashSet<SyntaxNode>(nodes.OfType<BoundMatch>()
                .Where(match => match.Handled is not null).Select(match => HirBinder.Unwrap(match.Subject).Syntax));
            return nodes.OfType<BoundCall>().Any(call => IfRejectPreconditionAnalyzer.CanRejectOrEmit(
                    call, hir, conversions, handled.Contains(call.Syntax), failing.MayFail, failing.Emits, includeEmits))
                || LandingSites.In(root.Syntax, hir.Analysis, includeStoredElements).Any(landing => !Under(landing.Node, dead));
        }
    }

    /// <summary>Whether a call to <paramref name="function"/> can end other than by returning, and whether it can under a
    /// <c>match</c> that takes what the function declares. The report on a binding reads both of each function its value
    /// calls.</summary>
    internal static (bool Fails, bool Escapes) CallCanFail(FunctionDeclarationSyntax function, ModuleAnalysis analysis,
        Func<ParsedModule, ModuleAnalysis?> analysisOf, Func<string, HashSet<SourceLocation>> unreachableIn)
    {
        var failing = new FailingCalls(analysis, analysisOf, unreachableIn);
        return (failing.MayFail(function, null, handled: false), failing.MayFail(function, null, handled: true));
    }

    /// <summary>The nodes under <paramref name="root"/>, without the arms and rows at <paramref name="unreachable"/>.</summary>
    private static IEnumerable<BoundNode> Reachable(BoundNode root, HashSet<SourceLocation>? unreachable)
    {
        if (unreachable is not null && root is BoundMatchArm or BoundTableRow && unreachable.Contains(root.Location)) yield break;
        yield return root;
        foreach (var child in HirWalk.Children(root))
            foreach (var below in Reachable(child, unreachable))
                yield return below;
    }

    private static bool Under(SyntaxNode node, HashSet<SyntaxNode> roots)
    {
        for (var at = node; at is not null; at = at.Parent)
            if (roots.Contains(at)) return true;
        return false;
    }

    /// <summary>Whether a call to a function can end other than by returning. It <c>Fails</c> when it declares
    /// <c>rejects</c>, has a <c>check</c> or a <c>reject</c>, or escapes. It <c>Escapes</c>, past a handling
    /// <c>match</c> that takes what it declares, when it lands on a checked type that its <c>rejects</c> clause does not
    /// take, or calls a function that escapes, or that fails with no <c>rejects</c> clause, without handling it. A
    /// rejection that a function does not declare propagates as a throw, so both facts are transitive. What an arm or
    /// a row that cannot match holds never runs.</summary>
    private sealed class FailingCalls(ModuleAnalysis home, Func<ParsedModule, ModuleAnalysis?> analysisOf, Func<string, HashSet<SourceLocation>> unreachableIn)
    {
        private readonly Dictionary<FunctionDeclarationSyntax, (bool Fails, bool Escapes)> _known = new();
        private readonly Dictionary<string, HashSet<SourceLocation>> _unreachable = new(StringComparer.Ordinal);
        private readonly Dictionary<FunctionDeclarationSyntax, HashSet<SyntaxNode>> _dead = new();
        private readonly Dictionary<FunctionDeclarationSyntax, bool> _emits = new();
        private readonly Dictionary<string, (ModuleAnalysis Analysis, SymbolTable Symbols, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> Conversions)?> _modules = new(StringComparer.Ordinal);

        internal bool MayFail(FunctionDeclarationSyntax function, string? module, bool handled) =>
            Module(module ?? home.Module.Name) is { } found && Of(function, found) is var facts && (handled ? facts.Escapes : facts.Fails);

        private (bool Fails, bool Escapes) Of(FunctionDeclarationSyntax function,
            (ModuleAnalysis Analysis, SymbolTable Symbols, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> Conversions) module)
        {
            if (_known.TryGetValue(function, out var known)) return known;
            // A call graph has no cycle (TRULIC2038), so the guard only stops a malformed module.
            _known[function] = (false, false);
            var analysis = module.Analysis;
            var roots = Roots(function);
            var dead = Dead(function, module.Analysis);
            var calls = roots.SelectMany(root => RejectionSites.Unhandled(root, module.Conversions, analysis).Calls)
                .Where(site => !Under(site.Call.Node, dead));
            var handledSubjects = roots.SelectMany(root => RejectionSites.FindMatchSubjectCallSites(root, analysis))
                .Where(call => !Under(call.Node, dead))
                .Select(call => RejectionSites.CallSiteOf(call, analysis)).OfType<RejectionCallSite>();
            var channels = RejectionChannels.Of(function, analysis.RejectionDomains);
            // A rejection that the function passes on is one it declares (TRULIC2027), so only a throw escapes.
            var escapes = LandingSites.InFunction(function, analysis).Any(landing => !Under(landing.Node, dead)
                    && RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, analysis).Count == 0)
                || calls.Any(site => Callee(site, module) is { } callee && Of(callee.Function, callee.Module).Escapes)
                || handledSubjects.Any(site => Callee(site, module) is { } callee && Of(callee.Function, callee.Module).Escapes);
            var fails = escapes
                || ExternContracts.GetEffectiveRejects(function) is not null
                || function.Checks.Count > 0
                || function.Body is { } body && RejectionSites.FindRejectStatements(body).Any(reject => !Under(reject.Node, dead));
            _known[function] = (fails, escapes);
            return (fails, escapes);
        }

        internal bool Emits(FunctionDeclarationSyntax function, string module) =>
            Module(module) is { } found && EmitsIn(function, found);

        /// <summary>Whether a function emits outside the arms and rows that cannot match: through an <c>emit</c>, or a
        /// call to a function that emits. The module's emit inference bounds it, and decides a function with no body.</summary>
        private bool EmitsIn(FunctionDeclarationSyntax function,
            (ModuleAnalysis Analysis, SymbolTable Symbols, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> Conversions) module)
        {
            if (function.Name is not { } name || !module.Analysis.FunctionEmits(module.Analysis.Module.Name, name)) return false;
            if (function.Body is null) return true;
            if (_emits.TryGetValue(function, out var known)) return known;
            var dead = Dead(function, module.Analysis);
            _emits[function] = false;
            var roots = Roots(function);
            var emits = roots.SelectMany(root => NodeDescendants(root.Node))
                    .Any(node => SyntaxView.Of(node) is EmitStatementSyntax && !Under(node, dead))
                || roots.SelectMany(root => RejectionSites.FindCallSites(root, module.Analysis))
                    .Any(site => !Under(site.Call.Node, dead) && (Callee(site, module) is { } callee
                        ? EmitsIn(callee.Function, callee.Module)
                        : site.OnReceiver || site.Call.Target is { } target && module.Analysis.CallEmits(target)));
            _emits[function] = emits;
            return emits;
        }

        private static List<SyntaxView> Roots(FunctionDeclarationSyntax function) =>
            RejectionSites.CallRootsOf(function).Concat(function.Checks.Select(check => check.Condition).OfType<SyntaxView>()).ToList();

        /// <summary>The arms and rows of <paramref name="function"/> that cannot match.</summary>
        private HashSet<SyntaxNode> Dead(FunctionDeclarationSyntax function, ModuleAnalysis analysis)
        {
            if (_dead.TryGetValue(function, out var known)) return known;
            if (!_unreachable.TryGetValue(analysis.Module.Name, out var deadAt))
                _unreachable[analysis.Module.Name] = deadAt = unreachableIn(analysis.Module.Name);
            var dead = new HashSet<SyntaxNode>(deadAt.Count == 0 ? [] : Roots(function).SelectMany(root => NodeDescendants(root.Node))
                .Where(node => SyntaxView.Of(node) is MatchArmSyntax or TableRowSyntax && deadAt.Contains(SyntaxView.Of(node)!.Location)));
            _dead[function] = dead;
            return dead;
        }

        private static IEnumerable<SyntaxNode> NodeDescendants(SyntaxNode root) =>
            root.Children.OfType<SyntaxNode>().SelectMany(NodeDescendants).Prepend(root);

        private (FunctionDeclarationSyntax Function, (ModuleAnalysis, SymbolTable, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member>) Module)? Callee(
            RejectionCallSite site, (ModuleAnalysis Analysis, SymbolTable Symbols, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> Conversions) module) =>
            RejectionSites.ResolveCallee(site.OnReceiver ? null : site.Qualifier, site.Name, module.Symbols,
                module.Analysis.FunctionsByName, out var owner) is { } callee
            && Module(owner ?? module.Analysis.Module.Name) is { } calleeModule
                ? (callee, calleeModule)
                : null;

        private (ModuleAnalysis, SymbolTable, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member>)? Module(string name)
        {
            if (_modules.TryGetValue(name, out var cached)) return cached;
            var analysis = string.Equals(name, home.Module.Name, StringComparison.Ordinal) ? home
                : home.ModuleNamed(name) is { } parsed ? analysisOf(parsed) : null;
            var found = analysis is null ? ((ModuleAnalysis, SymbolTable, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member>)?)null
                : (analysis, SymbolTable.ForModule(analysis.Module, analysis.ModuleLookup),
                    TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode);
            _modules[name] = found;
            return found;
        }
    }

    private static IEnumerable<Diagnostic> Analyze(
        BoundDecl decl, BoundModule hir, VariantDomains.InjectionScope scope, HashSet<SourceLocation> skip,
        HashSet<SourceLocation> errors, Func<BoundLet, bool> hasEffect)
    {
        var bindings = new Dictionary<object, Binding>();
        var reads = new List<(object Key, object? Reader)>();
        var lets = new List<LetStatementSyntax>();
        var context = new Context(hir.Facts, skip, errors, hasEffect, bindings, reads, lets);
        Collect(decl, reader: null, refused: false, erred: false, inVerify: false, context);
        var names = context.Names;
        if (decl is BoundFunctionDecl function)
            names.UnionWith(function.Parameters.Select(parameter => parameter.Name));
        if (decl is BoundFunctionDecl { IsExtern: false, Body: not null } withBody)
            foreach (var parameter in withBody.Parameters)
                if (!parameter.Synthesized && parameter.WrittenSyntax?.NameToken is { } name && !OptsOut(parameter.Name))
                    Declare(bindings, ParameterKey(parameter.Name), new Binding(BindingKind.Parameter, parameter.Name, name.Location, Pattern: null));

        var reported = new HashSet<SourceLocation>(skip);
        foreach (var let in lets)
            if (hir.Facts.RebindingOf(let.Node) is { } prior && let.NameToken is { } name && reported.Add(name.Location))
                yield return new Diagnostic(DiagnosticCodes.RepeatedBinding,
                    $"`{name.Value}` is already bound by {Describe(prior)}; a `let` cannot bind a name that is in scope, so give this value its own name",
                    DiagnosticSeverity.Error, name.Location) { Length = name.Value.Length };

        // A read counts only when its reader has an effect; a read inside the value of an unused `let` does not.
        var dead = new HashSet<object> { Unreachable };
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
            if (reported.Contains(binding.Location)) continue;
            var unread = dead.Contains(key);
            var readers = reads.Where(r => Equals(r.Key, key) && r.Reader is not null && bindings.ContainsKey(r.Reader))
                .Select(r => bindings[r.Reader!].Name).Distinct(StringComparer.Ordinal).ToList();
            // A fix that writes over the binder is offered only when nothing reads the name, not even dead code.
            var free = unread && !reads.Any(r => Equals(r.Key, key));
            if (binding.SpellsCase && SpellsCase(binding, free, names, hir.Analysis, scope) is { } spelled)
                yield return spelled;
            else if (unread)
            {
                yield return Report(binding, readers, free, names, hir.Analysis, scope);
                // One report covers the name in every source of a transition's list.
                foreach (var other in binding.Together ?? [])
                    reported.Add(other.Location);
            }
        }
    }

    /// <summary>A binder whose name spells a case of its position, or a kind its <c>match</c> handles, matches every
    /// value instead of the case (TRULIC2190).</summary>
    private static Diagnostic? SpellsCase(
        Binding binding, bool free, HashSet<string> names, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        var binder = binding.Pattern!;
        if (binding.Handling is { } handling && KindSpelled(binder.Name, handling) is { } kind)
        {
            var sharing = RejectionSites.OwnersSharing(handling, kind.Name);
            var kindTaken = binding.Covered?.Contains(kind.Name) == true;
            var msg = kindTaken
                ? $"`{binder.Name}` binds the success value; the kind of `{kind.Owner}` is `{kind.Name}`. An earlier arm takes `{kind.Name}`, so rename `{binder.Name}` to keep the binding."
                : sharing.Count == 0
                ? $"`{binder.Name}` binds the success value; the kind of `{kind.Owner}` is `{kind.Name}`. Write `{kind.Name}` to handle the kind, or rename `{binder.Name}` to keep the binding."
                : $"`{binder.Name}` binds the success value; {string.Join(" and ", sharing.Select(o => $"`{o.Errors.Format()}`"))} each declare the kind `{kind.Name}`. Write {string.Join(" or ", sharing.Select(o => $"`{o.Errors.Format()}.{kind.Name}`"))} to handle a kind, or rename `{binder.Name}` to keep the binding.";
            return new Diagnostic(DiagnosticCodes.BinderSpellsCase, msg, DiagnosticSeverity.Error, binder.Location)
            {
                Length = binder.Name.Length,
                Fix = free && sharing.Count == 0 && !kindTaken && binding.Named?.Contains(kind.Name) != true && Completes(binding, kind.Name, analysis, scope)
                    ? SurfaceRulesAnalyzer.WriteOver(binder, kind.Name) : null,
            };
        }
        if (binder.Slot is not { } slot) return null;
        foreach (var (owner, name, spelled) in SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope))
        {
            if (!MatchPatternPolicyFunctions.SpellsCase(binder.Name, spelled)) continue;
            var noun = MatchPatternPolicyFunctions.CaseNoun(owner);
            var taken = binding.Covered?.Contains(name) == true;
            // At the top of a handling arm `_` also takes the kinds, so only a fresh `_name` matches the rest.
            var remedy = taken && binding.Handling is not null
                ? $"An earlier arm takes `{name}`, so name it `{Fresh("_" + binder.Name, names)}` to bind the other success values."
                : taken
                ? $"An earlier arm takes `{name}`, so write `_` to match the rest, or rename `{binder.Name}` to keep the binding."
                : $"Write `{name}` to match the {noun}, or rename `{binder.Name}` to keep the binding.";
            return new Diagnostic(DiagnosticCodes.BinderSpellsCase,
                $"`{binder.Name}` binds the value, so it matches every `{slot.Name.Format()}`; the {noun} is `{name}`. {remedy}",
                DiagnosticSeverity.Error, binder.Location)
            {
                Length = binder.Name.Length,
                Fix = free && !taken && binding.Named?.Contains(name) != true && Completes(binding, name, analysis, scope)
                    ? SurfaceRulesAnalyzer.WriteOver(binder, name) : null,
            };
        }
        return null;
    }

    private static (string Owner, string Name)? KindSpelled(string binder, RejectionHandling handling)
    {
        foreach (var owner in handling.Owners ?? [handling])
            foreach (var kind in owner.Kinds)
                if (MatchPatternPolicyFunctions.SpellsCase(binder, kind)) return (owner.Errors.Format(), kind);
        return null;
    }

    /// <param name="free">Nothing reads the name, not even an arm that cannot match, so a fix can write over it.</param>
    /// <param name="names">The names the declaration spells, so a suggested name binds nothing that is there.</param>
    private static Diagnostic Report(Binding binding, List<string> readers, bool free, HashSet<string> names,
        ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        var read = readers.Count > 0
            ? $"`{binding.Name}` is read only by {string.Join(" and ", readers.Select(r => $"`{r}`"))}, which has no effect"
            : free ? $"`{binding.Name}` is never read"
            : $"`{binding.Name}` is read only in an arm that cannot match";
        var kept = Fresh("_" + binding.Name, names);
        switch (binding.Kind)
        {
            case BindingKind.Let:
                return new Diagnostic(DiagnosticCodes.UnusedBinding,
                    binding.HasEffect
                        ? $"{read}; its value can reject or emit, so name it `{kept}` to keep its effect"
                        : $"{read}; remove the `let`, or name it `{kept}` to keep it",
                    DiagnosticSeverity.Warning, binding.Location)
                    { Length = binding.Name.Length };
            case BindingKind.Parameter:
                return new Diagnostic(DiagnosticCodes.UnusedParameter,
                    $"{read}; remove the parameter, or name it `{kept}` to keep it", DiagnosticSeverity.Warning, binding.Location)
                    { Length = binding.Name.Length };
        }
        // A binder after a case, in a position where no case can stand, or over a slot with no cases cannot be a
        // misspelled case, so it changes no match. One that an unread `let` reads goes with that `let`.
        var pattern = binding.Pattern!;
        if (binding.AfterCase || readers.Count > 0)
            return new Diagnostic(DiagnosticCodes.UnusedBinding,
                binding.AfterCase ? $"{read}; the pattern before it matches without a name, so remove `{binding.Name}`"
                : $"{read}; remove it with the `let` that reads it",
                DiagnosticSeverity.Warning, binding.Location) { Length = binding.Name.Length };
        var near = NearestCase(binding.Name, Cases(binding, analysis, scope));
        // At the top of a handling arm, `_` also takes the kinds, so only a name that starts with `_` binds every
        // success value without a read; such a binder is an error only when it is near a case.
        if (binding.Handling is not null && near is null)
            return new Diagnostic(DiagnosticCodes.UnusedBinding,
                $"{read}; `_` here also takes the error kinds, so name it `{kept}` to bind every success value",
                DiagnosticSeverity.Warning, binding.Location)
            {
                Length = binding.Name.Length,
                Fix = free ? SurfaceRulesAnalyzer.WriteOver(pattern, kept) : null,
            };
        if (!binding.CaseCanStand || binding.Handling is null && !HasCases(binding, analysis, scope))
            return new Diagnostic(DiagnosticCodes.UnusedBinding, $"{read}; write `_` to match without a name",
                DiagnosticSeverity.Warning, binding.Location)
            {
                Length = binding.Name.Length,
                Fix = !free ? null
                    : binding.Together is { Count: > 1 } together ? WriteOver(together, "_") : SurfaceRulesAnalyzer.WriteOver(pattern, "_"),
            };
        var keep = binding.Handling is null ? "Write `_` to match any value" : $"Name it `{kept}` to bind every success value";
        var matched = pattern.Slot is { } slot ? $"every `{slot.Name.Format()}`" : "every success value";
        var message = near is { } found
            ? $"{read}, so it matches {matched}; did you mean the {MatchPatternPolicyFunctions.CaseNoun(found.Owner)} `{found.Name}`? {keep}"
            : $"{read}, so it matches {matched}; write a case, or `_` to match any value";
        return new Diagnostic(DiagnosticCodes.UnusedPatternBinder, message, DiagnosticSeverity.Error, binding.Location)
        {
            Length = binding.Name.Length,
            Fix = !free || near is { Qualified: true }
                || near is { } named && (binding.Named?.Contains(named.Name) == true || !Completes(binding, named.Name, analysis, scope)) ? null
                : SurfaceRulesAnalyzer.WriteOver(pattern, near?.Name ?? "_"),
        };
    }

    /// <summary>Whether writing <paramref name="name"/> over the binder leaves its <c>match</c> whole. A binder in a
    /// position or a row has no such proof, so no fix writes a case there.</summary>
    private static bool Completes(Binding binding, string name, ModuleAnalysis analysis, VariantDomains.InjectionScope scope) =>
        binding.LaterCatchAll
        || binding is { Handling: null, OthersTake: { } others, Pattern.Slot: { } slot }
            && SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope).All(found => found.Name == name || others.Contains(found.Name));

    private static string Fresh(string name, HashSet<string> names)
    {
        var fresh = name;
        for (var n = 2; names.Contains(fresh); n++) fresh = name + n;
        return fresh;
    }

    /// <summary>The cases a binder's position can name: those of its slot, and the kinds its <c>match</c> handles at
    /// the top of an arm. <c>Qualified</c> marks a kind that more than one handled error declares.</summary>
    private static IEnumerable<(CaseOwner Owner, string Name, string Spelled, bool Qualified)> Cases(
        Binding binding, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        var kinds = binding.Handling is { } handling
            ? (handling.Owners ?? [handling]).SelectMany(owner => owner.Kinds).ToList()
            : [];
        // A bare name that a handled kind also spells names the kind, so the success case of that name is no fix.
        if (binding.Pattern?.Slot is { } slot)
            foreach (var (owner, name, spelled) in SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope))
                if (!kinds.Contains(name, StringComparer.Ordinal) && binding.Covered?.Contains(name) != true)
                    yield return (owner, name, spelled, false);
        foreach (var kind in kinds)
            if (binding.Covered?.Contains(kind) != true)
                yield return (CaseOwner.Kind, kind, kind, RejectionSites.OwnersSharing(binding.Handling!, kind).Count > 0);
    }

    // Whether the binder's slot has cases at all; one that an earlier arm takes still makes the binder a catch-all.
    private static bool HasCases(Binding binding, ModuleAnalysis analysis, VariantDomains.InjectionScope scope) =>
        binding.Pattern?.Slot is { } slot && SurfaceRulesAnalyzer.CasesOf(slot, analysis, scope).Any();

    private static SourceFix WriteOver(IReadOnlyList<BoundBinderPattern> binders, string text) =>
        new($"Write `{text}`", binders.SelectMany(binder => SurfaceRulesAnalyzer.WriteOver(binder, text).Changes).ToList());

    private static (CaseOwner Owner, string Name, bool Qualified)? NearestCase(
        string binder, IEnumerable<(CaseOwner Owner, string Name, string Spelled, bool Qualified)> cases)
    {
        (CaseOwner Owner, string Name, bool Qualified, int Distance)? best = null;
        foreach (var (owner, name, spelled, qualified) in cases)
        {
            var distance = EditDistance(binder, spelled);
            if (MatchPatternPolicyFunctions.IsNearCase(distance, spelled.Length) && (best is null || distance < best.Value.Distance))
                best = (owner, name, qualified, distance);
        }
        return best is { } b ? (b.Owner, b.Name, b.Qualified) : null;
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

    private static void Collect(BoundNode node, object? reader, bool refused, bool erred, bool inVerify, Context context)
    {
        // A binding under a reported pattern, or in an arm or a row that cannot match, already has a report.
        refused |= node is BoundPattern or BoundMatchArm or BoundTableRow && context.ErrorsAt.Contains(node.Location);
        erred |= node is BoundPattern or BoundMatchArm or BoundTableRow && context.Errors.Contains(node.Location);
        // A read in an arm or a row that cannot match never runs, so it keeps nothing live.
        if (node is BoundMatchArm or BoundTableRow && refused && !erred) reader = Unreachable;
        if (node is BoundBinderPattern { Name: var bound }) context.Names.Add(bound);
        inVerify |= node is BoundVerify or BoundForall;
        switch (node)
        {
            case BoundLet { WrittenSyntax: { NameToken: { } name } written } let:
                if (!erred) context.Lets.Add(written);
                context.Names.Add(let.Name);
                // A value with an effect runs whether or not the name is read, so its reads count.
                var hasEffect = context.HasEffect(let);
                if (!refused && !OptsOut(let.Name))
                    Declare(context.Bindings, written, new Binding(BindingKind.Let, let.Name, name.Location, Pattern: null, HasEffect: hasEffect));
                Collect(let.Value, hasEffect || ReferenceEquals(reader, Unreachable) ? reader : written, refused, erred, inVerify, context);
                return;
            case BoundMatch match:
                // A case that an earlier arm takes whole is no fix for a later binder: writing it adds a redundant arm.
                // A fix that writes a case over a top binder must leave the match whole: a later arm takes the rest, or
                // the other arms take every other case.
                var whole = match.Arms.Select(arm => arm.Guard is null && CaseName(arm.Pattern.Case) is { Length: > 0 } taken
                    && arm.Pattern.Case.Descendants().All(below => below.IsWildcard || below is BoundBinderPattern) ? taken : null).ToList();
                var catchAll = match.Arms.Select(arm => arm.Guard is null && arm.Pattern.Case is BoundWildcardPattern or BoundBinderPattern).ToList();
                for (var index = 0; index < match.Arms.Length; index++)
                {
                    var at = index;
                    foreach (var (binder, isTop) in Binders(match.Arms[at].Pattern, isTop: true))
                        context.Sites[SiteKey(binder)] = new Site(SpellsCase: true, CaseCanStand: true, isTop ? match.Handled : null)
                        {
                            Covered = isTop ? new HashSet<string>(whole.Take(at).OfType<string>(), StringComparer.Ordinal) : null,
                            Named = NamedAt(match.Arms.Take(at).Select(arm => arm.Pattern).ToList(), binder.Slot),
                            OthersTake = isTop ? new HashSet<string>(whole.Where((_, other) => other != at).OfType<string>(), StringComparer.Ordinal) : null,
                            LaterCatchAll = isTop && catchAll.Skip(at + 1).Any(all => all),
                        };
                }
                break;
            case BoundTable table:
                for (var row = 0; row < table.Rows.Length; row++)
                    for (var column = 0; column < table.Rows[row].Patterns.Length; column++)
                    {
                        var above = table.Rows.Take(row).Where(prior => column < prior.Patterns.Length)
                            .Select(prior => prior.Patterns[column]).ToList();
                        foreach (var (binder, _) in Binders(table.Rows[row].Patterns[column], isTop: true))
                            context.Sites[SiteKey(binder)] = new Site(SpellsCase: true, CaseCanStand: true, Handling: null)
                            {
                                Named = NamedAt(above, binder.Slot),
                            };
                    }
                break;
            // A transition source or a fact head binds a payload; a case cannot stand there.
            // Each source of a list binds the same names, so a fix writes over the name in every source.
            case BoundTransitionArrow arrow:
                foreach (var group in arrow.SourcePatterns.SelectMany(source => Binders(source, isTop: true))
                             .Select(found => found.Binder).GroupBy(binder => binder.Name, StringComparer.Ordinal))
                {
                    var together = group.ToList();
                    foreach (var binder in together)
                        context.Sites[SiteKey(binder)] = new Site(SpellsCase: false, CaseCanStand: false, Handling: null) { Together = together };
                }
                break;
            case BoundTransitionEntry { HeadPattern: { } head }:
                foreach (var (binder, _) in Binders(head, isTop: true))
                    context.Sites[SiteKey(binder)] = new Site(SpellsCase: false, CaseCanStand: false, Handling: null);
                break;
            case BoundAsPattern { Inner: not BoundWildcardPattern, Binder: { Symbol: BoundPatternBinderSymbol symbol } binder }
                when Reported(binder, symbol, refused, context.Facts):
                Declare(context.Bindings, symbol.Binder, PatternBinding(binder, context, afterCase: true));
                break;
            case BoundBinderPattern { Symbol: BoundPatternBinderSymbol symbol } binder when Reported(binder, symbol, refused, context.Facts):
                Declare(context.Bindings, symbol.Binder, PatternBinding(binder, context, afterCase: false));
                break;
            case BoundReference { Symbol: { } symbol } reference:
                context.Names.Add(reference.Name);
                if (context.Facts.RootBindersOf(reference.Syntax) is { Count: > 0 } binders)
                    context.Reads.AddRange(binders.Select(binder => ((object)binder, reader)));
                // A `verify` row or a `forall` claim names its own values; a name there is never a parameter of the function.
                else if (KeyOf(symbol) is { } key && !(inVerify && symbol is BoundParameterSymbol))
                    context.Reads.Add((key, reader));
                break;
        }
        foreach (var child in HirWalk.Children(node))
            Collect(child, reader, refused, erred, inVerify, context);
    }

    // A binder at the top of an arm or a cell has a synthesized syntax node that all such binders share; the
    // symbol's node is the binder's own.
    private static readonly object Unreachable = new();

    /// <summary>The cases that the earlier patterns name at a position of type <paramref name="slot"/>. Writing one of
    /// them over a later binder could repeat an earlier arm or row, so no fix does.</summary>
    private static HashSet<string>? NamedAt(List<BoundPattern> earlier, BoundType? slot)
    {
        if (slot is null || earlier.Count == 0) return null;
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in earlier.SelectMany(top => top.Descendants().Prepend(top)).Select(found => found.Case))
            if (pattern.Slot is { } at && ModuleAnalysis.SameType(at, slot) && CaseName(pattern) is { Length: > 0 } name)
                named.Add(name);
        return named;
    }

    private static string? CaseName(BoundPattern pattern) => pattern switch
    {
        BoundSomePattern => "Some",
        BoundNonePattern => "None",
        _ => MatchArmSubsumption.VariantName(pattern),
    };

    private static SyntaxNode SiteKey(BoundBinderPattern binder) =>
        binder.Symbol is BoundPatternBinderSymbol symbol ? symbol.Binder : binder.Syntax;

    private static Binding PatternBinding(BoundBinderPattern binder, Context context, bool afterCase)
    {
        var site = context.Sites.TryGetValue(SiteKey(binder), out var found) ? found : new Site(SpellsCase: false, CaseCanStand: true, Handling: null);
        return new Binding(BindingKind.PatternBinder, binder.Name, binder.Location, binder, afterCase)
        {
            SpellsCase = site.SpellsCase && !afterCase,
            CaseCanStand = site.CaseCanStand,
            Handling = site.Handling,
            Covered = site.Covered,
            Named = site.Named,
            OthersTake = site.OthersTake,
            LaterCatchAll = site.LaterCatchAll,
            Together = site.Together,
        };
    }

    /// <summary>The binders of a pattern; <c>IsTop</c> marks the pattern itself, as against one of its positions.</summary>
    private static IEnumerable<(BoundBinderPattern Binder, bool IsTop)> Binders(BoundPattern pattern, bool isTop)
    {
        switch (pattern)
        {
            case BoundAsPattern { Inner: BoundWildcardPattern, Binder: var name }:
                yield return (name, isTop); yield break;
            case BoundBinderPattern binder:
                yield return (binder, isTop); yield break;
            case BoundComparisonPattern or BoundLiteralPattern or BoundValuePattern:
                yield break;
        }
        foreach (var below in pattern.Positions)
            foreach (var nested in Binders(below.Pattern, isTop: false))
                yield return nested;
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
    /// <param name="HasEffect">The value of a <c>let</c> has an effect, so the <c>let</c> cannot go.</param>
    private sealed record Binding(
        BindingKind Kind, string Name, SourceLocation Location, BoundBinderPattern? Pattern, bool AfterCase = false, bool HasEffect = false)
    {
        /// <summary>The binder is in a <c>match</c> arm or a <c>table</c> cell, where TRULIC2190 applies.</summary>
        public bool SpellsCase { get; init; }
        public bool CaseCanStand { get; init; } = true;
        /// <summary>The handling of the <c>match</c> whose arm the binder tops.</summary>
        public RejectionHandling? Handling { get; init; }
        /// <summary>The cases that the earlier arms of the binder's <c>match</c> take whole.</summary>
        public HashSet<string>? Covered { get; init; }
        /// <summary>The cases that the earlier arms or rows name at the binder's position.</summary>
        public HashSet<string>? Named { get; init; }
        /// <summary>The cases that the other arms of the binder's <c>match</c> take whole.</summary>
        public HashSet<string>? OthersTake { get; init; }
        /// <summary>A later unguarded arm of the binder's <c>match</c> matches every value.</summary>
        public bool LaterCatchAll { get; init; }
        /// <summary>The binders of the same name in the other sources of a transition's list.</summary>
        public IReadOnlyList<BoundBinderPattern>? Together { get; init; }
    }

    private sealed record Site(bool SpellsCase, bool CaseCanStand, RejectionHandling? Handling)
    {
        public HashSet<string>? Covered { get; init; }
        public HashSet<string>? Named { get; init; }
        public HashSet<string>? OthersTake { get; init; }
        public bool LaterCatchAll { get; init; }
        public IReadOnlyList<BoundBinderPattern>? Together { get; init; }
    }

    private sealed record Context(
        BoundFacts Facts, HashSet<SourceLocation> ErrorsAt, HashSet<SourceLocation> Errors, Func<BoundLet, bool> HasEffect,
        Dictionary<object, Binding> Bindings, List<(object, object?)> Reads, List<LetStatementSyntax> Lets)
    {
        public Dictionary<SyntaxNode, Site> Sites { get; } = new();
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);
    }
}
