using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static partial class LandingProofGenerator
{
    internal sealed record Owed(
        AstNode Node,
        AstNode Value,
        CheckedType Type,
        ModuleDecl Declaring,
        IReadOnlyList<CheckClause> Checks,
        bool InLambda,
        FunctionDecl? Function,
        int Ordinal,
        bool Carried = false,
        bool Restated = false,
        bool Rebuilt = false)
    {
        public bool KeepsThrow => InLambda || Rebuilt;
    }

    internal sealed record Outcome(VerificationResult Result, Diagnostic? Diagnostic);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        BoundModule hir,
        LandingProofCache? cache = null,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null,
        ModuleDecl? unstrippedModule = null)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, hir.Analysis.BuiltOver))
        {
            if (rootFilter is not null && !rootFilter(root.TargetFqn))
                continue;
            foreach (var site in hir.SitesIn(root, node => LandingSites.StoredContainerLandingsAt(node, hir.Analysis).Count > 0))
            foreach (var (alias, declaring) in LandingSites.StoredContainerLandingsAt(site.Node, hir.Analysis))
            {
                var landing = new Owed(site.Node, site.Node, CheckedType.Of(alias), declaring,
                    alias.Checks, false, null, 0);
                var entry = EntryName(root, landing) + ".container";
                subjects.Add(new ModuleVcSubject(entry, sourceFile, site.Node.Location.Line,
                    site.Node.Location.Column, root.TargetFqn, ModuleVcClaim.AliasLanding, VcTier.Fast,
                    (subject, ctx) =>
                    {
                        var outcome = Report(landing, sourceFile, root.TargetFqn, VerificationState.Refused,
                            VerificationFailureReason.RefusedOperator,
                            $"implicit stored-container landing into `{alias.Name}` requires an element proof the encoder cannot express",
                            "construct each checked element explicitly, proving its checks or handling its rejection before storing the container");
                        if (outcome.Diagnostic is { } diagnostic) ctx.Diagnostics.Add(diagnostic);
                        return outcome.Result with { EntryName = subject.EntryName };
                    }));
            }
            var function = root.Kind is CodeRootKind.FunctionBody or CodeRootKind.CheckCondition
                ? module.Declarations.OfType<FunctionDecl>().FirstOrDefault(f =>
                    string.Equals($"{module.Name}.{f.Name}", root.TargetFqn, StringComparison.Ordinal)
                    && (ReferenceEquals(f.Body, root.Node) || f.Checks.Any(c => ReferenceEquals(c.Condition, root.Node))))
                : null;
            var sites = RootSites.Collect(root, hir);
            var owed = OwedIn(sites, function, hir);
            if (owed.Count == 0)
                continue;
            if (proveOnly)
            {
                var first = owed[0].Landing;
                var entry = EntryName(root, first);
                subjects.Add(new ModuleVcSubject(
                    EntryName: entry,
                    SourceFile: sourceFile,
                    Line: first.Value.Location.Line,
                    Column: first.Value.Location.Column,
                    TargetFunction: root.TargetFqn,
                    Claim: ModuleVcClaim.AliasLanding,
                    Tier: VcTier.Fast,
                    Discharge: (subject, ctx) =>
                    {
                        var outcomes = ProveRoot(root, sites, owed, hir, sourceFile, module, proveOnly: true, unstrippedModule: unstrippedModule);
                        var chosen = outcomes[0];
                        for (var idx = 0; idx < outcomes.Count; idx++)
                        {
                            if (outcomes[idx].Result.State != VerificationState.Verified)
                            {
                                chosen = outcomes[idx];
                                break;
                            }
                        }
                        return chosen.Result with { EntryName = subject.EntryName };
                    }));
                continue;
            }
            var proved = new Lazy<IReadOnlyList<Outcome>>(
                () => ProveRoot(root, sites, owed, hir, sourceFile, module, proveOnly),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            for (var index = 0; index < owed.Count; index++)
            {
                var landing = owed[index].Landing;
                var at = index;
                var entry = EntryName(root, landing);
                var key = cache?.KeyFor(module.Name, root.TargetFqn, landing);
                var hit = key is { } k ? cache!.TryGet(module.Name, k) : null;
                subjects.Add(new ModuleVcSubject(
                    EntryName: entry,
                    SourceFile: sourceFile,
                    Line: landing.Value.Location.Line,
                    Column: landing.Value.Location.Column,
                    TargetFunction: root.TargetFqn,
                    Claim: ModuleVcClaim.AliasLanding,
                    Tier: VcTier.Fast,
                    Discharge: (subject, ctx) =>
                    {
                        Outcome outcome;
                        if (hit is not null)
                        {
                            outcome = FromCache(subject, hit, landing);
                        }
                        else
                        {
                            outcome = proved.Value[at];
                            if (key is { } put)
                                cache!.Put(module.Name, put, outcome.Result);
                        }
                        if (outcome.Diagnostic is { } diagnostic)
                            ctx.Diagnostics.Add(diagnostic);
                        return outcome.Result with { EntryName = subject.EntryName };
                    }));
            }
        }
        // A generic owner's seed, which no row run reads (plan H).
        if (rootFilter is null)
            subjects.AddRange(SeedSubjects(module, sourceFile, hir));
        else
            subjects.AddRange(SeedSubjects(module, sourceFile, hir).Where(s => rootFilter(s.TargetFunction)));
        return subjects;
    }

    private static string EntryName(CodeRoot root, Owed landing) =>
        $"vc.landing.{root.ContextName}.{landing.Type.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}";

    private static List<(Owed Landing, LandingSite Site)> OwedIn(
        RootSites sites, FunctionDecl? function, BoundModule hir)
    {
        var owed = new List<(Owed Landing, LandingSite Site)>();
        var channels = function is null ? ChannelSet.Empty : RejectionChannels.Of(function, hir.Analysis.RejectionDomains);
        foreach (var site in sites.Landings)
        {
            foreach (var (type, declaring) in site.Types)
            {
                if (owed.Any(o => !o.Landing.Rebuilt && ReferenceEquals(o.Landing.Node, site.Known) && o.Landing.Type.Equals(type)))
                    continue;
                var value = ValueOf(site.Known, type, hir);
                var reached = ValueOf(site.Site.Node, type, site.Known, hir);
                if (ResultFlow.Leaves(reached).All(leaf => JudgedWithoutZ3(leaf, type, hir)))
                    continue;
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var open = type.Checks
                    .Where(check => !Restates(type, value, check, holding, SameName(hir, declaring), hir))
                    .ToList();
                if (open.Count == 0)
                {
                    owed.Add((new Owed(site.Known, value, type, declaring, [], site.InLambda, function,
                        owed.Count, Restated: true), site));
                    continue;
                }
                var accepted = site.InLambda ? [] : RejectionChannels.AcceptedAt(channels, type, declaring, hir.Analysis);
                var scope = RejectionScope.For(declaring, hir.Analysis.VisibleModules.ToList());
                var checks = open
                    .Where(check => AliasRejectionKinds.KindOf(check, declaring.Name, type, scope) is not { } kind
                        || !accepted.Any(k => k.SameAs(kind)))
                    .ToList();
                if (checks.Count == 0)
                {
                    owed.Add((new Owed(site.Known, value, type, declaring, open, site.InLambda, function,
                        owed.Count, Carried: true), site));
                    continue;
                }
                owed.Add((new Owed(site.Known, value, type, declaring, checks, site.InLambda, function, owed.Count), site));
            }
            foreach (var rebuilt in site.Rebuilt)
            {
                if (owed.Any(o => o.Landing.Rebuilt && ReferenceEquals(o.Landing.Node, site.Known)
                        && o.Landing.Value.Location == rebuilt.Value.Location && o.Landing.Type.Equals(rebuilt.Record))
                    || JudgedWithoutZ3(rebuilt.Value, rebuilt.Record, hir))
                    continue;
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var open = rebuilt.Record.Checks
                    .Where(check => !Restates(rebuilt.Record, rebuilt.Value, check, holding, SameName(hir, rebuilt.Declaring), hir))
                    .ToList();
                owed.Add((new Owed(site.Known, rebuilt.Value, rebuilt.Record, rebuilt.Declaring, open, site.InLambda, function,
                    owed.Count, Restated: open.Count == 0, Rebuilt: true), site));
            }
        }
        return owed;
    }

    internal static bool Restates(
        CheckedType type, AstNode value, CheckClause check, IReadOnlyDictionary<string, List<AstNode>> holding,
        Func<AstNode, AstNode, bool> sameName, BoundModule? hir = null)
    {
        var bindings = CheckBindings(type, value, hir);
        return RestatedGuards.Restates(check.Condition, bindings, holding, UnboundFields(type, bindings), sameName);
    }

    private static Func<AstNode, AstNode, bool> SameName(BoundModule hir, ModuleDecl declaring) =>
        (_, guard) =>
        {
            var symbol = guard is QualifiedIdentifierExpr path
                ? hir.SymbolOf(path) ?? hir.PathHeadOf(path)
                : hir.SymbolOf(guard);
            var local = symbol is BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol or BoundPatternBinderSymbol
                or BoundForallBinderSymbol or BoundFieldSymbol or BoundCapabilitySymbol or BoundMemberSymbol;
            if (string.Equals(hir.Analysis.Module.Name, declaring.Name, StringComparison.Ordinal))
                return !local;
            return symbol switch
            {
                BoundDeclarationSymbol declaration => string.Equals(declaration.Module, declaring.Name, StringComparison.Ordinal),
                BoundVariantSymbol { Owner.Identity: BoundTypeIdentity.Declared owner } =>
                    string.Equals(owner.ModuleName, declaring.Name, StringComparison.Ordinal),
                _ => false,
            };
        };

    internal static IReadOnlySet<string> UnboundFields(CheckedType type, IReadOnlyDictionary<string, BoundExpr> bindings) =>
        type.Fields.Select(f => f.Name).Where(name => !bindings.ContainsKey(name)).ToHashSet(StringComparer.Ordinal);

    internal static Dictionary<string, BoundExpr> CheckBindings(CheckedType type, AstNode value, BoundModule? hir = null)
    {
        BoundExpr Bind(AstNode node) => hir is not null ? hir.Bind(node) : new UnboundHir(null).Expression(node);

        var bindings = new Dictionary<string, BoundExpr>(StringComparer.Ordinal);
        if (!type.IsRecord)
        {
            bindings["value"] = Bind(value);
            return bindings;
        }
        var (assignments, copied) = value switch
        {
            ConstructExpr construct => (construct.Assignments, (AstNode?)null),
            WithExpr with => (with.Assignments.OfType<FieldAssignment>().ToList(), with.Base),
            _ => ((IReadOnlyList<FieldAssignment>)[], null),
        };
        // An indexed path rebuilds its field as a nested one does.
        var rebuilt = RestatedGuards.RebuiltFields(value is WithExpr all ? all.Assignments : assignments);
        foreach (var field in type.Fields)
        {
            if (rebuilt.Contains(field.Name))
                continue;
            if (assignments.FirstOrDefault(a => a.Path.Count == 1 && string.Equals(a.Path[0], field.Name, StringComparison.Ordinal)) is { } set)
                bindings[field.Name] = Bind(set.Value);
            else if (copied is not null)
                bindings[field.Name] = copied switch
                {
                    IdentifierExpr name => new BoundPath(Synthesis.NoSyntax, null, [name.Name, field.Name], null, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = copied.Location,
                    },
                    QualifiedIdentifierExpr dotted => new BoundPath(Synthesis.NoSyntax, null, [.. dotted.Parts, field.Name], null, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = copied.Location,
                    },
                    _ => new BoundMemberAccess(Synthesis.NoSyntax, null, Bind(copied), field.Name, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = copied.Location,
                    },
                };
        }
        return bindings;
    }

    private static AstNode ValueOf(AstNode node, CheckedType type, BoundModule hir) =>
        ValueOf(node, type, node, hir);

    private static AstNode ValueOf(AstNode node, CheckedType type, AstNode known, BoundModule hir) =>
        type.Alias is { } alias
            && LandingSites.AliasCalled(known, hir.Analysis) is { } called && ReferenceEquals(called.Alias, alias)
            && node is CallExpr { Arguments.Count: 1 } call
            ? call.Arguments[0]
            : node;

    private static bool JudgedWithoutZ3(AstNode value, CheckedType type, BoundModule hir) =>
        SureLandingAnalyzer.Decides(value, type, hir.Syntax, hir.Analysis);

    private sealed record LandingSite(
        BoundSite Site,
        AstNode Known,
        IReadOnlyList<(CheckedType Type, ModuleDecl Declaring)> Types,
        bool InLambda,
        int Order)
    {
        public IReadOnlyList<LandingSites.Rebuilt> Rebuilt { get; init; } = [];
    }

    private sealed class RootSites
    {
        private readonly BoundModule _hir;

        private readonly Dictionary<(Type, SourceLocation, SourceLocation?), AstNode>? _known;
        private readonly HashSet<AstNode> _handled = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<AstNode> _results = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<AstNode, HashSet<AstNode>> _within = new(ReferenceEqualityComparer.Instance);

        public CodeRoot Root { get; }
        public List<LandingSite> Landings { get; } = new();
        public Dictionary<AstNode, (BoundSite Site, int Order)> ByNode { get; } = new(ReferenceEqualityComparer.Instance);

        public List<(LambdaExpr Lambda, CallExpr? Call)> Lambdas { get; } = new();

        private RootSites(CodeRoot root, BoundModule hir)
        {
            Root = root;
            _hir = hir;
            if (!root.Scope.ContainsKey("self") && FreeIdentifiers.ReferencesName(root.Node, "self"))
            {
                _known = new Dictionary<(Type, SourceLocation, SourceLocation?), AstNode>();
                Index(root.Node);
            }
        }

        public static RootSites Collect(CodeRoot root, BoundModule hir)
        {
            var sites = new RootSites(root, hir);
            sites._arrowRebuilt = sites.ArrowRebuilt();
            var collected = hir.SitesIn(root, sites.Select);
            for (var order = 0; order < collected.Count; order++)
            {
                var site = collected[order];
                if (!sites.ByNode.ContainsKey(site.Node))
                    sites.ByNode[site.Node] = (site, order);
                switch (site.Node)
                {
                    case CallExpr call when call.Arguments.Any(a => a is LambdaExpr):
                        foreach (var lambda in call.Arguments.OfType<LambdaExpr>())
                            sites.Lambdas.Add((lambda, call));
                        break;
                    case LambdaExpr lambda:
                        sites.Lambdas.Add((lambda, null));
                        break;
                }
                if (sites._handled.Contains(site.Node))
                    continue;
                var types = LandingSites.TypesAt(sites.Known(site.Node), hir.Analysis);
                var rebuilt = ReferenceEquals(site.Node, root.Node) && sites._arrowRebuilt.Count > 0
                    ? sites._arrowRebuilt
                    : LandingSites.RebuiltAt(sites.Known(site.Node), hir.Analysis);
                if (types.Count == 0 && rebuilt.Count == 0)
                    continue;
                var inLambda = sites.Lambdas.Any(l => sites.Within(site.Node, l.Lambda));
                sites.Landings.Add(new LandingSite(site, sites.Known(site.Node), types, inLambda, order) { Rebuilt = rebuilt });
            }
            return sites;
        }

        private bool Select(AstNode node)
        {
            if (node is MatchExpr { Subject: CallExpr subject }
                && Known(subject) is CallExpr known
                && LandingSites.IsHandledAliasCall(known, _hir.Analysis))
                _handled.Add(subject);
            if (node is LambdaExpr || (node is CallExpr call && call.Arguments.Any(a => a is LambdaExpr)))
                return true;
            if (_results.Contains(node))
                return true;
            if (_handled.Contains(node))
                return false;
            var landings = LandingSites.TypesAt(Known(node), _hir.Analysis);
            if (landings.Count == 0)
                return (ReferenceEquals(node, Root.Node) && _arrowRebuilt.Count > 0)
                    || (Known(node) is WithExpr with && LandingSites.RebuiltAt(with, _hir.Analysis).Count > 0);
            foreach (var (type, _) in landings)
                foreach (var leaf in ResultFlow.Leaves(ValueOf(node, type, Known(node), _hir)))
                    if (!ReferenceEquals(leaf, node))
                        _results.Add(leaf);
            return true;
        }

        private IReadOnlyList<LandingSites.Rebuilt> _arrowRebuilt = [];

        private IReadOnlyList<LandingSites.Rebuilt> ArrowRebuilt()
        {
            if (Root.Kind != CodeRootKind.TransitionWithUpdate)
                return [];
            foreach (var declaration in _hir.Analysis.Module.Declarations)
                if (LandingSites.RebuiltByArrowUpdate(Root.Node, declaration, Root.HostFields, _hir.Analysis) is { Count: > 0 } rebuilt)
                    return rebuilt;
            return [];
        }

        public AstNode Known(AstNode node) =>
            _known is not null && _known.TryGetValue((node.GetType(), node.Location, node.End), out var known)
                ? known
                : node;

        private void Index(AstNode node)
        {
            _known!.TryAdd((node.GetType(), node.Location, node.End), node);
            foreach (var child in AstWalk.Children(node))
                Index(child);
        }

        public bool Within(AstNode node, AstNode container)
        {
            if (!_within.TryGetValue(container, out var inside))
            {
                inside = new HashSet<AstNode>(ReferenceEqualityComparer.Instance);
                Gather(container, inside);
                _within[container] = inside;
            }
            return inside.Contains(node);

            static void Gather(AstNode at, HashSet<AstNode> into)
            {
                into.Add(at);
                foreach (var child in AstWalk.Children(at))
                    Gather(child, into);
            }
        }
    }

    private static List<Outcome> ProveRoot(
        CodeRoot root, RootSites sites, IReadOnlyList<(Owed Landing, LandingSite Site)> owed,
        BoundModule hir, string sourceFile, ModuleDecl module, bool proveOnly = false,
        ModuleDecl? unstrippedModule = null)
    {
        if (proveOnly && root.Kind == CodeRootKind.FunctionBody)
        {
            FunctionDecl? targetFn = null;
            List<(CheckedType Type, AstNode Node)>? nonTrivial = null;
            for (var i = 0; i < owed.Count; i++)
            {
                var landing = owed[i].Landing;
                if (landing.Restated || landing.Carried) continue;
                targetFn ??= landing.Function;
                nonTrivial ??= new List<(CheckedType, AstNode)>(owed.Count);
                nonTrivial.Add((landing.Type, landing.Node));
            }
            if (targetFn is not null && nonTrivial is { Count: > 0 })
            {
                var verifySource = targetFn.VerifyBlocks.Count > 0
                    ? targetFn
                    : unstrippedModule?.Declarations.OfType<FunctionDecl>()
                        .FirstOrDefault(f => string.Equals(f.Name, targetFn.Name, StringComparison.Ordinal));
                if (verifySource is { VerifyBlocks.Count: > 0 }
                    && ConjectureSampler.TryPreFalsifyLanding(targetFn, verifySource, hir, nonTrivial))
                {
                    var falsified = new List<Outcome>(owed.Count);
                    for (var i = 0; i < owed.Count; i++)
                    {
                        falsified.Add(new Outcome(
                            Result(owed[i].Landing, sourceFile, root.TargetFqn, VerificationState.Failed, null,
                                VerificationFailureReason.ProofDisproven),
                            null));
                    }
                    return falsified;
                }
            }
        }
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var proof = new RootProof(ctx, root, sites, hir, module, proveOnly);
            if (!proveOnly)
                return owed.Select(o => proof.Prove(o.Landing, o.Site, sourceFile)).ToList();

            var outcomes = new Outcome[owed.Count];
            Outcome? failed = null;
            // In prove-only mode for multi-landing rounding roots, prove later dependent landings first so
            // compound terms (e.g. balance = total - rounded) fail fast without proving earlier landings first.
            var reverseOrder = owed.Count > 1 && owed.Any(o => o.Landing.Checks.Any(c => RootProof.ContainsRounded(c.Condition)));
            for (var step = 0; step < owed.Count; step++)
            {
                var idx = reverseOrder ? owed.Count - 1 - step : step;
                if (failed is not null)
                {
                    outcomes[idx] = failed;
                    continue;
                }
                var o = owed[idx];
                var outcome = proof.Prove(o.Landing, o.Site, sourceFile);
                if (outcome.Result.State != VerificationState.Verified)
                    failed = outcome;
                outcomes[idx] = outcome;
            }
            return [.. outcomes];
        }
        catch (EncoderResourceException exception)
        {
            return owed.Select(o => Report(o.Landing, sourceFile, root.TargetFqn,
                VerificationState.Unverified, VerificationFailureReason.OperationalResourceFailure,
                "the mandatory landing proof could not complete: " + exception.Message,
                "the landing still requires proof; samples cannot replace an aborted encoding")).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return owed.Select(o => CannotProve(
                o.Landing, o.Landing.Value, sourceFile, root.TargetFqn, $"the gate failed to encode the root ({ex.Message})",
                VerificationState.Unverified, VerificationFailureReason.EncoderError)).ToList();
        }
    }

    private sealed class SiteReading
    {
        public Dictionary<string, Expr> Env { get; } = new(StringComparer.Ordinal);
        public List<BoolExpr> Facts { get; } = new();
        public List<BoolExpr> Guards { get; } = new();
        public List<(int Start, int End, BoolExpr[] Earlier)> GuardDefinitions { get; } = new();
        public List<string> Unread { get; } = new();
        public Expr? Term { get; set; }
        public string? Failure { get; set; }
    }

    private sealed partial class RootProof
    {
        private readonly Context _ctx;
        private readonly CodeRoot _root;
        private readonly RootSites _sites;
        private readonly BoundModule _hir;
        private readonly SmtExprEncoder _encoder;
        private readonly bool _proveOnly;
        private readonly List<BoolExpr> _baseFacts = new();

        private readonly ISet<string> _rebound;

        private readonly Dictionary<string, (Expr Term, List<BoolExpr> Facts)?> _inputs = new(StringComparer.Ordinal);
        private readonly Dictionary<AstNode, (Expr Term, List<BoolExpr> Facts)?> _lets = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<AstNode, SiteReading> _readings = new(ReferenceEqualityComparer.Instance);
        private int _fresh;

        public RootProof(Context ctx, CodeRoot root, RootSites sites, BoundModule hir, ModuleDecl module, bool proveOnly = false)
        {
            _ctx = ctx;
            _root = root;
            _sites = sites;
            _hir = hir;
            _proveOnly = proveOnly;
            _rebound = hir.BindersUnder(root.Node, root.Scope);
            _encoder = SmtEncoder.ForModuleVc(ctx, hir, roundingIn: module);
        }

        public Outcome Prove(Owed landing, LandingSite site, string sourceFile)
        {
            // A rebuilt record is read off the `with` that rebuilds it.
            if (landing.Rebuilt)
                return ProveAt(landing, landing.Value, site.Site, site.Order, landing.Value, sourceFile);
            var value = ValueOf(site.Site.Node, landing.Type, site.Known, _hir);
            var leaves = ResultFlow.Leaves(value).ToList();
            if (leaves.Count == 1 && ReferenceEquals(leaves[0], value))
                return ProveAt(landing, landing.Value, site.Site, site.Order, value, sourceFile);

            Outcome? proved = null;
            foreach (var leaf in leaves)
            {
                if (JudgedWithoutZ3(leaf, landing.Type, _hir))
                    continue;
                var shown = _sites.Known(leaf);
                var outcome = _sites.ByNode.TryGetValue(leaf, out var at)
                    ? ProveAt(landing, shown, at.Site, at.Order, leaf, sourceFile)
                    : CannotProve(landing, shown, sourceFile, _root.TargetFqn, Unreadable(shown, "it is not reached"),
                        VerificationState.Refused, VerificationFailureReason.RefusedOperator);
                if (outcome.Result.State != VerificationState.Verified)
                    return outcome;
                proved ??= outcome;
            }
            return proved ?? new Outcome(
                Result(landing, sourceFile, _root.TargetFqn, VerificationState.Verified, null, null), null);
        }

        internal static bool ContainsRounded(AstNode node)
        {
            if (node is RoundedExpr) return true;
            foreach (var child in AstWalk.Children(node))
                if (ContainsRounded(child)) return true;
            return false;
        }

        private Outcome ProveAt(Owed landing, AstNode shown, BoundSite site, int order, AstNode value, string sourceFile)
        {
            var target = _root.TargetFqn;
            var definitionMark = _encoder.OverflowObligations.Count;
            var reading = Read(site, value);
            try { EnsureGuardsDefined(reading, _baseFacts.Concat(reading.Facts).Concat(StandingAxioms())); }
            catch (EncoderUnknownException exception) when (exception is not EncoderResourceException)
            {
                return CannotProve(landing, shown, sourceFile, target, exception.Message,
                    VerificationState.Refused, ModuleVcGenerator.RefusalReasonFor(exception));
            }
            if (landing.Restated)
                return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
            if (reading.Term is not { } term)
            {
                if (landing.Carried)
                    return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
                return CannotProve(landing, shown, sourceFile, target, reading.Failure ?? Describe(shown),
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }

            var facts = new List<BoolExpr>(_baseFacts);
            facts.AddRange(reading.Facts);
            foreach (var earlier in EarlierLandings(site, order))
                facts.AddRange(earlier);
            BoolExpr? owedHolds;
            List<(CheckClause Check, BoolExpr Holds)> owedChecks;
            try
            {
                if (landing.Carried)
                    return FailsOnEveryPath(landing, shown, reading, term, facts, sourceFile);
                (owedHolds, owedChecks) = OwedCondition(landing, term);
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                if (landing.Carried)
                    return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
                return CannotProve(landing, shown, sourceFile, target, Unreadable(landing.Type.Name, ex),
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }
            facts.AddRange(StandingAxioms());
            // When proving only, falsify cheap linear checks before mixing them with rounding checks.
            if (_proveOnly && owedChecks.Count > 1 && reading.Unread.Count == 0
                && owedChecks.Any(c => ContainsRounded(c.Check.Condition)))
            {
                foreach (var check in owedChecks)
                {
                    if (ContainsRounded(check.Check.Condition)) continue;
                    using var quick = SolverBounds.NewSolver(_ctx, rlimitOverride: 200_000, coreFallback: false);
                    foreach (var fact in facts)
                        quick.Assert(fact);
                    foreach (var guard in reading.Guards)
                        quick.Assert(guard);
                    quick.Assert(_ctx.MkNot(check.Holds));
                    if (quick.Check() == Status.SATISFIABLE)
                    {
                        return new Outcome(
                            Result(landing, sourceFile, target, VerificationState.Failed, null, VerificationFailureReason.ProofDisproven),
                            null);
                    }
                }
            }
            using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
            foreach (var fact in facts)
                solver.Assert(fact);
            foreach (var guard in reading.Guards)
                solver.Assert(guard);
            solver.Assert(_ctx.MkNot(owedHolds));
            var inputs = _proveOnly ? null : reading.Env.Select(e => (Name: e.Key, Term: e.Value)).ToList();
            var keptReads = _proveOnly
                ? null
                : landing.Type.IsRecord
                    ? CheckBindings(landing.Type, value, _hir).ToDictionary(
                        binding => binding.Key, binding => FieldReadTerms([binding.Value], reading.Env), StringComparer.Ordinal)
                    : new Dictionary<string, List<(string Spelled, Expr Term)>>(StringComparer.Ordinal);
            Expr[] evaluationArray;
            List<Expr>? evaluations = null;
            if (_proveOnly)
            {
                evaluationArray = Array.Empty<Expr>();
            }
            else
            {
                evaluations = new List<Expr> { term };
                evaluations.AddRange(inputs!.Select(i => i.Term));
                evaluations.AddRange(owedChecks.Select(c => (Expr)c.Holds));
                evaluations.AddRange(keptReads!.Values.SelectMany(reads => reads.Select(r => r.Term)));
                evaluationArray = evaluations.ToArray();
            }
            Status status;
            try { status = _encoder.CheckWitness(solver, facts.Concat(reading.Guards), evaluationArray, definitionMark); }
            catch (EncoderUnknownException exception) when (exception is not EncoderResourceException)
            {
                return CannotProve(landing, shown, sourceFile, target, exception.Message,
                    exception is EncoderRefusalException { Reason: VerificationFailureReason.TimeoutInDischarge or VerificationFailureReason.SolverIncomplete }
                        ? VerificationState.Unverified : VerificationState.Refused,
                    ModuleVcGenerator.RefusalReasonFor(exception));
            }
            switch (status)
            {
                case Status.UNSATISFIABLE:
                    return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
                case Status.SATISFIABLE when reading.Unread.Count == 0:
                {
                    if (_proveOnly)
                        return new Outcome(Result(landing, sourceFile, target, VerificationState.Failed, null, VerificationFailureReason.ProofDisproven), null);
                    var found = solver.Model;
                    var model = SmallModel(solver, evaluations!, inputs!, found);
                    var failing = owedChecks.FirstOrDefault(c => model.Eval(c.Holds) == "false");
                    var check = failing.Check ?? landing.Checks[0];
                    var bindings = inputs!
                        .Where(input => FreeIdentifiers.ReferencesName(shown, input.Name))
                        .Select(input => (input.Name, Value: Z3Values.Render(model.Eval(input.Term))))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    var read = new HashSet<string>(StringComparer.Ordinal);
                    FreeIdentifiers.CollectEvaluatedHeads(check.Condition, read);
                    foreach (var field in landing.Type.Fields.Where(f => read.Contains(f.Name)))
                        if (keptReads!.TryGetValue(field.Name, out var reads))
                            foreach (var (spelled, readTerm) in reads)
                                if (Z3Values.Render(model.Eval(readTerm)) is var shownValue && Z3Values.IsLiteral(shownValue)
                                    && !bindings.Contains($"{spelled} = {shownValue}"))
                                    bindings.Add($"{spelled} = {shownValue}");
                    var counterexample = Counterexample(landing, shown, sourceFile, target, Z3Values.Render(model.Eval(term)), bindings, check);
                    var fields = inputs!.ToDictionary(input => input.Name,
                        input => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(input.Term))));
                    fields["__value"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(term)));
                    return counterexample with { Result = counterexample.Result with { Witness = new WitnessModel(WitnessKind.Shape, Fields: fields) } };
                }
                case Status.SATISFIABLE:
                    return CannotProve(landing, shown, sourceFile, target, reading.Unread[0],
                        VerificationState.Refused, VerificationFailureReason.RefusedOperator);
                default:
                    return CannotProve(landing, shown, sourceFile, target,
                        $"an answer in its bounds{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        VerificationState.Unverified, SolverUnknown.Classify(solver.ReasonUnknown));
            }
        }

        private Outcome FailsOnEveryPath(
            Owed landing, AstNode shown, SiteReading reading, Expr term, List<BoolExpr> facts, string sourceFile)
        {
            var target = _root.TargetFqn;
            var passes = new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
            if (reading.Unread.Count > 0)
                return passes;
            var env = CheckEnv(landing.Type, term);
            var checks = landing.Type.Checks.Select(check => (Check: check, Holds: _encoder.EncodeBool(check.Condition, env))).ToList();
            facts.AddRange(StandingAxioms());
            using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
            foreach (var fact in facts)
                solver.Assert(fact);
            foreach (var guard in reading.Guards)
                solver.Assert(guard);
            if (solver.Check() != Status.SATISFIABLE)
                return passes;
            foreach (var (check, holds) in checks)
            {
                solver.Assert(holds);
                if (solver.Check() == Status.UNSATISFIABLE)
                    return SureFailure(landing, shown, sourceFile, target, check);
            }
            return passes;
        }

        private IEnumerable<BoolExpr> StandingAxioms() =>
            _encoder.DomainAxioms.Where(axiom => !_encoder.IsGuardedFact(axiom));

        private IEnumerable<IEnumerable<BoolExpr>> EarlierLandings(BoundSite site, int order)
        {
            foreach (var earlier in _sites.Landings)
            {
                if (ReferenceEquals(earlier.Site.Node, site.Node)
                    || earlier.InLambda
                    || earlier.Site.UnrecordedCondition
                    || !IsPrefix(earlier.Site.Guards, site.Guards))
                    continue;
                var inside = _sites.Within(earlier.Site.Node, site.Node);
                if (!inside && (earlier.Order >= order || _sites.Within(site.Node, earlier.Site.Node)))
                    continue;
                var facts = new List<BoolExpr>();
                foreach (var (type, _) in earlier.Types)
                {
                    var value = ValueOf(earlier.Site.Node, type, earlier.Known, _hir);
                    var reading = Read(earlier.Site, value);
                    if (reading.Term is not { } term)
                        continue;
                    try
                    {
                        var passes = AllChecks(type, term);
                        facts.AddRange(reading.Facts);
                        facts.Add(passes);
                    }
                    catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                    {
                        // A check Z3 does not read gives no fact.
                    }
                }
                yield return facts;
            }
        }

        private static bool IsPrefix(IReadOnlyList<PathGuard> prefix, IReadOnlyList<PathGuard> guards)
        {
            if (prefix.Count > guards.Count)
                return false;
            for (var i = 0; i < prefix.Count; i++)
            {
                var (a, b) = (prefix[i], guards[i]);
                if (!ReferenceEquals(a.Node, b.Node)
                    || a.Negated != b.Negated
                    || !string.Equals(a.SubjectVar, b.SubjectVar, StringComparison.Ordinal)
                    || !ReferenceEquals(a.CompanionGuard, b.CompanionGuard)
                    || !ReferenceEquals(a.RowPatterns, b.RowPatterns))
                    return false;
            }
            return true;
        }

        private SiteReading Read(BoundSite site, AstNode value)
        {
            if (_readings.TryGetValue(value, out var known))
                return known;
            var reading = new SiteReading();
            _readings[value] = reading;

            var names = new HashSet<string>(StringComparer.Ordinal);
            FreeIdentifiers.CollectEvaluatedHeads(value, names);
            foreach (var guard in site.Guards)
                GuardNames(guard, names);
            var lets = new List<(string Name, AstNode Initializer)>();
            var pending = new Queue<string>(names);
            while (pending.Count > 0)
            {
                var name = pending.Dequeue();
                if (!site.Lets.TryGetValue(name, out var initializer) || lets.Any(l => l.Name == name))
                    continue;
                lets.Add((name, initializer));
                var reads = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectEvaluatedHeads(initializer, reads);
                foreach (var read in reads)
                    if (names.Add(read))
                        pending.Enqueue(read);
            }

            foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                if (TypeAt(site, name) is not { } type || TermFor(site, name, type) is not { } bound)
                    continue;
                reading.Env[name] = bound.Term;
                reading.Facts.AddRange(bound.Facts);
            }

            _encoder.PathFactRecorded = reading.Facts.Add;
            try
            {
                foreach (var (name, initializer) in lets)
                {
                    if (!reading.Env.TryGetValue(name, out var bound))
                        continue;
                    var expected = TypeAt(site, name) is { } type ? BaseTypeName(type, BoundAt(site, name)) : null;
                    if (TryEncode(initializer, reading.Env, expected, out var term, out var failure))
                        reading.Facts.Add(Equal(bound, term!));
                    else
                        reading.Unread.Add($"the value of `{name}`, {failure}");
                }
                foreach (var guard in site.Guards)
                {
                    var depth = _encoder.PathDepth;
                    var mark = _encoder.OverflowObligations.Count;
                    var earlier = reading.Guards.ToArray();
                    try
                    {
                        reading.Guards.Add(ReadGuard(guard, reading.Env));
                    }
                    catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                    {
                        _encoder.TrimPath(depth);
                        reading.Unread.Add(GuardUnread(guard, ex));
                    }
                    reading.GuardDefinitions.Add((mark, _encoder.OverflowObligations.Count, earlier));
                }
                if (TryEncode(value, reading.Env, null, out var valueTerm, out var valueFailure, beforeCase: true))
                    reading.Term = valueTerm;
                else
                    reading.Failure = valueFailure;
            }
            finally
            {
                _encoder.PathFactRecorded = null;
            }

            if (site.UnrecordedCondition)
                reading.Unread.Add("the condition that leads here");
            foreach (var (lambda, call) in _sites.Lambdas)
            {
                if (!_sites.Within(site.Node, lambda) || call is null || ListProvenance(call) is not { } opaque)
                    continue;
                reading.Unread.Add($"what `{Describe(opaque)}` holds beyond its element type");
            }
            foreach (var guard in site.Guards)
            {
                if (guard.SubjectVar is not { } subject || guard.Negated)
                    continue;
                var bound = PatternSyntax.BoundNames(guard.Node);
                var read = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectEvaluatedHeads(value, read);
                if (bound.Any(name => read.Contains(name) && !site.BindingInitializers.ContainsKey(name)))
                    reading.Unread.Add($"what `{Describe(guard.Node)}` binds from `{subject}`");
            }
            return reading;
        }

        private void EnsureGuardsDefined(SiteReading reading, IEnumerable<BoolExpr> facts)
        {
            foreach (var (start, end, earlier) in reading.GuardDefinitions)
                _encoder.EnsureDefined(facts.Concat(earlier), start, end);
        }

        private static void GuardNames(PathGuard guard, HashSet<string> into)
        {
            if (guard.RowPatterns is { } pairs)
            {
                foreach (var (name, pattern) in pairs)
                {
                    into.Add(name);
                    FreeIdentifiers.CollectEvaluatedHeads(pattern, into);
                }
                return;
            }
            if (guard.SubjectVar is { } subject)
            {
                into.Add(subject);
                if (ComparisonPatterns.IsLeadingOperatorPattern(guard.Node))
                    FreeIdentifiers.CollectEvaluatedHeads(((BinaryExpr)guard.Node).Right, into);
                FreeIdentifiers.CollectEvaluatedHeads(guard.CompanionGuard, into);
                return;
            }
            FreeIdentifiers.CollectEvaluatedHeads(guard.Node, into);
        }

        private BoolExpr ReadGuard(PathGuard guard, Dictionary<string, Expr> env)
        {
            BoolExpr holds;
            if (guard.RowPatterns is { } pairs)
            {
                var all = new List<BoolExpr>();
                foreach (var (name, pattern) in pairs)
                    all.Add(Matches(Subject(name, env), pattern, env));
                holds = all.Count switch
                {
                    0 => _ctx.MkTrue(),
                    1 => all[0],
                    _ => _ctx.MkAnd(all.ToArray()),
                };
            }
            else if (guard.SubjectVar is { } subject)
            {
                holds = Matches(Subject(subject, env), guard.Node, env);
                if (guard.CompanionGuard is { } companion)
                {
                    _encoder.PushPathGuard(holds);
                    try
                    {
                        holds = _ctx.MkAnd(holds, _encoder.EncodeBool(companion, env));
                    }
                    finally
                    {
                        _encoder.PopPathGuard();
                    }
                }
            }
            else
            {
                holds = _encoder.EncodeBool(guard.Node, env);
            }
            return guard.Negated ? _ctx.MkNot(holds) : holds;
        }

        private static Expr Subject(string name, Dictionary<string, Expr> env) =>
            env.TryGetValue(name, out var subject)
                ? subject
                : throw new EncoderUnknownException($"`{name}` has no type the gate reads");

        private BoolExpr Matches(Expr subject, AstNode pattern, Dictionary<string, Expr> env)
        {
            if (PatternSyntax.IsWildcard(pattern))
                return _ctx.MkTrue();
            if (ComparisonPatterns.IsLeadingOperatorPattern(pattern))
            {
                var comparison = (BinaryExpr)pattern;
                if (subject is not ArithExpr left || _encoder.Encode(comparison.Right, env) is not ArithExpr right)
                    throw new EncoderUnknownException($"the comparison `{Describe(pattern)}` compares no numbers");
                (left, right) = SameSort(left, right);
                return comparison.Operator switch
                {
                    "<" => _ctx.MkLt(left, right),
                    "<=" => _ctx.MkLe(left, right),
                    ">" => _ctx.MkGt(left, right),
                    ">=" => _ctx.MkGe(left, right),
                    _ => throw new EncoderUnknownException($"the comparison `{Describe(pattern)}`"),
                };
            }
            if (pattern is LiteralExpr { Kind: LiteralKind.String } text && subject.Sort is UninterpretedSort)
                return _ctx.MkEq(subject, StringTerm(subject.Sort, text.RawValue));
            try
            {
                return _encoder.SubjectMatches(pattern, subject);
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                var spelled = _encoder.Encode(pattern, env);
                return Equal(subject, spelled);
            }
        }

        private BoolExpr Equal(Expr left, Expr right)
        {
            if (left is ArithExpr a && right is ArithExpr b)
            {
                var (l, r) = SameSort(a, b);
                return _ctx.MkEq(l, r);
            }
            return left.Sort.Equals(right.Sort)
                ? _ctx.MkEq(left, right)
                : throw new EncoderUnknownException("the two sides have different sorts");
        }

        private (ArithExpr, ArithExpr) SameSort(ArithExpr left, ArithExpr right) =>
            (left, right) switch
            {
                (IntExpr whole, _) when right is not IntExpr => (_ctx.MkInt2Real(whole), right),
                (_, IntExpr whole) when left is not IntExpr => (left, _ctx.MkInt2Real(whole)),
                _ => (left, right),
            };

        // One constant per string spelling a pattern names, distinct from each other.
        private readonly Dictionary<(Sort Sort, string Text), Expr> _strings = new();

        private Expr StringTerm(Sort sort, string text)
        {
            if (_strings.TryGetValue((sort, text), out var known))
                return known;
            var term = _ctx.MkConst($"str!{_strings.Count}", sort);
            foreach (var ((otherSort, _), other) in _strings)
                if (otherSort.Equals(sort))
                    _baseFacts.Add(_ctx.MkNot(_ctx.MkEq(term, other)));
            _strings[(sort, text)] = term;
            return term;
        }

        private bool TryEncode(
            AstNode node, Dictionary<string, Expr> env, string? expected, out Expr? term, out string? failure,
            bool beforeCase = false)
        {
            var depth = _encoder.PathDepth;
            try
            {
                term = _encoder.Encode(node, env, expected, beforeCase);
                failure = null;
                return true;
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                _encoder.TrimPath(depth);
                term = null;
                failure = Unreadable(node, ex);
                return false;
            }
        }

        private bool TryEncode(
            BoundExpr node, Dictionary<string, Expr> env, string? expected, out Expr? term, out string? failure,
            bool beforeCase = false)
        {
            var depth = _encoder.PathDepth;
            try
            {
                term = _encoder.Encode(node, env, expected, beforeCase);
                failure = null;
                return true;
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                _encoder.TrimPath(depth);
                term = null;
                failure = node.Synthesized && node.WrittenPath is { } path
                    ? $"`{string.Join(".", path)}` ({ex.Message})"
                    : Unreadable(node.Syntax, ex);
                return false;
            }
        }

        private List<(string Spelled, Expr Term)> FieldReadTerms(
            IEnumerable<BoundExpr> nodes, Dictionary<string, Expr> env)
        {
            var found = new List<(string Spelled, Expr Term)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes)
                Collect(node);
            return found;

            void Collect(BoundNode node)
            {
                if (node is BoundExpr expr)
                    node = HirBinder.Unwrap(expr);
                (string Head, string Field)? at = null;
                if (node is BoundExpr boundExpr)
                {
                    if (boundExpr.WrittenPath is { Count: 2 } dotted)
                        at = (dotted[0], dotted[1]);
                    else if (boundExpr.WrittenMemberAccess is (var receiver, var field)
                        && HirBinder.Unwrap(receiver).WrittenName is { } head)
                        at = (head, field);
                }
                if (at is { } read && read.Head != "self" && env.TryGetValue(read.Head, out var headTerm))
                {
                    if (seen.Add($"{read.Head}.{read.Field}"))
                    {
                        var depth = _encoder.PathDepth;
                        try
                        {
                            found.Add(($"{read.Head}.{read.Field}", _encoder.Project(headTerm, read.Field)));
                        }
                        catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                        {
                            _encoder.TrimPath(depth);
                        }
                    }
                    return;
                }
                if (node.WrittenPath is not null)
                    return;
                foreach (var child in HirWalk.Children(node))
                    Collect(child);
            }
        }

        private List<(string Spelled, Expr Term)> FieldReadTerms(
            IEnumerable<AstNode> nodes, Dictionary<string, Expr> env)
        {
            var found = new List<(string Spelled, Expr Term)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes)
                Collect(node);
            return found;

            void Collect(AstNode node)
            {
                (string Head, string Field)? at = node switch
                {
                    QualifiedIdentifierExpr { Parts.Count: 2 } dotted => (dotted.Parts[0], dotted.Parts[1]),
                    MemberAccessExpr { Object: IdentifierExpr receiver } member => (receiver.Name, member.MemberName),
                    _ => null,
                };
                if (at is { } read && read.Head != "self" && env.TryGetValue(read.Head, out var head))
                {
                    if (seen.Add($"{read.Head}.{read.Field}"))
                    {
                        var depth = _encoder.PathDepth;
                        try
                        {
                            found.Add(($"{read.Head}.{read.Field}", _encoder.Project(head, read.Field)));
                        }
                        catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                        {
                            _encoder.TrimPath(depth);
                        }
                    }
                    return;
                }
                foreach (var child in AstWalk.Children(node))
                    Collect(child);
            }
        }

        private static string GuardUnread(PathGuard guard, Exception ex) =>
            guard.RowPatterns is not null
                ? $"the rows above this one ({ex.Message})"
                : guard.SubjectVar is { } subject
                    ? $"whether `{subject}` matches `{Describe(guard.Node)}` ({ex.Message})"
                    : $"the condition `{Describe(guard.Node)}` that leads here ({ex.Message})";

        private AstNode? ListProvenance(CallExpr call)
        {
            var sources = new List<AstNode>();
            if (call.Target is MemberAccessExpr member)
                sources.Add(member.Object);
            sources.AddRange(call.Arguments.Where(a => a is not LambdaExpr));
            return sources.FirstOrDefault(source => !(source is IdentifierExpr id && IsInput(id.Name)));
        }

        private bool IsInput(string name) =>
            !_rebound.Contains(name) && (_root.Scope.ContainsKey(name) || (_root.Types?.ContainsKey(name) ?? false));

        private readonly record struct InputType(ScopeType? Scope, string? Name);

        private InputType? TypeAt(BoundSite site, string name)
        {
            if (ScopeType.In(name, site.Types, site.BoundTypes) is { } type)
                return new InputType(type, null);
            if (!IsInput(name) || !_root.Scope.TryGetValue(name, out var typeName))
                return null;
            var at = typeName.LastIndexOf(".Variants.", StringComparison.Ordinal);
            var spelled = at >= 0 ? typeName[(at + ".Variants.".Length)..] : typeName;
            return TryBindNamed(spelled, _root.Node.Location) is { } bound
                ? new InputType(ScopeType.Of(bound), null)
                : new InputType(null, spelled);
        }

        private (Expr Term, List<BoolExpr> Facts)? TermFor(BoundSite site, string name, InputType type)
        {
            var bound = BoundAt(site, name);
            if (site.BindingInitializers.TryGetValue(name, out var initializer))
            {
                if (!_lets.TryGetValue(initializer, out var let))
                    _lets[initializer] = let = Bind(name, type, bound);
                return let;
            }
            if (IsInput(name) && !site.Lets.ContainsKey(name))
            {
                if (!_inputs.TryGetValue(name, out var input))
                    _inputs[name] = input = Bind(name, type, bound);
                return input;
            }
            return Bind(name, type, bound);
        }

        private static BoundType? BoundAt(BoundSite site, string name) =>
            site.BoundTypes.TryGetValue(name, out var bound) ? bound : null;

        private string BaseTypeName(InputType type, BoundType? bound) =>
            bound is not null && _hir.Analysis.ResolveBaseType(bound)?.Base.Identity is { } identity
                ? identity switch
                {
                    BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                    BoundTypeIdentity.Declared declared => declared.Name,
                    _ => BaseTypeName(type),
                }
                : BaseTypeName(type);

        private string BaseTypeName(InputType type) =>
            type.Scope is { } scope ? BaseTypeName(scope) : BaseTypeName(type.Name!);

        private string BaseTypeName(ScopeType type)
        {
            try
            {
                return _hir.Analysis.BaseTypeName(type);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return type.Head;
            }
        }

        private string BaseTypeName(string typeName)
        {
            try
            {
                return _hir.Analysis.BaseTypeName(typeName);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return typeName;
            }
        }

        private (Expr Term, List<BoolExpr> Facts)? BindNamed(string name, string typeName, SourceLocation location) =>
            TryBindNamed(typeName, location) is { } bound
                ? Bind(name, new InputType(ScopeType.Of(bound), null), bound)
                : Bind(name, new InputType(null, typeName));

        private (Expr Term, List<BoolExpr> Facts)? Bind(string name, InputType type, BoundType? bound = null)
        {
            Expr input;
            string baseName;
            bound ??= type.Scope is { } scope ? TryBind(scope) : null;
            try
            {
                baseName = BaseTypeName(type, bound);
                input = _ctx.MkConst($"{name}!{_fresh++}", SmtTypeMapping.SortFor(_ctx, baseName));
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception or ArgumentException))
            {
                return null;
            }
            var facts = new List<BoolExpr>();
            _encoder.NoteInput(input, baseName);
            _encoder.SeedIntWidth(input, SmtExprEncoder.WidthForBaseType(baseName));
            if (_encoder.RepresentableRange(input, baseName) is { } range)
                facts.Add(range);
            foreach (var check in bound is null ? [] : _hir.Analysis.AliasChecksOf(bound))
            {
                var depth = _encoder.PathDepth;
                try
                {
                    var env = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = input };
                    if (_encoder.Encode(check.Condition, env) is BoolExpr holds)
                        facts.Add(holds);
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    // A check Z3 does not read is no fact about the value.
                    _encoder.TrimPath(depth);
                }
            }
            if ((bound is null ? null : _hir.Analysis.RecordOf(bound)) is { } record)
            {
                foreach (var check in record.Checks)
                {
                    var depth = _encoder.PathDepth;
                    try
                    {
                        if (_encoder.Encode(check.Condition, CheckEnv(record, input)) is BoolExpr holds)
                            facts.Add(holds);
                    }
                    catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                    {
                        _encoder.TrimPath(depth);
                    }
                }
            }
            return (input, facts);
        }

        private BoundType? TryBind(ScopeType type)
        {
            try
            {
                return type.Bind(_hir.Analysis);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private BoundType? TryBindNamed(string name, SourceLocation location)
        {
            try
            {
                return _hir.Analysis.BindTypeNamed(name, location);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private RemoteModel SmallModel(
            BoundedSolver solver, List<Expr> evaluations, List<(string Name, Expr Term)> inputs, RemoteModel found)
        {
            var numeric = inputs.Select(i => i.Term).OfType<ArithExpr>().ToList();
            if (numeric.Count == 0)
                return found;
            RemoteModel? model = null;
            foreach (var bound in new long[] { 10, 1000, 2147483647 })
            {
                if (Holds(solver, evaluations, numeric.Select(input => (input, (BigInteger)bound))) is { } bounded)
                {
                    model = bounded;
                    break;
                }
            }
            if (model is null)
                return found;
            var kept = new List<(ArithExpr Input, BigInteger Bound)>();
            foreach (var input in numeric)
            {
                if (Z3Values.Rational(model.Eval(input)) is not { } value)
                    continue;
                var high = BigInteger.Abs(value.Num) % value.Den == 0
                    ? BigInteger.Abs(value.Num) / value.Den
                    : BigInteger.Abs(value.Num) / value.Den + 1;
                var low = BigInteger.MinusOne;
                while (high - low > 1)
                {
                    var middle = low + (high - low) / 2;
                    if (Holds(solver, evaluations, kept.Append((input, middle))) is { } smaller)
                    {
                        model = smaller;
                        high = middle;
                    }
                    else
                    {
                        low = middle;
                    }
                }
                kept.Add((input, high));
            }
            return model;
        }

        private RemoteModel? Holds(
            BoundedSolver solver, List<Expr> evaluations, IEnumerable<(ArithExpr Input, BigInteger Bound)> bounds)
        {
            solver.Push();
            try
            {
                foreach (var (input, bound) in bounds)
                {
                    var spelled = bound.ToString(CultureInfo.InvariantCulture);
                    var high = input.Sort is IntSort ? (ArithExpr)_ctx.MkInt(spelled) : _ctx.MkReal(spelled);
                    var low = input.Sort is IntSort ? (ArithExpr)_ctx.MkInt("-" + spelled) : _ctx.MkReal("-" + spelled);
                    solver.Assert(_ctx.MkLe(low, input), _ctx.MkLe(input, high));
                }
                return solver.Check(evaluations.ToArray()) == Status.SATISFIABLE
                    ? solver.Model
                    : null;
            }
            finally
            {
                solver.Pop();
            }
        }

        private BoolExpr AllChecks(CheckedType type, Expr term)
        {
            var env = CheckEnv(type, term);
            var holds = type.Checks.Select(check => _encoder.EncodeBool(check.Condition, env)).ToArray();
            return holds.Length == 1 ? holds[0] : _ctx.MkAnd(holds);
        }

        private Dictionary<string, Expr> CheckEnv(CheckedType type, Expr term)
        {
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
            if (!type.IsRecord)
            {
                env["value"] = term;
                return env;
            }
            foreach (var field in type.Fields)
                env[field.Name] = _encoder.Project(term, field.Name);
            return env;
        }

        private (BoolExpr Holds, List<(CheckClause, BoolExpr)> Checks) OwedCondition(Owed landing, Expr term)
        {
            var env = CheckEnv(landing.Type, term);
            var passed = new List<BoolExpr>();
            var owed = new List<BoolExpr>();
            var checks = new List<(CheckClause, BoolExpr)>();
            foreach (var check in landing.Type.Checks)
            {
                var holds = _encoder.EncodeBool(check.Condition, env);
                if (landing.Checks.Contains(check))
                {
                    owed.Add(passed.Count == 0 ? holds : _ctx.MkImplies(_ctx.MkAnd(passed.ToArray()), holds));
                    checks.Add((check, holds));
                }
                passed.Add(holds);
            }
            return (owed.Count == 1 ? owed[0] : _ctx.MkAnd(owed.ToArray()), checks);
        }

    }

    internal static string Describe(AstNode node)
    {
        var spelled = node switch
        {
            ExprStatement statement => Describe(statement.Expression),
            MatchExpr match => $"match {Describe(match.Subject)} {{ "
                + string.Join("  ", match.Arms.Select(arm =>
                    $"{Describe(arm.Pattern)}{(arm.Guard is null ? "" : $" when {Describe(arm.Guard)}")} => {Describe(arm.Body)}"))
                + " }",
            IfExpr conditional =>
                $"if ({Describe(conditional.Condition)}) {Describe(conditional.ThenBranch)} else {Describe(conditional.ElseBranch)}",
            TableExpr table => $"table ({string.Join(", ", table.InputVars.Select(Describe))}) {{ … }}",
            Block { Statements.Count: 0, TrailingExpr: { } trailing } => $"{{ {Describe(trailing)} }}",
            Block => "{ … }",
            _ => TrulicExpressionFormatter.Format(node),
        };
        return Placeholder.Replace(spelled, "…");
    }

    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(
        "<[A-Z][A-Za-z]*(Expr|Statement|Decl|Block|Arm|Pattern|Clause|Row|Node)>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string Unreadable(AstNode node, Exception ex) => Unreadable(node, ex.Message);

    private static string Unreadable(AstNode node, string reason) => $"`{Describe(node)}` ({reason})";

    private static string Unreadable(string alias, Exception ex) =>
        $"the checks of {alias} ({ex.Message})";

    private static Outcome Counterexample(
        Owed landing, AstNode shown, string sourceFile, string target, string value, IReadOnlyList<string> bindings, CheckClause check)
    {
        var rejection = RejectionForms.Spelling(check, landing.Type.Name);
        var spelled = Describe(shown);
        var found = landing.Type.IsRecord && bindings.Count > 0
            ? $"Z3 found that for {string.Join(", ", bindings)} it fails"
            : landing.Type.IsRecord || SmtEncoder.Readable(value) is null
            ? bindings.Count == 0
                ? "Z3 found a value of it, which fails"
                : $"Z3 found that for {string.Join(", ", bindings)} it has a value, which fails"
            : shown is IdentifierExpr || bindings.Count == 0
            ? $"Z3 found it can be {value}, which fails"
            : $"Z3 found that for {string.Join(", ", bindings)} it is {value}, which fails";
        var message =
            $"`{spelled}`{RebuiltBy(landing)} may not be a valid {landing.Type.Name}: "
            + $"{found} `{Describe(check.Condition)}`"
            + (rejection is null ? "." : $" ({rejection}).");
        // A record's remedies name the check Z3 found failing.
        var help = landing.Type.IsRecord ? RecordRemedies(landing, check) : null;
        return Report(landing, sourceFile, target, VerificationState.Failed, VerificationFailureReason.ProofDisproven, message, help);
    }

    private static Outcome CannotProve(
        Owed landing, AstNode shown, string sourceFile, string target, string unread,
        VerificationState state, VerificationFailureReason reason)
    {
        var message =
            $"cannot prove that `{Describe(shown)}`{RebuiltBy(landing)} is a valid {landing.Type.Name}: "
            + $"Z3 does not read {unread}.";
        return Report(landing, sourceFile, target, state, reason, message);
    }

    private static string RebuiltBy(Owed landing) =>
        landing.Rebuilt ? ", which the `with` rebuilds," : "";

    private static Outcome SureFailure(Owed landing, AstNode shown, string sourceFile, string target, CheckClause check)
    {
        var rejection = RejectionForms.Spelling(check, landing.Type.Name);
        var message =
            $"`{Describe(shown)}` is never a valid {landing.Type.Name}: it fails "
            + $"`{Describe(check.Condition)}`"
            + (rejection is null ? "" : $" ({rejection})")
            + " wherever the code reaches it. "
            + "The value fails on every path, so a declared rejection does not make it valid.";
        var help = rejection is null
            ? "land a value the checks accept."
            : $"write `reject {rejection}` where the code means to reject, or land a value the checks accept.";
        return Report(landing, sourceFile, target, VerificationState.Failed, SureFailureReason, message, help);
    }

    internal const VerificationFailureReason SureFailureReason = VerificationFailureReason.TypeUninhabited;

    private static Outcome Report(
        Owed landing, string sourceFile, string target, VerificationState state,
        VerificationFailureReason reason, string message, string? help = null)
    {
        help ??= Help(landing, reason);
        return new Outcome(
            Result(landing, sourceFile, target, state, message, reason, help),
            Error(landing, reason, message, help));
    }

    private static Outcome FromCache(ModuleVcSubject subject, VerificationResult cached, Owed landing)
    {
        var row = cached with { SourceFile = subject.SourceFile, Line = subject.Line, Column = subject.Column };
        if (cached.State == VerificationState.Verified || cached.Message is null)
            return new Outcome(row, null);
        var reason = cached.Reason ?? VerificationFailureReason.RefusedOperator;
        return new Outcome(row, Error(landing, reason, cached.Message, cached.Help ?? Help(landing, reason)));
    }

    private static VerificationResult Result(
        Owed landing, string sourceFile, string target, VerificationState state, string? message,
        VerificationFailureReason? reason, string? help = null) =>
        new(
            EntryName: $"vc.landing.{target}.{landing.Type.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}",
            SourceFile: sourceFile,
            Line: landing.Value.Location.Line,
            Column: landing.Value.Location.Column,
            State: state,
            Message: message,
            TargetFunction: target,
            Claim: ModuleVcClaim.AliasLanding,
            Reason: reason,
            Tier: VcTier.Fast,
            Help: help,
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.ModuleVc);

    private static Diagnostic Error(Owed landing, VerificationFailureReason reason, string message, string help) =>
        new(reason == SureFailureReason ? DiagnosticCodes.SureLandingFailure : DiagnosticCodes.UnprovenLanding,
            message, DiagnosticSeverity.Error, landing.Value.Location)
        {
            Help = help,
        };

    private static string Help(Owed landing, VerificationFailureReason reason)
    {
        if (reason != SureFailureReason)
            return Remedies(landing);
        var rejection = RejectionForms.Spelling(landing.Checks[0], landing.Type.Name);
        return rejection is null
            ? "land a value the checks accept."
            : $"write `reject {rejection}` where the code means to reject, or land a value the checks accept.";
    }

    internal static string Remedies(Owed landing)
    {
        if (landing.Type.IsRecord)
            return RecordRemedies(landing);
        var alias = landing.Type.Name;
        var value = Describe(landing.Value);
        var check = landing.Checks[0];
        var rejection = RejectionForms.Spelling(check, alias);
        var remedies = new List<string>
        {
            landing.Value is IdentifierExpr id
                ? $"take `{id.Name}` as a `{alias}` parameter, so the caller lands it"
                : $"take the value as a `{alias}` parameter, so the caller lands it",
            $"guard the landing with `if ({Describe(check.Condition).Replace("value", value)}) {{ … }}`",
            rejection is null
                ? $"handle it with `match {alias}({value}) {{ … }}`"
                : $"handle it with `match {alias}({value}) {{ {rejection} => …  w => … }}`",
        };
        if (!landing.KeepsThrow && rejection is not null)
            remedies.Add($"declare the rejection: `rejects {rejection}`");
        return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
    }

    private static string RecordRemedies(Owed landing, CheckClause? failing = null)
    {
        var record = landing.Type.Name;
        var check = failing ?? landing.Checks[0];
        var rejection = RejectionForms.Spelling(check, record);
        var remedies = new List<string>();
        var bindings = CheckBindings(landing.Type, landing.Value);
        var spelled = RestatedGuards.Spelled(check.Condition, bindings, UnboundFields(landing.Type, bindings));
        if (landing.Rebuilt && landing.Node is not WithExpr)
        {
            var condition = spelled ?? $"<a condition under which `{Describe(check.Condition)}` holds of the rebuilt {record}>";
            remedies.Add($"guard the arrow with `when {condition}`");
            remedies.Add($"check it on the arrow: `check {condition} rejects <Error>.<Member>`");
            return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
        }
        if (spelled is { } guard)
            remedies.Add($"guard the landing with `if ({guard}) {{ … }}`");
        remedies.Add(landing.Rebuilt
            ? $"set the field to a whole `{record}`, which lands where it is built"
            : $"take the record as a `{record}` parameter, so the caller builds it");
        if (!landing.KeepsThrow && rejection is not null)
            remedies.Add($"declare the rejection: `rejects {rejection}`");
        return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
    }
}

internal static class Z3Values
{
    public static bool IsLiteral(string rendered) =>
        rendered is "true" or "false"
        || (rendered.Length > 0 && rendered.All(c => char.IsDigit(c) || c is '-' or '.' or '/'));

    public static (BigInteger Num, BigInteger Den)? Rational(string z3)
    {
        var tokens = z3.Replace("(", " ( ").Replace(")", " ) ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var position = 0;
        return Parse(tokens, ref position) is { } value && position == tokens.Length ? value : null;
    }

    public static string Render(string z3)
    {
        var tokens = z3.Replace("(", " ( ").Replace(")", " ) ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var position = 0;
        return Parse(tokens, ref position) is { } value && position == tokens.Length ? Format(value) : z3;
    }

    private static (BigInteger Num, BigInteger Den)? Parse(string[] tokens, ref int position)
    {
        if (position >= tokens.Length) return null;
        var token = tokens[position++];
        if (token != "(")
            return Number(token);
        if (position >= tokens.Length) return null;
        var op = tokens[position++];
        var args = new List<(BigInteger, BigInteger)>();
        while (position < tokens.Length && tokens[position] != ")")
        {
            if (Parse(tokens, ref position) is not { } arg) return null;
            args.Add(arg);
        }
        position++;
        return (op, args.Count) switch
        {
            ("-", 1) => (-args[0].Item1, args[0].Item2),
            ("/", 2) when !args[1].Item1.IsZero => Normalize(args[0].Item1 * args[1].Item2, args[0].Item2 * args[1].Item1),
            _ => null,
        };
    }

    private static (BigInteger, BigInteger)? Number(string token)
    {
        // The solver worker writes a rational as `n/d` (`-1/4`).
        var slash = token.IndexOf('/');
        if (slash > 0)
        {
            var negative = token.StartsWith('-');
            var unsigned = negative ? token[1..] : token;
            slash = unsigned.IndexOf('/');
            if (Number(unsigned[..slash]) is not { } top || Number(unsigned[(slash + 1)..]) is not { } bottom || bottom.Item1.IsZero)
                return null;
            var (n, d) = Normalize(top.Item1 * bottom.Item2, top.Item2 * bottom.Item1);
            return negative ? (-n, d) : (n, d);
        }
        if (token.StartsWith('-'))
            return Number(token[1..]) is { } magnitude ? (-magnitude.Item1, magnitude.Item2) : null;
        var dot = token.IndexOf('.');
        var digits = dot < 0 ? token : token.Remove(dot, 1);
        if (!BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var num)) return null;
        var den = dot < 0 ? BigInteger.One : BigInteger.Pow(10, token.Length - dot - 1);
        return Normalize(num, den);
    }

    private static (BigInteger, BigInteger) Normalize(BigInteger num, BigInteger den)
    {
        if (den.Sign < 0) { num = -num; den = -den; }
        var gcd = BigInteger.GreatestCommonDivisor(num, den);
        return gcd.IsZero || gcd.IsOne ? (num, den) : (num / gcd, den / gcd);
    }

    private static string Format((BigInteger Num, BigInteger Den) value)
    {
        var (num, den) = value;
        if (den.IsOne) return num.ToString(CultureInfo.InvariantCulture);
        var scale = 0;
        var rest = den;
        while (rest % 10 == 0) { rest /= 10; scale++; }
        var extra = 0;
        while (rest % 2 == 0) { rest /= 2; extra++; }
        while (rest % 5 == 0) { rest /= 5; extra++; }
        if (!rest.IsOne || scale + extra > 28)
            return $"{num.ToString(CultureInfo.InvariantCulture)}/{den.ToString(CultureInfo.InvariantCulture)}";
        var places = scale + extra;
        var scaled = num * BigInteger.Pow(10, places) / den;
        var sign = scaled.Sign < 0 ? "-" : "";
        var text = BigInteger.Abs(scaled).ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        return $"{sign}{text[..^places]}.{text[^places..]}";
    }
}
