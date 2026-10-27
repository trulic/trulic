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

namespace Trulic.Verification.Smt;

/// <summary>
/// The landing proof gate (#751): one <see cref="ModuleVcClaim.AliasLanding"/>
/// subject per landing whose alias check the code neither carries in its
/// <c>rejects</c> clause nor handles, so a failure there would throw. Z3 must
/// prove the check from the facts a landing may assume; a landing it cannot
/// prove is <see cref="DiagnosticCodes.UnprovenLanding"/>, an error no project
/// config can lower.
/// <para>
/// <b>What a proof may assume.</b> The alias checks of the root's inputs (a
/// parameter, a field, a lambda parameter typed by its list), the root's entry
/// preconditions (a function's earlier <c>check</c>s), the path guards that
/// reach the landing, the checks of an inlined callee and the alias checks of
/// what a projection or a callee returns, and every landing before it on its
/// path, which passed or the code left. Never a <c>where</c> clause or a
/// <c>forall</c> binding, and never the landing's own check.
/// </para>
/// <para>
/// <b>Only the landing is read.</b> The root is walked statement by
/// statement, and a statement Z3 does not read loses only the facts it would
/// have given: a guard it cannot read is not assumed, and a <c>let</c> it
/// cannot read holds any value of its type. Dropping a fact can make a true
/// landing unprovable, never a false one proved. A landing whose own value Z3
/// does not read, or whose proof needed a dropped fact, is reported as
/// "cannot prove: Z3 does not read …" rather than with a counterexample.
/// </para>
/// <para>
/// A numeric constant is judged by <see cref="LandingConstantJudge"/> in the
/// build, and any other constant by running the emitted check, so neither
/// reaches Z3 here.
/// </para>
/// </summary>
internal static class LandingProofGenerator
{
    /// <summary>One landing that owes a proof, found without Z3. A
    /// <paramref name="Carried"/> landing owes none, because the clause
    /// carries each rejection it can raise; Z3 only asks whether it fails on
    /// every path (TRULIC2173), and <paramref name="Checks"/> holds every
    /// check of the alias.</summary>
    internal sealed record Owed(
        AstNode Node,
        AstNode Value,
        TypeAliasDecl Alias,
        ModuleDecl Declaring,
        IReadOnlyList<CheckClause> Checks,
        bool InLambda,
        FunctionDecl? Function,
        int Ordinal,
        bool Carried = false);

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
        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            var function = root.Kind is CodeRootKind.FunctionBody or CodeRootKind.CheckCondition
                ? module.Declarations.OfType<FunctionDecl>().FirstOrDefault(f =>
                    string.Equals($"{module.Name}.{f.Name}", root.TargetFqn, StringComparison.Ordinal)
                    && (ReferenceEquals(f.Body, root.Node) || f.Checks.Any(c => ReferenceEquals(c.Condition, root.Node))))
                : null;
            var owed = OwedIn(root, function, analysis);
            if (owed.Count == 0)
                continue;
            var proved = new Lazy<IReadOnlyList<Outcome>>(
                () => ProveRoot(root, owed, analysis, sourceFile, module),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            foreach (var landing in owed)
            {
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
                            outcome = proved.Value[owed.IndexOf(landing)];
                            if (key is { } put)
                                cache!.Put(module.Name, put, outcome.Result);
                        }
                        if (outcome.Diagnostic is { } diagnostic)
                            ctx.Diagnostics.Add(diagnostic);
                        return outcome.Result with { EntryName = subject.EntryName };
                    }));
            }
        }
        return subjects;
    }

    private static string EntryName(CodeRoot root, Owed landing) =>
        $"vc.landing.{root.ContextName}.{landing.Alias.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}";

    /// <summary>The landings under <paramref name="root"/> that owe a proof,
    /// in source order, lambdas included.</summary>
    internal static List<Owed> OwedIn(CodeRoot root, FunctionDecl? function, ModuleAnalysis analysis)
    {
        var owed = new List<Owed>();
        var channels = function is null ? ChannelSet.Empty : RejectionChannels.Of(function, analysis.RejectionDomains);
        Walk(root.Node, inLambda: false);
        return owed;

        void Walk(AstNode node, bool inLambda)
        {
            if (node is MatchExpr { Subject: CallExpr subject } match && LandingSites.IsHandledAliasCall(subject, analysis))
            {
                foreach (var argument in subject.Arguments)
                    Walk(argument, inLambda);
                foreach (var child in AstWalk.Children(match))
                    if (!ReferenceEquals(child, subject))
                        Walk(child, inLambda);
                return;
            }
            foreach (var (alias, declaring) in LandingSites.LandingsAt(node, analysis))
                Consider(node, alias, declaring, inLambda);
            var lambda = inLambda || node is LambdaExpr;
            foreach (var child in AstWalk.Children(node))
                Walk(child, lambda);
        }

        void Consider(AstNode node, TypeAliasDecl alias, ModuleDecl declaring, bool inLambda)
        {
            if (owed.Any(o => ReferenceEquals(o.Node, node) && ReferenceEquals(o.Alias, alias)))
                return;
            var value = LandingSites.AliasCalled(node, analysis) is { } called && ReferenceEquals(called.Alias, alias)
                ? ((CallExpr)node).Arguments[0]
                : node;
            if (LandingSites.ResultLeaves(value).All(leaf => JudgedWithoutZ3(leaf, alias, analysis)))
                return;
            var accepted = inLambda ? [] : RejectionChannels.AcceptedAt(channels, alias, declaring, analysis);
            var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
            var checks = alias.Checks
                .Where(check => AliasRejectionKinds.KindOf(check, declaring.Name, alias, scope) is not { } kind
                    || !accepted.Any(k => k.SameAs(kind)))
                .ToList();
            if (checks.Count == 0)
            {
                // Carried: a failure rejects through the clause, unless it
                // fails on every path.
                if (alias.Checks.Count > 0)
                    owed.Add(new Owed(node, value, alias, declaring, alias.Checks.ToList(), inLambda, function, owed.Count, Carried: true));
                return;
            }
            owed.Add(new Owed(node, value, alias, declaring, checks, inLambda, function, owed.Count));
        }
    }

    /// <summary>
    /// Where <paramref name="targetFqn"/> lands a constant at the alias
    /// <paramref name="aliasName"/> (R2.4), or null where it lands none: a
    /// value no path changes, which the gate leaves to the run, so its failure
    /// at run time is a sure failure rather than a proof the run contradicts.
    /// The location is the constant's own, so the error points at the
    /// landing rather than at the row that ran it.
    /// </summary>
    internal static SourceLocation? ConstantLandingAt(
        IReadOnlyList<ModuleDecl> modules, int moduleIndex, string targetFqn, string aliasName,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits)
    {
        var module = UfcsRewriter.RewriteModule(
            modules[moduleIndex], allModules: modules, moduleLookup: moduleLookup, calleeEmits: calleeEmits);
        var analysis = ModuleAnalysis.Build(module, modules);
        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            if (!string.Equals(root.TargetFqn, targetFqn, StringComparison.Ordinal))
                continue;
            foreach (var landing in LandingSites.In(root.Node, analysis))
            {
                if (!string.Equals(landing.Alias.Name, aliasName, StringComparison.Ordinal))
                    continue;
                var value = LandingSites.AliasCalled(landing.Node, analysis) is not null
                    ? ((CallExpr)landing.Node).Arguments[0]
                    : landing.Node;
                if (LandingSites.ResultLeaves(value).FirstOrDefault(leaf => IsConstant(leaf, analysis)) is { } constant)
                    return constant.Location;
            }
        }
        return null;
    }

    /// <summary>Whether a constant judges this landing without Z3: a numeric
    /// one the build evaluates, or any other constant, which the emitted
    /// check judges when it runs.</summary>
    private static bool JudgedWithoutZ3(AstNode value, TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        if (!IsConstant(value, analysis))
            return false;
        var isDecimal = analysis.BaseTypeName(alias.BaseType) is "Decimal";
        return LandingConstantJudge.ConstantOf(value, isDecimal) is null
            || LandingConstantJudge.Judges(value, alias, isDecimal);
    }

    /// <summary>Whether <paramref name="node"/> reads no value of its scope:
    /// literals, variants and calls over them.</summary>
    private static bool IsConstant(AstNode node, ModuleAnalysis analysis)
    {
        switch (node)
        {
            case LiteralExpr:
                return true;
            case ItExpr or LambdaExpr:
                return false;
            case IdentifierExpr or QualifiedIdentifierExpr:
                return analysis.Typed.SymbolOf(node) is Trulic.Compiler.Analysis.Binding.Symbol.Variant or Trulic.Compiler.Analysis.Binding.Symbol.Declaration;
            default:
                foreach (var child in AstWalk.Children(node))
                    if (!IsConstant(child, analysis))
                        return false;
                return node is UnaryExpr or BinaryExpr or CallExpr or ListExpr or SomeExpr or NoneExpr;
        }
    }

    // ---------------------------------------------------------------------
    // Proof
    // ---------------------------------------------------------------------

    /// <summary>A landing the walk reached: its value's term, the guard that
    /// reaches it, how many domain axioms and earlier landings precede it, and
    /// the facts the walk could not read on the way.</summary>
    private sealed record Reached(
        TypeAliasDecl Alias,
        AstNode Node,
        Expr Term,
        BoolExpr? Guard,
        int AxiomMark,
        int LandingMark,
        IReadOnlyList<string> Unread,
        bool Typed);

    private static List<Outcome> ProveRoot(
        CodeRoot root, IReadOnlyList<Owed> owed, ModuleAnalysis analysis, string sourceFile, ModuleDecl module)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var walk = new RootWalk(ctx, root, analysis, owed, module);
            walk.Run();
            return owed.Select(landing => walk.Prove(landing, sourceFile)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return owed.Select(landing => CannotProve(
                landing, landing.Value, sourceFile, root.TargetFqn, $"the gate failed to encode the root ({ex.Message})",
                VerificationState.Unverified, VerificationFailureReason.EncoderError)).ToList();
        }
    }

    private sealed class RootWalk
    {
        private readonly Context _ctx;
        private readonly CodeRoot _root;
        private readonly ModuleAnalysis _analysis;
        private readonly SmtExprEncoder _encoder;
        private readonly List<BoolExpr> _baseFacts = new();
        private readonly List<string> _unread = new();
        private readonly List<Reached> _reached = new();
        private readonly List<(AstNode Node, string Reason)> _failures = new();
        private readonly Dictionary<string, Expr> _inputs = new(StringComparer.Ordinal);
        private readonly List<(string Name, Expr Term)> _lambdaInputs = new();

        // The results of an owed conditional landing (R2.1): each lands on its
        // own, so a result is a landing node of the walk too.
        private readonly List<(AstNode Leaf, TypeAliasDecl Alias)> _leaves = new();

        // Above zero while the walk reads a landing without the condition of
        // the branch it sits in: such a landing's passing is no fact.
        private int _guardless;

        // The domain axioms recorded while reading such a landing that hold
        // only on its path (a callee's check, a nonzero divisor), by index.
        // Without the branch's condition they are no fact either.
        private readonly HashSet<int> _pathlessAxioms = new();

        /// <summary>Every input a counterexample may name: the root's, then
        /// each lambda parameter's.</summary>
        private IEnumerable<(string Name, Expr Term)> AllInputs =>
            _inputs.Select(i => (i.Key, i.Value)).Concat(_lambdaInputs);

        public RootWalk(Context ctx, CodeRoot root, ModuleAnalysis analysis, IReadOnlyList<Owed> owed, ModuleDecl module)
        {
            _ctx = ctx;
            _root = root;
            _analysis = analysis;
            foreach (var landing in owed)
                foreach (var leaf in LandingSites.ResultLeaves(landing.Value))
                    if (!ReferenceEquals(leaf, landing.Value))
                        _leaves.Add((leaf, landing.Alias));
            _encoder = SmtEncoder.ForModuleVc(ctx, analysis, roundingIn: module);
            _encoder.Observed = Observe;
        }

        public void Run()
        {
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
            foreach (var (name, type) in RootInputs())
            {
                if (Bind(name, type, $"the value of `{name}`") is { } input)
                {
                    env[name] = input;
                    _inputs[name] = input;
                }
            }
            foreach (var guard in _root.InitialGuards)
            {
                if (TryEncodeBool(guard.Node, env) is { } condition)
                    _baseFacts.Add(guard.Negated ? _ctx.MkNot(condition) : condition);
                else
                    _unread.Add($"the precondition `{TrulicExpressionFormatter.Format(guard.Node)}`");
            }
            if (_root.Node is Block block)
                WalkBlock(block, env, 0);
            else
                TryEncode(_root.Node, env);
        }

        /// <summary>The root's inputs: its typed scope, and any name its scope
        /// types only by name (a projection handler's <c>state</c> and event
        /// binding). An event binding's type is spelled owner-qualified
        /// (<c>Events.Variants.Paid</c>); its fields are indexed under the
        /// variant's own name, which is what it is bound as.</summary>
        private IEnumerable<(string Name, TypeRef Type)> RootInputs()
        {
            var types = _root.Types ?? new Dictionary<string, TypeRef>();
            foreach (var (name, type) in types)
                yield return (name, type);
            foreach (var (name, typeName) in _root.Scope)
            {
                if (types.ContainsKey(name))
                    continue;
                var at = typeName.LastIndexOf(".Variants.", StringComparison.Ordinal);
                var spelled = at >= 0 ? typeName[(at + ".Variants.".Length)..] : typeName;
                yield return (name, TypeRef.Simple(spelled, _root.Node.Location));
            }
        }

        /// <summary>A fresh input of <paramref name="type"/>, with its range
        /// and its alias checks as facts; null where the tier has no sort.</summary>
        private Expr? Bind(string name, TypeRef type, string what)
        {
            Expr input;
            string baseName;
            try
            {
                baseName = _analysis.BaseTypeName(type);
                input = _ctx.MkConst(name, SmtTypeMapping.SortFor(_ctx, baseName));
            }
            catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception or ArgumentException)
            {
                return null;
            }
            _encoder.SeedBaseType(input, baseName);
            _encoder.SeedIntWidth(input, SmtExprEncoder.WidthForBaseType(baseName));
            if (_encoder.RepresentableRange(input, baseName) is { } range)
                _baseFacts.Add(range);
            AssumeAliasChecks(input, type.Name, what);
            return input;
        }

        private void AssumeAliasChecks(Expr term, string typeName, string what)
        {
            foreach (var check in _analysis.CollectInheritedChecks(typeName))
            {
                var depth = _encoder.PathDepth;
                try
                {
                    var env = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = term };
                    if (_encoder.Encode(check.Condition, env) is BoolExpr holds)
                        _baseFacts.Add(holds);
                }
                catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
                {
                    _encoder.TrimPath(depth);
                    _unread.Add($"the check `{TrulicExpressionFormatter.Format(check.Condition)}` on {what} ({ex.Message})");
                }
            }
        }

        /// <summary>The aliases <paramref name="node"/> lands at: through the
        /// typed table, or as a result of an owed conditional landing.</summary>
        private IEnumerable<TypeAliasDecl> LandingAliasesAt(AstNode node) =>
            LandingSites.LandingsAt(node, _analysis).Select(l => l.Alias)
                .Concat(_leaves.Where(l => ReferenceEquals(l.Leaf, node)).Select(l => l.Alias));

        private void Observe(AstNode node, Expr term)
        {
            var typed = LandingSites.LandingsAt(node, _analysis);
            foreach (var alias in LandingAliasesAt(node))
            {
                if (_reached.Any(r => ReferenceEquals(r.Node, node) && ReferenceEquals(r.Alias, alias)))
                    continue;
                _reached.Add(new Reached(
                    alias, node, term, _encoder.CurrentPathGuard(),
                    _encoder.DomainAxioms.Count, _reached.Count, _unread.ToList(),
                    _guardless == 0 && typed.Any(l => ReferenceEquals(l.Alias, alias))));
            }
        }

        private enum Flow { Continues, Exits }

        private Flow WalkBlock(Block block, Dictionary<string, Expr> outer, int start)
        {
            var env = new Dictionary<string, Expr>(outer, StringComparer.Ordinal);
            for (var index = start; index < block.Statements.Count; index++)
            {
                switch (block.Statements[index])
                {
                    case LetStatement let:
                    {
                        var expected = let.TypeAnnotation is { } annotated ? _analysis.BaseTypeName(annotated) : null;
                        if (TryEncode(let.Value, env, expected) is { } bound)
                        {
                            env[let.Name] = bound;
                            break;
                        }
                        var type = let.TypeAnnotation ?? _analysis.Typed.TypeOf(let.Value)?.Type;
                        _unread.Add($"the value of `{let.Name}`, {_failures[^1].Reason}");
                        if (type is not null && Bind($"{let.Name}!{let.Location.Line}", type, $"`{let.Name}`") is { } havoc)
                            env[let.Name] = havoc;
                        break;
                    }
                    case ReturnStatement ret:
                        TryEncode(ret.Value, env);
                        return Flow.Exits;
                    case RejectStatement reject:
                        TryEncode(reject.Error, env);
                        return Flow.Exits;
                    case IfStatement ifs:
                    {
                        var condition = TryEncodeBool(ifs.Condition, env);
                        var thenExits = Branch(condition, negated: false, () => WalkBlock(ifs.ThenBlock, env, 0));
                        var elseExits = ifs.ElseBlock is { } elseBlock
                            && Branch(condition, negated: true, () => WalkBlock(elseBlock, env, 0));
                        if (thenExits && elseExits)
                            return Flow.Exits;
                        if (thenExits && ifs.ElseBlock is null)
                            return Branch(condition, negated: true, () => WalkBlock(block, env, index + 1))
                                ? Flow.Exits : Flow.Continues;
                        if (elseExits)
                            return Branch(condition, negated: false, () => WalkBlock(block, env, index + 1))
                                ? Flow.Exits : Flow.Continues;
                        break;
                    }
                    case ExprStatement expression:
                        TryEncode(expression.Expression, env);
                        break;
                    case EmitStatement emit:
                        TryEncode(emit.Event, env);
                        break;
                    default:
                        TryEncode(block.Statements[index], env);
                        break;
                }
            }
            if (block.TrailingExpr is { } trailing)
            {
                TryEncode(trailing, env);
                return Flow.Exits;
            }
            return Flow.Continues;
        }

        /// <summary>Walk one side of a branch under its guard, or with the
        /// guard noted as unread when Z3 did not read the condition.</summary>
        private bool Branch(BoolExpr? condition, bool negated, Func<Flow> walk)
        {
            var unread = _unread.Count;
            if (condition is null)
                _unread.Add("the condition that leads here");
            else
                _encoder.PushPathGuard(negated ? (BoolExpr)_ctx.MkNot(condition) : condition);
            try
            {
                return walk() == Flow.Exits;
            }
            finally
            {
                if (condition is not null)
                    _encoder.PopPathGuard();
                _unread.RemoveRange(unread, _unread.Count - unread);
            }
        }

        private BoolExpr? TryEncodeBool(AstNode node, Dictionary<string, Expr> env) =>
            TryEncode(node, env) as BoolExpr;

        private Expr? TryEncode(AstNode node, Dictionary<string, Expr> env, string? expected = null)
        {
            var depth = _encoder.PathDepth;
            try
            {
                return _encoder.Encode(node, env, expected);
            }
            catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
            {
                _encoder.TrimPath(depth);
                _failures.Add((node, Unreadable(node, ex)));
                WalkLambdas(node, env);
                EncodeNestedLandings(node, env);
                return null;
            }
        }

        /// <summary>
        /// The landings under an expression Z3 did not read, each read on its
        /// own (R2.9): an argument, a record field, a <c>with</c> update. Only
        /// the landing's value must be read, so a sibling Z3 does not read
        /// (<c>Items: order.Items.add(item)</c>) costs the landing nothing. A
        /// landing under a branch of the unread expression (an arm, an
        /// <c>if</c> side, the right of <c>&amp;&amp;</c>) loses the condition
        /// that leads to it, which is noted as unread. A row of a table is
        /// the exception: its result is read where its row matches and no row
        /// above it does, when Z3 reads those rows (<see cref="RowMatches"/>).
        /// </summary>
        private void EncodeNestedLandings(AstNode failed, Dictionary<string, Expr> env)
        {
            if (failed is TableExpr failedTable)
            {
                VisitTable(failedTable, conditional: false);
                return;
            }
            var branches = Branches(failed);
            foreach (var child in AstWalk.Children(failed))
                Visit(child, branches);

            // Row k is read under ¬(row 1 ∨ … ∨ row k−1) ∧ row k. From the
            // first row Z3 does not read, each row loses its condition.
            void VisitTable(TableExpr table, bool conditional)
            {
                var subjects = table.InputVars.Select(subject => Read(subject, env)).ToList();
                var above = new List<BoolExpr>();
                var readable = !conditional;
                foreach (var row in table.Rows)
                {
                    var matches = readable ? RowMatches(table, row, subjects, env) : null;
                    if (matches is null)
                    {
                        readable = false;
                        Visit(row.Result, conditional: true);
                        continue;
                    }
                    var guard = above.Count == 0
                        ? matches
                        : _ctx.MkAnd(_ctx.MkNot(above.Count == 1 ? above[0] : _ctx.MkOr(above.ToArray())), matches);
                    _encoder.PushPathGuard(guard);
                    try
                    {
                        Visit(row.Result, conditional: false);
                    }
                    finally
                    {
                        _encoder.PopPathGuard();
                    }
                    above.Add(matches);
                }
            }

            void Visit(AstNode node, bool conditional)
            {
                if (node is LambdaExpr)
                    return;
                if (LandingAliasesAt(node).Any()
                    && !_reached.Any(r => ReferenceEquals(r.Node, node)))
                {
                    var unread = _unread.Count;
                    var axioms = _encoder.DomainAxioms.Count;
                    if (conditional)
                    {
                        _unread.Add("the condition that leads here");
                        _guardless++;
                    }
                    try
                    {
                        TryEncode(node, env);
                    }
                    finally
                    {
                        _unread.RemoveRange(unread, _unread.Count - unread);
                        if (conditional)
                        {
                            _guardless--;
                            for (var i = axioms; i < _encoder.DomainAxioms.Count; i++)
                                if (_encoder.IsGuardedFact(_encoder.DomainAxioms[i]))
                                    _pathlessAxioms.Add(i);
                        }
                    }
                    return;
                }
                if (node is TableExpr table)
                {
                    VisitTable(table, conditional);
                    return;
                }
                var nested = conditional || Branches(node);
                foreach (var child in AstWalk.Children(node))
                    Visit(child, nested);
            }

            static bool Branches(AstNode node) =>
                node is MatchExpr or TableExpr or IfExpr or BinaryExpr { Operator: "&&" or "||" };
        }

        /// <summary>A term for <paramref name="node"/>, or null where Z3 does
        /// not read it; nothing is noted as unread.</summary>
        private Expr? Read(AstNode node, Dictionary<string, Expr> env, string? expected = null)
        {
            var depth = _encoder.PathDepth;
            try
            {
                return _encoder.Encode(node, env, expected);
            }
            catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
            {
                _encoder.TrimPath(depth);
                return null;
            }
        }

        /// <summary>
        /// When <paramref name="row"/> of <paramref name="table"/> matches, or
        /// null where Z3 does not read one of its patterns. A wildcard matches
        /// anything; a comparison pattern (<c>&gt;= 100.00</c>) compares; any
        /// other pattern is an equality. A <c>String</c> has no literal term in
        /// Z3 (ADR-0028), so a string pattern on a <c>String</c> subject is a
        /// constant of the subject's sort, one per spelling, each distinct
        /// from the others: two spellings name two strings, and a string
        /// equal to none of them exists.
        /// </summary>
        private BoolExpr? RowMatches(TableExpr table, TableRow row, List<Expr?> subjects, Dictionary<string, Expr> env)
        {
            if (row.Patterns.Count != subjects.Count)
                return null;
            var all = new List<BoolExpr>();
            for (var column = 0; column < subjects.Count; column++)
            {
                var pattern = row.Patterns[column];
                if (ExpressionTypes.IsWildcard(pattern))
                    continue;
                if (subjects[column] is not { } subject
                    || PatternMatches(subject, table.InputVars[column], pattern, env) is not { } matches)
                    return null;
                all.Add(matches);
            }
            return all.Count switch
            {
                0 => _ctx.MkTrue(),
                1 => all[0],
                _ => _ctx.MkAnd(all.ToArray()),
            };
        }

        private BoolExpr? PatternMatches(Expr subject, AstNode subjectNode, AstNode pattern, Dictionary<string, Expr> env)
        {
            var expected = _analysis.Typed.TypeOf(subjectNode)?.Type is { } type ? _analysis.BaseTypeName(type) : null;
            if (ComparisonPatterns.IsLeadingOperatorPattern(pattern))
            {
                var comparison = (BinaryExpr)pattern;
                if (subject is not ArithExpr left || Read(comparison.Right, env, expected) is not ArithExpr right)
                    return null;
                (left, right) = SameSort(left, right);
                return comparison.Operator switch
                {
                    "<" => _ctx.MkLt(left, right),
                    "<=" => _ctx.MkLe(left, right),
                    ">" => _ctx.MkGt(left, right),
                    ">=" => _ctx.MkGe(left, right),
                    _ => null,
                };
            }
            if (pattern is LiteralExpr { Kind: LiteralKind.String } text && subject.Sort is UninterpretedSort)
                return _ctx.MkEq(subject, StringTerm(subject.Sort, text.RawValue));
            var value = Read(pattern, env, expected);
            if (subject is ArithExpr arithmetic && value is ArithExpr other)
            {
                var (left, right) = SameSort(arithmetic, other);
                return _ctx.MkEq(left, right);
            }
            return value is not null && subject.Sort.Equals(value.Sort) ? _ctx.MkEq(subject, value) : null;
        }

        private (ArithExpr, ArithExpr) SameSort(ArithExpr left, ArithExpr right) =>
            (left, right) switch
            {
                (IntExpr whole, _) when right is not IntExpr => (_ctx.MkInt2Real(whole), right),
                (_, IntExpr whole) when left is not IntExpr => (left, _ctx.MkInt2Real(whole)),
                _ => (left, right),
            };

        // One constant per string spelling a row names, distinct from each other.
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

        /// <summary>
        /// The lambdas under an expression Z3 did not read, each walked on its
        /// own: its parameter is an input of the list's element type, with
        /// that type's alias checks. What the list holds beyond its element
        /// type is a fact only where the list is one of the root's inputs; a
        /// list a call computes (<c>xs.filter(…)</c>) is noted as unread, so
        /// a landing that needs it is "cannot prove", never a false
        /// counterexample.
        /// </summary>
        private void WalkLambdas(AstNode node, Dictionary<string, Expr> env, string? provenance = null)
        {
            if (node is LambdaExpr lambda)
            {
                var unread = _unread.Count;
                if (provenance is not null)
                    _unread.Add(provenance);
                try
                {
                    var inner = new Dictionary<string, Expr>(env, StringComparer.Ordinal);
                    if (LambdaParameterType(lambda) is { } type
                        && Bind($"{lambda.Parameter}!{lambda.Location.Line}.{lambda.Location.Column}", type, $"`{lambda.Parameter}`") is { } input)
                    {
                        inner[lambda.Parameter] = input;
                        _lambdaInputs.Add((lambda.Parameter, input));
                    }
                    else
                    {
                        inner.Remove(lambda.Parameter);
                    }
                    if (lambda.Body is Block body)
                        WalkBlock(body, inner, 0);
                    else
                        TryEncode(lambda.Body, inner);
                }
                finally
                {
                    _unread.RemoveRange(unread, _unread.Count - unread);
                }
                return;
            }
            string? lambdaProvenance = null;
            if (node is CallExpr call && call.Arguments.Any(a => a is LambdaExpr))
            {
                var sources = new List<AstNode>();
                if (call.Target is MemberAccessExpr member)
                    sources.Add(member.Object);
                sources.AddRange(call.Arguments.Where(a => a is not LambdaExpr));
                var opaque = sources.FirstOrDefault(source => !(source is IdentifierExpr id
                    && _inputs.TryGetValue(id.Name, out var input)
                    && env.TryGetValue(id.Name, out var bound)
                    && ReferenceEquals(input, bound)));
                if (opaque is not null)
                    lambdaProvenance = $"what `{TrulicExpressionFormatter.Format(opaque)}` holds beyond its element type";
            }
            foreach (var child in AstWalk.Children(node))
                WalkLambdas(child, env, child is LambdaExpr ? lambdaProvenance : null);
        }

        private TypeRef? LambdaParameterType(LambdaExpr lambda)
        {
            TypeRef? found = null;
            void Find(AstNode node)
            {
                if (found is not null) return;
                if (node is IdentifierExpr id
                    && string.Equals(id.Name, lambda.Parameter, StringComparison.Ordinal)
                    && _analysis.Typed.SymbolOf(id) is Trulic.Compiler.Analysis.Binding.Symbol.LambdaParam { Lambda: var owner }
                    && ReferenceEquals(owner, lambda))
                {
                    found = _analysis.Typed.TypeOf(id)?.Type;
                    return;
                }
                foreach (var child in AstWalk.Children(node))
                    Find(child);
            }
            Find(lambda.Body);
            return found;
        }

        public Outcome Prove(Owed landing, string sourceFile)
        {
            var at = _reached.FindIndex(r => ReferenceEquals(r.Node, landing.Node) && ReferenceEquals(r.Alias, landing.Alias));
            if (at >= 0)
                return ProveAt(landing, landing.Value, _reached[at], sourceFile);
            var leaves = LandingSites.ResultLeaves(landing.Value);
            if (leaves.Count == 1 && ReferenceEquals(leaves[0], landing.Value))
                return Unreached(landing, landing.Value, sourceFile);

            // A conditional Z3 did not read as a whole: each result lands on
            // its own (R2.1), and the landing holds when every result does.
            // A constant result is the build's (LandingConstantJudge).
            Outcome? proved = null;
            foreach (var leaf in leaves)
            {
                if (JudgedWithoutZ3(leaf, landing.Alias, _analysis))
                    continue;
                var leafAt = _reached.FindIndex(r => ReferenceEquals(r.Node, leaf) && ReferenceEquals(r.Alias, landing.Alias));
                var outcome = leafAt >= 0
                    ? ProveAt(landing, leaf, _reached[leafAt], sourceFile)
                    : Unreached(landing, leaf, sourceFile);
                if (outcome.Result.State != VerificationState.Verified)
                    return outcome;
                proved ??= outcome;
            }
            return proved ?? new Outcome(
                Result(landing, sourceFile, _root.TargetFqn, VerificationState.Verified, null, null), null);
        }

        private Outcome Unreached(Owed landing, AstNode shown, string sourceFile)
        {
            if (landing.Carried)
                return new Outcome(Result(landing, sourceFile, _root.TargetFqn, VerificationState.Verified, null, null), null);
            var reason = _failures.FirstOrDefault(f => Contains(f.Node, shown)).Reason
                ?? "the expression that holds it";
            return CannotProve(landing, shown, sourceFile, _root.TargetFqn, reason,
                VerificationState.Refused, VerificationFailureReason.RefusedOperator);
        }

        private Outcome ProveAt(Owed landing, AstNode shown, Reached reached, string sourceFile)
        {
            var target = _root.TargetFqn;

            var facts = new List<BoolExpr>(_baseFacts);
            for (var i = 0; i < reached.AxiomMark && i < _encoder.DomainAxioms.Count; i++)
                if (!_pathlessAxioms.Contains(i))
                    facts.Add(_encoder.DomainAxioms[i]);
            var axiomsBefore = _encoder.DomainAxioms.Count;
            BoolExpr? owedHolds;
            List<(CheckClause Check, BoolExpr Holds)> owedChecks;
            try
            {
                for (var j = 0; j < reached.LandingMark; j++)
                {
                    // Only a landing the code makes is a fact once passed. A
                    // result of a conditional the walk read alone carries no
                    // guard of its arm, so its passing says nothing.
                    var earlier = _reached[j];
                    if (!earlier.Typed)
                        continue;
                    var passes = AllChecks(earlier.Alias, earlier.Term);
                    facts.Add(earlier.Guard is null ? passes : _ctx.MkImplies(earlier.Guard, passes));
                }
                if (landing.Carried)
                    return FailsOnEveryPath(landing, shown, reached, facts, axiomsBefore, sourceFile);
                (owedHolds, owedChecks) = OwedCondition(landing, reached.Term);
            }
            catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
            {
                if (landing.Carried)
                    return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
                return CannotProve(landing, shown, sourceFile, target, Unreadable(landing.Alias.Name, ex),
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }
            for (var i = axiomsBefore; i < _encoder.DomainAxioms.Count; i++)
                facts.Add(_encoder.DomainAxioms[i]);

            using var solver = SolverBounds.NewSolver(_ctx);
            foreach (var fact in facts)
                solver.Assert(fact);
            if (reached.Guard is not null)
                solver.Assert(reached.Guard);
            solver.Assert(_ctx.MkNot(owedHolds));
            var evaluations = new List<Expr> { reached.Term };
            evaluations.AddRange(AllInputs.Select(i => i.Term));
            evaluations.AddRange(owedChecks.Select(c => (Expr)c.Holds));
            var answer = RoundingRefinement.Check(_ctx, solver, _encoder, evaluations);
            var status = answer.Status;
            if (status == Status.SATISFIABLE && answer.Leans)
            {
                return CannotProve(landing, shown, sourceFile, target,
                    $"how the host rounds `{TrulicExpressionFormatter.Format(shown)}`",
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }
            switch (status)
            {
                case Status.UNSATISFIABLE:
                    return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
                case Status.SATISFIABLE when reached.Unread.Count == 0:
                {
                    // The model found is read before the small-model search,
                    // whose checks replace the solver's last answer.
                    var found = solver.Model;
                    var model = SmallModel(solver, evaluations, found);
                    var failing = owedChecks.FirstOrDefault(c => model.Eval(c.Holds) == "false");
                    var check = failing.Check ?? landing.Checks[0];
                    var bindings = AllInputs
                        .Where(input => Mentions(shown, input.Name))
                        .Select(input => (input.Name, Value: Z3Values.Render(model.Eval(input.Term))))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    return Counterexample(landing, shown, sourceFile, target, Z3Values.Render(model.Eval(reached.Term)), bindings, check);
                }
                case Status.SATISFIABLE:
                    return CannotProve(landing, shown, sourceFile, target, reached.Unread[0],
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
        /// order as the emitted validator reads them. The first check whose
        /// conjunction with the facts and the checks before it is
        /// unsatisfiable fails wherever the landing runs, so the clause's
        /// rejection is no excuse: TRULIC2173. A fact Z3 does not read only
        /// widens what the landing may take, so an unsatisfiable answer stays
        /// sure. Any other answer owes nothing.
        /// </summary>
        private Outcome FailsOnEveryPath(
            Owed landing, AstNode shown, Reached reached, List<BoolExpr> facts, int axiomsBefore, string sourceFile)
        {
            var target = _root.TargetFqn;
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = reached.Term };
            var checks = landing.Alias.Checks.Select(check => (Check: check, Holds: _encoder.EncodeBool(check.Condition, env))).ToList();
            for (var i = axiomsBefore; i < _encoder.DomainAxioms.Count; i++)
                facts.Add(_encoder.DomainAxioms[i]);
            using var solver = SolverBounds.NewSolver(_ctx);
            foreach (var fact in facts)
                solver.Assert(fact);
            if (reached.Guard is not null)
                solver.Assert(reached.Guard);
            foreach (var (check, holds) in checks)
            {
                solver.Assert(holds);
                if (solver.Check() == Status.UNSATISFIABLE)
                    return SureFailure(landing, shown, sourceFile, target, check);
            }
            return new Outcome(Result(landing, sourceFile, target, VerificationState.Verified, null, null), null);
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
        private RemoteModel SmallModel(BoundedSolver solver, List<Expr> evaluations, RemoteModel found)
        {
            var numeric = AllInputs.Select(i => i.Term).OfType<ArithExpr>().ToList();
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
                return RoundingRefinement.Check(_ctx, solver, _encoder, evaluations) is { Status: Status.SATISFIABLE, Leans: false }
                    ? solver.Model
                    : null;
            }
            finally
            {
                solver.Pop();
            }
        }

        private BoolExpr AllChecks(TypeAliasDecl alias, Expr term)
        {
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = term };
            var holds = alias.Checks.Select(check => _encoder.EncodeBool(check.Condition, env)).ToArray();
            return holds.Length == 1 ? holds[0] : _ctx.MkAnd(holds);
        }

        /// <summary>The checks the landing owes, each read where every check
        /// before it passed, as the emitted validator reads them.</summary>
        private (BoolExpr Holds, List<(CheckClause, BoolExpr)> Checks) OwedCondition(Owed landing, Expr term)
        {
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = term };
            var passed = new List<BoolExpr>();
            var owed = new List<BoolExpr>();
            var checks = new List<(CheckClause, BoolExpr)>();
            foreach (var check in landing.Alias.Checks)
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

        private static bool Contains(AstNode root, AstNode node)
        {
            if (ReferenceEquals(root, node)) return true;
            foreach (var child in AstWalk.Children(root))
                if (Contains(child, node)) return true;
            return false;
        }

        private static bool Mentions(AstNode root, string name)
        {
            if (root is IdentifierExpr id && string.Equals(id.Name, name, StringComparison.Ordinal)) return true;
            if (root is QualifiedIdentifierExpr q && string.Equals(q.Parts[0], name, StringComparison.Ordinal)) return true;
            foreach (var child in AstWalk.Children(root))
                if (Mentions(child, name)) return true;
            return false;
        }
    }

    /// <summary>What Z3 does not read: the expression it was reading, and
    /// the encoder's reason.</summary>
    private static string Unreadable(AstNode node, Exception ex) =>
        $"`{TrulicExpressionFormatter.Format(node)}` ({ex.Message})";

    /// <summary>What Z3 does not read in an alias's checks.</summary>
    private static string Unreadable(string alias, Exception ex) =>
        $"the checks of {alias} ({ex.Message})";

    // ---------------------------------------------------------------------
    // Messages
    // ---------------------------------------------------------------------

    private static Outcome Counterexample(
        Owed landing, AstNode shown, string sourceFile, string target, string value, IReadOnlyList<string> bindings, CheckClause check)
    {
        var rejection = LandingConstantJudge.RejectionSpelling(check, landing.Alias);
        var spelled = TrulicExpressionFormatter.Format(shown);
        var found = shown is IdentifierExpr || bindings.Count == 0
            ? $"Z3 found it can be {value}"
            : $"Z3 found that for {string.Join(", ", bindings)} it is {value}";
        var message =
            $"`{spelled}` may not be a valid {landing.Alias.Name}: "
            + $"{found}, which fails `{TrulicExpressionFormatter.Format(check.Condition)}`"
            + (rejection is null ? "." : $" ({rejection}).");
        return Report(landing, sourceFile, target, VerificationState.Failed, VerificationFailureReason.ProofDisproven, message);
    }

    private static Outcome CannotProve(
        Owed landing, AstNode shown, string sourceFile, string target, string unread,
        VerificationState state, VerificationFailureReason reason)
    {
        var message =
            $"cannot prove that `{TrulicExpressionFormatter.Format(shown)}` is a valid {landing.Alias.Name}: "
            + $"Z3 does not read {unread}.";
        return Report(landing, sourceFile, target, state, reason, message);
    }

    /// <summary>A carried landing that fails <paramref name="check"/> on
    /// every path (TRULIC2173).</summary>
    private static Outcome SureFailure(Owed landing, AstNode shown, string sourceFile, string target, CheckClause check)
    {
        var rejection = LandingConstantJudge.RejectionSpelling(check, landing.Alias);
        var message =
            $"`{TrulicExpressionFormatter.Format(shown)}` is never a valid {landing.Alias.Name}: it fails "
            + $"`{TrulicExpressionFormatter.Format(check.Condition)}`"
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
            EntryName: $"vc.landing.{target}.{landing.Alias.Name}.{landing.Value.Location.Line}.{landing.Value.Location.Column}",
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
        var rejection = LandingConstantJudge.RejectionSpelling(landing.Checks[0], landing.Alias);
        return rejection is null
            ? "land a value the checks accept."
            : $"write `reject {rejection}` where the code means to reject, or land a value the checks accept.";
    }

    internal static string Remedies(Owed landing)
    {
        var alias = landing.Alias.Name;
        var value = TrulicExpressionFormatter.Format(landing.Value);
        var check = landing.Checks[0];
        var rejection = LandingConstantJudge.RejectionSpelling(check, landing.Alias);
        var remedies = new List<string>
        {
            landing.Value is IdentifierExpr id
                ? $"take `{id.Name}` as a `{alias}` parameter, so the caller lands it"
                : $"take the value as a `{alias}` parameter, so the caller lands it",
            $"guard the landing with `if ({TrulicExpressionFormatter.Format(check.Condition).Replace("value", value)}) {{ … }}`",
            rejection is null
                ? $"handle it with `match {alias}({value}) {{ … }}`"
                : $"handle it with `match {alias}({value}) {{ {rejection} => …  w => … }}`",
        };
        if (!landing.InLambda && rejection is not null)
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
