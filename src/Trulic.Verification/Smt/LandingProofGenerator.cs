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
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Smt;

internal static partial class LandingProofGenerator
{
    internal sealed record Owed(
        BoundNode BoundNode,
        BoundExpr Value,
        CheckedType Type,
        ParsedModule Declaring,
        IReadOnlyList<BoundCheck> Checks,
        bool InLambda,
        BoundFunctionDecl? Function,
        ProtectedValues Protected,
        int Ordinal,
        bool Carried = false,
        bool Restated = false,
        bool Rebuilt = false)
    {
        public bool KeepsThrow => InLambda || Rebuilt;

        /// <summary>The code that decides the value and whether the landing is reached.</summary>
        public IReadOnlyList<BoundNode> Code { get; init; } = [Value];

        /// <summary>Whether a value that Z3 finds here can repeat a protected value.</summary>
        public bool HidesValues => Protected.Reach([.. Code, .. Checks.Select(check => check.Condition)]);

        /// <summary>Where a transition's code holds the landing; null for the code of a function or a check.</summary>
        public ArrowPlace? Arrow { get; init; }
    }

    /// <param name="Parameters">The parameters of the command.</param>
    internal sealed record ArrowPlace(bool InGuard, bool InOtherwise, bool IsFact, IReadOnlyList<string> Parameters)
    {
        public static ArrowPlace? Of(CodeRoot root)
        {
            var node = root.Node.Node;
            if (root.Kind == CodeRootKind.TransitionInit || node.FirstAncestor(SyntaxKind.TransitionsBlock) is null)
                return null;
            var command = node.FirstAncestor(SyntaxKind.Transition) is { } transition
                ? SyntaxView.Of(transition) as TransitionSyntax
                : null;
            return new ArrowPlace(
                root.Kind == CodeRootKind.TransitionGuard,
                node.FirstAncestor(SyntaxKind.TransitionArrow) is null && command?.OtherwiseRejects is { } otherwise
                    && ReferenceEquals(otherwise.Node, node),
                node.FirstAncestor(SyntaxKind.Fact) is not null,
                [.. (command?.Params ?? []).Select(p => p.Name).OfType<string>()]);
        }
    }

    internal sealed record Outcome(VerificationResult Result, Diagnostic? Diagnostic);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile,
        BoundModule hir,
        LandingProofCache? cache = null,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null,
        ParsedModule? unstrippedModule = null)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in hir.CodeRoots())
        {
            if (rootFilter is not null && !rootFilter(root.TargetFqn))
                continue;
            foreach (var site in hir.SitesIn(root, node => LandingSites.StoredContainerLandingsAt(node, hir.Analysis).Count > 0))
            {
                var boundSiteNode = hir.Bind(site.Node);
                foreach (var (alias, declaring) in LandingSites.StoredContainerLandingsAt(site.Node, hir.Analysis))
                {
                    IReadOnlyList<BoundCheck> boundChecks =
                        alias.Name is { } aliasName && hir.Declaring(declaring).Declaration<BoundTypeAliasDecl>(aliasName) is { } boundAlias
                            ? boundAlias.Checks
                            : hir.Checks(alias.Checks);
                    var landing = new Owed(boundSiteNode, boundSiteNode, CheckedType.Of(alias), declaring,
                        boundChecks, false, null, hir.Protected, 0);
                    var entry = EntryName(root, landing) + ".container";
                    subjects.Add(new ModuleVcSubject(entry, sourceFile, boundSiteNode.Location.Line,
                        boundSiteNode.Location.Column, root.TargetFqn, ModuleVcClaim.AliasLanding, VcTier.Fast,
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
            }
            var function = root.Kind is CodeRootKind.FunctionBody or CodeRootKind.CheckCondition
                ? hir.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f =>
                    string.Equals($"{hir.Name}.{f.Name}", root.TargetFqn, StringComparison.Ordinal)
                    && ((f.Body is not null && ReferenceEquals(f.Body.Syntax, root.Node.Node))
                        || f.Checks.Any(c => ReferenceEquals(c.Condition.Syntax, root.Node.Node))))
                : null;
            var sites = RootSites.Collect(root, hir);
            var place = ArrowPlace.Of(root);
            var code = CodeAround(root, function, hir);
            var owed = OwedIn(sites, function, hir)
                .Select(o => (Landing: o.Landing with { Arrow = place, Code = code }, o.Site))
                .ToList();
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
                        var outcomes = ProveRoot(root, sites, owed, hir, sourceFile, proveOnly: true, unstrippedModule: unstrippedModule);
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
                () => ProveRoot(root, sites, owed, hir, sourceFile, proveOnly),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            for (var index = 0; index < owed.Count; index++)
            {
                var landing = owed[index].Landing;
                var at = index;
                var entry = EntryName(root, landing);
                var key = cache?.KeyFor(hir.Name, root.TargetFqn, landing);
                var hit = key is { } k ? cache!.TryGet(hir.Name, k) : null;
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
                                cache!.Put(hir.Name, put, outcome.Result);
                        }
                        if (outcome.Diagnostic is { } diagnostic)
                            ctx.Diagnostics.Add(diagnostic);
                        return outcome.Result with { EntryName = subject.EntryName };
                    }));
            }
        }
        // A generic owner's seed, which no row run reads (plan H).
        if (rootFilter is null)
            subjects.AddRange(SeedSubjects(sourceFile, hir));
        else
            subjects.AddRange(SeedSubjects(sourceFile, hir).Where(s => rootFilter(s.TargetFunction)));
        return subjects;
    }

    private static string EntryName(CodeRoot root, Owed landing) =>
        $"vc.landing.{root.ContextName}.{landing.Type.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}";

    private static IReadOnlyList<BoundNode> ArrowsOf(BoundTransitions transitions) =>
        [.. transitions.Entries, .. transitions.Handles.SelectMany(group => group.Facts)];

    private static IReadOnlyList<BoundNode> CodeAround(CodeRoot root, BoundFunctionDecl? function, BoundModule hir)
    {
        if (function is not null)
            return [.. function.Checks.Select(check => check.Condition), .. function.Body is { } body ? [body] : Array.Empty<BoundNode>()];
        if (root.Node.Node.FirstAncestor(SyntaxKind.TransitionsBlock) is { } block && hir.Node(block) is BoundTransitions transitions)
            return ArrowsOf(transitions);
        return [hir.Bind(root.Node)];
    }

    private static List<(Owed Landing, LandingSite Site)> OwedIn(
        RootSites sites, BoundFunctionDecl? function, BoundModule hir)
    {
        var owed = new List<(Owed Landing, LandingSite Site)>();
        var channels = function is null ? ChannelSet.Empty : function.ChannelsIn(hir.Analysis.RejectionDomains);
        foreach (var site in sites.Landings)
        {
            foreach (var (type, declaring) in site.Types)
            {
                if (owed.Any(o => !o.Landing.Rebuilt && SameSyntax.Instance.Equals(o.Landing.BoundNode, site.Known) && o.Landing.Type.Equals(type)))
                    continue;
                var value = ValueOf(site.Known, type, hir);
                var reached = ValueOf(site.SiteNode, type, site.Known, hir);
                if (ResultFlowLeaves(reached).All(leaf => JudgedWithoutZ3(leaf, type, hir)))
                    continue;
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var typeChecks = hir.Checks(type.Checks);
                var open = typeChecks
                    .Where(check => !Restates(type, value, check, holding, SameName(hir, declaring)))
                    .ToList();
                if (open.Count == 0)
                {
                    owed.Add((new Owed(site.Known, value, type, declaring, [], site.InLambda, function, hir.Protected,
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
                    owed.Add((new Owed(site.Known, value, type, declaring, open, site.InLambda, function, hir.Protected,
                        owed.Count, Carried: true), site));
                    continue;
                }
                owed.Add((new Owed(site.Known, value, type, declaring, checks, site.InLambda, function, hir.Protected, owed.Count), site));
            }
            foreach (var rebuilt in site.Rebuilt)
            {
                var rebuiltValue = rebuilt.Value;
                if (owed.Any(o => o.Landing.Rebuilt && SameSyntax.Instance.Equals(o.Landing.BoundNode, site.Known)
                        && o.Landing.Value.Location == rebuiltValue.Location && o.Landing.Type.Equals(rebuilt.Record))
                    || JudgedWithoutZ3(rebuiltValue, rebuilt.Record, hir))
                    continue;
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var open = hir.Checks(rebuilt.Record.Checks)
                    .Where(check => !Restates(rebuilt.Record, rebuiltValue, check, holding, SameName(hir, rebuilt.Declaring)))
                    .ToList();
                owed.Add((new Owed(site.Known, rebuiltValue, rebuilt.Record, rebuilt.Declaring, open, site.InLambda, function, hir.Protected,
                    owed.Count, Restated: open.Count == 0, Rebuilt: true), site));
            }
        }
        return owed;
    }

    internal static bool Restates(
        CheckedType type, BoundExpr value, BoundCheck check, IReadOnlyDictionary<string, List<BoundExpr>> holding,
        Func<BoundExpr, BoundExpr, bool> sameName)
    {
        var bindings = CheckBindings(type, value);
        return RestatedGuards.Restates(check.Condition, bindings, holding, UnboundFields(type, bindings), sameName);
    }

    private static BoundSymbol? PathHeadOf(BoundNode? node) => node switch
    {
        BoundPath path => path.Head,
        BoundFieldReference field => field.PathHead,
        BoundMemberAccess { Object: var receiver } when HirBinder.Unwrap(receiver) is var unwrapped =>
            PathHeadOf(unwrapped) ?? BoundModule.SymbolOf(unwrapped),
        _ => null,
    };

    private static Func<BoundExpr, BoundExpr, bool> SameName(BoundModule hir, ParsedModule declaring) =>
        (_, guard) =>
        {
            var bound = hir.Node(guard.Syntax);
            var symbol = BoundModule.SymbolOf(bound) ?? PathHeadOf(bound);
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
        type.Fields.Select(f => f.Name).OfType<string>().Where(name => !bindings.ContainsKey(name)).ToHashSet(StringComparer.Ordinal);

    internal static Dictionary<string, BoundExpr> CheckBindings(CheckedType type, BoundExpr value)
    {
        var bindings = new Dictionary<string, BoundExpr>(StringComparer.Ordinal);
        if (!type.IsRecord)
        {
            bindings["value"] = value;
            return bindings;
        }
        var unwrapped = HirBinder.Unwrap(value);
        IReadOnlyList<BoundFieldInit> assignments;
        BoundExpr? copied;
        IEnumerable<BoundExpr> allUpdates;
        switch (unwrapped)
        {
            case BoundRecord record:
                assignments = record.Fields;
                copied = null;
                allUpdates = record.Fields;
                break;
            case BoundWith with:
                assignments = with.Updates.Select(HirBinder.Unwrap).OfType<BoundFieldInit>().ToList();
                copied = with.Base;
                allUpdates = with.Updates;
                break;
            default:
                assignments = [];
                copied = null;
                allUpdates = [];
                break;
        }
        // An indexed path rebuilds its field as a nested one does.
        var rebuilt = RestatedGuards.RebuiltFields(allUpdates);
        foreach (var field in type.Fields)
        {
            if (field.Name is not { } fieldName || rebuilt.Contains(fieldName))
                continue;
            if (assignments.FirstOrDefault(a => a.Path.Length == 1 && string.Equals(a.Path[0], fieldName, StringComparison.Ordinal)) is { } set)
                bindings[fieldName] = set.Value;
            else if (copied is not null)
            {
                var copiedUnwrapped = HirBinder.Unwrap(copied);
                bindings[fieldName] = copiedUnwrapped.WrittenName is { } name
                    ? new BoundPath(Synthesis.NoSyntax, null, [name, fieldName], null, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = copied.Location,
                    }
                    : copiedUnwrapped.WrittenPath is { } dotted
                        ? new BoundPath(Synthesis.NoSyntax, null, [.. dotted, fieldName], null, null)
                        {
                            Synthesized = true,
                            SynthesizedAt = copied.Location,
                        }
                        : new BoundMemberAccess(Synthesis.NoSyntax, null, copied, fieldName, null)
                        {
                            Synthesized = true,
                            SynthesizedAt = copied.Location,
                        };
            }
        }
        return bindings;
    }

    private static BoundExpr ValueOf(BoundExpr node, CheckedType type, BoundModule hir) =>
        ValueOf(node, type, node, hir);

    private static BoundExpr ValueOf(BoundExpr node, CheckedType type, BoundNode known, BoundModule hir) =>
        type.Alias is { } alias
            && LandingSites.AliasCalled(known.Syntax, hir.Analysis) is { } called && ReferenceEquals(called.Alias, alias)
            && HirBinder.Unwrap(node) is BoundCall { Arguments.Length: 1 } call
            ? call.Arguments[0]
            : node;

    private static IEnumerable<BoundExpr> ResultFlowLeaves(BoundExpr value)
    {
        var unwrapped = HirBinder.Unwrap(value);
        switch (unwrapped)
        {
            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }:
                foreach (var leaf in ResultFlowLeaves(inner))
                    yield return leaf;
                yield break;
            case BoundConditional conditional:
                foreach (var leaf in ResultFlowLeaves(conditional.Then))
                    yield return leaf;
                foreach (var leaf in ResultFlowLeaves(conditional.Else))
                    yield return leaf;
                yield break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in ResultFlowLeaves(arm.Body))
                        yield return leaf;
                yield break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var leaf in ResultFlowLeaves(row.Result))
                        yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Block, Result: { } trailing }:
                foreach (var leaf in ResultFlowLeaves(trailing))
                    yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Block }:
                yield break;
            default:
                yield return value;
                yield break;
        }
    }

    private static bool JudgedWithoutZ3(BoundExpr value, CheckedType type, BoundModule hir) =>
        SureLandingAnalyzer.Decides(value, type, hir);

    private static void CollectEvaluatedHeads(BoundNode? root, HashSet<string> into)
    {
        if (root is null) return;
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundFieldReference { WrittenWithSelf: true }:
                    into.Add("self");
                    continue;
                case BoundReference reference:
                    into.Add(reference.Name);
                    continue;
                case BoundPath { Parts.Length: > 0 } path:
                    into.Add(path.Parts[0]);
                    continue;
            }
            scratch.Clear();
            HirWalk.AppendEvaluatedChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static bool ReferencesName(BoundNode? root, string name)
    {
        if (root is null) return false;
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundFieldReference { WrittenWithSelf: true }:
                    if (string.Equals("self", name, StringComparison.Ordinal)) return true;
                    continue;
                case BoundReference reference:
                    if (string.Equals(reference.Name, name, StringComparison.Ordinal)) return true;
                    continue;
                case BoundBinderPattern binder:
                    if (string.Equals(binder.Name, name, StringComparison.Ordinal)) return true;
                    continue;
                case BoundPath { Parts.Length: > 0 } path:
                    if (string.Equals(path.Parts[0], name, StringComparison.Ordinal)) return true;
                    continue;
            }
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
        return false;
    }

    private static List<string> BoundPatternNames(BoundPattern pattern)
    {
        var names = new List<string>();
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(pattern);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundBinderPattern binder)
            {
                names.Add(binder.Name);
                continue;
            }
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
        return names;
    }

    private sealed record LandingSite(
        BoundSite Site,
        BoundExpr SiteNode,
        BoundExpr Known,
        IReadOnlyList<(CheckedType Type, ParsedModule Declaring)> Types,
        bool InLambda,
        int Order)
    {
        public IReadOnlyList<LandingSites.Rebuilt> Rebuilt { get; init; } = [];
    }

    private sealed class RootSites
    {
        private readonly BoundModule _hir;

        private readonly Dictionary<(string, SourceLocation, SourceLocation?), BoundNode>? _known;
        private readonly HashSet<BoundNode> _handled = new(SameSyntax.Instance);
        private readonly HashSet<BoundNode> _results = new(SameSyntax.Instance);
        private readonly Dictionary<BoundNode, HashSet<BoundNode>> _within = new(SameSyntax.Instance);

        public CodeRoot Root { get; }
        public List<LandingSite> Landings { get; } = new();
        public Dictionary<BoundNode, (BoundSite Site, int Order)> ByNode { get; } = new(SameSyntax.Instance);

        public List<(BoundLambda Lambda, BoundCall? Call)> Lambdas { get; } = new();

        private RootSites(CodeRoot root, BoundModule hir)
        {
            Root = root;
            _hir = hir;
            var rootNode = hir.Bind(root.Node);
            if (!root.Scope.ContainsKey("self") && ReferencesName(rootNode, "self"))
            {
                _known = new Dictionary<(string, SourceLocation, SourceLocation?), BoundNode>();
                Index(rootNode);
            }
        }

        public static RootSites Collect(CodeRoot root, BoundModule hir)
        {
            var sites = new RootSites(root, hir);
            sites._arrowRebuilt = sites.ArrowRebuilt();
            var collected = hir.SitesIn(root, raw => sites.Select(hir.Bind(raw), ReferenceEquals(raw, root.Node)));
            for (var order = 0; order < collected.Count; order++)
            {
                var site = collected[order];
                var boundSiteNode = hir.Bind(site.Node);
                var unwrapped = HirBinder.Unwrap(boundSiteNode);
                if (!sites.ByNode.ContainsKey(boundSiteNode))
                    sites.ByNode[boundSiteNode] = (site, order);
                switch (unwrapped)
                {
                    case BoundCall call when call.Arguments.Any(a => HirBinder.Unwrap(a) is BoundLambda):
                        foreach (var arg in call.Arguments)
                            if (HirBinder.Unwrap(arg) is BoundLambda lambda)
                                sites.Lambdas.Add((lambda, call));
                        break;
                    case BoundLambda lambda:
                        sites.Lambdas.Add((lambda, null));
                        break;
                }
                if (sites._handled.Contains(unwrapped))
                    continue;
                var known = sites.KnownExpr(boundSiteNode);
                var types = LandingSites.TypesAt(known.Syntax, hir.Analysis);
                var rebuilt = ReferenceEquals(site.Node, root.Node) && sites._arrowRebuilt.Count > 0
                    ? sites._arrowRebuilt
                    : HirBinder.Unwrap(known) is BoundWith boundWith
                        ? LandingSites.RebuiltAt(boundWith, hir.Analysis)
                        : [];
                if (types.Count == 0 && rebuilt.Count == 0)
                    continue;
                var inLambda = sites.Lambdas.Any(l => sites.Within(boundSiteNode, l.Lambda));
                sites.Landings.Add(new LandingSite(site, boundSiteNode, known, types, inLambda, order) { Rebuilt = rebuilt });
            }
            return sites;
        }

        private bool Select(BoundExpr bound, bool isRoot)
        {
            var node = HirBinder.Unwrap(bound);
            if (node is BoundMatch { Subject: var subject }
                && HirBinder.Unwrap(subject) is BoundCall subjectCall
                && LandingSites.IsHandledMatch(Known(node).Syntax, _hir.Analysis))
                _handled.Add(subjectCall);
            if (node is BoundLambda || (node is BoundCall call && call.Arguments.Any(a => HirBinder.Unwrap(a) is BoundLambda)))
                return true;
            if (_results.Contains(bound))
                return true;
            if (_handled.Contains(node))
                return false;
            var known = Known(bound);
            var landings = LandingSites.TypesAt(known.Syntax, _hir.Analysis);
            if (landings.Count == 0)
                return (isRoot && _arrowRebuilt.Count > 0)
                    || (known is BoundExpr ke && HirBinder.Unwrap(ke) is BoundWith boundWith && LandingSites.RebuiltAt(boundWith, _hir.Analysis).Count > 0);
            foreach (var (type, _) in landings)
                foreach (var leaf in ResultFlowLeaves(ValueOf(bound, type, known, _hir)))
                    if (!SameSyntax.Instance.Equals(leaf, bound))
                        _results.Add(leaf);
            return true;
        }

        private IReadOnlyList<LandingSites.Rebuilt> _arrowRebuilt = [];

        private IReadOnlyList<LandingSites.Rebuilt> ArrowRebuilt()
        {
            if (Root.Kind != CodeRootKind.TransitionWithUpdate)
                return [];
            foreach (var record in _hir.DeclarationsOf<BoundRecordDecl>())
                if (LandingSites.RebuiltByArrowUpdate(Root.Node, record, Root.HostFields, _hir.Analysis) is { Count: > 0 } rebuilt)
                    return rebuilt;
            return [];
        }

        public BoundNode Known(BoundNode node) =>
            _known is not null && _known.TryGetValue((node.FormName, node.Location, node.End), out var known)
                ? known
                : node;

        public BoundExpr KnownExpr(BoundExpr node) =>
            Known(node) as BoundExpr ?? node;

        private void Index(BoundNode root)
        {
            var pending = new Stack<BoundNode>();
            var scratch = new List<BoundNode>(8);
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node is BoundExpr expr)
                    node = HirBinder.Unwrap(expr);
                _known!.TryAdd((node.FormName, node.Location, node.End), node);
                scratch.Clear();
                HirWalk.AppendChildren(node, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }

        public bool Within(BoundNode node, BoundNode container)
        {
            if (!_within.TryGetValue(container, out var inside))
            {
                inside = new HashSet<BoundNode>(SameSyntax.Instance);
                var pending = new Stack<BoundNode>();
                var scratch = new List<BoundNode>(8);
                pending.Push(container);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    inside.Add(current);
                    scratch.Clear();
                    HirWalk.AppendChildren(current, scratch);
                    for (var i = scratch.Count - 1; i >= 0; i--)
                        pending.Push(scratch[i]);
                }
                _within[container] = inside;
            }
            return inside.Contains(node);
        }
    }

    private static List<Outcome> ProveRoot(
        CodeRoot root, RootSites sites, IReadOnlyList<(Owed Landing, LandingSite Site)> owed,
        BoundModule hir, string sourceFile, bool proveOnly = false,
        ParsedModule? unstrippedModule = null)
    {
        if (proveOnly && root.Kind == CodeRootKind.FunctionBody)
        {
            BoundFunctionDecl? targetFn = null;
            List<(CheckedType Type, BoundNode Node)>? nonTrivial = null;
            for (var i = 0; i < owed.Count; i++)
            {
                var landing = owed[i].Landing;
                if (landing.Restated || landing.Carried) continue;
                targetFn ??= landing.Function;
                nonTrivial ??= new List<(CheckedType, BoundNode)>(owed.Count);
                nonTrivial.Add((landing.Type, landing.BoundNode));
            }
            if (targetFn is not null && nonTrivial is { Count: > 0 })
            {
                var verifySource = targetFn.Verify.Length > 0
                    ? targetFn
                    : unstrippedModule is null
                        ? null
                        : EngineModules.Bind(
                            unstrippedModule,
                            [.. hir.Analysis.BuiltOver.Where(other => !string.Equals(other.Name, unstrippedModule.Name, StringComparison.Ordinal))])
                            .Declaration<BoundFunctionDecl>(targetFn.Name);
                if (verifySource is { Verify.Length: > 0 }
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
            var proof = new RootProof(ctx, root, sites, hir, proveOnly);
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

        private readonly HashSet<string> _rebound;

        private readonly Dictionary<string, (Expr Term, List<BoolExpr> Facts)?> _inputs = new(StringComparer.Ordinal);
        private readonly Dictionary<BoundNode, (Expr Term, List<BoolExpr> Facts)?> _lets = new(SameSyntax.Instance);
        private readonly Dictionary<BoundNode, SiteReading> _readings = new(SameSyntax.Instance);
        private int _fresh;

        public RootProof(Context ctx, CodeRoot root, RootSites sites, BoundModule hir, bool proveOnly = false)
        {
            _ctx = ctx;
            _root = root;
            _sites = sites;
            _hir = hir;
            _proveOnly = proveOnly;
            _rebound = HirReader.BindersUnder(root.Node);
            _encoder = SmtEncoder.ForModuleVc(ctx, hir);
        }

        public Outcome Prove(Owed landing, LandingSite site, string sourceFile)
        {
            // A rebuilt record is read off the `with` that rebuilds it.
            if (landing.Rebuilt)
                return ProveAt(landing, landing.Value, site.Site, site.Order, landing.Value, sourceFile);
            var value = ValueOf(site.SiteNode, landing.Type, site.Known, _hir);
            var leaves = ResultFlowLeaves(value).ToList();
            if (leaves.Count == 1 && SameSyntax.Instance.Equals(leaves[0], value))
                return ProveAt(landing, landing.Value, site.Site, site.Order, value, sourceFile);

            Outcome? proved = null;
            foreach (var leaf in leaves)
            {
                if (JudgedWithoutZ3(leaf, landing.Type, _hir))
                    continue;
                var shown = _sites.KnownExpr(leaf);
                var outcome = _sites.ByNode.TryGetValue(leaf, out var at)
                    ? ProveAt(landing, shown, at.Site, at.Order, leaf, sourceFile)
                    : CannotProve(landing, shown, sourceFile, _root.TargetFqn, Unreadable(shown, "it is not reached", landing.Protected),
                        VerificationState.Refused, VerificationFailureReason.RefusedOperator);
                if (outcome.Result.State != VerificationState.Verified)
                    return outcome;
                proved ??= outcome;
            }
            return proved ?? new Outcome(
                Result(landing, sourceFile, _root.TargetFqn, VerificationState.Verified, null, null), null);
        }

        internal static bool ContainsRounded(BoundNode root)
        {
            var pending = new Stack<BoundNode>();
            var scratch = new List<BoundNode>(8);
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node is BoundExpr expr)
                    node = HirBinder.Unwrap(expr);
                if (node is BoundRounded) return true;
                scratch.Clear();
                HirWalk.AppendChildren(node, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
            return false;
        }

        private Outcome ProveAt(Owed landing, BoundExpr shown, BoundSite site, int order, BoundExpr value, string sourceFile)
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
                return CannotProve(landing, shown, sourceFile, target, reading.Failure ?? Describe(shown, landing.Protected),
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }

            var facts = new List<BoolExpr>(_baseFacts);
            facts.AddRange(reading.Facts);
            foreach (var earlier in EarlierLandings(site, order))
                facts.AddRange(earlier);
            BoolExpr? owedHolds;
            List<(BoundCheck Check, BoolExpr Holds)> owedChecks;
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
                    ? CheckBindings(landing.Type, value).ToDictionary(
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
                        .Where(input => ReferencesName(shown, input.Name))
                        .Select(input => (input.Name, Value: _encoder.Show(model, input.Term)))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    var read = new HashSet<string>(StringComparer.Ordinal);
                    CollectEvaluatedHeads(check.Condition, read);
                    foreach (var field in landing.Type.Fields)
                        if (field.Name is { } fieldName && read.Contains(fieldName)
                            && keptReads!.TryGetValue(fieldName, out var reads))
                            foreach (var (spelled, readTerm) in reads)
                                if (_encoder.Show(model, readTerm) is var shownValue && Z3Values.IsLiteral(shownValue)
                                    && !bindings.Contains($"{spelled} = {shownValue}"))
                                    bindings.Add($"{spelled} = {shownValue}");
                    var counterexample = Counterexample(landing, shown, sourceFile, target, _encoder.Show(model, term), bindings, check);
                    if (landing.HidesValues)
                        return counterexample;
                    var fields = inputs!.ToDictionary(input => input.Name,
                        input => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, input.Term)));
                    fields["__value"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, term));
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
            Owed landing, BoundExpr shown, SiteReading reading, Expr term, List<BoolExpr> facts, string sourceFile)
        {
            var target = _root.TargetFqn;
            var passes = new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
            if (reading.Unread.Count > 0)
                return passes;
            var env = CheckEnv(landing.Type, term);
            var checks = _hir.Checks(landing.Type.Checks).Select(check => (Check: check, Holds: _encoder.EncodeBool(check.Condition, env))).ToList();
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
            var siteNode = _hir.Bind(site.Node);
            foreach (var earlier in _sites.Landings)
            {
                if (ReferenceEquals(earlier.Site.Node, site.Node)
                    || earlier.InLambda
                    || earlier.Site.UnrecordedCondition
                    || !IsPrefix(earlier.Site.Guards, site.Guards))
                    continue;
                var inside = _sites.Within(earlier.SiteNode, siteNode);
                if (!inside && (earlier.Order >= order || _sites.Within(siteNode, earlier.SiteNode)))
                    continue;
                var facts = new List<BoolExpr>();
                foreach (var (type, _) in earlier.Types)
                {
                    var value = ValueOf(earlier.SiteNode, type, earlier.Known, _hir);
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

        private SiteReading Read(BoundSite site, BoundExpr value)
        {
            if (_readings.TryGetValue(value, out var known))
                return known;
            var reading = new SiteReading();
            _readings[value] = reading;

            var names = new HashSet<string>(StringComparer.Ordinal);
            CollectEvaluatedHeads(value, names);
            foreach (var guard in site.Guards)
                GuardNames(guard, names);
            var lets = new List<(string Name, BoundExpr Initializer)>();
            var pending = new Queue<string>(names);
            while (pending.Count > 0)
            {
                var name = pending.Dequeue();
                if (!site.Lets.TryGetValue(name, out var initializer) || lets.Any(l => l.Name == name))
                    continue;
                var boundInitializer = _hir.Bind(initializer);
                lets.Add((name, boundInitializer));
                var reads = new HashSet<string>(StringComparer.Ordinal);
                CollectEvaluatedHeads(boundInitializer, reads);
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

            ReadState(site, reading, []);

            if (site.UnrecordedCondition)
                reading.Unread.Add("the condition that leads here");
            var siteNode = _hir.Bind(site.Node);
            foreach (var (lambda, call) in _sites.Lambdas)
            {
                if (!_sites.Within(siteNode, lambda) || call is null || ListProvenance(call) is not { } opaque)
                    continue;
                reading.Unread.Add($"what `{Describe(opaque, _hir.Protected)}` holds beyond its element type");
            }
            foreach (var guard in site.Guards)
            {
                if (guard.SubjectVar is not { } subject || guard.Negated)
                    continue;
                var boundPattern = _hir.BindPattern(guard.Node);
                var bound = BoundPatternNames(boundPattern);
                var read = new HashSet<string>(StringComparer.Ordinal);
                CollectEvaluatedHeads(value, read);
                if (bound.Any(name => read.Contains(name) && !site.BindingInitializers.ContainsKey(name)))
                    reading.Unread.Add($"what `{Describe(boundPattern, _hir.Protected)}` binds from `{subject}`");
            }
            return reading;
        }

        private void EnsureGuardsDefined(SiteReading reading, IEnumerable<BoolExpr> facts)
        {
            foreach (var (start, end, earlier) in reading.GuardDefinitions)
                _encoder.EnsureDefined(facts.Concat(earlier), start, end);
        }

        private void GuardNames(PathGuard guard, HashSet<string> into)
        {
            if (guard.RowPatterns is { } pairs)
            {
                foreach (var (name, pattern) in pairs)
                {
                    into.Add(name);
                    CollectEvaluatedHeads(_hir.BindPattern(pattern), into);
                }
                return;
            }
            if (guard.SubjectVar is { } subject)
            {
                into.Add(subject);
                if (_hir.BindPattern(guard.Node) is BoundComparisonPattern { Subject.WrittenName: "_" } cmp)
                    CollectEvaluatedHeads(cmp.Operand, into);
                if (guard.CompanionGuard is { } companion)
                    CollectEvaluatedHeads(_hir.Bind(companion), into);
                return;
            }
            CollectEvaluatedHeads(_hir.Bind(guard.Node), into);
        }

        private BoolExpr ReadGuard(PathGuard guard, Dictionary<string, Expr> env)
        {
            BoolExpr holds;
            if (guard.RowPatterns is { } pairs)
            {
                var all = new List<BoolExpr>();
                foreach (var (name, pattern) in pairs)
                    all.Add(Matches(Subject(name, env), _hir.BindPattern(pattern), env));
                holds = all.Count switch
                {
                    0 => _ctx.MkTrue(),
                    1 => all[0],
                    _ => _ctx.MkAnd(all.ToArray()),
                };
            }
            else if (guard.SubjectVar is { } subject)
            {
                holds = Matches(Subject(subject, env), _hir.BindPattern(guard.Node), env);
                if (guard.CompanionGuard is { } companion)
                {
                    _encoder.PushPathGuard(holds);
                    try
                    {
                        holds = _ctx.MkAnd(holds, _encoder.EncodeBool(_hir.Bind(companion), env));
                    }
                    finally
                    {
                        _encoder.PopPathGuard();
                    }
                }
            }
            else
            {
                holds = _encoder.EncodeBool(_hir.Bind(guard.Node), env);
            }
            return guard.Negated ? _ctx.MkNot(holds) : holds;
        }

        private static Expr Subject(string name, Dictionary<string, Expr> env) =>
            env.TryGetValue(name, out var subject)
                ? subject
                : throw new EncoderUnknownException($"`{name}` has no type the gate reads");

        private BoolExpr Matches(Expr subject, BoundPattern pattern, Dictionary<string, Expr> env)
        {
            if (pattern is BoundWildcardPattern)
                return _ctx.MkTrue();
            if (pattern is BoundComparisonPattern { Subject.WrittenName: "_" } comparison)
            {
                if (subject is not ArithExpr left || _encoder.Encode(comparison.Operand, env) is not ArithExpr right)
                    throw new EncoderUnknownException($"the comparison `{Describe(pattern, _hir.Protected)}` compares no numbers");
                (left, right) = SameSort(left, right);
                return comparison.Operator switch
                {
                    "<" => _ctx.MkLt(left, right),
                    "<=" => _ctx.MkLe(left, right),
                    ">" => _ctx.MkGt(left, right),
                    ">=" => _ctx.MkGe(left, right),
                    _ => throw new EncoderUnknownException($"the comparison `{Describe(pattern, _hir.Protected)}`"),
                };
            }
            if (pattern is BoundLiteralPattern { Value: var lv }
                && HirBinder.Unwrap(lv) is BoundLiteral { Kind: LiteralKind.String } text
                && subject.Sort is UninterpretedSort)
                return _ctx.MkEq(subject, StringTerm(subject.Sort, text.Value));
            try
            {
                return _encoder.SubjectMatches(pattern, subject);
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                var spelled = _encoder.Encode(_hir.ValueOf(pattern), env);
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
                    : Unreadable(node, ex.Message, _hir.Protected);
                return false;
            }
        }

        private List<(string Spelled, Expr Term)> FieldReadTerms(
            IEnumerable<BoundExpr> nodes, Dictionary<string, Expr> env)
        {
            var found = new List<(string Spelled, Expr Term)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<BoundNode>();
            var scratch = new List<BoundNode>(8);
            foreach (var root in nodes)
            {
                pending.Push(root);
                while (pending.Count > 0)
                {
                    var node = pending.Pop();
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
                        continue;
                    }
                    if (node.WrittenPath is not null)
                        continue;
                    scratch.Clear();
                    HirWalk.AppendChildren(node, scratch);
                    for (var i = scratch.Count - 1; i >= 0; i--)
                        pending.Push(scratch[i]);
                }
            }
            return found;
        }

        private string GuardUnread(PathGuard guard, Exception ex) =>
            guard.RowPatterns is not null
                ? $"the rows above this one ({ex.Message})"
                : guard.SubjectVar is { } subject
                    ? $"whether `{subject}` matches `{Describe(_hir.BindPattern(guard.Node), _hir.Protected)}` ({ex.Message})"
                    : $"the condition `{Describe(_hir.Bind(guard.Node), _hir.Protected)}` that leads here ({ex.Message})";

        private BoundExpr? ListProvenance(BoundCall call)
        {
            var sources = new List<BoundExpr>();
            if (call.Receiver is { } receiver)
                sources.Add(receiver);
            else if (HirBinder.Unwrap(call.Callee).WrittenMemberAccess is var (obj, _))
                sources.Add(obj);
            foreach (var arg in call.Arguments)
                if (HirBinder.Unwrap(arg) is not BoundLambda)
                    sources.Add(arg);
            return sources.FirstOrDefault(source => !(HirBinder.Unwrap(source).WrittenName is { } name && IsInput(name)));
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
                var boundInitializer = _hir.Bind(initializer);
                if (!_lets.TryGetValue(boundInitializer, out var let))
                    _lets[boundInitializer] = let = Bind(name, type, bound);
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

        private string BaseTypeName(BoundTypeRef type) =>
            type.AsScopeType is { } scope ? BaseTypeName(scope) : BaseTypeName(type.LookupName(_hir.Analysis));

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

        private (Expr Term, List<BoolExpr> Facts)? BindNamed(
            string name, string typeName, SourceLocation location, List<(BoundCheck Check, string Why)>? unread = null) =>
            TryBindNamed(typeName, location) is { } bound
                ? Bind(name, new InputType(ScopeType.Of(bound), null), bound, unread)
                : Bind(name, new InputType(null, typeName), unread: unread);

        private (Expr Term, List<BoolExpr> Facts)? Bind(
            string name, InputType type, BoundType? bound = null, List<(BoundCheck Check, string Why)>? unread = null)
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
            if (bound is not null)
                AddTypeFacts(bound, input, facts, unread);
            return (input, facts);
        }

        /// <summary>Adds the checks that a value of the type passed. One that Z3 does not read is no fact, and goes to
        /// <paramref name="unread"/>.</summary>
        private void AddTypeFacts(
            BoundType type, Expr value, List<BoolExpr> facts, List<(BoundCheck Check, string Why)>? unread = null)
        {
            var whole = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = value };
            foreach (var check in _hir.Checks(_hir.Analysis.AliasChecksOf(type)))
                if (!TryRan(check.Condition, whole, holds: true, facts, out var why))
                    unread?.Add((check, why!));
            if (_hir.Analysis.RecordOf(type) is not { } record)
                return;
            var fields = CheckEnv(record, value);
            foreach (var check in _hir.Checks(record.Checks))
                if (!TryRan(check.Condition, fields, holds: true, facts, out var why))
                    unread?.Add((check, why!));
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
            var holds = _hir.Checks(type.Checks).Select(check => _encoder.EncodeBool(check.Condition, env)).ToArray();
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
                if (field.Name is { } fieldName && TryProject(term, fieldName) is { } value)
                    env[fieldName] = value;
            return env;
        }

        private (BoolExpr Holds, List<(BoundCheck, BoolExpr)> Checks) OwedCondition(Owed landing, Expr term)
        {
            var env = CheckEnv(landing.Type, term);
            var passed = new List<BoolExpr>();
            var owed = new List<BoolExpr>();
            var checks = new List<(BoundCheck, BoolExpr)>();
            var owedSet = new HashSet<BoundNode>(landing.Checks, SameSyntax.Instance);
            foreach (var check in _hir.Checks(landing.Type.Checks))
            {
                var holds = _encoder.EncodeBool(check.Condition, env);
                if (owedSet.Contains(check))
                {
                    owed.Add(passed.Count == 0 ? holds : _ctx.MkImplies(_ctx.MkAnd(passed.ToArray()), holds));
                    checks.Add((check, holds));
                }
                passed.Add(holds);
            }
            return (owed.Count == 1 ? owed[0] : _ctx.MkAnd(owed.ToArray()), checks);
        }

    }

    /// <summary>The source of <paramref name="node"/> for a message, as <see cref="ProtectedValues.Spell"/> shows it.</summary>
    internal static string Describe(BoundNode node, ProtectedValues hidden)
    {
        if (node is BoundExpr expr)
            node = HirBinder.Unwrap(expr);
        var spelled = node switch
        {
            BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner } => Describe(inner, hidden),
            BoundMatch match => $"match {Describe(match.Subject, hidden)} {{ "
                + string.Join("  ", match.Arms.Select(arm =>
                    $"{Describe(arm.Pattern, hidden)}{(arm.Guard is null ? "" : $" when {Describe(arm.Guard, hidden)}")} => {Describe(arm.Body, hidden)}"))
                + " }",
            BoundConditional conditional =>
                $"if ({Describe(conditional.Condition, hidden)}) {Describe(conditional.Then, hidden)} else {Describe(conditional.Else, hidden)}",
            BoundTable table => $"match ({string.Join(", ", table.Inputs.Select(input => Describe(input, hidden)))}) {{ … }}",
            BoundBlock { Form: BoundBlockForm.Block, Statements.Length: 0, Result: { } trailing } => $"{{ {Describe(trailing, hidden)} }}",
            BoundBlock { Form: BoundBlockForm.Block } => "{ … }",
            BoundBlock { Form: BoundBlockForm.Statement, Statements: [var only] } => Describe(only, hidden),
            _ => hidden.Spell(node),
        };
        return Placeholder.Replace(spelled, "…");
    }

    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(
        "<[A-Z][A-Za-z]*(Expr|Statement|Decl|Block|Arm|Pattern|Clause|Row|Node)>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>How the lead of a message names a value. The build report keeps that lead, so it states no part of a value
    /// that is left out (<see cref="FailedExample.WithholdInputs"/>).</summary>
    private static string Quoted(BoundExpr value, ProtectedValues hidden) =>
        Whole(Describe(value, hidden)) is { } spelled ? $"`{spelled}`" : "this value";

    /// <summary><paramref name="spelled"/>, or null when a part of it is left out.</summary>
    private static string? Whole(string? spelled) =>
        spelled?.Contains(DocRedaction.Placeholder, StringComparison.Ordinal) == false ? spelled : null;

    private static string? Whole(BoundExpr? condition, ProtectedValues hidden) =>
        condition is null ? null : Whole(hidden.Spell(condition));

    private static string Capitalized(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static string Unreadable(BoundNode node, string reason, ProtectedValues hidden) => $"`{Describe(node, hidden)}` ({reason})";

    private static string Unreadable(string alias, Exception ex) =>
        $"the checks of {alias} ({ex.Message})";

    private static Outcome Counterexample(
        Owed landing, BoundExpr shown, string sourceFile, string target, string value, IReadOnlyList<string> bindings, BoundCheck check)
    {
        var rejection = RejectionForms.Spelling(check, landing.Type.Name);
        var found = landing.HidesValues
            ? "Z3 found that it can fail"
            : landing.Type.IsRecord && bindings.Count > 0
            ? $"Z3 found that for {string.Join(", ", bindings)} it fails"
            : landing.Type.IsRecord || SmtEncoder.Readable(value) is null
            ? bindings.Count == 0
                ? "Z3 found a value of it, which fails"
                : $"Z3 found that for {string.Join(", ", bindings)} it has a value, which fails"
            : HirBinder.Unwrap(shown).WrittenName is not null || bindings.Count == 0
            ? $"Z3 found it can be {value}, which fails"
            : $"Z3 found that for {string.Join(", ", bindings)} it is {value}, which fails";
        var message =
            $"{Capitalized(Quoted(shown, landing.Protected))}{RebuiltBy(landing)} may not be a valid {landing.Type.Name}: "
            + $"{found} `{Describe(check.Condition, landing.Protected)}`"
            + (rejection is null ? "." : $" ({rejection}).");
        // A record's remedies name the check Z3 found failing.
        var help = landing.Type.IsRecord ? RecordRemedies(landing, check) : null;
        return Report(landing, sourceFile, target, VerificationState.Failed, VerificationFailureReason.ProofDisproven, message, help);
    }

    private static Outcome CannotProve(
        Owed landing, BoundExpr shown, string sourceFile, string target, string unread,
        VerificationState state, VerificationFailureReason reason)
    {
        var message =
            $"cannot prove that {Quoted(shown, landing.Protected)}{RebuiltBy(landing)} is a valid {landing.Type.Name}: "
            + $"Z3 does not read {(landing.HidesValues ? "all of it" : unread)}.";
        return Report(landing, sourceFile, target, state, reason, message);
    }

    private static string RebuiltBy(Owed landing) =>
        landing.Rebuilt ? ", which the `with` rebuilds," : "";

    private static Outcome SureFailure(Owed landing, BoundExpr shown, string sourceFile, string target, BoundCheck check)
    {
        var rejection = RejectionForms.Spelling(check, landing.Type.Name);
        var message =
            $"{Capitalized(Quoted(shown, landing.Protected))} is never a valid {landing.Type.Name}: it fails "
            + $"`{Describe(check.Condition, landing.Protected)}`"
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
        var help = cached.Help ?? Help(landing, reason);
        return new Outcome(row with { Help = help }, Error(landing, reason, cached.Message, help));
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
        var value = Describe(landing.Value, landing.Protected);
        var check = landing.Checks[0];
        var holds = Describe(check.Condition, landing.Protected).Replace("value", value);
        var rejection = RejectionForms.Spelling(check, alias);
        if (landing.Arrow is { } arrow)
            return ArrowLandingRemedies(landing, arrow, Written(holds), rejection);
        var remedies = new List<string>
        {
            HirBinder.Unwrap(landing.Value).WrittenName is { } idName
                ? $"take `{idName}` as a `{alias}` parameter, so the caller lands it"
                : $"take the value as a `{alias}` parameter, so the caller lands it",
            $"guard the landing with `if ({holds}) {{ … }}`",
            rejection is null
                ? $"handle it with `match {alias}({value}) {{ … }}`"
                : $"handle it with `match {alias}({value}) {{ {rejection} => …  w => … }}`",
        };
        if (!landing.KeepsThrow && rejection is not null)
            remedies.Add($"declare the rejection: `rejects {rejection}`");
        return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
    }

    private static string ArrowLandingRemedies(Owed landing, ArrowPlace arrow, string? condition, string? rejection)
    {
        var type = landing.Type.Name;
        var remedies = new List<string>();
        if (HirBinder.Unwrap(landing.Value).WrittenName is { } name && arrow.Parameters.Contains(name))
            remedies.Add($"take `{name}` as a `{type}` parameter, so the caller lands it");
        var holds = condition ?? $"<a condition under which the value is a valid {type}>";
        if (arrow.InGuard)
            remedies.Add($"test it first in the `when`: `{holds} && …`");
        else if (!arrow.InOtherwise)
        {
            remedies.Add($"guard the arrow with `when {holds}`"
                + (arrow.IsFact
                    ? ", and add an arrow below it for when it does not hold, since a fact refuses no state"
                    : ""));
            remedies.Add($"check it on the arrow: `check {holds} rejects <Error>.<Member>`");
        }
        var landed = Written(landing.Value, landing.Protected);
        if (!landing.Type.IsRecord)
            remedies.Add(rejection is null
                ? $"handle it with `match {type}({landed}) {{ … }}`"
                : $"handle it with `match {type}({landed}) {{ {rejection} => …  w => … }}`");
        return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
    }

    private static string RecordRemedies(Owed landing, BoundCheck? failing = null)
    {
        var record = landing.Type.Name;
        var check = failing ?? landing.Checks[0];
        var rejection = RejectionForms.Spelling(check, record);
        var remedies = new List<string>();
        var bindings = CheckBindings(landing.Type, landing.Value);
        var spelled = Whole(RestatedGuards.Restated(check.Condition, bindings, UnboundFields(landing.Type, bindings)), landing.Protected);
        if (landing.Rebuilt && (landing.BoundNode is not BoundExpr be || HirBinder.Unwrap(be) is not BoundWith))
        {
            var condition = spelled ?? $"<a condition under which `{Describe(check.Condition, landing.Protected)}` holds of the rebuilt {record}>";
            remedies.Add($"guard the arrow with `when {condition}`");
            remedies.Add($"check it on the arrow: `check {condition} rejects <Error>.<Member>`");
            return "Remedies, in order: " + string.Join("; ", remedies.Select((r, i) => $"{i + 1}) {r}")) + ".";
        }
        if (landing.Arrow is { } arrow)
            return ArrowLandingRemedies(landing, arrow, spelled is null ? null : Written(spelled), rejection);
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
        rendered is "true" or "false" || rendered.StartsWith('"')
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
