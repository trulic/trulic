using System.Collections.Generic;
using System.Globalization;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim families for decision tables (#394): coverage
/// (<see cref="ModuleVcClaim.DecisionTableCoverage"/>) and per-row
/// reachability (<see cref="ModuleVcClaim.DecisionTableReachability"/>). Fills
/// the §4.7.3 promise that a table's rows are proven total for finite/bounded
/// domains and that no row is dead under first-match — a guarantee the fast
/// syntactic tier (TRULIC2013 full-shadow, TRULIC2014 open-domain) only
/// approximated.
///
/// <para><b>Scope.</b> Columns are resolved through their binding (function
/// parameter, shape/entity field, projection <c>state</c>, or <c>value</c>) to
/// a declared type. Integer / Decimal / Money columns encode to Z3
/// <c>Int</c>/<c>Real</c> sorts (linear arithmetic — decidable) and get coverage
/// + reachability; a refined alias column additionally asserts its inherited
/// <c>check</c> clauses so the discharge ranges over the <em>refined</em>
/// domain, not the base primitive. String columns use a syntactic hybrid — each
/// distinct string literal is a fresh integer id, so equal literals overlap and
/// distinct literals are disjoint, and the unbounded string domain is the
/// unbounded integer. Boolean columns are encoded too (<c>Bool</c> sort):
/// reachability always, and coverage on alias-check / transition roots where
/// the syntactic exhaustiveness tier doesn't run (elsewhere the syntactic tier
/// owns boolean coverage). A <em>mixed</em> Boolean + numeric/string table is
/// also covered — the Boolean is a finite two-valued dimension Z3 discharges
/// directly, and the bounded-vs-open tail probe skips Boolean columns (they can
/// never open an uncovered region). A column of any <em>unencodable</em> sort
/// (union, enum, shape, date, or an unresolved type) makes the whole table
/// <c>Refuse</c> via the four-state contract (ADR-0003) rather than silently
/// passing — unless a row's patterns are all wildcards, which makes coverage
/// trivially total without SMT (any row after such a catch-all is instead
/// reported unreachable syntactically on roots the syntactic tier doesn't run
/// on).</para>
///
/// <para><b>Code roots.</b> Tables are lowered from more than function bodies,
/// so subjects are enumerated from every root a table can appear in: a
/// function body and its <c>check</c> clauses, shape / entity / alias
/// declaration checks, and projection <c>init</c> / <c>when</c> handler bodies
/// (#394 completeness).</para>
///
/// <para><b>Discharge shapes</b>, reusing
/// <see cref="MatchExhaustivenessGenerator"/>'s negated-disjunction idiom:</para>
/// <list type="bullet">
///   <item><b>Coverage</b>: <c>¬(⋁ rowᵢ)</c> UNSAT ⇒ total (Verified). SAT ⇒ a
///   gap; if every uncovered point is inside the range the thresholds (table
///   <em>and</em> refinement) bound it is a bounded hole ⇒ <c>Failed</c> with
///   the model as witness; if any encoded column is left free/unbounded in the
///   uncovered region ⇒ <c>Refused</c>
///   (<see cref="VerificationFailureReason.TableDomainOpen"/>), the
///   wildcard-required case §4.7.3 keeps a TRULIC2014 warning.</item>
///   <item><b>Reachability</b> (per row, including row 0):
///   <c>rowᵢ ∧ ¬(⋁ rows&lt;ᵢ)</c> UNSAT ⇒ the row is fully shadowed ⇒
///   <c>Failed</c> (row 0 has no priors, so it is checked for satisfiability
///   under the refinement). Partial overlap stays SAT and permitted
///   (first-match).</item>
/// </list>
/// </summary>
internal static class DecisionTableGenerator
{
    private const uint SolverTimeoutMs = 5000;

    /// <summary>
    /// Enumerate the decision-table VC obligations for <paramref name="module"/>
    /// without invoking Z3 — one coverage subject per encodable-or-refusing
    /// table, plus one reachability subject per row when the
    /// table's columns all encode. Column-type resolution is Z3-free (it walks
    /// the alias chain via <see cref="ModuleAnalysis"/>), so the subject set a
    /// discharge produces is fixed here.
    /// </summary>
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var decl in module.Declarations)
        {
            foreach (var root in CodeRoots(module, decl))
            {
                foreach (var site in TableSites.Collect(root.Node, root.Scope, analysis, root.InitialGuards))
                    CollectTable(sourceFile, analysis, site.Scope, root.ContextName, root.TargetFqn,
                        root.SyntacticExhaustiveness, site.Table, site.Guards, site.Lets, subjects);
            }
        }
        return subjects;
    }

    /// <summary>
    /// A lowered code position that can contain a <c>table</c>, paired with the
    /// value scope visible there (binding name → declared type) so columns type
    /// correctly, the short context name used in messages, and the VC target FQN.
    /// <see cref="SyntacticExhaustiveness"/> records whether the compiler's
    /// syntactic tier (<c>SemanticAnalyzer</c> Phase 6 →
    /// <c>TransitionAnalyzer.CheckTableExhaustiveness</c>) already runs boolean
    /// exhaustiveness on this root; it does for function / projection /
    /// shape / entity roots, but NOT for alias-check or transition roots, which
    /// therefore need this tier to supply boolean coverage too (#394 review).
    /// </summary>
    private readonly record struct CodeRoot(
        AstNode Node,
        IReadOnlyDictionary<string, string> Scope,
        string ContextName,
        string TargetFqn,
        bool SyntacticExhaustiveness,
        IReadOnlyList<PathGuard> InitialGuards);

    private static IEnumerable<CodeRoot> CodeRoots(ModuleDecl module, AstNode decl)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var scope = ParamScope(fn.Params);
                var target = $"{module.Name}.{fn.Name}";
                // A function's `check` preconditions gate its body: the body runs
                // only when every check passed, so a body table exhaustive under
                // the checks isn't a false gap over the excluded domain (:122).
                if (fn.Body is not null)
                    yield return new CodeRoot(fn.Body, scope, fn.Name, target, SyntacticExhaustiveness: true,
                        InitialGuards: AllChecksPassed(fn.Checks));
                // A function's emitted validator short-circuits on the first
                // failing check, so its checks sequence.
                foreach (var root in CheckRoots(fn.Checks, scope, fn.Name, target, syntactic: true, sequenced: true))
                    yield return root;
                break;
            }
            case ShapeDecl shape:
                foreach (var root in ShapeRoots(module, shape.Name, shape.Fields, shape.Checks, shape.Transitions))
                    yield return root;
                break;
            case EntityDecl entity:
                foreach (var root in ShapeRoots(module, entity.Name, entity.Fields, entity.Checks, entity.Transitions))
                    yield return root;
                break;
            case TypeAliasDecl alias:
            {
                // A refined alias's check ranges over `value`, typed by the base.
                // The syntactic tier does NOT run table exhaustiveness on alias
                // checks, so this tier owns boolean coverage there too.
                var scope = new Dictionary<string, string>(1) { ["value"] = alias.BaseType.Name };
                // A refined alias's `Create` short-circuits on the first failing
                // check, so its checks sequence (like a function's).
                foreach (var root in CheckRoots(alias.Checks, scope, alias.Name, $"{module.Name}.{alias.Name}",
                    syntactic: false, sequenced: true))
                    yield return root;
                break;
            }
            case ProjectionDecl proj:
            {
                var target = $"{module.Name}.{proj.Name}";
                // The implicit `state` accumulator is typed by the projection.
                var initScope = new Dictionary<string, string>(1) { ["state"] = proj.Name };
                // A projection `init` block and its `when` handlers have no `check`
                // preconditions — a handler runs on its event (the binding is the
                // precondition, carried in scope), init runs unconditionally — so
                // no entry guards to carry.
                yield return new CodeRoot(proj.InitBlock, initScope, proj.Name, target, SyntacticExhaustiveness: true,
                    InitialGuards: System.Array.Empty<PathGuard>());
                foreach (var handler in proj.Handlers)
                {
                    // Type the event binding OWNER-QUALIFIED (`Union.Variants.Variant`)
                    // so `evt.Amount` resolves via the owner-keyed variant index —
                    // otherwise a same-named variant in another visible union
                    // poisons the bare name and the payload un-types, Refusing an
                    // otherwise-encodable table (:156).
                    var scope = new Dictionary<string, string>(2)
                    {
                        ["state"] = proj.Name,
                        [handler.BindingName] = $"{proj.EventUnion.Name}.Variants.{handler.EventVariantName}",
                    };
                    yield return new CodeRoot(handler.Body, scope, proj.Name, target, SyntacticExhaustiveness: true,
                        InitialGuards: System.Array.Empty<PathGuard>());
                }
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> ShapeRoots(
        ModuleDecl module, string name, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock? transitions)
    {
        var target = $"{module.Name}.{name}";
        var fieldScope = FieldScope(fields);
        // A shape/entity's `Validate` evaluates EVERY invariant independently for
        // all inputs (accumulates errors), so its decl checks do NOT sequence —
        // each invariant's table is discharged over the full declared domain
        // (:188); sequencing them would mask a gap for inputs failing an earlier
        // invariant.
        foreach (var root in CheckRoots(checks, fieldScope, name, target, syntactic: true, sequenced: false))
            yield return root;

        // Transition arrows lower expression roots (guard/rejection checks and
        // `with`-update values) that the syntactic tier never runs table
        // exhaustiveness on — a table there would otherwise ship no VC (#394
        // review). The scope adds the transition entry's params to the fields.
        if (transitions is null) yield break;
        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
            foreach (var p in entry.Params)
                scope[p.Name] = p.Type.Name;
            foreach (var arrow in entry.Arrows)
            {
                // The arrow's own `check`s sequence like a function's: check_i is
                // evaluated under earlier checks passed; its rejects payload under
                // (earlier passed ∧ ¬check_i); and the TARGET payload + with-updates
                // run only when EVERY arrow check passed (the transition succeeds).
                // Carry those as entry preconditions so a table there isn't a false
                // gap over the excluded domain (:217, extends round-12 roots).
                var arrowPassed = new List<PathGuard>();
                foreach (var check in arrow.Checks)
                {
                    yield return new CodeRoot(check.Condition, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed));
                    var rej = new List<PathGuard>(arrowPassed) { new PathGuard(check.Condition, Negated: true) };
                    yield return new CodeRoot(check.RejectsExpr, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: rej);
                    arrowPassed.Add(new PathGuard(check.Condition, Negated: false));
                }
                // The target new-state is a postfix expression (ParseTransitionTarget),
                // so a payload-carrying target (`Active => Closed(table (amount) {…})`)
                // lowers an executable table in the payload — root it so a gap /
                // dead row there is caught, not silently shipped (#394 review).
                yield return new CodeRoot(arrow.TargetVariant, scope, name, target, SyntacticExhaustiveness: false,
                    InitialGuards: new List<PathGuard>(arrowPassed));
                foreach (var update in arrow.WithUpdates)
                    yield return new CodeRoot(update.Value, scope, name, target, SyntacticExhaustiveness: false,
                        InitialGuards: new List<PathGuard>(arrowPassed));
            }
        }
    }

    // Yield a check-block's condition and rejects-payload roots with their ENTRY
    // PRECONDITIONS carried as initial guards. Whether earlier checks gate a later
    // one depends on the owner's runtime semantics:
    //   * SEQUENCED (function `Create`/body, type-alias `Create`) — the emitted
    //     validator SHORT-CIRCUITS: `if (!check_i) return/throw` — so check_i is
    //     evaluated only under "checks 1..i-1 passed", and its rejects payload
    //     under "(1..i-1 passed) ∧ ¬check_i" (FunctionEmitter / TypeEmitter).
    //   * INDEPENDENT (shape / entity `Validate`) — the emitted validator
    //     evaluates EVERY check for ALL inputs and accumulates errors
    //     (`foreach c: if (!c) errors.Add(…)`, ShapeEmitter / EntityEmitter), so
    //     a later invariant's table is discharged over the FULL declared domain
    //     — carrying earlier-check preconditions would OVER-narrow and MASK a gap
    //     for inputs that fail those earlier checks (a silent-pass, :188). Its
    //     rejects payload still runs only when THIS check failed (¬check_i).
    private static IEnumerable<CodeRoot> CheckRoots(
        IReadOnlyList<CheckClause> checks,
        IReadOnlyDictionary<string, string> scope,
        string contextName,
        string target,
        bool syntactic,
        bool sequenced)
    {
        var passed = new List<PathGuard>(); // conditions of the earlier checks (sequenced only)
        foreach (var check in checks)
        {
            var condGuards = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
            yield return new CodeRoot(check.Condition, scope, contextName, target, syntactic,
                InitialGuards: condGuards);
            var rej = sequenced ? new List<PathGuard>(passed) : new List<PathGuard>();
            rej.Add(new PathGuard(check.Condition, Negated: true));
            yield return new CodeRoot(check.RejectsExpr, scope, contextName, target, syntactic, InitialGuards: rej);
            if (sequenced) passed.Add(new PathGuard(check.Condition, Negated: false));
        }
    }

    // The "every check passed" precondition of a function body: the conjunction
    // of all the function's check conditions, as initial path guards.
    private static List<PathGuard> AllChecksPassed(IReadOnlyList<CheckClause> checks)
    {
        var guards = new List<PathGuard>(checks.Count);
        foreach (var c in checks)
            guards.Add(new PathGuard(c.Condition, Negated: false));
        return guards;
    }

    private static Dictionary<string, string> ParamScope(IReadOnlyList<ParamDecl> parameters)
    {
        var scope = new Dictionary<string, string>(parameters.Count, System.StringComparer.Ordinal);
        foreach (var p in parameters)
            scope[p.Name] = p.Type.Name;
        return scope;
    }

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDecl> fields)
    {
        var scope = new Dictionary<string, string>(fields.Count, System.StringComparer.Ordinal);
        foreach (var f in fields)
            scope[f.Name] = f.Type.Name;
        return scope;
    }

    private static void CollectTable(
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope,
        string context,
        string targetFqn,
        bool syntacticExhaustiveness,
        TableExpr table,
        IReadOnlyList<PathGuard> guards,
        IReadOnlyDictionary<string, AstNode> lets,
        List<ModuleVcSubject> subjects)
    {
        ModuleVcSubject Coverage() => new(
            EntryName: $"vc.table.coverage.{context}.{table.Location.Line}_{table.Location.Column}",
            SourceFile: sourceFile,
            Line: table.Location.Line,
            Column: table.Location.Column,
            TargetFunction: targetFqn,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeCoverage(s, analysis, scope, context, table, guards, lets, ctx.Diagnostics));

        // A row shadowed by an earlier all-wildcard row is dead syntactically —
        // the discharge is SMT-free (used where columns are unencodable but the
        // syntactic tier doesn't run: alias-check / transition roots).
        ModuleVcSubject PostWildcardUnreachableSubject(int rowIndex)
        {
            var row = table.Rows[rowIndex];
            return new ModuleVcSubject(
                EntryName: $"vc.table.reach.{context}.{row.Location.Line}_{row.Location.Column}",
                SourceFile: sourceFile,
                Line: row.Location.Line,
                Column: row.Location.Column,
                TargetFunction: targetFqn,
                Claim: ModuleVcClaim.DecisionTableReachability,
                Tier: VcTier.Fast,
                Discharge: (s, _) => PostWildcardUnreachable(s, context, rowIndex));
        }

        // Plan columns FIRST: a table with ANY unencodable column (union / enum
        // / date / unresolved) is owned by NOBODY — the syntactic boolean tier
        // only owns tables whose non-wildcard patterns are all boolean, so a
        // mixed variant+boolean table (e.g. `(Active, true)`) would otherwise
        // slip through every tier. Emit ONE coverage subject that Refuses
        // (honest "cannot certify"), never a silent skip; no reachability, since
        // the predicate can't be built.
        //
        // An all-wildcard catch-all row makes coverage TRIVIALLY total, so such
        // a table is certifiably total without SMT — Refusing it would falsely
        // claim coverage is uncertifiable. Refuse only a wildcard-less
        // unencodable table, whose totality genuinely can't be established here.
        if (PlanColumns(table, scope, analysis) is not { } columns)
        {
            var wildcardRow = FirstAllWildcardRowIndex(table);
            if (wildcardRow < 0)
            {
                subjects.Add(Coverage()); // discharge → Refused (unencodable columns)
            }
            else if (!syntacticExhaustiveness)
            {
                // Coverage is trivially total via the catch-all, but a row AFTER
                // it is dead under first-match — a purely SYNTACTIC fact needing
                // no SMT (the columns are unencodable). On a function / projection
                // / shape / entity root the syntactic TRULIC2013 tier already
                // flags this, so we stay silent there to avoid a double-report; on
                // an alias-check / transition root it does NOT run, so emit a
                // syntactic post-wildcard reachability result for each such row.
                for (var i = wildcardRow + 1; i < table.Rows.Count; i++)
                    subjects.Add(PostWildcardUnreachableSubject(i));
            }
            return;
        }

        // Every column encodes (numeric / string-hybrid / boolean). Suppress the
        // coverage subject ONLY for a PURELY-Boolean table on a root the
        // syntactic exhaustiveness tier already owns (so it isn't double-
        // reported). "Purely Boolean" is derived from the PLANNED COLUMN KINDS,
        // not pattern shape: a mixed table whose numeric/string dimension is only
        // `_`-matched still carries an encodable non-Bool column the solver must
        // check, so it MUST get a coverage subject even with no numeric literal
        // pattern (#394 review — else its `flag = false` slice silent-passes).
        var booleanOnly = true;
        foreach (var c in columns)
            if (c.Kind != ColKind.Bool) { booleanOnly = false; break; }
        if (!(booleanOnly && syntacticExhaustiveness))
            subjects.Add(Coverage());

        // Reachability subjects — one per row (row 0 included: under a refinement
        // the first row can be dead over the refined domain with no prior row to
        // shadow it).
        //
        // A row AFTER an all-wildcard `(_)` catch-all is dead by first-match
        // SYNTACTICALLY — independent of whether its columns / refinements model.
        // If its SMT reachability would Refuse (an unmodellable column refinement
        // or guard), the dead row silent-passes on a root the syntactic tier
        // doesn't own (alias-check / transition). Emit the SMT-free post-wildcard
        // result for those rows instead — the encodable-column analog of the
        // unencodable-path floor above (:257 / :334). On a syntacticExhaustiveness
        // root the TRULIC2013 tier owns the dead-after-catch-all fact, so stay
        // SMT-only there (no double-report).
        var postWildcardFloor = syntacticExhaustiveness ? -1 : FirstAllWildcardRowIndex(table);
        for (var i = 0; i < table.Rows.Count; i++)
        {
            if (postWildcardFloor >= 0 && i > postWildcardFloor)
            {
                subjects.Add(PostWildcardUnreachableSubject(i));
                continue;
            }
            var rowIndex = i;
            var row = table.Rows[i];
            subjects.Add(new ModuleVcSubject(
                EntryName: $"vc.table.reach.{context}.{row.Location.Line}_{row.Location.Column}",
                SourceFile: sourceFile,
                Line: row.Location.Line,
                Column: row.Location.Column,
                TargetFunction: targetFqn,
                Claim: ModuleVcClaim.DecisionTableReachability,
                Tier: VcTier.Fast,
                Discharge: (s, ctx) => DischargeReachability(s, analysis, scope, context, table, rowIndex, guards, lets, ctx.Diagnostics)));
        }
    }

    // ------------------------------------------------------------------
    // Coverage
    // ------------------------------------------------------------------

    private static VerificationResult DischargeCoverage(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope,
        string context,
        TableExpr table,
        IReadOnlyList<PathGuard> guards,
        IReadOnlyDictionary<string, AstNode> lets,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, scope, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");

            // An all-wildcard catch-all row makes ¬(⋁ rows) UNSAT regardless of
            // how the columns encode — coverage is trivially total. Certify it
            // before any per-kind handling (in particular before mixed
            // Boolean+numeric handling), so a provably-total table is never
            // Refused for its column mix.
            if (HasAllWildcardRow(table))
                return Verified(subject, ModuleVcClaim.DecisionTableCoverage);

            var boolCount = 0;
            foreach (var c in columns)
                if (c.Kind == ColKind.Bool) boolCount++;

            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns);
            var coverage = enc.Coverage(table, columns);

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);

            // Collect the full asserted set once — the refined domain (inherited
            // alias checks) and the reachable path (enclosing if-branch / arm /
            // row / precondition guards) — so the coverage check and the
            // bounded-vs-open classification reason over the SAME constraints.
            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            // Capture the encoder's accumulated non-negativity / domain axioms
            // (e.g. `items.length >= 0`) AFTER all encoding, so both the solver and
            // the boundedness region reason over them (:471).
            enc.CollectDomainAxioms(constraints);
            foreach (var c in constraints) solver.Assert(c);

            // A purely-Boolean table is a FINITE domain: no bounded-vs-open
            // classification, a gap is simply a missing combination (Failed). This
            // path is only reached for roots the syntactic tier doesn't cover
            // (alias-check / transition), so there is no double-report.
            if (boolCount == columns.Count)
            {
                solver.Assert(ctx.MkNot(coverage));
                return solver.Check() switch
                {
                    Status.UNSATISFIABLE => Verified(subject, ModuleVcClaim.DecisionTableCoverage),
                    Status.SATISFIABLE => BooleanGap(subject, Encoding.WitnessFrom(solver.Model, columns), context),
                    _ => SolverUnknownResult(subject, ModuleVcClaim.DecisionTableCoverage, solver,
                        "decision-table coverage"),
                };
            }

            var negCoverage = ctx.MkNot(coverage);
            solver.Assert(negCoverage);
            switch (solver.Check())
            {
                case Status.UNSATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                case Status.SATISFIABLE:
                {
                    // The gap point is the SAT model; classify bounded-vs-open by
                    // optimizing over the SAME asserted set (region = constraints ∧
                    // ¬coverage), not a harvested threshold mirror.
                    var witness = Encoding.WitnessFrom(solver.Model, columns);
                    var region = new List<BoolExpr>(constraints) { negCoverage };
                    return ClassifyGap(subject, ctx, region, columns, witness, context);
                }
                default:
                    return SolverUnknownResult(subject, ModuleVcClaim.DecisionTableCoverage, solver,
                        "decision-table coverage");
            }
        }
        catch (EncoderUnknownException ex)
        {
            return Refused(subject, ModuleVcClaim.DecisionTableCoverage,
                VerificationFailureReason.RefusedOperator,
                $"refused by decision-table encoder: {ex.Message}");
        }
        catch (System.Exception ex)
        {
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "decision-table coverage", subject.TargetFunction, ex.Message, table.Location));
            return EncoderError(subject, ModuleVcClaim.DecisionTableCoverage, ex.Message);
        }
    }

    /// <summary>
    /// Classify a confirmed coverage gap (¬coverage SAT under the full asserted
    /// set) as a BOUNDED hole (Failed) or an OPEN uncovered tail (Refused) by
    /// asking the SOLVER about that same asserted set — not a hand-maintained
    /// threshold mirror. The gap region (<paramref name="region"/> = refinements ∧
    /// inherited checks ∧ path guards ∧ arm/row exclusions ∧ preconditions ∧
    /// ¬coverage) is loaded into a Z3 <see cref="Optimize"/>, and each ENCODED
    /// numeric / string-hybrid column const is maximized AND minimized over it.
    /// If every such column is bounded above AND below (finite optima) the hole is
    /// a bounded box ⇒ Failed with the witness; if ANY column is unbounded
    /// (Optimize reports ±∞) the uncovered region is open in that dimension ⇒
    /// Refused. Boolean columns are a finite dimension and can never open a region,
    /// so they are skipped. This automatically accounts for EVERYTHING asserted (a
    /// refinement <c>value + 100 &gt;= 0</c>, a guard <c>x &lt;= 10</c>, a string
    /// guard binding an id to one value, an arm exclusion, a precondition) — no
    /// harvest, no affine normalization, no string/affine special cases.
    /// </summary>
    private static VerificationResult ClassifyGap(
        ModuleVcSubject subject,
        Context ctx,
        IReadOnlyList<BoolExpr> region,
        IReadOnlyList<Column> columns,
        (WitnessModel Model, string Rendered) witness,
        string context)
    {
        var boundedness = GapBoundedness.Bounded;
        foreach (var c in columns)
        {
            if (c.Kind == ColKind.Bool) continue; // finite — can never open a region
            var lhs = (ArithExpr)c.Const!;
            var above = ColumnBoundedness(ctx, region, lhs, maximize: true);
            if (above != GapBoundedness.Bounded) { boundedness = above; break; }
            var below = ColumnBoundedness(ctx, region, lhs, maximize: false);
            if (below != GapBoundedness.Bounded) { boundedness = below; break; }
        }
        return ClassifyGapBoundedness(boundedness, subject, witness, context);
    }

    /// <summary>Whether the gap region is BOUNDED, OPEN (unbounded), or UNDECIDED
    /// in one direction of one encoded column, via a Z3 <see cref="Optimize"/>
    /// over the whole asserted region.</summary>
    private static GapBoundedness ColumnBoundedness(
        Context ctx, IReadOnlyList<BoolExpr> region, ArithExpr col, bool maximize)
    {
        using var opt = ctx.MkOptimize();
        SetTimeout(ctx, opt);
        foreach (var c in region) opt.Assert(c);
        var handle = maximize ? opt.MkMaximize(col) : opt.MkMinimize(col);
        var status = opt.Check();
        // The region is non-empty (the gap was already found SAT), so Check is
        // SATISFIABLE unless the optimizer gives up → UNKNOWN (undecided).
        if (status == Status.UNKNOWN) return GapBoundedness.Undecided;
        var bound = maximize ? handle.Upper : handle.Lower;
        return IsInfinite(bound) ? GapBoundedness.Open : GapBoundedness.Bounded;
    }

    // Z3 Optimize reports an unbounded optimum with the infinity token `oo` (as
    // `oo`, `-oo`, or a compound like `(* (- 1) oo)`); a finite optimum — even at
    // a strict bound — is a numeral / epsilon term that never contains it. Match
    // `oo` as a WHOLE token (delimited by non-alphanumerics or the ends), not a
    // loose substring, so a hypothetical finite rendering that merely embeds the
    // letters can't be misread — while still catching every negated / compound
    // infinity form, keeping the classifier conservative toward Open/Refused and
    // never a false bounded Failed.
    private static bool IsInfinite(Expr bound)
    {
        var s = bound.ToString();
        for (var i = s.IndexOf("oo", System.StringComparison.Ordinal); i >= 0;
             i = s.IndexOf("oo", i + 1, System.StringComparison.Ordinal))
        {
            var beforeOk = i == 0 || !char.IsLetterOrDigit(s[i - 1]);
            var afterOk = i + 2 >= s.Length || !char.IsLetterOrDigit(s[i + 2]);
            if (beforeOk && afterOk) return true;
        }
        return false;
    }

    internal enum GapBoundedness { Bounded, Open, Undecided }

    /// <summary>
    /// Map the bounded-vs-open classification of a confirmed gap to a verdict.
    /// BOUNDED ⇒ <c>Failed</c> (<c>TableCoverageGap</c>) + witness; OPEN ⇒
    /// <c>Refused</c> (<c>TableDomainOpen</c>, add a wildcard); UNDECIDED (the
    /// boundedness Optimize returned UNKNOWN — defensive, shouldn't occur in
    /// LIA/LRA) ⇒ <c>Unverified</c> — an undecided classification must never
    /// assert a build-breaking Failed (:453). Internal so the mapping is pinned.
    /// </summary>
    internal static VerificationResult ClassifyGapBoundedness(
        GapBoundedness boundedness,
        ModuleVcSubject subject,
        (WitnessModel Model, string Rendered) witness,
        string context) =>
        boundedness switch
        {
            GapBoundedness.Open => Refused(subject, ModuleVcClaim.DecisionTableCoverage,
                VerificationFailureReason.TableDomainOpen,
                $"decision table in `{context}` has an open (unbounded) uncovered domain; " +
                "add a wildcard (_) catch-all row or bound the domain (TRULIC2014)"),
            GapBoundedness.Undecided => new VerificationResult(
                EntryName: subject.EntryName,
                SourceFile: subject.SourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Unverified,
                Message: $"decision-table coverage bounded-vs-open classification for `{context}` " +
                    "was undecided: the boundedness optimizer returned unknown",
                TargetFunction: subject.TargetFunction,
                Claim: ModuleVcClaim.DecisionTableCoverage,
                Reason: VerificationFailureReason.SolverIncomplete,
                Tier: VcTier.Fast),
            // BOUNDED — the only case that Fails.
            _ => CoverageGapFailed(subject, witness, context),
        };

    /// <summary>A conclusively bounded coverage hole: <c>Failed</c> with the
    /// uncovered witness (shared by the tail-UNSAT and no-unbounded-dimension
    /// paths).</summary>
    private static VerificationResult CoverageGapFailed(
        ModuleVcSubject subject, (WitnessModel Model, string Rendered) witness, string context) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: $"decision table in `{context}` is not exhaustive: no row matches {witness.Rendered}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Reason: VerificationFailureReason.TableCoverageGap,
            Witness: witness.Model,
            Tier: VcTier.Fast);

    /// <summary>A purely-Boolean table's coverage gap: a finite domain, so a
    /// missing combination is simply Failed (no bounded-vs-open probe).</summary>
    private static VerificationResult BooleanGap(
        ModuleVcSubject subject, (WitnessModel Model, string Rendered) witness, string context) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: $"decision table in `{context}` is not exhaustive: no row matches {witness.Rendered}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Reason: VerificationFailureReason.TableCoverageGap,
            Witness: witness.Model,
            Tier: VcTier.Fast);

    // ------------------------------------------------------------------
    // Reachability
    // ------------------------------------------------------------------

    private static VerificationResult DischargeReachability(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope,
        string context,
        TableExpr table,
        int rowIndex,
        IReadOnlyList<PathGuard> guards,
        IReadOnlyDictionary<string, AstNode> lets,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, scope, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");
            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns);

            var row = enc.RowConstraint(table.Rows[rowIndex], columns);
            // The prior-row count is known (= rowIndex), so build the exact-size
            // array directly rather than a resizable list + ToArray (:645).
            var priors = new BoolExpr[rowIndex];
            for (var k = 0; k < rowIndex; k++)
                priors[k] = enc.RowConstraint(table.Rows[k], columns);
            // Row 0 has no priors: nothing shadows it, so it is reachable iff
            // it is satisfiable at all under the refinement.
            var prior = priors.Length switch
            {
                0 => ctx.MkFalse(),
                1 => priors[0],
                _ => ctx.MkOr(priors),
            };

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);
            // A row shadowed only over values the refined type excludes is
            // genuinely dead; a row reachable only for in-domain values must
            // stay reachable — so reachability discharges over the refined
            // domain AND the reachable if-branch path.
            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            // Capture the encoder's accumulated non-negativity / domain axioms
            // (e.g. `items.length >= 0`) AFTER all encoding, so both the solver and
            // the boundedness region reason over them (:471).
            enc.CollectDomainAxioms(constraints);
            foreach (var c in constraints) solver.Assert(c);
            solver.Assert(row);
            solver.Assert(ctx.MkNot(prior));
            var status = solver.Check();

            switch (status)
            {
                case Status.SATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableReachability);
                case Status.UNSATISFIABLE:
                    return new VerificationResult(
                        EntryName: subject.EntryName,
                        SourceFile: subject.SourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: rowIndex == 0
                            // Row 0 has no priors to shadow it: it is dead only
                            // because its own patterns can't be satisfied under
                            // the column refinements.
                            ? $"decision-table row 1 in `{context}` is unreachable: its patterns are " +
                              "unsatisfiable under the column refinements (no input can reach it)"
                            : $"decision-table row {rowIndex + 1} in `{context}` is unreachable: " +
                              "earlier rows already match every input it would (first-match shadowing)",
                        TargetFunction: subject.TargetFunction,
                        Claim: ModuleVcClaim.DecisionTableReachability,
                        Reason: VerificationFailureReason.TableRowUnreachable,
                        Tier: VcTier.Fast);
                default:
                    return SolverUnknownResult(subject, ModuleVcClaim.DecisionTableReachability, solver,
                        "decision-table reachability");
            }
        }
        catch (EncoderUnknownException ex)
        {
            return Refused(subject, ModuleVcClaim.DecisionTableReachability,
                VerificationFailureReason.RefusedOperator,
                $"refused by decision-table encoder: {ex.Message}");
        }
        catch (System.Exception ex)
        {
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "decision-table reachability", subject.TargetFunction, ex.Message,
                table.Rows[rowIndex].Location));
            return EncoderError(subject, ModuleVcClaim.DecisionTableReachability, ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // Column planning
    // ------------------------------------------------------------------

    private enum ColKind { Int, Real, StringHybrid, Bool }

    private sealed class Column
    {
        public Column(int index, string label, ColKind kind, string declaredType)
        {
            Index = index;
            Label = label;
            Kind = kind;
            DeclaredType = declaredType;
        }

        public int Index { get; }
        public string Label { get; }
        public ColKind Kind { get; }

        // Declared (possibly refined-alias) type name, for inherited checks.
        public string DeclaredType { get; }

        // Bound at encoding time.
        public Expr? Const { get; set; }

        // String-literal → id assignment (StringHybrid only), and the reverse
        // for witness rendering. Mutable references so columns that share one
        // const (duplicate inputs, `table (zip, zip)`) also share the interner —
        // otherwise the same string could map to different ids per column and
        // the shared const would falsely equate distinct literals.
        public Dictionary<string, int> StringIds { get; private set; } = new(System.StringComparer.Ordinal);
        public Dictionary<int, string> StringById { get; private set; } = new();

        public int StringId(string raw)
        {
            if (StringIds.TryGetValue(raw, out var id)) return id;
            id = StringIds.Count;
            StringIds[raw] = id;
            StringById[id] = raw;
            return id;
        }

        /// <summary>Share another column's const and string interner (a duplicate
        /// input binds to the same value, so its literals and ids are one
        /// variable's).</summary>
        public void ShareWith(Column other)
        {
            Const = other.Const;
            StringIds = other.StringIds;
            StringById = other.StringById;
        }
    }

    /// <summary>
    /// Resolve every column of <paramref name="table"/> to an encodable
    /// <see cref="Column"/> (Integer/Money → Int, Decimal → Real, String →
    /// hybrid int-id, Boolean → Bool), or return <c>null</c> when any column's
    /// type is unresolvable or maps to a non-encodable sort (union, enum, shape,
    /// date, …). Z3-free.
    /// </summary>
    private static List<Column>? PlanColumns(
        TableExpr table, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        // A row with the wrong arity is malformed AST — refuse the table.
        foreach (var row in table.Rows)
        {
            if (row.Patterns.Count != table.InputVars.Count) return null;
        }

        var columns = new List<Column>(table.InputVars.Count);
        for (var j = 0; j < table.InputVars.Count; j++)
        {
            var input = table.InputVars[j];
            var (declaredType, label) = ResolveColumn(input, scope, analysis);
            if (declaredType is null) return null;
            var baseType = analysis.ResolveBaseTypeName(declaredType);
            var kind = ClassifyColumn(baseType);
            if (kind is null) return null;
            columns.Add(new Column(j, label, kind.Value, declaredType));
        }
        return columns;
    }

    /// <summary>
    /// Resolve a table input variable to its declared type name, seeing through
    /// the <c>.Value</c> access the code-gen rewriter inserts to unwrap a
    /// constrained alias into its primitive (so a refined column still carries
    /// its declared alias name for inherited-check assertion). Returns
    /// <c>(null, …)</c> when the column isn't a resolvable binding / member.
    /// </summary>
    private static (string? DeclaredType, string Label) ResolveColumn(
        AstNode input, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var node = PeelValueAccess(input, scope, analysis);
        return (ResolveDeclaredType(node, scope, analysis), DescribeInput(node));
    }

    /// <summary>
    /// See through the <c>.Value</c> access the code-gen rewriter inserts to
    /// unwrap a refined alias into its primitive — but ONLY that. A refined
    /// alias is a fieldless primitive wrapper, so a <c>.Value</c> whose object
    /// resolves to a refined-alias type must be the rewriter's unwrap; a
    /// <c>.Value</c> whose object is a shape / entity / union variant is a real
    /// declared field (e.g. our dogfooded <c>Recognized(Value: ConfigSeverity)</c>)
    /// and is kept. An unresolvable object is left unpeeled — the column then
    /// resolves null and the table Refuses honestly rather than mis-typing.
    /// </summary>
    // Rewrite a transition arrow check / payload expression's `self.<field>`
    // references (the UfcsRewriter's code-gen vocabulary) back to the bare field
    // name the transition root scope + table columns use, so an arrow
    // `check self.Balance >= 0` narrows a `table (Balance)` column (:209). The
    // rewriter wraps ONLY field references as `self.<field>`, so any `self.X` is a
    // field — strip it unconditionally. Recurses the boolean / arithmetic /
    // projection forms a `check` condition or rejects payload can take.
    private static AstNode StripSelfFieldRefs(AstNode node)
    {
        switch (node)
        {
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } m:
                return new IdentifierExpr(m.MemberName, m.Location);
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2 && q.Parts[0] == "self":
            {
                if (q.Parts.Count == 2) return new IdentifierExpr(q.Parts[1], q.Location);
                var parts = new List<string>(q.Parts.Count - 1);
                for (var i = 1; i < q.Parts.Count; i++) parts.Add(q.Parts[i]);
                return new QualifiedIdentifierExpr(parts, q.Location);
            }
            case BinaryExpr b:
                return b with { Left = StripSelfFieldRefs(b.Left), Right = StripSelfFieldRefs(b.Right) };
            case UnaryExpr u:
                return u with { Operand = StripSelfFieldRefs(u.Operand) };
            case IfExpr ife:
                return ife with
                {
                    Condition = StripSelfFieldRefs(ife.Condition),
                    ThenBranch = StripSelfFieldRefs(ife.ThenBranch),
                    ElseBranch = StripSelfFieldRefs(ife.ElseBranch),
                };
            case MemberAccessExpr m2:
                return m2 with { Object = StripSelfFieldRefs(m2.Object) };
            case IndexExpr ix:
                return ix with { Collection = StripSelfFieldRefs(ix.Collection), Index = StripSelfFieldRefs(ix.Index) };
            case RoundedDivisionExpr rde:
                return rde with
                {
                    Left = StripSelfFieldRefs(rde.Left),
                    Right = StripSelfFieldRefs(rde.Right),
                    Increment = rde.Increment is null ? null : StripSelfFieldRefs(rde.Increment),
                };
            case CallExpr c:
            {
                var args = new List<AstNode>(c.Arguments.Count);
                foreach (var a in c.Arguments) args.Add(StripSelfFieldRefs(a));
                return c with { Target = StripSelfFieldRefs(c.Target), Arguments = args };
            }
            default:
                return node;
        }
    }

    private static AstNode PeelValueAccess(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        // A `with`-update value the rewriter touched carries a table input as
        // `self.<field>`; normalize it to the bare field so the column matches the
        // transition scope (and the normalized arrow-check guards). Guarded on
        // `self` not being a real binding, so a genuine value named `self` is left
        // alone (the rewriter's synthetic handle never appears in scope).
        if (node is MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } selfField
            && !scope.ContainsKey("self"))
        {
            node = new IdentifierExpr(selfField.MemberName, selfField.Location);
        }
        while (node is MemberAccessExpr { MemberName: "Value" } m)
        {
            var objType = ResolveDeclaredType(m.Object, scope, analysis);
            if (objType is not null && analysis.ResolveBaseTypeName(objType) != objType)
                node = m.Object; // refined-alias unwrap inserted by the rewriter
            else
                break; // a real `.Value` field (or unresolvable) — keep it
        }
        return node;
    }

    private static string? ResolveDeclaredType(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var t) ? t : null;
            case MemberAccessExpr m:
            {
                var objType = ResolveDeclaredType(m.Object, scope, analysis);
                return objType is null ? null : ResolveMember(objType, m.MemberName, analysis);
            }
            case QualifiedIdentifierExpr q when q.Parts.Count >= 1:
            {
                if (!scope.TryGetValue(q.Parts[0], out var cur)) return null;
                for (var i = 1; i < q.Parts.Count; i++)
                {
                    var next = ResolveMember(cur, q.Parts[i], analysis);
                    if (next is null) return null;
                    cur = next;
                }
                return cur;
            }
            case BinaryExpr { Operator: "+" or "-" or "*" } b:
            {
                // A numeric arithmetic result has the BASE primitive of its
                // operands, never a refined alias — `+ - *` do NOT preserve a
                // refinement (`x - 5` over `x: PositiveInt` can be ≤ 0). Resolving
                // to the base (Integer / Decimal) types a `let s = x + 1` column so
                // the solver-side `s == x + 1` equality can narrow it, WITHOUT
                // falsely inheriting the operand's `value > 0` check. Trulic WIDENS
                // to Decimal when EITHER operand is Decimal/Money (mirroring
                // NumericNarrowingAnalyzer), so `i + d` is Decimal — its column
                // const is Real, matching `encode(i + d)` so the defining equality
                // asserts instead of being skipped on a sort mismatch (:909).
                var leftBase = BaseTypeOf(b.Left, scope, analysis);
                var rightBase = BaseTypeOf(b.Right, scope, analysis);
                if (IsRealBase(leftBase)) return leftBase;
                if (IsRealBase(rightBase)) return rightBase;
                return leftBase ?? rightBase;
            }
            case UnaryExpr { Operator: "-" } neg:
                // Unary negation preserves the operand's numeric BASE (Integer /
                // Decimal) but not a refinement (`-x` over `PositiveInt` can be ≤ 0),
                // so resolve to the base. The encoder encodes unary minus, so a
                // `let n = -x` column's `n == -x` equality asserts and the table
                // discharges instead of Refusing an untyped column (:979). Plain `/`
                // and `rounded` division are intentionally NOT typed here: the SMT
                // encoder cannot encode them, so their column's defining equality
                // can't be asserted and the table Refuses honestly (four-state)
                // rather than discharge over a free value disconnected from `x / y`.
                return BaseTypeOf(neg.Operand, scope, analysis);
            case LiteralExpr lit:
                // A `let`-column bound to a literal (`let x = 42; table (x)`) types by
                // the literal's kind so the column encodes and its `x == 42` equality
                // asserts, instead of an untyped column being Refused (:965). A String
                // literal types the id-hybrid column; the encoder can't equate a raw
                // String literal (no String sort), so that column Refuses via the
                // encode-or-refuse gate — the same honest outcome as before, never a
                // silent pass.
                return lit.Kind switch
                {
                    LiteralKind.Integer => "Integer",
                    LiteralKind.Decimal => "Decimal",
                    LiteralKind.Boolean => "Boolean",
                    LiteralKind.String => "String",
                    _ => null,
                };
            default:
                return null;
        }
    }

    private static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var t = ResolveDeclaredType(node, scope, analysis);
        return t is null ? null : analysis.ResolveBaseTypeName(t);
    }

    // Whether a base primitive type name maps to the Z3 Real sort (Decimal /
    // Money), so arithmetic widening picks it over an Integer operand.
    private static bool IsRealBase(string? baseType) =>
        baseType is not null && ClassifyColumn(baseType) == ColKind.Real;

    /// <summary>
    /// Resolve a member of <paramref name="objType"/>. An owner-qualified variant
    /// type <c>Union.Variants.Variant</c> (a projection handler's event binding,
    /// or a rewriter-qualified subject) resolves its payload field via the
    /// owner-keyed variant index, bypassing the bare-name poison a same-named
    /// variant in another visible union would cause (:156). Anything else uses the
    /// aggregate <c>(type, member)</c> index (shape/entity fields, and
    /// non-colliding variant payloads).
    /// </summary>
    private static string? ResolveMember(string objType, string member, ModuleAnalysis analysis)
    {
        var parts = objType.Split('.');
        if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
            return analysis.VariantNamedFieldTypeName(parts[parts.Length - 3], parts[parts.Length - 1], member);
        return analysis.MemberDeclaredTypeName(objType, member);
    }

    private static string DescribeInput(AstNode input) => input switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        MemberAccessExpr m => $"{DescribeInput(m.Object)}.{m.MemberName}",
        _ => "column",
    };

    private static ColKind? ClassifyColumn(string baseType) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(baseType) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ColKind.Int,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ColKind.Real,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => ColKind.Bool,
            SmtEncodingPolicy.SmtSort.Variants.Uninterpreted when baseType == "String" => ColKind.StringHybrid,
            _ => null,
        };

    /// <summary>Whether some row is a genuine (correct-arity) all-wildcard
    /// catch-all — coverage is then trivially total. Used both at collection (an
    /// unencodable table with such a catch-all needs no Refused coverage row) and
    /// at discharge (an encodable table short-circuits to Verified before any
    /// per-kind handling). A wrong-arity all-wildcard row is malformed, not a
    /// catch-all, so a malformed table without a valid catch-all still Refuses
    /// (:867 / :288).</summary>
    private static bool HasAllWildcardRow(TableExpr table) =>
        FirstAllWildcardRowIndex(table) >= 0;

    /// <summary>Index of the first row that is a genuine all-wildcard catch-all —
    /// its pattern count EQUALS the table's column count AND every pattern is a
    /// wildcard — so coverage is trivially total and rows after it are dead under
    /// first-match; or -1 if none.
    /// <para>Used in BOTH the unencodable-column branch (via
    /// <see cref="HasAllWildcardRow"/> and the syntactic post-wildcard floor
    /// there) AND the encodable post-wildcard reachability floor (:334). The
    /// arity check is load-bearing: a WRONG-ARITY row (pattern count ≠ column
    /// count) is malformed AST, not a catch-all — recognizing a fake catch-all
    /// (e.g. a 1-pattern <c>(_)</c> in a 2-column table) would wrongly certify a
    /// malformed table as total and SUPPRESS the Refused coverage subject
    /// <see cref="PlanColumns"/> demands (which returns null for any wrong-arity
    /// row). This matches <see cref="PlanColumns"/>: skip wrong-arity rows as
    /// malformed. It subsumes the 0-pattern skip (0 ≠ N for a multi-column table)
    /// and stays correct for a genuine 0-arity table (0 == 0) — whose <c>()</c>
    /// catch-all is handled here (correct arity) and whose duplicate is pinned by
    /// <c>ZeroArityTable_DuplicateCatchAllRow_IsFlaggedUnreachable</c>.</para></summary>
    private static int FirstAllWildcardRowIndex(TableExpr table)
    {
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            // A genuine catch-all matches every column: wrong arity is malformed,
            // not a catch-all (align with PlanColumns → Refuse, :867 / :288).
            if (row.Patterns.Count != table.InputVars.Count) continue;
            var allWild = true;
            foreach (var p in row.Patterns)
            {
                if (!IsWildcard(p)) { allWild = false; break; }
            }
            if (allWild) return i;
        }
        return -1;
    }

    // ------------------------------------------------------------------
    // Z3 encoding of columns / patterns / rows
    // ------------------------------------------------------------------

    private sealed class Encoding
    {
        private readonly Context _ctx;
        private readonly ModuleAnalysis _analysis;
        private readonly SmtExprEncoder _encoder;
        private readonly Dictionary<string, Expr> _empty = new();

        public Encoding(Context ctx, ModuleAnalysis analysis)
        {
            _ctx = ctx;
            _analysis = analysis;
            // The encoder's projection range must resolve the SAME field types the
            // column planner does, or `encode(evt.Amount)` and the column const
            // disagree on sort and the defining let-equality is dropped. Bare
            // `MemberBaseTypeName` can't read the owner-qualified `Union.Variants.
            // Variant` type string the generator gives a projection-handler event
            // binding, so a variant field like `Bumped(Amount: Integer)` fell to the
            // name heuristic (`Amount` → Real) and mismatched the Int column. Resolve
            // the variant-qualified form via the owner-keyed index (mirroring
            // `ResolveMember`) and delegate everything else unchanged, so numeric
            // projection columns keep their equality (and don't spuriously Refuse via
            // the column encode-or-refuse gate below).
            _encoder = new SmtExprEncoder(ctx, fallback: null, (declaringType, member) =>
            {
                var parts = declaringType.Split('.');
                if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
                {
                    var vt = analysis.VariantNamedFieldTypeName(parts[parts.Length - 3], parts[parts.Length - 1], member);
                    return vt is null ? null : (analysis.ResolveBaseTypeName(vt) ?? vt);
                }
                return analysis.MemberBaseTypeName(declaringType, member);
            });
        }

        public void Bind(IReadOnlyList<Column> columns)
        {
            // Columns that resolve to the SAME input identity (`table (x, x)`,
            // syntactically-identical inputs) share ONE const, so a row like
            // `(< 0, >= 0)` is correctly unsatisfiable (no single x is both)
            // rather than treated as two independent dimensions. Keyed by the
            // resolved input label (identifier name / member path).
            var byInput = new Dictionary<string, Column>(System.StringComparer.Ordinal);
            foreach (var c in columns)
            {
                if (byInput.TryGetValue(c.Label, out var prior))
                {
                    c.ShareWith(prior);
                    continue;
                }
                var sort = c.Kind switch
                {
                    ColKind.Int => (Sort)_ctx.IntSort,
                    ColKind.Real => _ctx.RealSort,
                    ColKind.Bool => _ctx.BoolSort,
                    // A String column rides on an unbounded integer whose named
                    // points are the distinct string literals.
                    _ => _ctx.IntSort,
                };
                c.Const = _ctx.MkConst($"__col{c.Index}", sort);
                byInput[c.Label] = c;
            }
        }

        /// <summary>
        /// Collect each column's inherited refined-alias <c>check</c> clauses,
        /// bound to that column's const, so the discharge ranges over the refined
        /// domain. Numeric columns encode through the shared arithmetic encoder;
        /// String-hybrid columns encode <em>equality / membership</em> refinements
        /// against the literal-id map (<c>value == "lit"</c> ⇒ <c>col == id("lit")</c>),
        /// so a singleton alias (<c>check value == "local"</c>) is total over its
        /// one literal and a row outside it is dead — never a silent drop. A string
        /// refinement the hybrid genuinely cannot model (length / format / ordering
        /// on the abstract string) throws <see cref="EncoderUnknownException"/> so
        /// the discharge REFUSES rather than silently ignore a constraint (four-state
        /// contract). Appended to <paramref name="into"/>, which the caller asserts
        /// onto the solver AND (for coverage) the boundedness Optimize.
        /// </summary>
        public void CollectRefinements(IReadOnlyList<Column> columns, List<BoolExpr> into)
        {
            foreach (var c in columns)
            {
                var env = new Dictionary<string, Expr> { ["value"] = c.Const! };
                foreach (var clause in _analysis.CollectInheritedChecks(c.DeclaredType))
                {
                    into.Add(c.Kind == ColKind.StringHybrid
                        // Equality/membership against the shared literal-id interner
                        // (a refinement literal and a row literal map to the SAME
                        // id); an unmodellable check refuses honestly.
                        ? EncodeStringRefinement(clause.Condition, c)
                        : _encoder.EncodeBool(clause.Condition, env));
                }
            }
        }

        /// <summary>
        /// Append the universally-true domain facts the encoder accumulated while
        /// building the rows / refinements / guards / let-equalities — chiefly the
        /// non-negativity of a heuristic size projection (<c>items.length &gt;=
        /// 0</c>, #500). Without them Z3 could make <c>items.length</c> negative and
        /// treat an unreachable <c>length &lt; 0</c> branch as reachable, reporting
        /// a bounded gap / dead row that can't occur at runtime (:471). Call AFTER
        /// all other encoding so every accumulated axiom is captured, and assert the
        /// result into the solver AND the boundedness region.
        /// </summary>
        public void CollectDomainAxioms(List<BoolExpr> into)
        {
            foreach (var axiom in _encoder.DomainAxioms)
                into.Add(axiom);
        }

        // Encode a String-hybrid column's inherited refinement over the literal-id
        // map: conjunction/disjunction/negation of `value == "lit"` / `value !=
        // "lit"` comparisons. Any other shape (ordering `<`/`>`, a length/format
        // projection, a non-literal operand) is not modellable by the id hybrid,
        // so it throws EncoderUnknownException → the discharge Refuses instead of
        // silently discharging a string table while ignoring the refinement.
        private BoolExpr EncodeStringRefinement(AstNode node, Column col)
        {
            switch (node)
            {
                case BinaryExpr { Operator: "&&" } b:
                    return _ctx.MkAnd(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BinaryExpr { Operator: "||" } b:
                    return _ctx.MkOr(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BinaryExpr { Operator: "==" or "!=" } b:
                {
                    var literal = StringEqualityLiteral(b.Left, b.Right, col);
                    var eq = _ctx.MkEq(col.Const!, _ctx.MkInt(col.StringId(literal)));
                    return b.Operator == "==" ? eq : _ctx.MkNot(eq);
                }
                case UnaryExpr { Operator: "!" } u:
                    return _ctx.MkNot(EncodeStringRefinement(u.Operand, col));
                default:
                    throw StringRefinementUnmodelled(col);
            }
        }

        // One side of a string equality must be `value`, the other a string
        // literal; return the literal's raw value. Anything else refuses.
        private static string StringEqualityLiteral(AstNode left, AstNode right, Column col)
        {
            if (IsValueRef(left) && right is LiteralExpr { Kind: LiteralKind.String } rs) return rs.RawValue;
            if (IsValueRef(right) && left is LiteralExpr { Kind: LiteralKind.String } ls) return ls.RawValue;
            throw StringRefinementUnmodelled(col);
        }

        // A single, form-agnostic refusal for any string refinement the id-hybrid
        // can't model — an equality against a non-literal, or a length / format /
        // ordering constraint where `value` may not even appear literally. Does
        // NOT assert a specific offending shape (a `value.length == 5` check is
        // not a "value == non-literal"); states only what the hybrid supports.
        private static EncoderUnknownException StringRefinementUnmodelled(Column col) =>
            new($"string column `{col.Label}`'s refinement cannot be modeled by the string-hybrid " +
                "solver (only equality / membership over string literals is supported; length / " +
                "format / ordering constraints are not)");

        private static bool IsValueRef(AstNode node) => node is IdentifierExpr { Name: "value" };

        /// <summary>
        /// Assert the lexically-enclosing path predicates, narrowing the
        /// discharge to the reachable path so a table exhaustive only on its
        /// path isn't a false gap. A BOOLEAN-condition guard (if/else/`when`) is
        /// encoded over the column consts (else-side negated); one that references
        /// no table column is skipped (safe — `if flag { table (x) … }`), one that
        /// references a column but can't be encoded throws → Refused. A
        /// SUBJECT-PATTERN guard (a match-arm pattern, or a first-match exclusion)
        /// narrows only the column that IS the match subject variable — an
        /// independent column is unconstrained (skip); a pattern the column can't
        /// be predicated on throws → Refused. A COMPOSITE subject-pattern guard
        /// (<see cref="PathGuard.CompanionGuard"/> set — a guarded prior arm's
        /// exclusion) narrows by "pattern ∧ companion-guard": if the guard touches
        /// no table column it can't be expressed here, so the WHOLE composite is
        /// skipped (conservative — a larger domain, never a false Verify, and
        /// never the over-exclusion of asserting <c>¬pattern</c> alone); if it
        /// touches a column but can't be encoded it throws → Refused. A ROW-PATTERNS
        /// guard (<see cref="PathGuard.RowPatterns"/> — an earlier outer-table row's
        /// first-match exclusion) asserts ¬(⋀ col ~ pattern) over that row's
        /// bare-id columns, but ONLY if every listed variable is a column of this
        /// inner table; otherwise a missing conjunct would leave the negation
        /// over-excluding, so the whole exclusion is dropped (conservative). Never
        /// a false Failed from ignoring a predicate we couldn't encode.
        /// </summary>
        public void CollectGuards(
            IReadOnlyList<Column> columns, IReadOnlyList<PathGuard> guards,
            IReadOnlyDictionary<string, AstNode> lets, IReadOnlyDictionary<string, string> scope,
            List<BoolExpr> into)
        {
            // Normalize a transition arrow's `self.<field>` references (the
            // UfcsRewriter's code-gen vocabulary) back to the bare field name the
            // transition scope + table columns use, so an arrow `check self.Balance
            // >= 0` narrows a `let bal = Balance; table (bal)` column instead of
            // being dropped over an unbound `self` → a false open/gap (:209).
            //
            // Gated on `self` NOT being a real in-scope binding — `self` is not a
            // reserved word, so a user function with a genuine `self: Order` param
            // must keep `self.Amount` intact: stripping it would drop the
            // `a == self.Amount` equality and the guard narrowing the column,
            // making a dead row read reachable (silent pass) or the table falsely
            // Refuse (:1256). In a transition the scope holds the bare field names
            // (never a `self` key), so the normalization still fires there.
            if (!scope.ContainsKey("self"))
            {
                var normLets = new Dictionary<string, AstNode>(lets.Count, System.StringComparer.Ordinal);
                foreach (var (n, init) in lets) normLets[n] = StripSelfFieldRefs(init);
                var normGuards = new List<PathGuard>(guards.Count);
                foreach (var g in guards)
                    normGuards.Add(g with
                    {
                        Node = StripSelfFieldRefs(g.Node),
                        CompanionGuard = g.CompanionGuard is null ? null : StripSelfFieldRefs(g.CompanionGuard),
                    });
                lets = normLets;
                guards = normGuards;
            }

            // The COLUMN env keys each table column to its const — used for the
            // column-relevance gates (`ReferencesAnyColumn`) and String-hybrid
            // handling. The BINDING env additionally mints a const for every other
            // in-scope binding (parameters, fields, `let` names that aren't columns)
            // so a let initializer or guard that projects off one (`order.Amount`)
            // encodes. Minted consts are free unless a let-equality or guard links
            // them, so adding them never over-constrains.
            var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            var byLabel = new Dictionary<string, Column>(System.StringComparer.Ordinal);
            foreach (var c in columns) { env[c.Label] = c.Const!; byLabel[c.Label] = c; }
            var bindingEnv = new Dictionary<string, Expr>(env, System.StringComparer.Ordinal);
            // The non-column bindings the table actually depends on (`order` in
            // `order.Amount`, `x` in a column `let s = x + 1`). Only these need a
            // minted const — an unrelated in-scope binding is never encoded, so
            // minting it (and asserting its refined check) would needlessly Refuse a
            // table that doesn't use it.
            //
            // Relevance is the transitive closure REACHABLE from the table's COLUMNS
            // and GUARDS, following let-alias initializers — NOT a flat scan of every
            // in-scope let. An unrelated `let unused = email` upstream of the table
            // is unreachable from `table (x)`, so `email`'s (possibly unmodellable)
            // refinement is never asserted and can't spuriously Refuse a table that
            // doesn't use it (:1339). A let that IS a column stays reachable (seeded
            // by its label), so its own alias chain — and refinement — is still
            // asserted (:1163 / :1223).
            var referenced = new HashSet<string>(System.StringComparer.Ordinal);
            var work = new Stack<string>();
            foreach (var c in columns) work.Push(c.Label);
            foreach (var g in guards)
            {
                if (g.SubjectVar is null && g.RowPatterns is null) PushFreeIdentifiers(g.Node, work);
                if (g.CompanionGuard is { } comp) PushFreeIdentifiers(comp, work);
            }
            while (work.Count > 0)
            {
                var name = work.Pop();
                if (!referenced.Add(name)) continue;
                if (lets.TryGetValue(name, out var init)) PushFreeIdentifiers(init, work);
            }
            foreach (var name in referenced)
            {
                if (bindingEnv.ContainsKey(name) || !scope.TryGetValue(name, out var type)) continue;
                // Mint the binding's const at its BASE SMT sort (resolving the alias
                // chain to a primitive), not an uninterpreted alias sort — so a
                // refined-alias binding (`x: PositiveInt`) is an Int, `x + 1`
                // encodes, and the defining equality can assert. Then assert the
                // binding's inherited refined-alias checks bound to its const, the
                // same refined-domain handling a table column receives, so the
                // discharge ranges over the refined domain (`x > 0`) not a free base
                // value (:1163). An UNENCODABLE inherited check (e.g. a String
                // `value.contains("@")`) PROPAGATES → the table Refuses honestly, the
                // same encode-or-refuse discipline column checks follow: swallowing
                // it would drop the refinement, widening the domain so a row dead
                // only under the check reads as reachable — a silent pass (:1223).
                var baseType = _analysis.ResolveBaseTypeName(type) ?? type;
                var bindConst = _ctx.MkConst($"__bind_{name}", SmtTypeMapping.SortFor(_ctx, baseType));
                bindingEnv[name] = bindConst;
                var checkEnv = new Dictionary<string, Expr> { ["value"] = bindConst };
                foreach (var clause in _analysis.CollectInheritedChecks(type))
                    into.Add(_encoder.EncodeBool(clause.Condition, checkEnv)); // may throw → Refused
            }

            // Solver-side let-equalities (subsumes the collector-side alias remap):
            // for every in-scope `let name = initializer`, assert
            // `nameConst == encode(initializer)` whenever the initializer encodes
            // and its sort matches. Z3 then resolves ALL aliasing uniformly — a
            // bare identifier (`s == x`, so `(< 0, >= 0)` over `table (s, x)` is
            // UNSAT → dead row, :1012), a field projection (`amount ==
            // order.Amount`, so a guard on `order.Amount` narrows `amount`, :1881),
            // or arithmetic (`s == x + 1`). Asserting a TRUE defining equality only
            // adds correct constraints: it removes spurious gaps and makes
            // impossible rows UNSAT, and can never introduce a silent pass. An
            // unencodable initializer is simply not asserted (the honest residual).
            foreach (var (name, initializer) in lets)
            {
                if (!bindingEnv.TryGetValue(name, out var nameConst)) continue;
                // A `let` that IS a table column carries its own defining equality.
                // Dropping it (unencodable initializer, or a sort mismatch — e.g. a
                // String projection `let z = order.Zone` whose encoder result is the
                // uninterpreted String sort, not the column's id-hybrid Int) leaves
                // the column FREE. That is sound for coverage (a larger domain), but
                // for reachability a row dead only via a guard over the initializer's
                // source (`order.Zone == "def"`) then reads reachable — a silent pass
                // (:1331). So a column whose own definition can't be faithfully
                // encoded Refuses the table, the same encode-or-refuse discipline the
                // column's checks/guards follow. A non-column auxiliary binding stays
                // the honest residual: not asserting its equality only widens the
                // domain of a free helper const, never a column we certify over.
                var isColumn = byLabel.ContainsKey(name);
                Expr encoded;
                try { encoded = _encoder.Encode(initializer, bindingEnv); }
                catch (EncoderUnknownException) when (!isColumn) { continue; }
                if (encoded.Sort == nameConst.Sort)
                    into.Add(_ctx.MkEq(nameConst, encoded));
                else if (isColumn)
                    throw new EncoderUnknownException(
                        $"decision-table column '{name}' is a let-alias whose initializer encodes to sort " +
                        $"{encoded.Sort} but the column is {nameConst.Sort} (e.g. a String projection vs the " +
                        "id-hybrid): refusing rather than dropping the column's defining equality (:1331)");
            }

            if (guards.Count == 0) return;
            foreach (var g in guards)
            {
                if (g.RowPatterns is { } rowPairs)
                {
                    // Prior outer-table row exclusion: ¬(⋀ col ~ pattern). Sound
                    // only over columns this inner table actually has — a pair
                    // over a variable it lacks would leave that conjunct free and
                    // turn ¬(⋀) into an over-exclusion, so drop the exclusion whole.
                    BoolExpr? conj = null;
                    var drop = false;
                    foreach (var (var, pat) in rowPairs)
                    {
                        if (!byLabel.TryGetValue(var, out var rcol)) { drop = true; break; }
                        var pe = EncodeSubjectPattern(rcol, pat); // may throw → Refused
                        conj = conj is null ? pe : _ctx.MkAnd(conj, pe);
                    }
                    if (drop) continue;
                    var rowConj = conj ?? _ctx.MkTrue(); // all-wildcard row matched everything
                    into.Add(g.Negated ? _ctx.MkNot(rowConj) : rowConj);
                    continue;
                }
                if (g.SubjectVar is { } v)
                {
                    // Same-variable only: narrows a table column that IS the match
                    // subject; an independent column isn't constrained by it.
                    if (!byLabel.TryGetValue(v, out var col)) continue;
                    var pat = EncodeSubjectPattern(col, g.Node); // may throw → Refused
                    if (g.CompanionGuard is { } companion)
                    {
                        // Guarded prior arm: exclude only "pattern ∧ guard". The
                        // guard part must reach a table column to constrain this
                        // table; if it doesn't, drop the whole exclusion (asserting
                        // ¬pattern alone would wrongly exclude the pattern ∧ ¬guard
                        // slice that DOES reach here — :1666). A guard that touches
                        // a column but can't be encoded throws → Refused.
                        if (!ReferencesAnyColumn(companion, env)) continue;
                        var gbool = EncodeGuardBool(companion, bindingEnv, byLabel); // may throw → Refused
                        var composite = _ctx.MkAnd(pat, gbool);
                        into.Add(g.Negated ? _ctx.MkNot(composite) : composite);
                        continue;
                    }
                    into.Add(g.Negated ? _ctx.MkNot(pat) : pat);
                    continue;
                }
                // A boolean guard that references a table column MUST encode or the
                // table Refuses (dropping a real column constraint would be a false
                // Verify). One that references NO column directly may still narrow a
                // column THROUGH a let-equality it shares a binding with (a guard on
                // `order.Amount` where `amount == order.Amount`, :1881) — so try to
                // encode it over the binding env and assert on success; a genuinely
                // unrelated or unencodable one (`if flag`, an unmodelled projection)
                // is dropped, never Refused.
                if (ReferencesAnyColumn(g.Node, env))
                {
                    var pred = EncodeGuardBool(g.Node, bindingEnv, byLabel); // may throw → Refused
                    into.Add(g.Negated ? _ctx.MkNot(pred) : pred);
                }
                else
                {
                    BoolExpr pred;
                    try { pred = EncodeGuardBool(g.Node, bindingEnv, byLabel); }
                    catch (EncoderUnknownException) { continue; } // unrelated / unmodelled — drop
                    into.Add(g.Negated ? _ctx.MkNot(pred) : pred);
                }
            }
        }

        /// <summary>
        /// Encode an enclosing boolean guard over the column consts, routing any
        /// sub-expression that touches a StringHybrid column through the SAME
        /// modellability gate as string refinements (:882): only equality /
        /// inequality against a string LITERAL interned in that column's own space
        /// is modellable. ANY other String-column form — a member projection
        /// (<c>z.length</c>), an ordering, or a cross-column comparison (the :1066
        /// case) — is not related to the real string values under the id hybrid, so
        /// it throws <see cref="EncoderUnknownException"/> → the table Refuses
        /// rather than assert a meaningless relation and false-Verify a dead row
        /// (:1096). Boolean structure (&amp;&amp; / || / !) recurses; a String-free
        /// leaf (numeric / Boolean) goes through the generic encoder unchanged.
        /// </summary>
        private BoolExpr EncodeGuardBool(
            AstNode node, IReadOnlyDictionary<string, Expr> env, Dictionary<string, Column> byLabel)
        {
            switch (node)
            {
                case BinaryExpr { Operator: "&&" } b:
                    return _ctx.MkAnd(EncodeGuardBool(b.Left, env, byLabel), EncodeGuardBool(b.Right, env, byLabel));
                case BinaryExpr { Operator: "||" } b:
                    return _ctx.MkOr(EncodeGuardBool(b.Left, env, byLabel), EncodeGuardBool(b.Right, env, byLabel));
                case UnaryExpr { Operator: "!" } u:
                    return _ctx.MkNot(EncodeGuardBool(u.Operand, env, byLabel));
                case BinaryExpr { Operator: "==" or "!=" } b when TouchesStringColumn(b, byLabel):
                {
                    // Modellable iff `stringColumn ==/!= "literal"`; anything else
                    // touching a String column (member projection, cross-column,
                    // ordering) throws → Refused.
                    var (col, literal) = StringGuardEquality(b, byLabel);
                    var eq = _ctx.MkEq(col.Const!, _ctx.MkInt(col.StringId(literal)));
                    return b.Operator == "==" ? eq : _ctx.MkNot(eq);
                }
                default:
                    // No String column in a modellable equality: a String column
                    // reaching here (in a member / ordering / call form) is
                    // unmodellable → Refuse; otherwise the generic encoder handles
                    // the numeric / Boolean leaf.
                    if (TouchesStringColumn(node, byLabel)) throw StringGuardUnmodelled();
                    return _encoder.EncodeBool(node, env); // may throw → Refused
            }
        }

        // `stringColumn ==/!= "literal"` → (column, raw literal); anything else
        // (a member projection, a cross-column comparison, a non-literal side)
        // throws so the guard Refuses.
        private static (Column Col, string Literal) StringGuardEquality(
            BinaryExpr b, Dictionary<string, Column> byLabel)
        {
            if (StringColumn(b.Left, byLabel) is { } lcol && b.Right is LiteralExpr { Kind: LiteralKind.String } rs)
                return (lcol, rs.RawValue);
            if (StringColumn(b.Right, byLabel) is { } rcol && b.Left is LiteralExpr { Kind: LiteralKind.String } ls)
                return (rcol, ls.RawValue);
            throw StringGuardUnmodelled();
        }

        // Whether any leaf of the expression references a StringHybrid column
        // (a bare column identifier, or the object of a member/index/call path).
        private static bool TouchesStringColumn(AstNode node, Dictionary<string, Column> byLabel) => node switch
        {
            IdentifierExpr => StringColumn(node, byLabel) is not null,
            BinaryExpr b => TouchesStringColumn(b.Left, byLabel) || TouchesStringColumn(b.Right, byLabel),
            UnaryExpr u => TouchesStringColumn(u.Operand, byLabel),
            MemberAccessExpr m => TouchesStringColumn(m.Object, byLabel),
            IndexExpr ix => TouchesStringColumn(ix.Collection, byLabel) || TouchesStringColumn(ix.Index, byLabel),
            CallExpr c => TouchesStringColumn(c.Target, byLabel) || AnyTouchesStringColumn(c.Arguments, byLabel),
            RoundedDivisionExpr rde => TouchesStringColumn(rde.Left, byLabel) || TouchesStringColumn(rde.Right, byLabel),
            IfExpr ife => TouchesStringColumn(ife.Condition, byLabel)
                || TouchesStringColumn(ife.ThenBranch, byLabel) || TouchesStringColumn(ife.ElseBranch, byLabel),
            _ => false,
        };

        private static bool AnyTouchesStringColumn(IReadOnlyList<AstNode> nodes, Dictionary<string, Column> byLabel)
        {
            foreach (var n in nodes)
                if (TouchesStringColumn(n, byLabel)) return true;
            return false;
        }

        // The StringHybrid column a bare identifier names, or null.
        private static Column? StringColumn(AstNode node, Dictionary<string, Column> byLabel) =>
            node is IdentifierExpr id && byLabel.TryGetValue(id.Name, out var c) && c.Kind == ColKind.StringHybrid
                ? c
                : null;

        // Shared refusal wording with the refinement gate (StringRefinementUnmodelled)
        // so guards and refinements agree on what the id-hybrid can model.
        private static EncoderUnknownException StringGuardUnmodelled() =>
            new("a String-column guard can only be modeled by the string-hybrid solver as " +
                "equality / inequality against a string literal; member projections (`.length`), " +
                "ordering, and cross-column comparisons are not");

        // Encode "the subject column matches this arm pattern". A wildcard or a
        // bare binding identifier is a catch-all (matches every value) → no
        // constraint; a comparison / literal pattern is the real predicate (via
        // the same encoder table rows use); anything else the column can't be
        // predicated on (a variant / constructor pattern over a numeric column)
        // throws → the table's VC Refuses rather than narrow unsoundly.
        private BoolExpr EncodeSubjectPattern(Column col, AstNode pattern) =>
            pattern is IdentifierExpr ? _ctx.MkTrue() : EncodePattern(col, pattern);

        // Whether a guard mentions any table column by its label (a bare
        // identifier, or the head of a qualified/member path). Only such guards
        // constrain the discharge; a guard over unrelated names is skipped.
        private static bool ReferencesAnyColumn(AstNode node, Dictionary<string, Expr> env) => node switch
        {
            IdentifierExpr id => env.ContainsKey(id.Name),
            QualifiedIdentifierExpr q => q.Parts.Count > 0 && env.ContainsKey(q.Parts[0]),
            BinaryExpr b => ReferencesAnyColumn(b.Left, env) || ReferencesAnyColumn(b.Right, env),
            UnaryExpr u => ReferencesAnyColumn(u.Operand, env),
            MemberAccessExpr m => ReferencesAnyColumn(m.Object, env),
            RoundedDivisionExpr rde => ReferencesAnyColumn(rde.Left, env) || ReferencesAnyColumn(rde.Right, env),
            IfExpr ife => ReferencesAnyColumn(ife.Condition, env)
                || ReferencesAnyColumn(ife.ThenBranch, env) || ReferencesAnyColumn(ife.ElseBranch, env),
            CallExpr c => ReferencesAnyColumn(c.Target, env) || AnyArgReferencesColumn(c.Arguments, env),
            _ => false,
        };

        private static bool AnyArgReferencesColumn(IReadOnlyList<AstNode> args, Dictionary<string, Expr> env)
        {
            foreach (var a in args)
                if (ReferencesAnyColumn(a, env)) return true;
            return false;
        }

        // The free identifier names a node references — a bare identifier, or the
        // head of a qualified / member path (`order` in `order.Amount`). Used to
        // find which non-column bindings a let initializer or guard actually needs
        // a minted const for.
        private static void CollectFreeIdentifiers(AstNode? node, HashSet<string> into)
        {
            switch (node)
            {
                case null: break;
                case IdentifierExpr id: into.Add(id.Name); break;
                case QualifiedIdentifierExpr q when q.Parts.Count > 0: into.Add(q.Parts[0]); break;
                case BinaryExpr b:
                    CollectFreeIdentifiers(b.Left, into); CollectFreeIdentifiers(b.Right, into); break;
                case UnaryExpr u: CollectFreeIdentifiers(u.Operand, into); break;
                case MemberAccessExpr m: CollectFreeIdentifiers(m.Object, into); break;
                case IndexExpr ix:
                    CollectFreeIdentifiers(ix.Collection, into); CollectFreeIdentifiers(ix.Index, into); break;
                case RoundedDivisionExpr rde:
                    CollectFreeIdentifiers(rde.Left, into); CollectFreeIdentifiers(rde.Right, into); break;
                case IfExpr ife:
                    CollectFreeIdentifiers(ife.Condition, into);
                    CollectFreeIdentifiers(ife.ThenBranch, into);
                    CollectFreeIdentifiers(ife.ElseBranch, into);
                    break;
                case CallExpr c:
                    CollectFreeIdentifiers(c.Target, into);
                    foreach (var a in c.Arguments) CollectFreeIdentifiers(a, into);
                    break;
            }
        }

        // The free identifiers of a node, pushed onto a worklist — the reachability
        // frontier for binding-relevance (:1339). Deduped by the caller's visited
        // set, so pushing an already-seen name is harmless.
        private static void PushFreeIdentifiers(AstNode? node, Stack<string> work)
        {
            var ids = new HashSet<string>(System.StringComparer.Ordinal);
            CollectFreeIdentifiers(node, ids);
            foreach (var id in ids) work.Push(id);
        }

        public BoolExpr Coverage(TableExpr table, IReadOnlyList<Column> columns)
        {
            var disjuncts = new List<BoolExpr>(table.Rows.Count);
            foreach (var row in table.Rows)
                disjuncts.Add(RowConstraint(row, columns));
            return disjuncts.Count == 1 ? disjuncts[0] : _ctx.MkOr(disjuncts.ToArray());
        }

        public BoolExpr RowConstraint(TableRow row, IReadOnlyList<Column> columns)
        {
            var conj = new List<BoolExpr>(columns.Count);
            for (var j = 0; j < columns.Count; j++)
            {
                var c = EncodePattern(columns[j], row.Patterns[j]);
                if (c.IsTrue) continue; // a wildcard adds nothing
                conj.Add(c);
            }
            if (conj.Count == 0) return _ctx.MkTrue();
            return conj.Count == 1 ? conj[0] : _ctx.MkAnd(conj.ToArray());
        }

        private BoolExpr EncodePattern(Column col, AstNode pattern)
        {
            if (IsWildcard(pattern)) return _ctx.MkTrue();

            if (col.Kind == ColKind.Bool)
            {
                // A Boolean column matches by literal equality; wildcards were
                // handled above. A comparison / non-Boolean literal is invalid.
                if (pattern is LiteralExpr { Kind: LiteralKind.Boolean } bl)
                    return _ctx.MkEq((BoolExpr)col.Const!, (BoolExpr)_encoder.Encode(bl, _empty));
                throw new EncoderUnknownException(
                    $"non-Boolean pattern on Boolean column `{col.Label}` is not encoded");
            }

            if (ComparisonPatterns.IsLeadingOperatorPattern(pattern))
            {
                if (col.Kind == ColKind.StringHybrid)
                {
                    throw new EncoderUnknownException(
                        $"comparison predicate on String column `{col.Label}` is not encoded");
                }
                var b = (BinaryExpr)pattern;
                var threshold = Coerce(col, _encoder.Encode(b.Right, _empty));
                var lhs = (ArithExpr)col.Const!;
                return b.Operator switch
                {
                    "<" => _ctx.MkLt(lhs, threshold),
                    "<=" => _ctx.MkLe(lhs, threshold),
                    ">" => _ctx.MkGt(lhs, threshold),
                    ">=" => _ctx.MkGe(lhs, threshold),
                    _ => throw new EncoderUnknownException($"relational operator `{b.Operator}` is not encoded"),
                };
            }

            if (col.Kind == ColKind.StringHybrid)
            {
                if (pattern is LiteralExpr { Kind: LiteralKind.String } s)
                {
                    var idExpr = _ctx.MkInt(col.StringId(s.RawValue));
                    return _ctx.MkEq(col.Const!, idExpr);
                }
                throw new EncoderUnknownException(
                    $"non-string pattern on String column `{col.Label}` is not encoded");
            }

            // Numeric equality literal (int / decimal, possibly signed). A
            // variant identifier / call / string literal throws through the
            // shared encoder, refusing the table.
            var value = Coerce(col, _encoder.Encode(pattern, _empty));
            return _ctx.MkEq(col.Const!, value);
        }

        private ArithExpr Coerce(Column col, Expr encoded)
        {
            // The shared encoder returns a bare ArithExpr for some numeric
            // terms (a unary-minus result is not an IntExpr/RealExpr subtype),
            // so classify by sort, not by C# type — otherwise a signed literal
            // threshold (`< -5`, `-10`) is wrongly refused as unencodable.
            if (encoded is not ArithExpr a)
            {
                throw new EncoderUnknownException(
                    $"`{encoded.Sort}` is not a numeric term for column `{col.Label}`");
            }
            if (col.Kind == ColKind.Int)
            {
                if (a.IsInt) return a; // ArithExpr accepted directly — no cast
                throw new EncoderUnknownException(
                    $"`{a.Sort}` does not match Integer column `{col.Label}`");
            }
            // Real column: keep a real term, lift an integer one. `MkInt2Real`
            // needs an IntExpr, but an int-SORTED term can be a bare ArithExpr
            // (unary minus, compound constant) — so try the instance, then a
            // simplified form (folds `-10` / `50 + 50` to an IntNum), and if it
            // still isn't an IntExpr refuse CLEANLY rather than throwing an
            // InvalidCastException that surfaces as an internal EncoderError.
            if (a.IsReal) return a;
            if (a is IntExpr ie) return _ctx.MkInt2Real(ie);
            if (a.IsInt && a.Simplify() is IntExpr sie) return _ctx.MkInt2Real(sie);
            throw new EncoderUnknownException(
                $"`{a.Sort}` term for Decimal column `{col.Label}` is not liftable to Real");
        }

        public static (WitnessModel Model, string Rendered) WitnessFrom(
            Model model, IReadOnlyList<Column> columns)
        {
            var fields = new Dictionary<string, WitnessModel>(System.StringComparer.Ordinal);
            var parts = new List<string>(columns.Count);
            foreach (var c in columns)
            {
                var raw = model.Eval(c.Const!, true);
                var rendered = RenderValue(c, raw);
                // Two columns can share a label (`table (x, x)` parses), so
                // disambiguate the structured key — first occurrence stays bare,
                // later ones get `#2`, `#3`, … — so every column contributes a
                // distinct entry and no part of the counter-example is dropped.
                // The rendered string already lists each column positionally.
                var key = c.Label;
                for (var n = 2; fields.ContainsKey(key); n++)
                    key = $"{c.Label}#{n}";
                fields[key] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: rendered);
                parts.Add($"{c.Label} = {rendered}");
            }
            var witness = new WitnessModel(WitnessKind.Shape, Fields: fields);
            return (witness, string.Join(", ", parts));
        }

        private static string RenderValue(Column col, Expr value)
        {
            if (col.Kind == ColKind.StringHybrid)
                return RenderStringHybridValue(col.StringById, value);
            return value switch
            {
                IntNum i => i.BigInteger.ToString(CultureInfo.InvariantCulture),
                RatNum r => RenderRational(r),
                _ => value.ToString(),
            };
        }

        private static string RenderRational(RatNum r)
        {
            if (r.Denominator.BigInteger.IsOne)
                return r.Numerator.BigInteger.ToString(CultureInfo.InvariantCulture);
            // A readable decimal rendering; witnesses are diagnostic, not exact.
            var text = r.ToDecimalString(6);
            if (text.Contains('.'))
                text = text.TrimEnd('0').TrimEnd('.');
            return text;
        }
    }

    /// <summary>
    /// Render a String-hybrid column's model value: the quoted literal when the
    /// id maps to a listed string, else the "other than the listed literals"
    /// fallback. An unlisted string is an unconstrained id, so Z3 can pick a
    /// value beyond int32 — range-check on <c>BigInteger</c> before the cast
    /// (<c>IntNum.Int</c> throws on overflow) instead of crashing. Internal so
    /// the overflow guard can be pinned directly.
    /// </summary>
    internal static string RenderStringHybridValue(
        IReadOnlyDictionary<int, string> byId, Expr value)
    {
        if (value is IntNum n
            && n.BigInteger >= 0 && n.BigInteger <= int.MaxValue
            && byId.TryGetValue((int)n.BigInteger, out var s))
            return $"\"{EscapeStringLiteral(s)}\"";
        return "<a string other than the listed literals>";
    }

    // Escape a witness string's quotes / backslashes / control characters so the
    // rendered counterexample stays an unambiguous, pasteable literal (:1814).
    private static string EscapeStringLiteral(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length + 2);
        foreach (var c in s)
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        return sb.ToString();
    }

    private static bool IsWildcard(AstNode pattern) =>
        pattern is IdentifierExpr { Name: "_" };

    // ------------------------------------------------------------------
    // Result helpers
    // ------------------------------------------------------------------

    private static void SetTimeout(Context ctx, Solver solver)
    {
        using var p = ctx.MkParams();
        p.Add("timeout", SolverTimeoutMs);
        solver.Parameters = p;
    }

    // The boundedness Optimize must honor the same wall-clock cap as the main
    // solver: it runs once per encoded column per gap, and an expensive (esp.
    // nonlinear) max/min query would otherwise hang `compile verify` / the LSP.
    // On timeout Z3 returns UNKNOWN, which ColumnBoundedness routes to Undecided
    // ⇒ Unverified / SolverIncomplete — an honest degrade, never a false verdict.
    private static void SetTimeout(Context ctx, Optimize optimize)
    {
        using var p = ctx.MkParams();
        p.Add("timeout", SolverTimeoutMs);
        optimize.Parameters = p;
    }

    private static VerificationResult Verified(ModuleVcSubject subject, ModuleVcClaim claim) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Verified,
            TargetFunction: subject.TargetFunction,
            Claim: claim,
            Tier: VcTier.Fast);

    /// <summary>A row shadowed by an earlier all-wildcard (_) row is unreachable
    /// under first-match — a purely syntactic fact reported without SMT. Used on
    /// roots the syntactic TRULIC2013 tier doesn't cover (alias-check /
    /// transition) both when the columns are unencodable (no predicate can be
    /// built) and when they encode but SMT reachability would Refuse under an
    /// unmodellable column refinement (the :334 post-wildcard floor); the
    /// shadowing holds regardless of column modellability.</summary>
    private static VerificationResult PostWildcardUnreachable(
        ModuleVcSubject subject, string context, int rowIndex) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: $"decision-table row {rowIndex + 1} in `{context}` is unreachable: " +
                     "an earlier all-wildcard (_) row already matches every input (first-match shadowing)",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.DecisionTableReachability,
            Reason: VerificationFailureReason.TableRowUnreachable,
            Tier: VcTier.Fast);

    private static VerificationResult Refused(
        ModuleVcSubject subject, ModuleVcClaim claim, VerificationFailureReason reason, string message) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Refused,
            Message: message,
            TargetFunction: subject.TargetFunction,
            Claim: claim,
            Reason: reason,
            Tier: VcTier.Fast);

    private static VerificationResult EncoderError(
        ModuleVcSubject subject, ModuleVcClaim claim, string detail) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Unverified,
            Message: $"encoder failure: {detail}",
            TargetFunction: subject.TargetFunction,
            Claim: claim,
            Reason: VerificationFailureReason.EncoderError,
            Tier: VcTier.Fast);

    private static VerificationResult SolverUnknownResult(
        ModuleVcSubject subject, ModuleVcClaim claim, Solver solver, string what) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Unverified,
            Message: $"solver returned unknown for {what}{SolverUnknown.Describe(solver.ReasonUnknown)}",
            TargetFunction: subject.TargetFunction,
            Claim: claim,
            Reason: SolverUnknown.Classify(solver.ReasonUnknown),
            Tier: VcTier.Fast);

    // ------------------------------------------------------------------
    // Table-site collection (walks a single code root)
    // ------------------------------------------------------------------

    /// <summary>
    /// A lexically-enclosing path predicate carried to a table site so a table
    /// exhaustive only on its reachable path isn't a false gap. Two forms, both
    /// asserted (negated when <see cref="Negated"/>) only over a table column
    /// they constrain:
    /// <list type="bullet">
    ///   <item><b>Boolean condition</b> (<see cref="SubjectVar"/> null): an
    ///   <c>if</c>/<c>else</c> condition or a match-arm <c>when</c> guard —
    ///   <see cref="Node"/> is the condition, encoded over the column consts.</item>
    ///   <item><b>Subject pattern</b> (<see cref="SubjectVar"/> set): a match-arm
    ///   PATTERN (or a first-match exclusion of an earlier arm's pattern) on the
    ///   bare-identifier match subject — <see cref="Node"/> is the pattern,
    ///   asserted as "<see cref="SubjectVar"/> matches it" on the column named
    ///   <see cref="SubjectVar"/> (same-variable only). When
    ///   <see cref="CompanionGuard"/> is set the predicate is the COMPOSITE
    ///   "<see cref="Node"/> ∧ <see cref="CompanionGuard"/>" — a guarded prior
    ///   arm's first-match exclusion, which removes only the slice where both the
    ///   arm pattern AND its <c>when</c> guard held (:1666), so it is strictly
    ///   weaker than an unguarded arm's <c>¬pattern</c>.</item>
    ///   <item><b>Row patterns</b> (<see cref="RowPatterns"/> set): a first-match
    ///   exclusion of an EARLIER OUTER-TABLE ROW carried into a table nested in a
    ///   later row's result — the composite "<c>⋀ (col ~ pattern)</c>" over that
    ///   row's bare-identifier columns, asserted negated (:1602). Sound only when
    ///   every listed variable is a column of the inner table (else the negated
    ///   conjunction would over-exclude, so it's dropped); an unencodable pattern
    ///   Refuses.</item>
    /// </list>
    /// </summary>
    private readonly record struct PathGuard(
        AstNode Node,
        bool Negated,
        string? SubjectVar = null,
        AstNode? CompanionGuard = null,
        IReadOnlyList<(string Var, AstNode Pattern)>? RowPatterns = null);

    /// <summary>A table paired with the value scope visible at its position —
    /// the root's binding scope extended with any <c>let</c> locals in effect
    /// (so a column bound by <c>let s = state.Score</c> resolves to the field's
    /// type) — and the lexically-enclosing if-branch guards in effect. The scope
    /// and guards are snapshotted per table because the walk mutates them.</summary>
    private readonly record struct TableSite(
        TableExpr Table,
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyList<PathGuard> Guards,
        // In-scope `let name = initializer` bindings (name → initializer AST). The
        // discharge asserts each as a solver-side defining equality
        // `nameConst == encode(initializer)`, so Z3 resolves aliasing uniformly.
        IReadOnlyDictionary<string, AstNode> Lets);

    private static class TableSites
    {
        public static List<TableSite> Collect(
            AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis,
            IReadOnlyList<PathGuard> initialGuards)
        {
            var sites = new List<TableSite>();
            var scope = new Dictionary<string, string>(baseScope, System.StringComparer.Ordinal);
            // In-scope `let` bindings (name → initializer AST): none at a root;
            // established by `let` statements below and asserted as solver-side
            // defining equalities at each table site.
            var lets = new Dictionary<string, AstNode>(System.StringComparer.Ordinal);
            // The root's entry preconditions (a function's passed checks, a rejects
            // payload's ¬check, …) narrow the table like an enclosing if-branch.
            Visit(root, scope, lets, sites, analysis, initialGuards);
            return sites;
        }

        // Table input columns must be bare identifiers (the grammar rejects
        // member access in the input list), so a `let s = state.Score` binding
        // is how a field flows into a column. Infer such a let's type from an
        // annotation, an in-scope identifier, or a resolvable member access so
        // the column types; anything else leaves the name unbound (the table
        // then Refuses rather than silently passing).
        private static string? InferLetType(
            LetStatement let, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
        {
            if (let.TypeAnnotation is not null) return let.TypeAnnotation.Name;
            return ResolveDeclaredType(PeelValueAccess(let.Value, scope, analysis), scope, analysis);
        }

        // A match arm pattern binds payload variables (`Bumped(amount)`,
        // `Bumped(Amount: amount)`) that its guard/body — and any nested table —
        // see. Type each binding from the matched variant's payload field:
        // positional index i → the variant's i-th declared payload field type;
        // named path → that field's declared type. A binding whose type can't be
        // resolved (unknown variant, poisoned, or a sub-pattern that isn't a
        // plain binder) is REMOVED from a copied scope, never left bound to an
        // outer shadowed type — so the nested table Refuses honestly rather than
        // reasoning over the wrong domain (mirrors the let / lambda fixes).
        private static Dictionary<string, string> ExtendWithArmBindings(
            AstNode pattern, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
            string? subjectOwner = null)
        {
            var armScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
            var variant = MatchArmSubsumption.VariantName(pattern);
            if (variant is null) return armScope;

            // When the pattern QUALIFIES its union (`SomeUnion.Variants.Bumped` —
            // the form the UfcsRewriter produces once the subject's union type is
            // known), prefer the owner-keyed lookup: it bypasses the bare-name
            // poison, so a qualified pattern types even when the bare variant name
            // collides across unions (#394 :1449). A POSITIONAL arm (`Bumped(x)`)
            // the rewriter leaves unqualified falls back to the match SUBJECT's
            // union — recovered from the collector scope when the subject is a bare
            // identifier — so a positional payload still types over the handled
            // union despite a colliding bare name (:1615). Only a non-identifier
            // subject whose type isn't in scope stays the honest-Refuse residual.
            var owner = PatternUnionOwner(pattern) ?? subjectOwner;

            string? Positional(int i) =>
                (owner is not null ? analysis.VariantPayloadTypeName(owner, variant, i) : null)
                ?? analysis.VariantPayloadTypeName(variant, i);
            string? Named(string field) =>
                (owner is not null ? analysis.VariantNamedFieldTypeName(owner, variant, field) : null)
                ?? analysis.VariantNamedFieldTypeName(variant, field);

            void Bind(string name, string? declaredType)
            {
                if (name == "_") return;
                if (declaredType is not null) armScope[name] = declaredType;
                else armScope.Remove(name);
            }

            switch (pattern)
            {
                case CallExpr call:
                    // Positional destructuring: `Bumped(amount, _)`.
                    for (var i = 0; i < call.Arguments.Count; i++)
                        if (call.Arguments[i] is IdentifierExpr id)
                            Bind(id.Name, Positional(i));
                    break;
                case ConstructExpr ctor:
                    // Named destructuring: `Bumped { Amount: a }` — bind by field
                    // name against the VARIANT's own payload, not the aggregate
                    // `(name, field)` index (which a same-named shape would own),
                    // so a variant/shape name collision types over the variant.
                    foreach (var asn in ctor.Assignments)
                        if (asn is FieldAssignment { Path.Count: 1 } fa && fa.Value is IdentifierExpr id)
                            Bind(id.Name, Named(fa.Path[0]));
                    break;
            }
            return armScope;
        }

        // The union owner a match pattern names, or null when unqualified. The
        // rewriter emits `Union.Variants.Variant`; an unrewritten qualified
        // pattern is `Union.Variant`. Reads the owner from the segment before the
        // variant (skipping the `Variants` holder).
        private static string? PatternUnionOwner(AstNode pattern) => pattern switch
        {
            CallExpr { Target: { } target } => PatternUnionOwner(target),
            ConstructExpr ctor => QualifiedOwner(ctor.Type.Name.Split('.')),
            QualifiedIdentifierExpr q => QualifiedOwner(q.Parts),
            _ => null,
        };

        private static string? QualifiedOwner(IReadOnlyList<string> parts)
        {
            if (parts.Count < 2) return null;
            if (parts[parts.Count - 2] == "Variants")
                return parts.Count >= 3 ? parts[parts.Count - 3] : null;
            return parts[parts.Count - 2];
        }

        private static void Visit(
            AstNode? node, Dictionary<string, string> scope,
            IReadOnlyDictionary<string, AstNode> lets, List<TableSite> sites,
            ModuleAnalysis analysis, IReadOnlyList<PathGuard> guards)
        {
            if (node is null) return;
            switch (node)
            {
                case TableExpr t:
                    sites.Add(new TableSite(
                        t,
                        new Dictionary<string, string>(scope, System.StringComparer.Ordinal),
                        guards,
                        new Dictionary<string, AstNode>(lets, System.StringComparer.Ordinal)));
                    foreach (var iv in t.InputVars) Visit(iv, scope, lets, sites, analysis,guards);
                    // A table nested in a row's RESULT runs only when that row
                    // matches under first-match — so it's narrowed by the row's own
                    // pattern predicate and the negation of earlier rows' patterns,
                    // exactly as a match arm is narrowed by its pattern + prior-arm
                    // exclusions (:1602). Each outer column that is a bare identifier
                    // is a variable a nested table can share; peel the `.Value`
                    // unwrap for a constrained-alias column.
                    var colVars = new string?[t.InputVars.Count];
                    for (var j = 0; j < t.InputVars.Count; j++)
                        colVars[j] = PeelValueAccess(t.InputVars[j], scope, analysis) is IdentifierExpr cid
                            ? cid.Name
                            : null;
                    // Each earlier row's pattern predicate over its bare-id columns,
                    // plus whether that predicate is COMPLETE (every non-wildcard
                    // pattern sits on a bare-id column). Only a complete row can be
                    // soundly excluded — a partial ¬(⋀ subset) would over-exclude.
                    var priorRows = new List<(List<(string Var, AstNode Pattern)> Pairs, bool Complete)>();
                    foreach (var row in t.Rows)
                    {
                        foreach (var p in row.Patterns) Visit(p, scope, lets, sites, analysis,guards);
                        var narrowed = guards;
                        foreach (var (pairs, complete) in priorRows)
                            if (complete)
                                narrowed = Append(narrowed, new PathGuard(row, Negated: true, RowPatterns: pairs));
                        var mine = new List<(string Var, AstNode Pattern)>();
                        // A wrong-arity row (over OR under the column count) is
                        // malformed — PlanColumns will null → the table Refuses — so
                        // it can't soundly exclude later rows, and the walk must stay
                        // within the column bounds (an excess-arity row would index
                        // colVars past its end, :1924). Bound the walk and mark
                        // incomplete on any arity mismatch.
                        var mineComplete = row.Patterns.Count == colVars.Length;
                        var walk = System.Math.Min(row.Patterns.Count, colVars.Length);
                        for (var j = 0; j < walk; j++)
                        {
                            if (IsWildcard(row.Patterns[j])) continue; // matches all — no constraint
                            if (colVars[j] is { } cv)
                            {
                                narrowed = Append(narrowed, new PathGuard(row.Patterns[j], Negated: false, SubjectVar: cv));
                                mine.Add((cv, row.Patterns[j]));
                            }
                            else
                            {
                                // A non-wildcard pattern on a non-bare-id column
                                // can't be encoded as a column predicate (same-var
                                // only), so this row can't be soundly excluded from
                                // later rows — mark it incomplete.
                                mineComplete = false;
                            }
                        }
                        Visit(row.Result, scope, lets, sites, analysis,narrowed);
                        priorRows.Add((mine, mineComplete));
                    }
                    break;
                case Block b:
                {
                    // A block introduces its own let scope; extend a copy so
                    // bindings don't leak to sibling blocks. A `let` that RE-BINDS
                    // a name an active path guard references also DROPS that guard
                    // for the rest of the block — the guard's `x` no longer refers
                    // to the same binding as a later `table (x)` column, so
                    // asserting it would be a false narrowing (#394 review :1481).
                    var local = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    var localLets = new Dictionary<string, AstNode>(lets, System.StringComparer.Ordinal);
                    var blockGuards = guards;
                    foreach (var s in b.Statements)
                    {
                        if (s is LetStatement let)
                        {
                            // The initializer is evaluated BEFORE the shadow, so it
                            // still sees the outer guards.
                            Visit(let.Value, local, localLets, sites, analysis, blockGuards);
                            var inferred = InferLetType(let, local, analysis);
                            if (inferred is not null)
                            {
                                local[let.Name] = inferred;
                            }
                            else
                            {
                                // An untypeable initializer must not leave the
                                // name bound to an outer (shadowed) type — that
                                // would type a `table(name)` column with the
                                // wrong refined domain and produce a false
                                // unreachable / gap. Drop it so the column is
                                // untyped and the table Refuses honestly.
                                local.Remove(let.Name);
                            }
                            // Rebinding `let.Name` invalidates every prior let it
                            // shadows (same key) or whose initializer referenced the
                            // OLD `let.Name` — drop those before recording this one,
                            // so a stale defining equation is never re-encoded
                            // against a different later binding.
                            DropLetInPlace(localLets, let.Name);
                            // Record this let's DEFINING EQUATION: `let.Name` equals
                            // its initializer. The discharge asserts `nameConst ==
                            // encode(initializer)` into the solver whenever the
                            // initializer encodes, so Z3 handles ALL aliasing
                            // uniformly — a bare identifier (`let s = x` → s == x), a
                            // field projection (`let a = order.Amount`), or arithmetic
                            // (`let s = x + 1`). An unencodable initializer simply
                            // isn't asserted (the honest residual). Recorded only for
                            // a typed binding whose initializer does NOT reference the
                            // name being bound: a SELF-shadowing `let x = x + 1` refers
                            // to the OLD `x`, which is gone from scope at the site, so
                            // re-encoding it against the NEW `x` would assert a false
                            // `x == x + 1` contradiction (a silent pass) — leave it
                            // unrecorded (the sound residual).
                            if (inferred is not null && !GuardReferencesName(let.Value, let.Name))
                                localLets[let.Name] = let.Value;
                            blockGuards = DropShadowed(blockGuards, let.Name);
                        }
                        else
                        {
                            Visit(s, local, localLets, sites, analysis, blockGuards);
                        }
                    }
                    Visit(b.TrailingExpr, local, localLets, sites, analysis, blockGuards);
                    break;
                }
                case ReturnStatement r: Visit(r.Value, scope, lets, sites, analysis,guards); break;
                case LetStatement let2:
                    // A let reached outside a block statement list (defensive).
                    Visit(let2.Value, scope, lets, sites, analysis,guards);
                    break;
                case ExprStatement es: Visit(es.Expression, scope, lets, sites, analysis,guards); break;
                case RejectStatement rej: Visit(rej.Error, scope, lets, sites, analysis,guards); break;
                case EmitStatement em: Visit(em.Event, scope, lets, sites, analysis,guards); break;
                case IfStatement ifs:
                    // The condition is evaluated on the enclosing path (unguarded
                    // by this if); each branch carries the condition (negated on
                    // else) so a table there discharges over its reachable path.
                    Visit(ifs.Condition, scope, lets, sites, analysis,guards);
                    Visit(ifs.ThenBlock, scope, lets, sites, analysis,Append(guards, new PathGuard(ifs.Condition, false)));
                    if (ifs.ElseBlock is not null)
                        Visit(ifs.ElseBlock, scope, lets, sites, analysis,Append(guards, new PathGuard(ifs.Condition, true)));
                    break;
                case IfExpr ife:
                    Visit(ife.Condition, scope, lets, sites, analysis,guards);
                    Visit(ife.ThenBranch, scope, lets, sites, analysis,Append(guards, new PathGuard(ife.Condition, false)));
                    Visit(ife.ElseBranch, scope, lets, sites, analysis,Append(guards, new PathGuard(ife.Condition, true)));
                    break;
                case MatchExpr m:
                    // The subject is evaluated in the outer scope; each arm's
                    // guard/body see the arm pattern's payload bindings typed by
                    // the matched variant's payload fields (so `Bumped(amount) =>
                    // table (amount) {…}` types `amount`). An un-resolvable
                    // binding is dropped, never left bound to an outer (shadowed)
                    // type — mirroring the let / lambda shadow fixes. A path guard
                    // referencing a name the arm re-binds is dropped too (:1481).
                    Visit(m.Subject, scope, lets, sites, analysis,guards);
                    // When the subject is a bare identifier it can be a table
                    // column, so an arm narrows a `table (v)` in its body by the
                    // arm's PATTERN and the first-match exclusion of earlier
                    // UNGUARDED arms (#394 :1613). A non-identifier subject narrows
                    // nothing here. Peel the `.Value` unwrap the rewriter inserts
                    // for a constrained-alias subject (predicate-dispatch match),
                    // so `match x` over `x: Pct` still resolves to the column `x`.
                    var subjectVar = PeelValueAccess(m.Subject, scope, analysis) is IdentifierExpr sid
                        ? sid.Name
                        : null;
                    // The subject's declared type is the union a positional arm
                    // (`Bumped(amount)`, which the rewriter leaves unqualified) owns
                    // its payload from — recovered here so the owner-keyed lookup
                    // bypasses the bare-name poison (:1615). Null for a non-identifier
                    // subject (the honest-Refuse residual).
                    var subjectOwner = ResolveDeclaredType(m.Subject, scope, analysis);
                    var prior = new List<(AstNode Pattern, AstNode? Guard)>();
                    foreach (var arm in m.Arms)
                    {
                        var armScope = ExtendWithArmBindings(arm.Pattern, scope, analysis, subjectOwner);
                        var narrowed = guards;
                        var armBound = new HashSet<string>(ArmBoundNames(arm.Pattern), System.StringComparer.Ordinal);
                        // Each payload binder rebinds its name, so drop every alias
                        // keyed OR rooted at it — a nested `table` binding aliased to
                        // an outer value must not carry over across the rebind.
                        var armLets = lets;
                        foreach (var bound in armBound)
                        {
                            narrowed = DropShadowed(narrowed, bound);
                            armLets = DropLet(armLets, bound);
                        }
                        // If this arm's payload binder REUSES the subject name
                        // (`match x { Bumped(x) => table (x) {…} }`), then inside
                        // this arm `subjectVar` denotes the PAYLOAD column, not the
                        // match subject — so the subject-pattern exclusions below
                        // (this arm's own pattern and the prior-arm exclusions, both
                        // keyed by `subjectVar`) no longer refer to the subject and
                        // must NOT be asserted: encoding `Bumped(x)` as a predicate
                        // on the numeric payload column would falsely Refuse the
                        // table. Skip them for this arm; later NON-shadowing arms
                        // still exclude this arm's pattern against the outer subject
                        // (the `prior` list is appended unconditionally below).
                        var subjectShadowed = subjectVar is not null && armBound.Contains(subjectVar);
                        if (subjectVar is not null && !subjectShadowed)
                        {
                            // First-match: this arm runs only when no earlier arm
                            // matched, and when the subject matches this arm's
                            // pattern. An UNGUARDED prior arm fully excludes its
                            // pattern (`¬pattern`); a GUARDED prior arm excludes
                            // only the slice where BOTH its pattern and its guard
                            // held (`¬(pattern ∧ guard)`) — the weaker, sound
                            // exclusion (:1666).
                            foreach (var (pp, pg) in prior)
                                narrowed = Append(narrowed,
                                    new PathGuard(pp, Negated: true, subjectVar, CompanionGuard: pg));
                            narrowed = Append(narrowed, new PathGuard(arm.Pattern, Negated: false, subjectVar));
                        }
                        // The `when` guard is evaluated under the pattern +
                        // exclusions (never asserted over itself); the body
                        // additionally carries the guard (:1563).
                        if (arm.Guard is not null) Visit(arm.Guard, armScope, armLets, sites, analysis, narrowed);
                        var bodyGuards = arm.Guard is not null
                            ? Append(narrowed, new PathGuard(arm.Guard, Negated: false))
                            : narrowed;
                        Visit(arm.Body, armScope, armLets, sites, analysis, bodyGuards);
                        if (subjectVar is not null)
                            prior.Add((arm.Pattern, arm.Guard));
                    }
                    break;
                case BinaryExpr be:
                    Visit(be.Left, scope, lets, sites, analysis,guards); Visit(be.Right, scope, lets, sites, analysis,guards); break;
                case UnaryExpr u: Visit(u.Operand, scope, lets, sites, analysis,guards); break;
                case CallExpr c:
                    Visit(c.Target, scope, lets, sites, analysis,guards);
                    foreach (var a in c.Arguments) Visit(a, scope, lets, sites, analysis,guards);
                    break;
                case MemberAccessExpr ma: Visit(ma.Object, scope, lets, sites, analysis,guards); break;
                case IndexExpr ix:
                    Visit(ix.Collection, scope, lets, sites, analysis,guards); Visit(ix.Index, scope, lets, sites, analysis,guards); break;
                case WithExpr we:
                    Visit(we.Base, scope, lets, sites, analysis,guards);
                    foreach (var asn in we.Assignments) Visit(asn, scope, lets, sites, analysis,guards);
                    break;
                case FieldAssignment fa: Visit(fa.Value, scope, lets, sites, analysis,guards); break;
                case IndexedFieldAssignment ifa:
                    foreach (var seg in ifa.Segments)
                        if (seg.Index is not null) Visit(seg.Index, scope, lets, sites, analysis,guards);
                    Visit(ifa.Value, scope, lets, sites, analysis,guards);
                    break;
                case ConstructExpr ce:
                    foreach (var asn in ce.Assignments) Visit(asn, scope, lets, sites, analysis,guards);
                    break;
                case SomeExpr se: Visit(se.Value, scope, lets, sites, analysis,guards); break;
                case ListExpr le:
                    foreach (var e in le.Elements) Visit(e, scope, lets, sites, analysis,guards);
                    break;
                case LambdaExpr la:
                {
                    // The lambda parameter binds a fresh value inside the body; if
                    // it reuses an outer name, that name must NOT keep the outer
                    // (possibly refined) type — a nested `table(param)` would then
                    // reason over the wrong domain. Un-type it in a copied scope so
                    // the column resolves null (Refuses honestly). A path guard
                    // referencing the param is dropped for the body too (:1481).
                    var inner = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    inner.Remove(la.Parameter);
                    Visit(la.Body, inner, DropLet(lets, la.Parameter), sites, analysis, DropShadowed(guards, la.Parameter));
                    break;
                }
                case RoundedDivisionExpr rde:
                    Visit(rde.Left, scope, lets, sites, analysis,guards); Visit(rde.Right, scope, lets, sites, analysis,guards); break;
            }
        }

        // Append a guard, producing a new list (each branch/scope gets its own so
        // siblings never inherit each other's predicates).
        private static List<PathGuard> Append(IReadOnlyList<PathGuard> guards, PathGuard g)
        {
            var next = new List<PathGuard>(guards.Count + 1);
            next.AddRange(guards);
            next.Add(g);
            return next;
        }

        // Drop every let binding invalidated by rebinding <paramref name="name"/>:
        // one KEYED by it (that name is being shadowed) or whose INITIALIZER
        // references it (the value the initializer named was just rebound, so the
        // stored defining equation no longer holds for the new binding). Dropping
        // keeps the solver-side equalities sound under shadowing — a stale
        // `s = x` is never re-encoded against a later, different `x`. Returns the
        // original map when nothing is dropped (no allocation).
        private static IReadOnlyDictionary<string, AstNode> DropLet(
            IReadOnlyDictionary<string, AstNode> lets, string name)
        {
            if (lets.Count == 0) return lets;
            Dictionary<string, AstNode>? kept = null;
            foreach (var (k, v) in lets)
            {
                if (k == name || GuardReferencesName(v, name))
                    kept ??= NewLetMapExcluding(lets, name);
            }
            return kept ?? lets;
        }

        private static Dictionary<string, AstNode> NewLetMapExcluding(
            IReadOnlyDictionary<string, AstNode> lets, string name)
        {
            var next = new Dictionary<string, AstNode>(System.StringComparer.Ordinal);
            foreach (var (k, v) in lets)
                if (k != name && !GuardReferencesName(v, name))
                    next[k] = v;
            return next;
        }

        // In-place variant for the block loop's own mutable let map.
        private static void DropLetInPlace(Dictionary<string, AstNode> lets, string name)
        {
            if (lets.Count == 0) return;
            List<string>? toRemove = null;
            foreach (var (k, v) in lets)
                if (k == name || GuardReferencesName(v, name))
                    (toRemove ??= new List<string>()).Add(k);
            if (toRemove is null) return;
            foreach (var k in toRemove) lets.Remove(k);
        }

        // Drop every active guard whose free variables include a name that has
        // just been RE-BOUND (a shadowing let / lambda param / match-arm payload):
        // the guard's name no longer denotes the same binding as a later
        // same-named table column, so asserting it would be a false narrowing.
        // Returns the original list when nothing is dropped (no allocation).
        private static IReadOnlyList<PathGuard> DropShadowed(IReadOnlyList<PathGuard> guards, string boundName)
        {
            if (guards.Count == 0) return guards;
            List<PathGuard>? kept = null;
            for (var i = 0; i < guards.Count; i++)
            {
                // A row-patterns exclusion references the name iff one of its
                // columns IS that variable; a boolean guard references it via its
                // free identifiers; a subject-pattern guard references it iff it IS
                // the subject var — or, for a composite exclusion, its companion.
                var refs = guards[i].RowPatterns is { } rp
                    ? RowPatternsReferenceName(rp, boundName)
                    : guards[i].SubjectVar is { } v
                        ? v == boundName
                          || (guards[i].CompanionGuard is { } cg && GuardReferencesName(cg, boundName))
                        : GuardReferencesName(guards[i].Node, boundName);
                if (refs)
                {
                    kept ??= Prefix(guards, i);
                }
                else
                {
                    kept?.Add(guards[i]);
                }
            }
            return kept ?? guards;
        }

        private static List<PathGuard> Prefix(IReadOnlyList<PathGuard> guards, int count)
        {
            var list = new List<PathGuard>(guards.Count);
            for (var i = 0; i < count; i++) list.Add(guards[i]);
            return list;
        }

        private static bool RowPatternsReferenceName(
            IReadOnlyList<(string Var, AstNode Pattern)> rowPairs, string name)
        {
            foreach (var (var, _) in rowPairs)
                if (var == name) return true;
            return false;
        }

        // Whether a guard's free identifiers include <paramref name="name"/>
        // (a bare identifier, or the head of a qualified / member path).
        private static bool GuardReferencesName(AstNode node, string name) => node switch
        {
            IdentifierExpr id => id.Name == name,
            QualifiedIdentifierExpr q => q.Parts.Count > 0 && q.Parts[0] == name,
            BinaryExpr b => GuardReferencesName(b.Left, name) || GuardReferencesName(b.Right, name),
            UnaryExpr u => GuardReferencesName(u.Operand, name),
            MemberAccessExpr m => GuardReferencesName(m.Object, name),
            RoundedDivisionExpr rde => GuardReferencesName(rde.Left, name) || GuardReferencesName(rde.Right, name),
            CallExpr c => GuardReferencesName(c.Target, name) || AnyArgReferencesName(c.Arguments, name),
            _ => false,
        };

        private static bool AnyArgReferencesName(IReadOnlyList<AstNode> args, string name)
        {
            foreach (var a in args)
                if (GuardReferencesName(a, name)) return true;
            return false;
        }

        // The plain-identifier names a match-arm pattern binds (positional args /
        // named field bindings), excluding the `_` discard.
        private static IEnumerable<string> ArmBoundNames(AstNode pattern)
        {
            switch (pattern)
            {
                case CallExpr call:
                    foreach (var arg in call.Arguments)
                        if (arg is IdentifierExpr { Name: var n } && n != "_")
                            yield return n;
                    break;
                case ConstructExpr ctor:
                    foreach (var asn in ctor.Assignments)
                        if (asn is FieldAssignment { Value: IdentifierExpr { Name: var n } } && n != "_")
                            yield return n;
                    break;
            }
        }
    }
}
