using System.Collections.Generic;
using System.Globalization;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim families for decision tables (#394): coverage
/// (<see cref="ModuleVcClaim.DecisionTableCoverage"/>) and per-row
/// reachability (<see cref="ModuleVcClaim.DecisionTableReachability"/>). Fills
/// the §4.7.3 guarantee that a table's rows are proven total for finite/bounded
/// domains and that no row is dead under first-match — a guarantee the fast
/// syntactic tier (TRULIC2013 full-shadow, TRULIC2014 open-domain) only
/// approximated.
///
/// <para><b>Scope.</b> Columns are resolved through their binding (function
/// parameter, shape/entity field, projection <c>state</c>, or <c>value</c>) to
/// a declared type. Integer / Decimal columns and their declared aliases encode to Z3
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
/// <para><b>Code roots and binding.</b> Root enumeration (with entry
/// preconditions), scope/let/guard threading, and path narrowing live in the
/// compiler's binder (<see cref="CodeRootEnumerator"/> /
/// <see cref="BoundSites"/> / <see cref="ExpressionTypes"/>) — this generator
/// only selects <c>table</c> sites and encodes them, so a new language
/// construct is handled once, in the binder, for every consumer.</para>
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
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            // A decorating clause's copy on another arrow (#744, Q5) owes
            // what the clause as written owes, under its one name; a copy
            // that reads it at other types owes its own, named apart.
            if (root.Copy) continue;
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is TableExpr))
                CollectTable(sourceFile, analysis, site.Scope, root.ContextName, root.EntryScope ?? root.ContextName,
                    root.TargetFqn, root.SyntacticExhaustiveness, (TableExpr)site.Node, site.Guards, site.Lets, subjects);
        }
        return subjects;
    }

    private static void CollectTable(
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope,
        string context,
        string named,
        string targetFqn,
        bool syntacticExhaustiveness,
        TableExpr table,
        IReadOnlyList<PathGuard> guards,
        IReadOnlyDictionary<string, AstNode> lets,
        List<ModuleVcSubject> subjects)
    {
        ModuleVcSubject Coverage() => new(
            EntryName: $"vc.table.coverage.{named}.{table.Location.Line}_{table.Location.Column}",
            SourceFile: sourceFile,
            Line: table.Location.Line,
            Column: table.Location.Column,
            TargetFunction: targetFqn,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeCoverage(s, analysis, scope, context, table, guards, lets, ctx.Diagnostics));

        // A row after the closing row is dead without SMT (used where columns
        // are unencodable but the syntactic tier doesn't run: alias-check /
        // transition roots).
        ModuleVcSubject PostWildcardUnreachableSubject(int rowIndex)
        {
            var row = table.Rows[rowIndex];
            return new ModuleVcSubject(
                EntryName: $"vc.table.reach.{named}.{row.Location.Line}_{row.Location.Column}",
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
            if (!HasAllWildcardRow(table))
                subjects.Add(Coverage()); // discharge → Refused (unencodable columns)
            // A row AFTER the closing row is dead under first-match — a fact
            // needing no SMT (the columns are unencodable). On a function /
            // projection / shape / entity root the syntactic TRULIC2013 tier
            // already flags it, so we stay silent there to avoid a
            // double-report; on an alias-check / transition root it does NOT
            // run, so emit an SMT-free reachability result for each such row.
            var closingRow = MatchArmSubsumption.ClosingRowIndex(table, analysis);
            if (closingRow >= 0 && !syntacticExhaustiveness)
            {
                for (var i = closingRow + 1; i < table.Rows.Count; i++)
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
        // pattern (else its `flag = false` slice silent-passes).
        var booleanOnly = true;
        foreach (var c in columns)
            if (c.Kind != ColKind.Bool) { booleanOnly = false; break; }
        if (!(booleanOnly && syntacticExhaustiveness))
            subjects.Add(Coverage());

        // Reachability subjects — one per row (row 0 included: under a refinement
        // the first row can be dead over the refined domain with no prior row to
        // shadow it).
        //
        // A row AFTER the closing row (an all-wildcard `(_)` row or any cover
        // the coverage owner recognizes) is dead by first-match — independent
        // of whether its columns / refinements model.
        // If its SMT reachability would Refuse (an unmodellable column refinement
        // or guard), the dead row silent-passes on a root the syntactic tier
        // doesn't own (alias-check / transition). Emit the SMT-free post-wildcard
        // result for those rows instead — the encodable-column analog of the
        // unencodable-path floor above. On a syntacticExhaustiveness
        // root the TRULIC2013 tier owns the dead-after-closing fact, so stay
        // SMT-only there (no double-report).
        var postWildcardFloor = syntacticExhaustiveness ? -1 : MatchArmSubsumption.ClosingRowIndex(table, analysis);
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
                EntryName: $"vc.table.reach.{named}.{row.Location.Line}_{row.Location.Column}",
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
            // An all-wildcard catch-all row makes ¬(⋁ rows) UNSAT regardless of
            // how the columns encode — coverage is trivially total. Certify it
            // before any per-kind handling (in particular before mixed
            // Boolean+numeric handling), so a provably-total table is never
            // Refused for its column mix. This is a purely syntactic fact, so
            // decide it before constructing the (serialized, ~9ms) Z3 context and
            // planning columns — a table with a catch-all needs neither.
            if (HasAllWildcardRow(table))
                return Verified(subject, ModuleVcClaim.DecisionTableCoverage);

            // Plan columns before the context: an unencodable-column refusal
            // needs no solver either, so it shouldn't pay for a context.
            var columns = PlanColumns(table, scope, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");

            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });

            var boolCount = 0;
            foreach (var c in columns)
                if (c.Kind == ColKind.Bool) boolCount++;

            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns, lets);
            var coverage = enc.Coverage(table, columns);

            using var solver = SolverBounds.NewSolver(ctx);

            // Collect the full asserted set once — the refined domain (inherited
            // alias checks) and the reachable path (enclosing if-branch / arm /
            // row / precondition guards) — so the coverage check and the
            // bounded-vs-open classification reason over the SAME constraints.
            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            // Capture the encoder's accumulated non-negativity / domain axioms
            // (e.g. `items.Length >= 0`) AFTER all encoding, so both the solver and
            // the boundedness region reason over them.
            enc.CollectDomainAxioms(constraints);
            // The length facts LAST of all: every literal a row, a refinement or
            // a guard names is interned by now, and a literal whose length went
            // unstated would leave a dead row reading as reachable.
            enc.CollectStringLengthFacts(columns, constraints);
            foreach (var c in constraints) solver.Assert(c);

            // A purely-Boolean table is a FINITE domain: no bounded-vs-open
            // classification, a gap is simply a missing combination (Failed). This
            // path is only reached for roots the syntactic tier doesn't cover
            // (alias-check / transition), so there is no double-report.
            if (boolCount == columns.Count)
            {
                solver.Assert(ctx.MkNot(coverage));
                return enc.CheckWitness(solver, columns) switch
                {
                    Status.UNSATISFIABLE => Verified(subject, ModuleVcClaim.DecisionTableCoverage),
                    Status.SATISFIABLE => BooleanGap(subject, enc.WitnessFrom(solver.Model, columns), context),
                    _ => SolverUnknownResult(subject, ModuleVcClaim.DecisionTableCoverage, solver,
                        "decision-table coverage"),
                };
            }

            var negCoverage = ctx.MkNot(coverage);
            solver.Assert(negCoverage);
            switch (enc.CheckWitness(solver, columns))
            {
                case Status.UNSATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                case Status.SATISFIABLE:
                {
                    // The gap point is the SAT model; classify bounded-vs-open by
                    // optimizing over the SAME asserted set (region = constraints ∧
                    // ¬coverage), not a harvested threshold mirror.
                    var witness = enc.WitnessFrom(solver.Model, columns);
                    var region = new List<BoolExpr>(constraints) { negCoverage };
                    return ClassifyGap(subject, ctx, region, columns, witness, context);
                }
                default:
                    return SolverUnknownResult(subject, ModuleVcClaim.DecisionTableCoverage, solver,
                        "decision-table coverage");
            }
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            return Refused(subject, ModuleVcClaim.DecisionTableCoverage,
                ModuleVcGenerator.RefusalReasonFor(ex),
                $"refused by decision-table encoder: {ex.Message}");
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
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
    /// <para>The dimensions are the COLUMN consts and nothing else. A string
    /// column's length term is a function OF the column's id, not a column, so
    /// it is never probed: a refinement that pins a length bounds no dimension,
    /// the tail id stays unbounded, and a gap over the strings of that length
    /// stays open. That is the honest reading — the hybrid can say how long an
    /// interned literal is, never how many strings have that length.</para>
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
            if (c.Kind is ColKind.Bool or ColKind.Int
                || SmtEncodingPolicy.SmtEncodingPolicyFunctions.HasDecimalDomain(c.DeclaredType)) continue;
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
        // A bounded-out max/min returns UNKNOWN, which routes to Undecided ⇒
        // Unverified / SolverIncomplete — an honest degrade, never a false verdict.
        using var opt = SolverBounds.NewOptimize(ctx);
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
    private static bool IsInfinite(string bound)
    {
        var s = bound;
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
    /// assert a build-breaking Failed. Internal so the mapping is pinned.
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
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, scope, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");
            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns, lets);

            var row = enc.RowConstraint(table.Rows[rowIndex], columns);
            // The prior-row count is known (= rowIndex), so build the exact-size
            // array directly rather than a resizable list + ToArray.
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

            using var solver = SolverBounds.NewSolver(ctx);
            // A row shadowed only over values the refined type excludes is
            // genuinely dead; a row reachable only for in-domain values must
            // stay reachable — so reachability discharges over the refined
            // domain AND the reachable if-branch path.
            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            // Capture the encoder's accumulated non-negativity / domain axioms
            // (e.g. `items.Length >= 0`) AFTER all encoding, so both the solver and
            // the boundedness region reason over them.
            enc.CollectDomainAxioms(constraints);
            // The length facts LAST of all: every literal a row, a refinement or
            // a guard names is interned by now, and a literal whose length went
            // unstated would leave a dead row reading as reachable.
            enc.CollectStringLengthFacts(columns, constraints);
            foreach (var c in constraints) solver.Assert(c);
            solver.Assert(row);
            solver.Assert(ctx.MkNot(prior));
            var status = enc.CheckWitness(solver, columns);

            switch (status)
            {
                case Status.SATISFIABLE:
                    enc.RequireCompleteWitness();
                    return Verified(subject, ModuleVcClaim.DecisionTableReachability) with { Witness = enc.WitnessFrom(solver.Model, columns).Model };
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
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            return Refused(subject, ModuleVcClaim.DecisionTableReachability,
                ModuleVcGenerator.RefusalReasonFor(ex),
                $"refused by decision-table encoder: {ex.Message}");
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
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

        // The length projection over this column's ids, minted on first use by
        // `Encoding.LengthFuncFor` and null while no refinement or guard reads
        // `.Length`. Shared with a duplicate input, whose length is the same
        // variable's.
        public FuncDecl? LengthOf { get; set; }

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
            LengthOf = other.LengthOf;
        }
    }

    /// <summary>
    /// Resolve every column of <paramref name="table"/> to an encodable
    /// <see cref="Column"/> (Integer → Int, Decimal → Real, String →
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
            var baseType = analysis.BaseTypeName(declaredType);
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
        var node = ExpressionTypes.PeelValueAccess(input, scope, analysis);
        return (ExpressionTypes.TypeNameOf(node, scope, analysis), ExpressionTypes.DescribeInput(node));
    }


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
    /// catch-all, so a malformed table without a valid catch-all still
    /// Refuses. Rows after the closing row
    /// (<see cref="MatchArmSubsumption.ClosingRowIndex"/>) are dead, but
    /// coverage keeps this narrower shortcut: a table that closes another way
    /// still asks Z3, or refuses where Z3 cannot read its guards.</summary>
    private static bool HasAllWildcardRow(TableExpr table) =>
        FirstAllWildcardRowIndex(table) >= 0;

    /// <summary>Index of the first row that is a genuine all-wildcard catch-all —
    /// its pattern count EQUALS the table's column count AND every pattern is a
    /// wildcard — so coverage is trivially total and rows after it are dead under
    /// first-match; or -1 if none.
    /// <para>Used through <see cref="HasAllWildcardRow"/>. The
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
            // not a catch-all (align with PlanColumns → Refuse).
            if (row.Patterns.Count != table.InputVars.Count) continue;
            var allWild = true;
            foreach (var p in row.Patterns)
            {
                if (!ExpressionTypes.IsWildcard(p)) { allWild = false; break; }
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
        private bool _completeWitness = true;
        private readonly List<(Column Column, Expr Value)> _hybridBindings = new();
        private readonly Dictionary<string, Expr> _witnessTerms = new(System.StringComparer.Ordinal);

        public Expr[] WitnessTerms(IReadOnlyList<Column> columns) =>
            [.. columns.Select(column => column.Const!), .. _witnessTerms.Values];

        public Status CheckWitness(BoundedSolver solver, IReadOnlyList<Column> columns) =>
            _encoder.CheckWitness(solver, _encoder.DomainAxioms, WitnessTerms(columns));

        public void RequireCompleteWitness()
        {
            if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, false, _completeWitness))
                throw new EncoderUnknownException("a complete witness cannot be validated because a path constraint or definition was not encoded");
        }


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
            //
            // Built through the module-VC factory so a guard, a `let` or a
            // refinement that calls a same-module function reaches the proof
            // tier's inliner (#897). The member-type resolver above and the
            // absent member-check resolver are passed through unchanged, so no
            // projection range and no alias axiom moves.
            // Not held: the encoder's fallback delegate is bound to the inliner,
            // so the inliner lives exactly as long as the encoder that needs it.
            _encoder = SmtEncoder.ForModuleVc(
                ctx,
                analysis,
                (declaringType, member) =>
                {
                    var parts = declaringType.Split('.');
                    if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
                    {
                        var vt = analysis.VariantNamedFieldTypeName(parts[parts.Length - 3], parts[parts.Length - 1], member);
                        return vt is null ? null : (analysis.BaseTypeName(vt) ?? vt);
                    }
                    return analysis.MemberBaseTypeName(declaringType, member);
                },
                withMemberChecks: false);
        }

        private IReadOnlyDictionary<string, AstNode> _lets = new Dictionary<string, AstNode>();

        public void Bind(IReadOnlyList<Column> columns, IReadOnlyDictionary<string, AstNode> lets)
        {
            _lets = lets;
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
                if (lets.ContainsKey(c.Label))
                {
                    _encoder.SeedBaseType(c.Const, _analysis.BaseTypeName(c.DeclaredType));
                    _encoder.SeedIntWidth(c.Const, SmtExprEncoder.WidthForBaseType(_analysis.BaseTypeName(c.DeclaredType)));
                }
                else _encoder.NoteInput(c.Const, _analysis.BaseTypeName(c.DeclaredType));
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
                if (_lets.ContainsKey(c.Label)) continue;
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
        /// non-negativity of a heuristic size projection (<c>items.Length &gt;=
        /// 0</c>, #500). Without them Z3 could make <c>items.Length</c> negative and
        /// treat an unreachable <c>Length &lt; 0</c> branch as reachable, reporting
        /// a bounded gap / dead row that can't occur at runtime. Call AFTER
        /// all other encoding so every accumulated axiom is captured, and assert the
        /// result into the solver AND the boundedness region.
        /// </summary>
        public void CollectDomainAxioms(List<BoolExpr> into)
        {
            foreach (var axiom in _encoder.DomainAxioms)
                into.Add(axiom);
        }

        /// <summary>
        /// The length projection over a String-hybrid column's ids: one
        /// uninterpreted <c>len : Int → Int</c> per column, minted on first use.
        /// </summary>
        /// <remarks>
        /// <para>The hybrid gives each distinct literal a fresh id and leaves the
        /// TAIL — every string no row and no refinement names — as the rest of
        /// the integers. A length refinement has to reach both halves, and this
        /// is how: <see cref="CollectStringLengthFacts"/> pins <c>len</c> at each
        /// interned id to that literal's own length, and says nothing about the
        /// tail beyond non-negativity. So a tail value of the required length
        /// still exists, which is what keeps an uncovered region of such strings
        /// a real gap rather than one the refinement argues away.</para>
        /// <para>Per COLUMN, not per table: two String columns are two variables,
        /// and one function over both would make their lengths a function of the
        /// id alone — which is true only because the ids come from one interner,
        /// and is not something this encoding should lean on. A duplicate input
        /// (<c>table (zip, zip)</c>) shares the column's const, interner and this
        /// function through <see cref="Column.ShareWith"/>.</para>
        /// </remarks>
        private FuncDecl LengthFuncFor(Column col) =>
            col.LengthOf ??= _ctx.MkFuncDecl($"len_col{col.Index}", _ctx.IntSort, _ctx.IntSort);

        /// <summary>
        /// The facts that make <c>len</c> mean the length a run reports: one per
        /// interned literal, plus non-negativity of the column's own length.
        /// </summary>
        /// <remarks>
        /// <para>Call AFTER every literal is interned — rows, refinements and
        /// guards all intern — or a literal named only by a row would carry a
        /// free length and a dead row could read as reachable.</para>
        /// <para>The length of a literal is <see cref="TrulicString.Length"/>,
        /// the same function the emitted code calls, so the encoder counts code
        /// points exactly as <c>.Length</c> does at run time (§3.1.2). Reading
        /// the .NET <c>string.Length</c> here would count UTF-16 code units and
        /// disagree with the runtime on any astral character.</para>
        /// <para>Nothing PINS the length of a value no literal names, beyond the
        /// non-negativity above. That silence is the soundness of the whole
        /// scheme: the tail keeps every length the refinement admits, so a gap
        /// over it survives.</para>
        /// </remarks>
        public void CollectStringLengthFacts(IReadOnlyList<Column> columns, List<BoolExpr> into)
        {
            var literals = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            foreach (var (column, value) in _hybridBindings)
                foreach (var literal in column.StringIds)
                {
                    if (!literals.TryGetValue(literal.Key, out var text))
                    {
                        text = _ctx.MkConst("__table_text_" + literals.Count, value.Sort);
                        literals.Add(literal.Key, text);
                    }
                    into.Add(_ctx.MkIff(_ctx.MkEq(column.Const!, _ctx.MkInt(literal.Value)), _ctx.MkEq(value, text)));
                }
            if (literals.Count > 1) into.Add(_ctx.MkDistinct(literals.Values.ToArray()));
            var recorded = new HashSet<uint>();
            foreach (var col in columns)
            {
                if (col.LengthOf is not { } len) continue;
                // A duplicate input shares the function; its facts are one set.
                if (!recorded.Add(len.Id)) continue;

                into.Add(_ctx.MkGe((ArithExpr)_ctx.MkApp(len, col.Const!), _ctx.MkInt(0)));
                foreach (var interned in col.StringIds)
                {
                    into.Add(_ctx.MkEq(
                        _ctx.MkApp(len, _ctx.MkInt(interned.Value)),
                        _ctx.MkInt(TrulicString.Length(interned.Key))));
                }
            }
        }

        /// <summary>
        /// The <c>.Length</c> projection a comparison carries: the name of its
        /// receiver, and the side it sits on. Null when neither side is one.
        /// </summary>
        /// <remarks>
        /// The one owner of the shape test. A caller that must find the COLUMN
        /// reads the receiver's name here and hands the side to
        /// <see cref="LengthComparison"/>, which then tests no shape of its own
        /// — the guard used to scan every column label and make the same test
        /// the comparison immediately made again.
        /// </remarks>
        private static (string Subject, bool OnLeft)? LengthProjection(BinaryExpr b) =>
            LengthReceiver(b.Left) is { } left ? (left, true)
            : LengthReceiver(b.Right) is { } right ? (right, false)
            : null;

        // The receiver of a `<name>.Length` read, in either spelling the parser
        // produces: a member access when the receiver is an expression, a
        // two-part qualified name when it is a bare identifier. Null for
        // anything else.
        private static string? LengthReceiver(AstNode node) => node switch
        {
            MemberAccessExpr { MemberName: "Length", Object: IdentifierExpr id } => id.Name,
            QualifiedIdentifierExpr { Parts.Count: 2 } q
                when string.Equals(q.Parts[1], "Length", System.StringComparison.Ordinal) => q.Parts[0],
            _ => null,
        };

        /// <summary>
        /// A String-hybrid column's <c>.Length</c> compared with an integer
        /// literal, or null when the other side is not one.
        /// </summary>
        /// <remarks>
        /// The integer side is a LITERAL and nothing wider. A term reading the
        /// column itself would be a claim about the id, which denotes nothing
        /// about the string; a term reading another column would relate two
        /// variables the hybrid models independently. Both refuse, as they did
        /// before this shape was encoded at all.
        /// <para>Which side the projection sits on is the CALLER's answer, from
        /// <see cref="LengthProjection"/>, so the shape is read once.</para>
        /// </remarks>
        private BoolExpr? LengthComparison(BinaryExpr b, Column col, bool projectionOnLeft)
        {
            if (b.Operator is not ("==" or "!=" or "<" or "<=" or ">" or ">=")) return null;

            var op = b.Operator;
            var other = projectionOnLeft ? b.Right : b.Left;
            if (!projectionOnLeft)
            {
                // The projection sits on the right, so the ordering flips with it.
                op = op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };
            }

            if (other is not LiteralExpr { Kind: LiteralKind.Integer } lit
                || !long.TryParse(lit.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return null;
            }

            var length = (ArithExpr)_ctx.MkApp(LengthFuncFor(col), col.Const!);
            var bound = (ArithExpr)_ctx.MkInt(n);
            return op switch
            {
                "==" => _ctx.MkEq(length, bound),
                "!=" => _ctx.MkNot(_ctx.MkEq(length, bound)),
                "<" => _ctx.MkLt(length, bound),
                "<=" => _ctx.MkLe(length, bound),
                ">" => _ctx.MkGt(length, bound),
                _ => _ctx.MkGe(length, bound),
            };
        }

        // `value.Length <op> <integer literal>` in a column's inherited
        // refinement, where the subject is always `value`.
        private BoolExpr? LengthRefinement(BinaryExpr b, Column col)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!string.Equals(projection.Subject, "value", System.StringComparison.Ordinal)) return null;
            return LengthComparison(b, col, projection.OnLeft);
        }

        // Encode a String-hybrid column's inherited refinement over the literal-id
        // map: conjunction/disjunction/negation of `value == "lit"` / `value !=
        // "lit"` comparisons, plus `value.Length <op> <integer literal>` over the
        // length projection. Any other shape (ordering `<`/`>` on the string, a
        // format or `startsWith` projection, a non-literal operand) is not
        // modellable by the id hybrid, so it throws EncoderUnknownException → the
        // discharge Refuses instead of silently discharging a string table while
        // ignoring the refinement.
        private BoolExpr EncodeStringRefinement(AstNode node, Column col)
        {
            switch (node)
            {
                case BinaryExpr { Operator: "&&" } b:
                    return _ctx.MkAnd(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BinaryExpr { Operator: "||" } b:
                    return _ctx.MkOr(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                // `value.Length <op> <integer literal>`, in any of the six
                // comparisons. Tried before the equality arm below, which reads
                // `value` itself and would call `value.Length` a non-literal
                // operand.
                case BinaryExpr cmp when LengthRefinement(cmp, col) is { } length:
                    return length;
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
        // can't model — an equality against a non-literal, or a format / ordering
        // constraint where `value` may not even appear literally. Does NOT assert
        // a specific offending shape (a `value.matches(...)` check is not a
        // "value == non-literal"); states only what the hybrid models, which now
        // includes `.Length` against an integer literal.
        private static EncoderUnknownException StringRefinementUnmodelled(Column col) =>
            new($"string column `{col.Label}`'s refinement cannot be modeled by the string-hybrid " +
                "solver (equality / membership over string literals, and `.Length` against an " +
                "integer literal, are what it models; format, `matches`, `startsWith`, ordering, " +
                "cross-column and non-literal comparisons are not)");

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
            // being dropped over an unbound `self` → a false open/gap.
            //
            // Gated on `self` NOT being a real in-scope binding — `self` is not a
            // reserved word, so a user function with a genuine `self: Order` param
            // must keep `self.Amount` intact: stripping it would drop the
            // `a == self.Amount` equality and the guard narrowing the column,
            // making a dead row read reachable (silent pass) or the table falsely
            // Refuse. In a transition the scope holds the bare field names
            // (never a `self` key), so the normalization still fires there.
            if (!scope.ContainsKey("self"))
            {
                var normLets = new Dictionary<string, AstNode>(lets.Count, System.StringComparer.Ordinal);
                foreach (var (n, init) in lets) normLets[n] = SelfFieldNormalizer.Normalize(init);
                var normGuards = new List<PathGuard>(guards.Count);
                foreach (var g in guards)
                    normGuards.Add(g with
                    {
                        Node = SelfFieldNormalizer.Normalize(g.Node),
                        CompanionGuard = g.CompanionGuard is null ? null : SelfFieldNormalizer.Normalize(g.CompanionGuard),
                    });
                lets = normLets;
                guards = normGuards;
            }

            // The COLUMN env keys each table column to its const — used for the
            // column-relevance gates (`FreeIdentifiers.ReferencesAny`) and String-hybrid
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
            // doesn't use it. A let that IS a column stays reachable (seeded
            // by its label), so its own alias chain — and refinement — is still
            // asserted.
            var referenced = new HashSet<string>(System.StringComparer.Ordinal);
            var work = new Stack<string>();
            foreach (var c in columns) work.Push(c.Label);
            // One scratch set reused across the guard frontier and every let
            // edge (Clear+Collect) — this closure runs per table site, so a
            // fresh set per edge would be avoidable GC pressure.
            var heads = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var g in guards)
            {
                if (g.SubjectVar is null && g.RowPatterns is null) FreeIdentifiers.CollectHeads(g.Node, heads);
                if (g.SubjectVar is { } subjectName) work.Push(subjectName);
                foreach (var pair in g.RowPatterns ?? []) work.Push(pair.Var);
                if (g.CompanionGuard is { } comp) FreeIdentifiers.CollectHeads(comp, heads);
            }
            foreach (var name in heads) work.Push(name);
            while (work.Count > 0)
            {
                var name = work.Pop();
                if (!referenced.Add(name)) continue;
                if (!lets.TryGetValue(name, out var init)) continue;
                heads.Clear();
                FreeIdentifiers.CollectHeads(init, heads);
                foreach (var head in heads) work.Push(head);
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
                // value. An UNENCODABLE inherited check (e.g. a String
                // `value.contains("@")`) PROPAGATES → the table Refuses honestly, the
                // same encode-or-refuse discipline column checks follow: swallowing
                // it would drop the refinement, widening the domain so a row dead
                // only under the check reads as reachable — a silent pass.
                var baseType = _analysis.BaseTypeName(type) ?? type;
                var bindConst = _ctx.MkConst($"__bind_{name}", SmtTypeMapping.SortFor(_ctx, baseType));
                bindingEnv[name] = bindConst;
                if (lets.ContainsKey(name))
                {
                    _encoder.SeedBaseType(bindConst, baseType);
                    _encoder.SeedIntWidth(bindConst, SmtExprEncoder.WidthForBaseType(baseType));
                    continue;
                }
                _encoder.NoteInput(bindConst, baseType);
                var checkEnv = new Dictionary<string, Expr> { ["value"] = bindConst };
                foreach (var clause in _analysis.CollectInheritedChecks(type))
                    into.Add(_encoder.EncodeBool(clause.Condition, checkEnv)); // may throw → Refused
            }

            // Solver-side let-equalities (subsumes the collector-side alias remap):
            // for every in-scope `let name = initializer`, assert
            // `nameConst == encode(initializer)` whenever the initializer encodes
            // and its sort matches. Z3 then resolves ALL aliasing uniformly — a
            // bare identifier (`s == x`, so `(< 0, >= 0)` over `table (s, x)` is
            // UNSAT → dead row), a field projection (`amount ==
            // order.Amount`, so a guard on `order.Amount` narrows `amount`),
            // or arithmetic (`s == x + 1`). Asserting a TRUE defining equality only
            // adds correct constraints: it removes spurious gaps and makes
            // impossible rows UNSAT, and can never introduce a silent pass. An
            // unencodable initializer is simply not asserted (the honest residual).
            var pending = lets.OrderBy(pair => pair.Value.Location.Line)
                .ThenBy(pair => pair.Value.Location.Column).ToList();
            void InitializersBefore(SourceLocation? location)
            {
                while (pending.Count > 0 && (location is null
                    || pending[0].Value.Location.Line < location.Line
                    || pending[0].Value.Location.Line == location.Line && pending[0].Value.Location.Column < location.Column))
                {
                    var (name, initializer) = pending[0];
                    pending.RemoveAt(0);
                    Initializer(name, initializer);
                }
            }
            void Initializer(string name, AstNode initializer)
            {
                if (!bindingEnv.TryGetValue(name, out var nameConst)) return;
                // A `let` that IS a table column carries its own defining equality.
                // Dropping it (unencodable initializer, or a sort mismatch — e.g. a
                // String projection `let z = order.Zone` whose encoder result is the
                // uninterpreted String sort, not the column's id-hybrid Int) leaves
                // the column FREE. That is sound for coverage (a larger domain), but
                // for reachability a row dead only via a guard over the initializer's
                // source (`order.Zone == "def"`) then reads reachable — a silent
                // pass. So a column whose own definition can't be faithfully
                // encoded Refuses the table, the same encode-or-refuse discipline the
                // column's checks/guards follow. A non-column auxiliary binding stays
                // the honest residual: not asserting its equality only widens the
                // domain of a free helper const, never a column we certify over.
                var isColumn = byLabel.ContainsKey(name);
                Expr encoded;
                var depth = _encoder.PathDepth;
                _encoder.PushPathGuard(_ctx.MkAnd(into.ToArray()));
                try { encoded = _encoder.Encode(initializer, bindingEnv); }
                catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException && !isColumn) { _completeWitness = false; return; }
                finally { _encoder.TrimPath(depth); }
                if (encoded.Sort == nameConst.Sort)
                    into.Add(_ctx.MkEq(nameConst, encoded));
                else if (isColumn)
                    throw new EncoderUnknownException(
                        $"decision-table column '{name}' is a let-alias whose initializer encodes to sort " +
                        $"{encoded.Sort} but the column is {nameConst.Sort} (e.g. a String projection vs the " +
                        "id-hybrid): refusing rather than dropping the column's defining equality (:1331)");
                else _completeWitness = false;
            }

            foreach (var (name, term) in bindingEnv)
                if (!env.ContainsKey(name)) _witnessTerms[name] = term;
            if (guards.Count == 0) { InitializersBefore(null); return; }
            // A subject or prior-row pattern encodes as a table cell does. One the
            // column cannot be predicated on throws, so the table Refuses rather
            // than narrow unsoundly. A bare name is no catch-all (#674).
            foreach (var g in guards)
            {
                InitializersBefore(g.Node.WrittenLocation ?? g.Node.Location);
                var depth = _encoder.PathDepth;
                _encoder.PushPathGuard(_ctx.MkAnd(into.ToArray()));
                try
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
                        BoolExpr pe;
                        try { pe = PathPattern(var, pat, bindingEnv, byLabel, bind: false, out _); }
                        catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { drop = true; break; }
                        conj = conj is null ? pe : _ctx.MkAnd(conj, pe);
                    }
                    if (drop) { _completeWitness = false; continue; }
                    var rowConj = conj ?? _ctx.MkTrue(); // all-wildcard row matched everything
                    into.Add(g.Negated ? _ctx.MkNot(rowConj) : rowConj);
                    continue;
                }
                if (g.SubjectVar is { } v)
                {
                    try
                    {
                        var pattern = PathPattern(v, g.Node, bindingEnv, byLabel, !g.Negated, out var patternEnv);
                        if (g.CompanionGuard is { } companion)
                        {
                            var patternDepth = _encoder.PathDepth;
                            _encoder.PushPathGuard(pattern);
                            BoolExpr companionPredicate;
                            try { companionPredicate = EncodeGuardBool(companion, patternEnv, byLabel); }
                            finally { _encoder.TrimPath(patternDepth); }
                            pattern = _ctx.MkAnd(pattern, companionPredicate);
                        }
                        into.Add(g.Negated ? _ctx.MkNot(pattern) : pattern);
                    }
                    catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { _completeWitness = false; }
                    continue;
                }
                // A boolean guard that references a table column MUST encode or the
                // table Refuses (dropping a real column constraint would be a false
                // Verify). One that references NO column directly may still narrow a
                // column THROUGH a let-equality it shares a binding with (a guard on
                // `order.Amount` where `amount == order.Amount`) — so try to
                // encode it over the binding env and assert on success; a genuinely
                // unrelated or unencodable one (`if flag`, an unmodelled projection)
                // is dropped, never Refused.
                if (FreeIdentifiers.ReferencesAny(g.Node, env.ContainsKey))
                {
                    var pred = EncodeGuardBool(g.Node, bindingEnv, byLabel); // may throw → Refused
                    into.Add(g.Negated ? _ctx.MkNot(pred) : pred);
                }
                else
                {
                    BoolExpr pred;
                    try { pred = EncodeGuardBool(g.Node, bindingEnv, byLabel); }
                    catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { _completeWitness = false; continue; }
                    into.Add(g.Negated ? _ctx.MkNot(pred) : pred);
                }
                }
                finally
                {
                    _encoder.TrimPath(depth);
                }
            }
            InitializersBefore(null);
        }

        private BoolExpr PathPattern(string name, AstNode pattern, Dictionary<string, Expr> env,
            Dictionary<string, Column> columns, bool bind, out Dictionary<string, Expr> bindings)
        {
            bindings = new Dictionary<string, Expr>(env, System.StringComparer.Ordinal);
            if (columns.TryGetValue(name, out var column)) return EncodePattern(column, pattern);
            if (!env.TryGetValue(name, out var subject))
                throw new EncoderUnknownException($"path subject `{name}` has no encoded input");
            var predicate = _encoder.PatternPredicate(pattern, subject, bindings);
            if (bind)
                foreach (var (binding, value) in bindings)
                    if (env.TryGetValue(binding, out var known) && !known.Equals(value))
                    {
                        if (columns.TryGetValue(binding, out var hybrid) && hybrid.Kind == ColKind.StringHybrid)
                            _hybridBindings.Add((hybrid, value));
                        else
                            predicate = _ctx.MkAnd(predicate, _ctx.MkEq(known, value));
                    }
            return predicate;
        }

        /// <summary>
        /// Encode an enclosing boolean guard over the column consts, routing any
        /// sub-expression that touches a StringHybrid column through the SAME
        /// modellability gate as string refinements: only equality /
        /// inequality against a string LITERAL interned in that column's own space
        /// is modellable. ANY other String-column form — a member projection
        /// (<c>z.Length</c>), an ordering, or a cross-column comparison — is not
        /// related to the real string values under the id hybrid, so
        /// it throws <see cref="EncoderUnknownException"/> → the table Refuses
        /// rather than assert a meaningless relation and false-Verify a dead row.
        /// Boolean structure (&amp;&amp; / || / !) recurses; a String-free
        /// leaf (numeric / Boolean) goes through the generic encoder unchanged.
        /// </summary>
        private BoolExpr EncodeGuardBool(
            AstNode node, IReadOnlyDictionary<string, Expr> env, Dictionary<string, Column> byLabel)
        {
            switch (node)
            {
                case BinaryExpr { Operator: "&&" or "||" } b:
                {
                    var left = EncodeGuardBool(b.Left, env, byLabel);
                    var isAnd = b.Operator == "&&";
                    _encoder.PushPathGuard(isAnd ? left : _ctx.MkNot(left), [b.Left.Location.Line]);
                    BoolExpr right;
                    try { right = EncodeGuardBool(b.Right, env, byLabel); }
                    finally { _encoder.PopPathGuard(); }
                    return isAnd ? _ctx.MkAnd(left, right) : _ctx.MkOr(left, right);
                }
                case UnaryExpr { Operator: "!" } u:
                    return _ctx.MkNot(EncodeGuardBool(u.Operand, env, byLabel));
                // The same-owner rule: a guard reads `.Length` exactly where a
                // refinement does, or the two would disagree about what the
                // hybrid models.
                case BinaryExpr cmp when LengthGuard(cmp, byLabel) is { } length:
                    return length;
                case BinaryExpr { Operator: "==" or "!=" } b when TouchesAnyStringColumn(b, byLabel):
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
                    if (TouchesAnyStringColumn(node, byLabel)) throw StringGuardUnmodelled();
                    return _encoder.EncodeBool(node, env); // may throw → Refused
            }
        }

        // `stringColumn.Length <op> <integer literal>` over a String-hybrid
        // column, or null when the node is not that shape. The projection NAMES
        // its own receiver, so the column is read from the node rather than
        // found by making the same shape test against every label; a guard over
        // a column this table does not have falls through to the generic
        // encoder as before.
        private BoolExpr? LengthGuard(BinaryExpr b, Dictionary<string, Column> byLabel)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!byLabel.TryGetValue(projection.Subject, out var col)) return null;
            if (col.Kind != ColKind.StringHybrid) return null;
            return LengthComparison(b, col, projection.OnLeft);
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

        // Whether any referenced head identifier names a StringHybrid column —
        // via the shared, exhaustive FreeIdentifiers walk, so a node kind added
        // to the traversal is covered here automatically.
        private static bool TouchesAnyStringColumn(AstNode node, Dictionary<string, Column> byLabel) =>
            FreeIdentifiers.ReferencesAny(node,
                n => byLabel.TryGetValue(n, out var c) && c.Kind == ColKind.StringHybrid);

        // The StringHybrid column a bare identifier names, or null.
        private static Column? StringColumn(AstNode node, Dictionary<string, Column> byLabel) =>
            node is IdentifierExpr id && byLabel.TryGetValue(id.Name, out var c) && c.Kind == ColKind.StringHybrid
                ? c
                : null;

        // Shared refusal wording with the refinement gate (StringRefinementUnmodelled)
        // so guards and refinements agree on what the id-hybrid can model.
        private static EncoderUnknownException StringGuardUnmodelled() =>
            new("a String-column guard cannot be modeled by the string-hybrid solver beyond " +
                "equality / inequality against a string literal and `.Length` against an integer " +
                "literal; format, `matches`, `startsWith`, ordering, and cross-column comparisons " +
                "are not modelled");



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
            if (ExpressionTypes.IsWildcard(pattern)) return _ctx.MkTrue();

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

        public (WitnessModel Model, string Rendered) WitnessFrom(
            RemoteModel model, IReadOnlyList<Column> columns)
        {
            RequireCompleteWitness();
            var fields = new Dictionary<string, WitnessModel>(System.StringComparer.Ordinal);
            foreach (var (name, term) in _witnessTerms)
                fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(term)));
            var parts = new List<string>(columns.Count);
            foreach (var c in columns)
            {
                var raw = model.Eval(c.Const!);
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

        private static string RenderValue(Column col, string value)
        {
            if (col.Kind == ColKind.StringHybrid)
                return RenderStringHybridValue(col.StringById, value);
            return Z3Values.Render(value);
        }
    }

    /// <summary>
    /// Render a String-hybrid column's model value: the quoted literal when the
    /// id maps to a listed string, else the "other than the listed literals"
    /// fallback. An unlisted string is an unconstrained id, so Z3 can pick a
    /// value beyond int32 — range-check on <c>BigInteger</c> before the cast
    /// (<c>IntNum.Int</c> throws on overflow) instead of crashing. Internal so
    /// the overflow guard can be pinned directly.
    /// <para>A value a length refinement admits but no row names falls in that
    /// same fallback: the model fixes an id and a length, never a string, so
    /// the witness names the REGION ("a string other than the listed
    /// literals") rather than invent a member of it. Naming one would be a
    /// string the encoding never chose.</para>
    /// </summary>
    internal static string RenderStringHybridValue(
        IReadOnlyDictionary<int, string> byId, string value)
    {
        if (System.Numerics.BigInteger.TryParse(value, CultureInfo.InvariantCulture, out var number)
            && number >= 0 && number <= int.MaxValue
            && byId.TryGetValue((int)number, out var s))
            return $"\"{EscapeStringLiteral(s)}\"";
        return "<a string other than the listed literals>";
    }

    internal static string RenderStringHybridValue(
        IReadOnlyDictionary<int, string> byId, Expr value) =>
        RenderStringHybridValue(byId, value.ToString());

    // Escape a witness string's quotes / backslashes / control characters so the
    // rendered counterexample stays an unambiguous, pasteable literal.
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

    // ------------------------------------------------------------------
    // Result helpers
    // ------------------------------------------------------------------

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

    /// <summary>A row after the closing row
    /// (<see cref="MatchArmSubsumption.ClosingRowIndex"/>) is
    /// unreachable under first-match — a fact reported without SMT. Used on
    /// roots the syntactic TRULIC2013 tier doesn't cover (alias-check /
    /// transition) both when the columns are unencodable (no predicate can be
    /// built) and when they encode but SMT reachability would Refuse under an
    /// unmodellable column refinement; the shadowing holds regardless of column
    /// modellability.</summary>
    private static VerificationResult PostWildcardUnreachable(
        ModuleVcSubject subject, string context, int rowIndex) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: $"decision-table row {rowIndex + 1} in `{context}` is unreachable: " +
                     "the rows before it already match every input (first-match shadowing)",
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
        ModuleVcSubject subject, ModuleVcClaim claim, BoundedSolver solver, string what) =>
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
}
