using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class VariantConstructionAnalyzer
{
    public sealed record Site(CallExpr Call, UnionVariant Variant, string OwnerName);

    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules = null) =>
        Analyze(module, ModuleAnalysis.Build(module, [module, .. importedModules ?? []]));

    internal static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var (expectationHeads, rejectionHeads) = ExpectationHeads(module);
        var cases = PayloadCases.For(analysis);
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call
                    || rejectionHeads.Contains(call)
                    || cases.Of(call) is not { } site
                    || site.Variant.Fields.Count < 2)
                    continue;
                yield return new Diagnostic(
                    DiagnosticCodes.PositionalVariantConstruction,
                    PositionalConstructionMessage(site.Owner, site.Variant),
                    DiagnosticSeverity.Error,
                    call.Location);
            }

        var patterns = PatternNodes(module);

        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr call
                    || rejectionHeads.Contains(call)
                    || cases.Of(call) is not { } target
                    || target.Variant.Fields.Count >= 2
                    || target.Variant.Fields.Count == call.Arguments.Count
                       && UnionCases.TypeOf(target.Variant) is null)
                {
                    continue;
                }
                if (UnionCases.TypeOf(target.Variant) is not null)
                {
                    if (call.Arguments.Count != 1 && !patterns.Contains(call))
                        yield return new Diagnostic(
                            DiagnosticCodes.PositionalVariantArity,
                            $"Case '{target.Owner}.{target.Variant.Name}' holds one value of type '{target.Variant.Name}' but is applied to {call.Arguments.Count} argument(s); "
                            + $"write '{target.Owner}.{target.Variant.Name}(value)'.",
                            DiagnosticSeverity.Error,
                            call.Location);
                    continue;
                }
                yield return new Diagnostic(
                    DiagnosticCodes.PositionalVariantArity,
                    PositionalArityMessage(target.Owner, target.Variant, call.Arguments.Count),
                    DiagnosticSeverity.Error,
                    call.Location);
            }

        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
            {
                if (node is not ConstructExpr ctor || rejectionHeads.Contains(ctor))
                    continue;
                if (cases.TypeCaseOf(ctor) is { } typeCase)
                {
                    if (!patterns.Contains(ctor))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            $"`{typeCase.Owner}.{typeCase.Variant.Name}` is a type case, which holds one value of type `{typeCase.Variant.Name}` "
                            + "and declares no field of its own; build that value and write it alone, "
                            + $"or as `{typeCase.Owner}.{typeCase.Variant.Name}(value)`",
                            DiagnosticSeverity.Error,
                            ctor.Location);
                    continue;
                }
                if (cases.Of(ctor) is not { } vr)
                    continue;
                var declared = new HashSet<string>(vr.Variant.Fields.Select(f => f.Name), System.StringComparer.Ordinal);
                var assigned = new HashSet<string>(System.StringComparer.Ordinal);
                var isExpectation = expectationHeads.Contains(ctor);
                var builds = !isExpectation && !patterns.Contains(ctor);
                foreach (var a in ctor.Assignments)
                {
                    var name = a.Path.Count == 1 || builds && a.Path.Count > 1 ? a.Path[0] : null;
                    if (isExpectation && name is null)
                    {
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            PayloadPathMessage(vr.Owner, vr.Variant, a.Path),
                            DiagnosticSeverity.Error,
                            a.Location);
                        continue;
                    }
                    if (name is not null && !assigned.Add(name))
                        continue;
                    if (name is not null && !declared.Contains(name))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            UnknownFieldMessage(vr.Owner, vr.Variant, name),
                            DiagnosticSeverity.Error,
                            a.Location);
                }
                if (isExpectation)
                    continue;
                foreach (var f in vr.Variant.Fields)
                    if (!assigned.Contains(f.Name))
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidVariantConstructionField,
                            builds
                                ? $"Variant '{vr.Owner}.{vr.Variant.Name}' construction is missing field '{f.Name}'."
                                : $"Pattern '{vr.Owner}.{vr.Variant.Name}' does not name field '{f.Name}'. Write `{f.Name}: _` to ignore it.",
                            DiagnosticSeverity.Error,
                            ctor.Location);
            }
    }

    internal static string PositionalConstructionMessage(string owner, UnionVariant variant) =>
        $"Variant '{owner}.{variant.Name}' has {variant.Fields.Count} payload fields; write it "
        + $"by name, with its fields {string.Join(", ", variant.Fields.Select(f => f.Name))}, not positionally. "
        + "A positional payload can silently swap two same-typed fields (ADR-0013).";

    internal static string PositionalArityMessage(string owner, UnionVariant variant, int written)
    {
        var payload = variant.Fields.Count == 0
            ? "no payload"
            : $"1 payload field ({variant.Fields[0].Name}: {variant.Fields[0].Type.Name})";
        return $"Variant '{owner}.{variant.Name}' has {payload} "
            + $"but is applied to {written} {(written == 1 ? "argument" : "arguments")}.";
    }

    internal static string UnknownFieldMessage(string owner, UnionVariant variant, string field) =>
        $"Variant '{owner}.{variant.Name}' has no field '{field}'. "
        + $"Declared fields: {string.Join(", ", variant.Fields.Select(f => f.Name))}.";

    internal static string PayloadPathMessage(
        string owner, UnionVariant variant, IReadOnlyList<string> path) =>
        $"Variant '{owner}.{variant.Name}' expectation names the path "
        + $"'{string.Join(".", path)}'. A payload expectation names one declared "
        + "field of the member, not a path through it.";

    internal static IEnumerable<VerifyAssertion> AssertionsOf(FunctionDecl fn)
    {
        foreach (var a in fn.VerifyBlocks.SelectMany(b => b.Assertions)) yield return a;
        foreach (var a in fn.ForallBlocks.SelectMany(b => b.Assertions)) yield return a;
    }

    internal sealed record PayloadCase(VariantDomain Union, UnionVariant Variant, BoundType? Case)
    {
        public string Owner => Union.Name;
    }

    internal sealed class PayloadCases
    {
        private readonly ModuleAnalysis _analysis;

        private PayloadCases(ModuleAnalysis analysis) => _analysis = analysis;

        public static PayloadCases For(ModuleAnalysis analysis) => new(analysis);

        public PayloadCase? Of(ConstructExpr construct) =>
            Named(construct) is { } found && UnionCases.TypeOf(found.Variant) is null ? found : null;

        public PayloadCase? TypeCaseOf(ConstructExpr construct) =>
            Named(construct) is { } found && UnionCases.TypeOf(found.Variant) is not null ? found : null;

        private PayloadCase? Named(ConstructExpr construct) =>
            _analysis.Typed.TypeOf(construct.Type) is { } owner
                ? CaseOf(owner, RejectionForms.LastSegment(construct.Type.Name))
                : null;

        public PayloadCase? Of(CallExpr call) =>
            _analysis.Typed.SymbolOf(call.Target) is Binding.Symbol.Variant variant
                ? CaseOf(variant.Owner, variant.Name)
                : null;

        private PayloadCase? CaseOf(BoundType owner, string name)
        {
            var scope = _analysis.VariantInjectionScope();
            if (_analysis.ResolveBaseType(owner)?.Base is not { } resolved
                || _analysis.DeclarationOf(resolved) is null
                || _analysis.VariantDomainOf(resolved, scope) is not { } domain
                || domain.Variant(name) is not { } variant)
                return null;
            return new PayloadCase(domain, variant,
                _analysis.CaseTypeOf(resolved, variant.Name, scope) is { Identity: BoundTypeIdentity.Case } @case ? @case : null);
        }
    }

    public static IReadOnlyList<Site> CollectSites(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? system = null)
    {
        var sites = new List<Site>();
        if (system is not null)
        {
            var analysis = ModuleAnalysis.Build(
                module, [module, .. system.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]);
            var cases = PayloadCases.For(analysis);
            foreach (var root in RootNodes(module))
                foreach (var node in Descendants(root))
                    if (node is CallExpr { Target: IdentifierExpr bare } call
                        && cases.Of(call) is { Variant.Fields.Count: >= 2 } found
                        && string.Equals(found.Union.DeclaringModule, module.Name, StringComparison.Ordinal)
                        && found.Union.TypeParameters.Count == 0
                        && analysis.BindType(TypeRef.Simple(bare.Name)) is null
                        && analysis.RejectionDomains.Domains.Count(domain =>
                            !string.Equals(domain.DeclaringModule, VariantDomains.BuiltInModule, StringComparison.Ordinal)
                            && domain.Declares(bare.Name)) == 1)
                        sites.Add(new Site(call, found.Variant, found.Owner));
            return sites;
        }
        if (module.Imports.Any(i => !string.Equals(i.ModulePath, module.Name, StringComparison.Ordinal)))
            return sites;
        var variants = BuildVariantIndex(module, null);
        var shadowing = BuildShadowingNames(module, null);
        var generic = new HashSet<string>(
            VariantDomains.BuildIndex([module], module).Domains
                .Where(domain => domain.TypeParameters.Count > 0)
                .Select(domain => domain.Name),
            StringComparer.Ordinal);
        foreach (var root in RootNodes(module))
        {
            foreach (var node in Descendants(root))
            {
                if (node is not CallExpr { Target: IdentifierExpr } call)
                    continue;
                var resolved = Resolve(call.Target, variants, shadowing);
                if (resolved is null || resolved.Value.Variant.Fields.Count < 2 || generic.Contains(resolved.Value.Owner))
                    continue;
                sites.Add(new Site(call, resolved.Value.Variant, resolved.Value.Owner));
            }
        }
        return sites;
    }

    internal readonly record struct VariantRef(UnionVariant Variant, string Owner);

    internal sealed class VariantIndex
    {
        public Dictionary<string, VariantRef> ByQualified { get; } = new(System.StringComparer.Ordinal);
        public Dictionary<string, List<VariantRef>> ByName { get; } = new(System.StringComparer.Ordinal);
    }

    public sealed class VariantCallResolver
    {
        private readonly VariantIndex _index;
        private readonly HashSet<string> _shadowing;

        internal VariantCallResolver(VariantIndex index, HashSet<string> shadowing)
        {
            _index = index;
            _shadowing = shadowing;
        }

        public bool IsVariantConstruction(AstNode? target) =>
            target is not null && Resolve(target, _index, _shadowing) is not null;
    }

    public static VariantCallResolver BuildCallResolver(ModuleDecl? owner, IReadOnlyList<ModuleDecl> scope) =>
        new(BuildVariantIndex(scope, owner), BuildShadowingNames(scope));

    private static VariantIndex BuildVariantIndex(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules)
    {
        var scope = new List<ModuleDecl>(1 + (importedModules?.Count ?? 0)) { module };
        if (importedModules is not null)
            scope.AddRange(importedModules);
        return BuildVariantIndex(scope, module);
    }

    private static VariantIndex BuildVariantIndex(IReadOnlyList<ModuleDecl> scope, ModuleDecl? owner)
    {
        var index = new VariantIndex();
        void Add(string owner, UnionVariant v)
        {
            var key = $"{owner}.{v.Name}";
            if (!index.ByQualified.ContainsKey(key)) // first owner wins
                index.ByQualified[key] = new VariantRef(v, owner);
            if (!index.ByName.TryGetValue(v.Name, out var list))
                index.ByName[v.Name] = list = new List<VariantRef>();
            list.Add(new VariantRef(v, owner));
        }
        foreach (var domain in VariantDomains.BuildIndex(scope, owner).Visible)
            foreach (var v in domain.EffectiveVariants)
                Add(domain.Name, v);
        return index;
    }

    internal static bool? NamesAVariant(AstNode target, ModuleAnalysis analysis) =>
        analysis.Typed.SymbolOf(target) is { } symbol ? symbol is Binding.Symbol.Variant : null;

    private static VariantRef? Resolve(
        AstNode target, VariantIndex index, HashSet<string> shadowing)
    {
        switch (target)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                var key = $"{q.Parts[^2]}.{q.Parts[^1]}";
                return index.ByQualified.TryGetValue(key, out var qref) ? qref : null;

            case IdentifierExpr id when index.ByName.TryGetValue(id.Name, out var list):
                return list.Count == 1 && !shadowing.Contains(id.Name) ? list[0] : (VariantRef?)null;

            default:
                return null;
        }
    }

    private static HashSet<string> BuildShadowingNames(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? importedModules) =>
        BuildShadowingNames(
            new[] { module }.Concat(importedModules ?? System.Array.Empty<ModuleDecl>()).ToList());

    private static HashSet<string> BuildShadowingNames(IReadOnlyList<ModuleDecl> scope)
    {
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m in scope)
            foreach (var decl in m.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl f: names.Add(f.Name); break;
                    case ShapeDecl s: names.Add(s.Name); break;
                    case EntityDecl e: names.Add(e.Name); break;
                    case UnionDecl u: names.Add(u.Name); break;
                    case EnumDecl en: names.Add(en.Name); break;
                    case ErrorDecl er: names.Add(er.Name); break;
                    case TypeAliasDecl a: names.Add(a.Name); break;
                    case TraitDecl t: names.Add(t.Name); break;
                }
            }
        return names;
    }

    internal static IEnumerable<AstNode> RootNodes(ModuleDecl module)
    {
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(module))
            if (seen.Add(root.Node))
                yield return root.Node;
        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => [],
            };
            foreach (var field in fields)
                if (field.Default is { } value && seen.Add(value))
                    yield return value;
            foreach (var pattern in TransitionPatterns.AllPatterns(decl))
                if (seen.Add(pattern))
                    yield return pattern;
        }
    }

    private static (HashSet<AstNode> Expectations, HashSet<AstNode> Rejections)
        ExpectationHeads(ModuleDecl module)
    {
        var expectations = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var rejections = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var assertion in Assertions(module))
        {
            var expected = assertion.Expected;
            if (expected.RejectsValue is { } rejects)
            {
                expectations.Add(rejects);
                rejections.Add(rejects);
            }
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    expectations.Add(emitted);
        }
        return (expectations, rejections);
    }

    private static IEnumerable<VerifyAssertion> Assertions(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var a in AssertionsOf(fn)) yield return a;
                    break;
                case ShapeDecl { Transitions: { } shapeTransitions }:
                    foreach (var a in shapeTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
                case EntityDecl { Transitions: { } entityTransitions }:
                    foreach (var a in entityTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
                case UnionDecl { Transitions: { } unionTransitions }:
                    foreach (var a in unionTransitions.VerifyBlocks.SelectMany(b => b.Assertions))
                        yield return a;
                    break;
            }
        }
    }

    private static HashSet<AstNode> PatternNodes(ModuleDecl module)
    {
        var patterns = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        void Mark(AstNode node)
        {
            if (patterns.Add(node))
                foreach (var child in AstWalk.Children(node))
                    Mark(child);
        }
        foreach (var root in RootNodes(module))
            foreach (var node in Descendants(root))
                foreach (var pattern in AstWalk.PatternChildren(node))
                    Mark(pattern);
        foreach (var declaration in module.Declarations)
            foreach (var pattern in TransitionPatterns.AllPatterns(declaration))
                Mark(pattern);
        return patterns;
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descendants(child))
                yield return d;
    }
}
