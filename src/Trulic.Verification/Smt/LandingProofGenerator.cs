using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using BindingSymbol = Trulic.Compiler.Analysis.Binding.Symbol;

namespace Trulic.Verification.Smt;

/// <summary>
/// The landing proof gate (#751): one <see cref="ModuleVcClaim.AliasLanding"/>
/// subject per landing whose alias check the code neither carries in its
/// <c>rejects</c> clause nor handles, so a failure there would throw. Z3 must
/// prove the check from the facts a landing may assume; a landing it cannot
/// prove is <see cref="DiagnosticCodes.UnprovenLanding"/>, an error no project
/// config can lower.
/// <para>
/// <b>Where a landing stands.</b> The shared binder (<see cref="BoundSites"/>)
/// gives each landing its site: the names in scope with their types, the path
/// guards that reach it (an <c>if</c> side, the code after an <c>if</c> one
/// side of which always exits, a match arm's pattern and <c>when</c>, a table
/// row and the rows above it, the root's preconditions) and the <c>let</c>s it
/// may read. The gate does not walk scope or paths itself.
/// </para>
/// <para>
/// <b>What a proof may assume.</b> Each name the landing reads is a value of
/// its type with that type's alias checks: a parameter, a field, a lambda
/// parameter typed by its list, an arm's payload, a <c>let</c>, which also
/// equals its initializer. Then the site's guards, the checks of an inlined
/// callee and the alias checks of what a projection or a callee returns, and
/// each earlier landing that always runs before this one: its value passed
/// its alias, or the code left. An earlier landing counts only where its
/// guards are a prefix of this one's, it is not in a lambda, and no condition
/// the binder does not record stands over it; a fact the code states while
/// it reads that landing comes with it. Never a <c>where</c> clause or a
/// <c>forall</c> binding, and never the landing's own check.
/// </para>
/// <para>
/// <b>Only the landing is read.</b> A guard, a <c>let</c> or a lambda's list
/// Z3 does not read loses only the fact it would have given. Dropping a fact
/// can make a true landing unprovable, never a false one proved. A landing
/// whose own value Z3 does not read, or whose proof needed a dropped fact, is
/// reported as "cannot prove: Z3 does not read …" rather than with a
/// counterexample.
/// </para>
/// <para>
/// A constant the build judges (<see cref="LandingConstantJudge"/>: a number,
/// or a string whose checks it evaluates) never reaches Z3 here; every other
/// value, a call over constants among them, does.
/// </para>
/// <para>
/// A check a guard on the landing's path restates (<see cref="RestatedGuards"/>:
/// <c>if (xs.all(x =&gt; x &gt; 0)) { let p: Positives = xs; }</c>) holds there,
/// whatever Z3 reads of it, so the landing owes only its other checks. A
/// landing whose every check is restated is verified without Z3.
/// </para>
/// </summary>
internal static partial class LandingProofGenerator
{
    /// <summary>One landing that owes a proof, found without Z3. A
    /// <paramref name="Carried"/> landing owes none, because the clause
    /// carries each rejection it can raise; Z3 only asks whether it fails on
    /// every path (TRULIC2173), and <paramref name="Checks"/> holds every
    /// check of the type. A <paramref name="Restated"/> landing owes none,
    /// because a guard on its path restates each check; its
    /// <paramref name="Checks"/> is empty. A <paramref name="Rebuilt"/>
    /// landing is a record a nested or an indexed path of the <c>with</c>
    /// <paramref name="Node"/> rebuilds (<see cref="LandingSites.Rebuilt"/>):
    /// <paramref name="Value"/> is that record, and it keeps its throw, as a
    /// landing in a lambda does.</summary>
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
        /// <summary>Whether a failed check throws rather than rejecting
        /// through the function's clause.</summary>
        public bool KeepsThrow => InLambda || Rebuilt;
    }

    /// <summary>A landing's answer: the result row and, unless it proved,
    /// the error it reports.</summary>
    internal sealed record Outcome(VerificationResult Result, Diagnostic? Diagnostic);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        LandingProofCache? cache = null)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, node => LandingSites.StoredContainerLandingsAt(node, analysis).Count > 0))
            foreach (var (alias, declaring) in LandingSites.StoredContainerLandingsAt(site.Node, analysis))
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
            var sites = RootSites.Collect(root, analysis);
            var owed = OwedIn(sites, function, analysis);
            if (owed.Count == 0)
                continue;
            var proved = new Lazy<IReadOnlyList<Outcome>>(
                () => ProveRoot(root, sites, owed, analysis, sourceFile, module),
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
        subjects.AddRange(SeedSubjects(module, sourceFile, analysis));
        return subjects;
    }

    private static string EntryName(CodeRoot root, Owed landing) =>
        $"vc.landing.{root.ContextName}.{landing.Type.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}";

    /// <summary>The landings of a root that owe a proof, in the binder's
    /// order, lambdas included, each with its site.</summary>
    private static List<(Owed Landing, LandingSite Site)> OwedIn(
        RootSites sites, FunctionDecl? function, ModuleAnalysis analysis)
    {
        var owed = new List<(Owed Landing, LandingSite Site)>();
        var channels = function is null ? ChannelSet.Empty : RejectionChannels.Of(function, analysis.RejectionDomains);
        foreach (var site in sites.Landings)
        {
            foreach (var (type, declaring) in site.Types)
            {
                if (owed.Any(o => !o.Landing.Rebuilt && ReferenceEquals(o.Landing.Node, site.Known) && o.Landing.Type.Equals(type)))
                    continue;
                var value = ValueOf(site.Known, type, analysis);
                var reached = ValueOf(site.Site.Node, type, site.Known, analysis);
                if (ResultFlow.Leaves(reached).All(leaf => JudgedWithoutZ3(leaf, type, analysis)))
                    continue;
                // A check a guard on the path restates holds there: it owes
                // no proof and cannot fail on every path.
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var open = type.Checks
                    .Where(check => !Restates(type, value, check, holding, SameName(analysis, declaring)))
                    .ToList();
                if (open.Count == 0)
                {
                    owed.Add((new Owed(site.Known, value, type, declaring, [], site.InLambda, function,
                        owed.Count, Restated: true), site));
                    continue;
                }
                var accepted = site.InLambda ? [] : RejectionChannels.AcceptedAt(channels, type, declaring, analysis);
                var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
                var checks = open
                    .Where(check => AliasRejectionKinds.KindOf(check, declaring.Name, type, scope) is not { } kind
                        || !accepted.Any(k => k.SameAs(kind)))
                    .ToList();
                if (checks.Count == 0)
                {
                    // Carried: a failure rejects through the clause, unless it
                    // fails on every path.
                    owed.Add((new Owed(site.Known, value, type, declaring, open, site.InLambda, function,
                        owed.Count, Carried: true), site));
                    continue;
                }
                owed.Add((new Owed(site.Known, value, type, declaring, checks, site.InLambda, function, owed.Count), site));
            }
            // Each record a nested or an indexed path rebuilds keeps its
            // throw, so it owes every check a guard does not restate.
            foreach (var rebuilt in site.Rebuilt)
            {
                if (owed.Any(o => o.Landing.Rebuilt && ReferenceEquals(o.Landing.Node, site.Known)
                        && o.Landing.Value.Location == rebuilt.Value.Location && o.Landing.Type.Equals(rebuilt.Record))
                    || JudgedWithoutZ3(rebuilt.Value, rebuilt.Record, analysis))
                    continue;
                var holding = RestatedGuards.HoldingNodes(site.Site.Guards);
                var open = rebuilt.Record.Checks
                    .Where(check => !Restates(rebuilt.Record, rebuilt.Value, check, holding, SameName(analysis, rebuilt.Declaring)))
                    .ToList();
                owed.Add((new Owed(site.Known, rebuilt.Value, rebuilt.Record, rebuilt.Declaring, open, site.InLambda, function,
                    owed.Count, Restated: open.Count == 0, Rebuilt: true), site));
            }
        }
        return owed;
    }

    /// <summary>Whether a guard in <paramref name="holding"/> restates
    /// <paramref name="check"/> of <paramref name="type"/> at a landing of
    /// <paramref name="value"/>, its names read as
    /// <see cref="CheckBindings"/> reads them. A field the landing leaves
    /// unbound restates nothing (review N3).</summary>
    internal static bool Restates(
        CheckedType type, AstNode value, CheckClause check, IReadOnlyDictionary<string, List<AstNode>> holding,
        Func<AstNode, AstNode, bool> sameName)
    {
        var bindings = CheckBindings(type, value);
        return RestatedGuards.Restates(check.Condition, bindings, holding, UnboundFields(type, bindings), sameName);
    }

    /// <summary>
    /// Whether a name a check of a type <paramref name="declaring"/> declares
    /// writes and the name a guard writes at the same place name the same
    /// thing (Codex P1 on #1286), as the binder resolves the guard's in
    /// <paramref name="analysis"/>. In the check's own module a name the guard
    /// reads off the function (a parameter, a <c>let</c>, a binder) is not the
    /// check's, and anything else resolves as the check's does. In another
    /// module the guard's name is the check's only where it is a declaration
    /// of the check's module, or of a type whose variant it names there; any
    /// other name, a built-in one included, is not shown to be the same.
    /// </summary>
    private static Func<AstNode, AstNode, bool> SameName(ModuleAnalysis analysis, ModuleDecl declaring) =>
        (_, guard) =>
        {
            var symbol = guard is QualifiedIdentifierExpr path
                ? analysis.Typed.SymbolOf(path) ?? analysis.Typed.PathHeadSymbolOf(path)
                : analysis.Typed.SymbolOf(guard);
            var local = symbol is BindingSymbol.Parameter or BindingSymbol.Let or BindingSymbol.LambdaParam or BindingSymbol.ArmBinder
                or BindingSymbol.ForallBinder or BindingSymbol.Field or BindingSymbol.Member;
            if (string.Equals(analysis.Module.Name, declaring.Name, StringComparison.Ordinal))
                return !local;
            return symbol switch
            {
                BindingSymbol.Declaration declaration => string.Equals(declaration.Module, declaring.Name, StringComparison.Ordinal),
                BindingSymbol.Variant { Owner.Identity: BoundTypeIdentity.Declared owner } =>
                    string.Equals(owner.ModuleName, declaring.Name, StringComparison.Ordinal),
                _ => false,
            };
        };

    /// <summary>The fields of a record <paramref name="bindings"/> gives no
    /// value: read bare, a check's name for one would read a name of the
    /// function instead. Empty for an alias.</summary>
    internal static IReadOnlySet<string> UnboundFields(CheckedType type, IReadOnlyDictionary<string, AstNode> bindings) =>
        type.Fields.Select(f => f.Name).Where(name => !bindings.ContainsKey(name)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What each name a check of <paramref name="type"/> reads stands for at
    /// a landing of <paramref name="value"/>: an alias's <c>value</c> is the
    /// value; a record's field is the value a literal or a <c>with</c> sets
    /// it to, or, for a field a <c>with</c> leaves, the base's own field. A
    /// field a <c>with</c>'s nested or indexed path rebuilds
    /// (<c>p with { Home.City: "" }</c>, <c>l with { Items[0].Balance: n }</c>,
    /// <see cref="RestatedGuards.RebuiltFields"/>) binds nothing
    /// (<see cref="UnboundFields"/>).
    /// </summary>
    internal static Dictionary<string, AstNode> CheckBindings(CheckedType type, AstNode value)
    {
        var bindings = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        if (!type.IsRecord)
        {
            bindings["value"] = value;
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
                bindings[field.Name] = set.Value;
            else if (copied is not null)
                bindings[field.Name] = copied switch
                {
                    IdentifierExpr name => new QualifiedIdentifierExpr([name.Name, field.Name], copied.Location),
                    QualifiedIdentifierExpr dotted => new QualifiedIdentifierExpr([.. dotted.Parts, field.Name], copied.Location),
                    _ => new MemberAccessExpr(copied, field.Name, copied.Location),
                };
        }
        return bindings;
    }

    /// <summary>The value a landing node lands at <paramref name="type"/>:
    /// the argument of an explicit alias call, else the node.</summary>
    private static AstNode ValueOf(AstNode node, CheckedType type, ModuleAnalysis analysis) =>
        ValueOf(node, type, node, analysis);

    /// <summary>The same, for a node of the binder's tree whose typed-table
    /// counterpart is <paramref name="known"/>.</summary>
    private static AstNode ValueOf(AstNode node, CheckedType type, AstNode known, ModuleAnalysis analysis) =>
        type.Alias is { } alias
            && LandingSites.AliasCalled(known, analysis) is { } called && ReferenceEquals(called.Alias, alias)
            && node is CallExpr { Arguments.Count: 1 } call
            ? call.Arguments[0]
            : node;

    /// <summary>Whether the build judges this landing without Z3: a constant
    /// <see cref="LandingConstantJudge"/> evaluates every check of, or a
    /// record whose checks it evaluates over the fields set. It passes, or
    /// the build reports it (TRULIC2173). Any other value, a call over
    /// constants among them, is the gate's.</summary>
    private static bool JudgedWithoutZ3(AstNode value, CheckedType type, ModuleAnalysis analysis) =>
        type.Alias is { } alias
            ? LandingConstantJudge.Judges(value, alias, analysis.BaseTypeName(alias.BaseType) is "Decimal")
            : LandingConstantJudge.JudgesRecord(value, type.Checks);

    // ---------------------------------------------------------------------
    // Sites
    // ---------------------------------------------------------------------

    /// <summary>One node that lands: its site, the node the typed table knows
    /// at that place, the types with checks it lands at, whether it runs in a
    /// lambda, and its place in the binder's order.</summary>
    private sealed record LandingSite(
        BoundSite Site,
        AstNode Known,
        IReadOnlyList<(CheckedType Type, ModuleDecl Declaring)> Types,
        bool InLambda,
        int Order)
    {
        /// <summary>The records with checks a <c>with</c>'s nested or
        /// indexed paths rebuild here (<see cref="LandingSites.RebuiltAt"/>).</summary>
        public IReadOnlyList<LandingSites.Rebuilt> Rebuilt { get; init; } = [];
    }

    /// <summary>
    /// The sites of one root, read off the shared binder: each node that lands,
    /// each result of a conditional landing (each lands on its own, R2.1), and
    /// each lambda with the call that passes it. The binder gives them in the
    /// order the code evaluates them: a node before what it holds, and the
    /// parts of a node left to right.
    /// </summary>
    private sealed class RootSites
    {
        private readonly ModuleAnalysis _analysis;

        // Where the binder rebuilt the root (one that reads `self`), the node
        // the typed table knows at the same place.
        private readonly Dictionary<(Type, SourceLocation, SourceLocation?), AstNode>? _known;
        private readonly HashSet<AstNode> _handled = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<AstNode> _results = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<AstNode, HashSet<AstNode>> _within = new(ReferenceEqualityComparer.Instance);

        public CodeRoot Root { get; }
        public List<LandingSite> Landings { get; } = new();
        public Dictionary<AstNode, (BoundSite Site, int Order)> ByNode { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Each lambda, with the call that passes it (null for a
        /// lambda no call passes).</summary>
        public List<(LambdaExpr Lambda, CallExpr? Call)> Lambdas { get; } = new();

        private RootSites(CodeRoot root, ModuleAnalysis analysis)
        {
            Root = root;
            _analysis = analysis;
            if (!root.Scope.ContainsKey("self") && FreeIdentifiers.ReferencesName(root.Node, "self"))
            {
                _known = new Dictionary<(Type, SourceLocation, SourceLocation?), AstNode>();
                Index(root.Node);
            }
        }

        public static RootSites Collect(CodeRoot root, ModuleAnalysis analysis)
        {
            var sites = new RootSites(root, analysis);
            sites._arrowRebuilt = sites.ArrowRebuilt();
            var collected = BoundSites.Collect(root, analysis, sites.Select);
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
                var types = LandingSites.TypesAt(sites.Known(site.Node), analysis);
                var rebuilt = ReferenceEquals(site.Node, root.Node) && sites._arrowRebuilt.Count > 0
                    ? sites._arrowRebuilt
                    : LandingSites.RebuiltAt(sites.Known(site.Node), analysis);
                if (types.Count == 0 && rebuilt.Count == 0)
                    continue;
                var inLambda = sites.Lambdas.Any(l => sites.Within(site.Node, l.Lambda));
                sites.Landings.Add(new LandingSite(site, sites.Known(site.Node), types, inLambda, order) { Rebuilt = rebuilt });
            }
            return sites;
        }

        /// <summary>The binder's selector: a node that lands (not the subject
        /// of a handled <c>match Alias(value)</c>), each result of its value,
        /// and each lambda with the call that passes it.</summary>
        private bool Select(AstNode node)
        {
            if (node is MatchExpr { Subject: CallExpr subject }
                && Known(subject) is CallExpr known
                && LandingSites.IsHandledAliasCall(known, _analysis))
                _handled.Add(subject);
            if (node is LambdaExpr || (node is CallExpr call && call.Arguments.Any(a => a is LambdaExpr)))
                return true;
            if (_results.Contains(node))
                return true;
            if (_handled.Contains(node))
                return false;
            var landings = LandingSites.TypesAt(Known(node), _analysis);
            if (landings.Count == 0)
                return (ReferenceEquals(node, Root.Node) && _arrowRebuilt.Count > 0)
                    || (Known(node) is WithExpr with && LandingSites.RebuiltAt(with, _analysis).Count > 0);
            foreach (var (type, _) in landings)
                foreach (var leaf in ResultFlow.Leaves(ValueOf(node, type, Known(node), _analysis)))
                    if (!ReferenceEquals(leaf, node))
                        _results.Add(leaf);
            return true;
        }

        // The records an arrow's nested update rebuilds, at the update's
        // value: the root of a transition's `with` update.
        private IReadOnlyList<LandingSites.Rebuilt> _arrowRebuilt = [];

        private IReadOnlyList<LandingSites.Rebuilt> ArrowRebuilt()
        {
            if (Root.Kind != CodeRootKind.TransitionWithUpdate)
                return [];
            foreach (var declaration in _analysis.Module.Declarations)
                if (LandingSites.RebuiltByArrowUpdate(Root.Node, declaration, Root.HostFields, _analysis) is { Count: > 0 } rebuilt)
                    return rebuilt;
            return [];
        }

        /// <summary>The node the typed table knows at <paramref name="node"/>'s
        /// place: the node itself, unless the binder rebuilt the root.</summary>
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

        /// <summary>Whether <paramref name="node"/> is <paramref name="container"/>
        /// or lies inside it.</summary>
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

    // ---------------------------------------------------------------------
    // Proof
    // ---------------------------------------------------------------------

    private static List<Outcome> ProveRoot(
        CodeRoot root, RootSites sites, IReadOnlyList<(Owed Landing, LandingSite Site)> owed,
        ModuleAnalysis analysis, string sourceFile, ModuleDecl module)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var proof = new RootProof(ctx, root, sites, analysis, module);
            return owed.Select(o => proof.Prove(o.Landing, o.Site, sourceFile)).ToList();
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

    /// <summary>What Z3 reads at one site: a term per name the site reads,
    /// with the facts its type states; the facts the code states on the way
    /// to the value (a <c>let</c>'s equality, a callee's check, a nonzero
    /// divisor); the guards it reads; the value's term; and what it could
    /// not read.</summary>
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
        private readonly ModuleAnalysis _analysis;
        private readonly SmtExprEncoder _encoder;
        private readonly List<BoolExpr> _baseFacts = new();

        // The names the root binds anywhere under it: such a name is no
        // single input, so each site that reads it reads its own value.
        private readonly ISet<string> _rebound;

        // One term per input no binder under the root rebinds, and one per
        // `let`, keyed by the initializer the binder captured for it, so two
        // sites that read one binding read one term.
        private readonly Dictionary<string, (Expr Term, List<BoolExpr> Facts)?> _inputs = new(StringComparer.Ordinal);
        private readonly Dictionary<AstNode, (Expr Term, List<BoolExpr> Facts)?> _lets = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<AstNode, SiteReading> _readings = new(ReferenceEqualityComparer.Instance);
        private int _fresh;

        public RootProof(Context ctx, CodeRoot root, RootSites sites, ModuleAnalysis analysis, ModuleDecl module)
        {
            _ctx = ctx;
            _root = root;
            _sites = sites;
            _analysis = analysis;
            _rebound = BoundSites.BindersUnder(root.Node, root.Scope, analysis);
            _encoder = SmtEncoder.ForModuleVc(ctx, analysis, roundingIn: module);
        }

        public Outcome Prove(Owed landing, LandingSite site, string sourceFile)
        {
            // A rebuilt record is read off the `with` that rebuilds it.
            if (landing.Rebuilt)
                return ProveAt(landing, landing.Value, site.Site, site.Order, landing.Value, sourceFile);
            var value = ValueOf(site.Site.Node, landing.Type, site.Known, _analysis);
            var leaves = ResultFlow.Leaves(value).ToList();
            if (leaves.Count == 1 && ReferenceEquals(leaves[0], value))
                return ProveAt(landing, landing.Value, site.Site, site.Order, value, sourceFile);

            // A conditional: each result lands on its own (R2.1), and the
            // landing holds when every result does. A constant result is the
            // build's (LandingConstantJudge).
            Outcome? proved = null;
            foreach (var leaf in leaves)
            {
                if (JudgedWithoutZ3(leaf, landing.Type, _analysis))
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
            // Every input of a landing is bounded (a 64-bit `Integer` is),
            // the shape Z3's default strategy can spend the whole limit on:
            // the SMT core answers it then (Fable recheck of 3c07532b).
            using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
            foreach (var fact in facts)
                solver.Assert(fact);
            foreach (var guard in reading.Guards)
                solver.Assert(guard);
            solver.Assert(_ctx.MkNot(owedHolds));
            var inputs = reading.Env.Select(e => (Name: e.Key, Term: e.Value)).ToList();
            // A record's field the check reads from an input record (a field
            // a `with` keeps: `a.Limit`) is shown by its value too (review N5).
            var keptReads = landing.Type.IsRecord
                ? CheckBindings(landing.Type, value).ToDictionary(
                    binding => binding.Key, binding => FieldReadTerms([binding.Value], reading.Env), StringComparer.Ordinal)
                : new Dictionary<string, List<(string Spelled, Expr Term)>>(StringComparer.Ordinal);
            var evaluations = new List<Expr> { term };
            evaluations.AddRange(inputs.Select(i => i.Term));
            evaluations.AddRange(owedChecks.Select(c => (Expr)c.Holds));
            evaluations.AddRange(keptReads.Values.SelectMany(reads => reads.Select(r => r.Term)));
            Status status;
            try { status = _encoder.CheckWitness(solver, facts.Concat(reading.Guards), evaluations.ToArray(), definitionMark); }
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
                    // The model found is read before the small-model search,
                    // whose checks replace the solver's last answer.
                    var found = solver.Model;
                    var model = SmallModel(solver, evaluations, inputs, found);
                    var failing = owedChecks.FirstOrDefault(c => model.Eval(c.Holds) == "false");
                    var check = failing.Check ?? landing.Checks[0];
                    var bindings = inputs
                        .Where(input => FreeIdentifiers.ReferencesName(shown, input.Name))
                        .Select(input => (input.Name, Value: Z3Values.Render(model.Eval(input.Term))))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    var read = new HashSet<string>(StringComparer.Ordinal);
                    FreeIdentifiers.CollectEvaluatedHeads(check.Condition, read);
                    foreach (var field in landing.Type.Fields.Where(f => read.Contains(f.Name)))
                        if (keptReads.TryGetValue(field.Name, out var reads))
                            foreach (var (spelled, readTerm) in reads)
                                if (Z3Values.Render(model.Eval(readTerm)) is var shownValue && Z3Values.IsLiteral(shownValue)
                                    && !bindings.Contains($"{spelled} = {shownValue}"))
                                    bindings.Add($"{spelled} = {shownValue}");
                    var counterexample = Counterexample(landing, shown, sourceFile, target, Z3Values.Render(model.Eval(term)), bindings, check);
                    var fields = inputs.ToDictionary(input => input.Name,
                        input => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: model.Eval(input.Term)));
                    fields["__value"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: model.Eval(term));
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

        /// <summary>
        /// Whether a carried landing fails on every path (R2.4): no value it
        /// takes where the code reaches it passes the alias's checks, read in
        /// order as the emitted validator reads them. The path is asked first:
        /// where no input reaches the landing (B-4), the landing fails
        /// nowhere and owes nothing. Then the first check whose conjunction
        /// with the facts and the checks before it is unsatisfiable fails
        /// wherever the landing runs, so the clause's rejection is no excuse:
        /// TRULIC2173. A path Z3 does not read in full may be one no input
        /// reaches, so it gives no sure failure. Any other answer owes nothing.
        /// </summary>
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

        /// <summary>The axioms true of the terms they name wherever they are
        /// read (a length is not negative, a variant is one of its union's):
        /// every axiom the encoder holds but those that hold only where the
        /// code that stated them ran.</summary>
        private IEnumerable<BoolExpr> StandingAxioms() =>
            _encoder.DomainAxioms.Where(axiom => !_encoder.IsGuardedFact(axiom));

        /// <summary>
        /// The facts each earlier landing gives the landing at
        /// <paramref name="site"/>: that its value passed its alias, with the
        /// facts its reading states. An earlier landing is one the code always
        /// runs before this one: it comes first in the binder's order (or
        /// lies inside this landing's value), its guards are a prefix of this
        /// site's, it is not in a lambda, and no condition the binder does not
        /// record stands over it. Only then does reaching this landing mean
        /// the earlier one ran and passed, or the code left.
        /// </summary>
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
                    var value = ValueOf(earlier.Site.Node, type, earlier.Known, _analysis);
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

        // -----------------------------------------------------------------
        // Reading a site
        // -----------------------------------------------------------------

        /// <summary>
        /// What Z3 reads at <paramref name="site"/> for <paramref name="value"/>:
        /// each name the value, the guards and the <c>let</c>s they lean on
        /// read is a term with its type's facts, each such <c>let</c> equals its
        /// initializer, and each guard is read where it can be. The facts the
        /// code states while it is read are kept with the site, so they are
        /// used only where that code is known to have run.
        /// </summary>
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
                if (TryEncode(value, reading.Env, null, out var valueTerm, out var valueFailure))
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
                var bound = ExpressionTypes.ArmBoundNames(guard.Node);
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

        /// <summary>One recorded guard as Z3 reads it: a condition, a pattern
        /// on the match subject (with the <c>when</c> of an earlier arm it
        /// excludes, read where that arm's pattern held), or the rows above a
        /// table row. Throws where Z3 does not read it.</summary>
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

        /// <summary>
        /// Whether <paramref name="subject"/> matches <paramref name="pattern"/>.
        /// A wildcard matches anything; a comparison pattern (<c>&gt;= 100.00</c>)
        /// compares. A <c>String</c> has no literal term in Z3 (ADR-0028), so a
        /// string pattern on a <c>String</c> subject is a constant of the
        /// subject's sort, one per spelling, each distinct from the others: two
        /// spellings name two strings, and a string equal to none of them
        /// exists. Any other pattern is read as a match arm reads it, or as an
        /// equality with the value it spells.
        /// </summary>
        private BoolExpr Matches(Expr subject, AstNode pattern, Dictionary<string, Expr> env)
        {
            if (ExpressionTypes.IsWildcard(pattern))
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
            AstNode node, Dictionary<string, Expr> env, string? expected, out Expr? term, out string? failure)
        {
            var depth = _encoder.PathDepth;
            try
            {
                term = _encoder.Encode(node, env, expected);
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

        /// <summary>
        /// Each read of an input record's field under <paramref name="nodes"/>
        /// (<c>a.Limit</c>, <c>evt.Amount</c>), spelled as written, with its
        /// term, for a counterexample to show (review N5). A read Z3 has no
        /// term for is left out.
        /// </summary>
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

        /// <summary>
        /// What a lambda's list holds beyond its element type is a fact only
        /// where the list is one of the root's inputs: a list a call computes
        /// (<c>xs.filter(…)</c>) may hold less, so a landing that needs it is
        /// "cannot prove", never a false counterexample. Returns the first
        /// source of the call's elements that is no such input.
        /// </summary>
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

        /// <summary>The type a name has at a site: the binder's, or for a name
        /// the root's scope types only by name (a projection handler's
        /// <c>state</c> and event binding), that name. An event binding's type
        /// is spelled owner-qualified (<c>Events.Variants.Paid</c>); its fields
        /// are indexed under the variant's own name, which is what it is bound
        /// as.</summary>
        private TypeRef? TypeAt(BoundSite site, string name)
        {
            if (site.Types.TryGetValue(name, out var type))
                return type;
            if (!IsInput(name) || !_root.Scope.TryGetValue(name, out var typeName))
                return null;
            var at = typeName.LastIndexOf(".Variants.", StringComparison.Ordinal);
            var spelled = at >= 0 ? typeName[(at + ".Variants.".Length)..] : typeName;
            return TypeRef.Simple(spelled, _root.Node.Location);
        }

        /// <summary>
        /// The term a site reads for <paramref name="name"/>: one per input no
        /// binder under the root rebinds, one per <c>let</c> (keyed by the
        /// initializer the binder captured for that binding), and a fresh one
        /// for any other binding, which this site alone reads. A fresh term
        /// can only lose facts, never join two values.
        /// </summary>
        private (Expr Term, List<BoolExpr> Facts)? TermFor(BoundSite site, string name, TypeRef type)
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

        /// <summary>The type the binder resolved for a name at a site, or
        /// null where it has none.</summary>
        private static BoundType? BoundAt(BoundSite site, string name) =>
            site.BoundTypes.TryGetValue(name, out var bound) ? bound : null;

        /// <summary>
        /// The base a type ends on, by its identity where the binder resolved
        /// it: a <c>let</c> typed off an imported function's result is that
        /// module's alias, never this module's alias spelled alike (Codex P2
        /// on #1286). A type the binder has not resolved is read by its name.
        /// </summary>
        private string BaseTypeName(TypeRef type, BoundType? bound) =>
            bound is not null && _analysis.ResolveBaseType(bound)?.Base.Identity is { } identity
                ? identity switch
                {
                    BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                    BoundTypeIdentity.Declared declared => declared.Name,
                    _ => BaseTypeName(type),
                }
                : BaseTypeName(type);

        private string BaseTypeName(TypeRef type)
        {
            try
            {
                return _analysis.BaseTypeName(type);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return type.Name;
            }
        }

        /// <summary>A fresh term of <paramref name="type"/>, with its range
        /// and its alias checks as facts; null where the tier has no sort.</summary>
        private (Expr Term, List<BoolExpr> Facts)? Bind(string name, TypeRef type, BoundType? bound = null)
        {
            Expr input;
            string baseName;
            // The type as the binder resolved it, else as written, bound
            // where it is written: its checks are those of the declarations
            // it names (Codex P2 on #1286).
            bound ??= TryBind(type);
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
            foreach (var check in bound is null ? [] : _analysis.AliasChecksOf(bound))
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
            // A record passed its checks where it was built: every construction
            // runs them (§3.6), and a host entry re-checks a record it is
            // handed, so each is a fact about its fields.
            if ((bound is null ? null : _analysis.RecordOf(bound)) is { } record)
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

        /// <summary><paramref name="type"/> as the binder resolves it where
        /// it is written, or null.</summary>
        private BoundType? TryBind(TypeRef type)
        {
            try
            {
                return _analysis.BindType(type);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// A model whose numeric inputs are as near zero as Z3 finds, so the
        /// counterexample reads as an author would write one: <c>-1</c>, not
        /// <c>-10</c>. Z3 first finds a model within a few bounds; then each
        /// input in turn is shrunk toward zero by a binary search on a whole
        /// bound of its size, with the inputs before it kept at theirs. The
        /// unbounded model <paramref name="found"/> stands when no bounded
        /// model exists.
        /// </summary>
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
                // The whole bound the value is within now: a model under it
                // is known to exist.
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

        /// <summary>A model with each input within its bound, or null.</summary>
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

        /// <summary>The names a check of <paramref name="type"/> reads, over
        /// the value <paramref name="term"/>: an alias's <c>value</c>, or
        /// each field of the record, read as the projection a member access
        /// reads.</summary>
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

        /// <summary>The checks the landing owes, each read where every check
        /// before it passed, as the emitted validator reads them.</summary>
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

    /// <summary>
    /// A node as an author reads it, for every gate message. The expression
    /// formatter cannot print a <c>match</c>, a <c>table</c>, an <c>if</c>, a
    /// block or the statement an arm body is stored in, so those are spelled
    /// here from their parts, and any other node the formatter would leave as
    /// a placeholder (<c>&lt;ExprStatement&gt;</c>) reads as <c>…</c>.
    /// </summary>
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

    /// <summary>The formatter's placeholder for a node it cannot print, the
    /// node's type name in angle brackets. A type argument (<c>List&lt;Integer&gt;</c>)
    /// is not one: every AST node type name ends in one of these words.</summary>
    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(
        "<[A-Z][A-Za-z]*(Expr|Statement|Decl|Block|Arm|Pattern|Clause|Row|Node)>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>What Z3 does not read: the expression it was reading, and
    /// the encoder's reason.</summary>
    private static string Unreadable(AstNode node, Exception ex) => Unreadable(node, ex.Message);

    /// <summary>What Z3 does not read: the expression, spelled as the author
    /// wrote it, and why.</summary>
    private static string Unreadable(AstNode node, string reason) => $"`{Describe(node)}` ({reason})";

    /// <summary>What Z3 does not read in an alias's checks.</summary>
    private static string Unreadable(string alias, Exception ex) =>
        $"the checks of {alias} ({ex.Message})";

    // ---------------------------------------------------------------------
    // Messages
    // ---------------------------------------------------------------------

    private static Outcome Counterexample(
        Owed landing, AstNode shown, string sourceFile, string target, string value, IReadOnlyList<string> bindings, CheckClause check)
    {
        var rejection = LandingConstantJudge.RejectionSpelling(check, landing.Type.Name);
        var spelled = Describe(shown);
        // An element of an uninterpreted sort (a `String` Z3 holds as an
        // opaque value, a record) names nothing the author can write, so the
        // message says a value was found without showing Z3's internal name
        // for it.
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

    /// <summary>What a landing's refusal says Z3 does not read when a
    /// counterexample leans on a value the host rounds
    /// (<see cref="RoundingRefinement.Answer.Leans"/>). The refusal census
    /// reads it.</summary>
    internal const string HostRoundingUnread = "how the host rounds";

    private static Outcome CannotProve(
        Owed landing, AstNode shown, string sourceFile, string target, string unread,
        VerificationState state, VerificationFailureReason reason)
    {
        var message =
            $"cannot prove that `{Describe(shown)}`{RebuiltBy(landing)} is a valid {landing.Type.Name}: "
            + $"Z3 does not read {unread}.";
        return Report(landing, sourceFile, target, state, reason, message);
    }

    /// <summary>A record a <c>with</c>'s nested or indexed path rebuilds is
    /// no value the author wrote, so the message says where it comes from.
    /// The wording also keeps the editor's quick fixes off it: the record
    /// keeps its throw, so the function's clause does not help.</summary>
    private static string RebuiltBy(Owed landing) =>
        landing.Rebuilt ? ", which the `with` rebuilds," : "";

    /// <summary>A carried landing that fails <paramref name="check"/> on
    /// every path (TRULIC2173).</summary>
    private static Outcome SureFailure(Owed landing, AstNode shown, string sourceFile, string target, CheckClause check)
    {
        var rejection = LandingConstantJudge.RejectionSpelling(check, landing.Type.Name);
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

    /// <summary>The reason a sure failure carries: on this path, no value the
    /// landing takes inhabits the alias.</summary>
    internal const VerificationFailureReason SureFailureReason = VerificationFailureReason.TypeUninhabited;

    /// <summary>
    /// The row and the error for one answer. The row's message carries the
    /// help after its first line, so the editor, which reads only the row,
    /// shows it too (and a cached row keeps it); the error splits them again.
    /// </summary>
    private static Outcome Report(
        Owed landing, string sourceFile, string target, VerificationState state,
        VerificationFailureReason reason, string message, string? help = null)
    {
        help ??= Help(landing, reason);
        return new Outcome(
            Result(landing, sourceFile, target, state, message + "\n" + help, reason),
            Error(landing, reason, message, help));
    }

    private static Outcome FromCache(ModuleVcSubject subject, VerificationResult cached, Owed landing)
    {
        var row = cached with { SourceFile = subject.SourceFile, Line = subject.Line, Column = subject.Column };
        if (cached.State == VerificationState.Verified || cached.Message is null)
            return new Outcome(row, null);
        var reason = cached.Reason ?? VerificationFailureReason.RefusedOperator;
        var split = cached.Message.IndexOf('\n', StringComparison.Ordinal);
        return split < 0
            ? new Outcome(row, Error(landing, reason, cached.Message, Help(landing, reason)))
            : new Outcome(row, Error(landing, reason, cached.Message[..split], cached.Message[(split + 1)..]));
    }

    private static VerificationResult Result(
        Owed landing, string sourceFile, string target, VerificationState state, string? message,
        VerificationFailureReason? reason) =>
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
            Tier: VcTier.Fast);

    /// <summary>The error at the landing: a sure failure (TRULIC2173), or an
    /// unproven landing (TRULIC3020) with the remedies in the order the
    /// language prefers them (§3.3.1).</summary>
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
        var rejection = LandingConstantJudge.RejectionSpelling(landing.Checks[0], landing.Type.Name);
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
        var rejection = LandingConstantJudge.RejectionSpelling(check, alias);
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

    /// <summary>
    /// The remedies for a record: guard the fields the first owed check
    /// reads, the check spelled over the values the record is built from;
    /// take the record as a parameter, so the caller builds it; or declare
    /// the rejection. A record has no handling form. A record a nested or an
    /// indexed path rebuilds keeps its throw, so its clause is no remedy; it
    /// is set whole instead, and on an arrow the guard is the arrow's own.
    /// </summary>
    private static string RecordRemedies(Owed landing, CheckClause? failing = null)
    {
        var record = landing.Type.Name;
        var check = failing ?? landing.Checks[0];
        var rejection = LandingConstantJudge.RejectionSpelling(check, record);
        var remedies = new List<string>();
        var bindings = CheckBindings(landing.Type, landing.Value);
        var spelled = RestatedGuards.Spelled(check.Condition, bindings, UnboundFields(landing.Type, bindings));
        // A record a transition arrow's nested update rebuilds: its landing
        // node is the update's value, not a `with`.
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

/// <summary>Model values as an author writes them.</summary>
internal static class Z3Values
{
    /// <summary>Whether a rendered value reads as a Trulic literal (a
    /// number or a Boolean), not as one of Z3's internal names.</summary>
    public static bool IsLiteral(string rendered) =>
        rendered is "true" or "false"
        || (rendered.Length > 0 && rendered.All(c => char.IsDigit(c) || c is '-' or '.' or '/'));

    /// <summary>A Z3 numeral as a reduced rational, or null for any other
    /// text.</summary>
    public static (BigInteger Num, BigInteger Den)? Rational(string z3)
    {
        var tokens = z3.Replace("(", " ( ").Replace(")", " ) ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var position = 0;
        return Parse(tokens, ref position) is { } value && position == tokens.Length ? value : null;
    }

    /// <summary>A Z3 numeral (<c>(- 1)</c>, <c>(/ 1.0 4.0)</c>, <c>2.5</c>)
    /// as a Trulic literal; anything else unchanged.</summary>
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
