using System.Collections.Generic;
using System.Globalization;
using Microsoft.Z3;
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
/// <c>Int</c>/<c>Real</c> sorts (linear arithmetic — decidable); a refined
/// alias column additionally asserts its inherited <c>check</c> clauses so the
/// discharge ranges over the <em>refined</em> domain, not the base primitive.
/// String columns use a syntactic hybrid — each distinct string literal is a
/// fresh integer id, so equal literals overlap and distinct literals are
/// disjoint, and the unbounded string domain is the unbounded integer. A column
/// of any other sort (Boolean, union, enum, shape, date, or an unresolved type)
/// is <b>unencodable</b>: the whole table's coverage VC <c>Refuses</c> via the
/// four-state contract (ADR-0003) rather than silently passing.</para>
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
                foreach (var site in TableSites.Collect(root.Node, root.Scope, analysis))
                    CollectTable(sourceFile, analysis, site.Scope, root.ContextName, root.TargetFqn, site.Table, subjects);
            }
        }
        return subjects;
    }

    /// <summary>
    /// A lowered code position that can contain a <c>table</c>, paired with the
    /// value scope visible there (binding name → declared type) so columns type
    /// correctly, the short context name used in messages, and the VC target FQN.
    /// </summary>
    private readonly record struct CodeRoot(
        AstNode Node,
        IReadOnlyDictionary<string, string> Scope,
        string ContextName,
        string TargetFqn);

    private static IEnumerable<CodeRoot> CodeRoots(ModuleDecl module, AstNode decl)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var scope = ParamScope(fn.Params);
                var target = $"{module.Name}.{fn.Name}";
                if (fn.Body is not null)
                    yield return new CodeRoot(fn.Body, scope, fn.Name, target);
                foreach (var root in CheckRoots(fn.Checks, scope, fn.Name, target))
                    yield return root;
                break;
            }
            case ShapeDecl shape:
                foreach (var root in CheckRoots(
                    shape.Checks, FieldScope(shape.Fields), shape.Name, $"{module.Name}.{shape.Name}"))
                    yield return root;
                break;
            case EntityDecl entity:
                foreach (var root in CheckRoots(
                    entity.Checks, FieldScope(entity.Fields), entity.Name, $"{module.Name}.{entity.Name}"))
                    yield return root;
                break;
            case TypeAliasDecl alias:
            {
                // A refined alias's check ranges over `value`, typed by the base.
                var scope = new Dictionary<string, string>(1) { ["value"] = alias.BaseType.Name };
                foreach (var root in CheckRoots(alias.Checks, scope, alias.Name, $"{module.Name}.{alias.Name}"))
                    yield return root;
                break;
            }
            case ProjectionDecl proj:
            {
                var target = $"{module.Name}.{proj.Name}";
                // The implicit `state` accumulator is typed by the projection.
                var initScope = new Dictionary<string, string>(1) { ["state"] = proj.Name };
                yield return new CodeRoot(proj.InitBlock, initScope, proj.Name, target);
                foreach (var handler in proj.Handlers)
                {
                    var scope = new Dictionary<string, string>(2)
                    {
                        ["state"] = proj.Name,
                        [handler.BindingName] = handler.EventVariantName,
                    };
                    yield return new CodeRoot(handler.Body, scope, proj.Name, target);
                }
                break;
            }
        }
    }

    private static IEnumerable<CodeRoot> CheckRoots(
        IReadOnlyList<CheckClause> checks,
        IReadOnlyDictionary<string, string> scope,
        string contextName,
        string target)
    {
        foreach (var check in checks)
        {
            yield return new CodeRoot(check.Condition, scope, contextName, target);
            yield return new CodeRoot(check.RejectsExpr, scope, contextName, target);
        }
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
        TableExpr table,
        List<ModuleVcSubject> subjects)
    {
        // Ownership. A numeric/string literal-threshold table gets the full
        // treatment (coverage + reachability). A purely-Boolean literal table
        // is owned for REACHABILITY only: the syntactic tier handles boolean
        // exhaustiveness (coverage) and all-wildcard shadows (TRULIC2013/2014)
        // but NOT a duplicate covered row (`(true); (true); (false)` — the
        // second row is dead with no diagnostic), which is a finite-domain
        // reachability defect this family closes. A table that is neither is a
        // different family's concern and is left out (not a silent pass — the
        // syntactic tier still covers it).
        var literalThreshold = IsLiteralThresholdTable(table);
        var booleanLiteral = HasBooleanLiteralPattern(table);
        if (!literalThreshold && !booleanLiteral) return;

        // Coverage subject — only for numeric/string tables. Boolean coverage
        // stays with the syntactic exhaustiveness tier (no double-reporting);
        // a mixed table carrying a Boolean column has its coverage discharge
        // Refuse for that reason. When a column is unencodable the discharge
        // Refuses; otherwise it proves totality.
        if (literalThreshold)
        {
            subjects.Add(new ModuleVcSubject(
                EntryName: $"vc.table.coverage.{context}.{table.Location.Line}_{table.Location.Column}",
                SourceFile: sourceFile,
                Line: table.Location.Line,
                Column: table.Location.Column,
                TargetFunction: targetFqn,
                Claim: ModuleVcClaim.DecisionTableCoverage,
                Tier: VcTier.Fast,
                Discharge: (s, ctx) => DischargeCoverage(s, analysis, scope, context, table, ctx.Diagnostics)));
        }

        // Reachability subjects — one per row, but only when every column
        // encodes. If a column is unencodable the reachability predicate cannot
        // be built, so the single coverage Refusal is the honest signal and no
        // reachability rows are emitted (they would each duplicate the same
        // refusal). Row 0 is included: under a refinement the first row can be
        // dead over the refined domain (e.g. `(< 0)` for a positive type), and
        // it has no prior-row disjunction to shadow it, so it would otherwise
        // ship unchecked.
        if (PlanColumns(table, scope, analysis) is null) return;
        for (var i = 0; i < table.Rows.Count; i++)
        {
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
                Discharge: (s, ctx) => DischargeReachability(s, analysis, scope, context, table, rowIndex, ctx.Diagnostics)));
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
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, scope, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");
            // Boolean-column coverage is the syntactic exhaustiveness tier's
            // job (this family owns booleans for reachability only), and a
            // Boolean column is not a numeric/string dimension the tail probe
            // models — so a table carrying one refuses coverage here.
            foreach (var c in columns)
            {
                if (c.Kind == ColKind.Bool)
                    throw new EncoderUnknownException(
                        $"Boolean column `{c.Label}` coverage is handled by the syntactic exhaustiveness tier");
            }
            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns);

            var coverage = enc.Coverage(table, columns);

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);
            // Range the discharge over the refined domain: assert each column's
            // inherited refined-alias checks (and harvest their bound constants
            // into the tail probe) before the negated coverage.
            enc.AssertRefinements(solver, columns, harvestThresholds: true);
            solver.Assert(ctx.MkNot(coverage));
            var status = solver.Check();

            switch (status)
            {
                case Status.UNSATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                case Status.SATISFIABLE:
                    return ClassifyGap(subject, ctx, solver, enc, columns, context);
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
    /// A coverage gap (¬coverage SAT). Decide bounded vs open with the tail
    /// probe: does an uncovered point exist where some encoded column is beyond
    /// every threshold that constrains it? A column's predicates and refinement
    /// bounds are all comparisons/equalities to constants, so coverage's truth
    /// is constant past those extremes — a point beyond them witnesses an
    /// unbounded uncovered tail (open domain). A thresholdless encoded column is
    /// a free, unbounded dimension, so it is always "beyond": its presence in a
    /// non-empty uncovered region makes the gap open. If no such point exists
    /// the uncovered set is inside the bounded threshold box — a genuine hole,
    /// an error under §4.7.3.
    /// </summary>
    private static VerificationResult ClassifyGap(
        ModuleVcSubject subject,
        Context ctx,
        Solver solver,
        Encoding enc,
        IReadOnlyList<Column> columns,
        string context)
    {
        // Witness from the negated-coverage model (an uncovered input).
        var witness = Encoding.WitnessFrom(solver.Model, columns);

        var beyond = enc.BeyondAllThresholds(columns);
        if (beyond is not null)
        {
            solver.Push();
            solver.Assert(beyond);
            var tail = solver.Check();
            solver.Pop();
            if (tail == Status.SATISFIABLE)
            {
                return Refused(subject, ModuleVcClaim.DecisionTableCoverage,
                    VerificationFailureReason.TableDomainOpen,
                    $"decision table in `{context}` has an open (unbounded) uncovered domain; " +
                    "add a wildcard (_) catch-all row or bound the domain (TRULIC2014)");
            }
        }

        return new VerificationResult(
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
    }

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
            var priors = new List<BoolExpr>();
            for (var k = 0; k < rowIndex; k++)
                priors.Add(enc.RowConstraint(table.Rows[k], columns));
            // Row 0 has no priors: nothing shadows it, so it is reachable iff
            // it is satisfiable at all under the refinement.
            var prior = priors.Count switch
            {
                0 => ctx.MkFalse(),
                1 => priors[0],
                _ => ctx.MkOr(priors.ToArray()),
            };

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);
            // A row shadowed only over values the refined type excludes is
            // genuinely dead; a row reachable only for in-domain values must
            // stay reachable — so reachability discharges over the refined
            // domain too. No threshold harvest (the tail probe is coverage-only).
            enc.AssertRefinements(solver, columns, harvestThresholds: false);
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
        // for witness rendering.
        public readonly Dictionary<string, int> StringIds = new(System.StringComparer.Ordinal);
        public readonly Dictionary<int, string> StringById = new();

        // Distinct threshold terms seen while encoding (table patterns and
        // refinement bounds), used for the bounded-vs-open tail probe.
        public readonly List<ArithExpr> Thresholds = new();
        public readonly HashSet<string> ThresholdSeen = new(System.StringComparer.Ordinal);

        public int StringId(string raw)
        {
            if (StringIds.TryGetValue(raw, out var id)) return id;
            id = StringIds.Count;
            StringIds[raw] = id;
            StringById[id] = raw;
            return id;
        }
    }

    /// <summary>
    /// Resolve every column of <paramref name="table"/> to an encodable
    /// <see cref="Column"/>, or return <c>null</c> when any column's type is
    /// unresolvable or maps to a non-encodable sort (Boolean, union, shape,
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
        var node = PeelValueAccess(input);
        return (ResolveDeclaredType(node, scope, analysis), DescribeInput(node));
    }

    private static AstNode PeelValueAccess(AstNode node)
    {
        while (node is MemberAccessExpr { MemberName: "Value" } m)
            node = m.Object;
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
                return objType is null ? null : analysis.MemberDeclaredTypeName(objType, m.MemberName);
            }
            case QualifiedIdentifierExpr q when q.Parts.Count >= 1:
            {
                if (!scope.TryGetValue(q.Parts[0], out var cur)) return null;
                for (var i = 1; i < q.Parts.Count; i++)
                {
                    var next = analysis.MemberDeclaredTypeName(cur, q.Parts[i]);
                    if (next is null) return null;
                    cur = next;
                }
                return cur;
            }
            default:
                return null;
        }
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

    /// <summary>
    /// Whether this family owns <paramref name="table"/>: it carries at least
    /// one comparison predicate or a non-Boolean (numeric / string) literal
    /// threshold.
    /// </summary>
    private static bool IsLiteralThresholdTable(TableExpr table)
    {
        foreach (var row in table.Rows)
        {
            foreach (var p in row.Patterns)
            {
                if (ComparisonPatterns.IsLeadingOperatorPattern(p)) return true;
                if (AsThresholdLiteral(p) is { } lit && lit.Kind != LiteralKind.Boolean) return true;
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="table"/> carries a Boolean literal
    /// pattern (`(true)` / `(false)`) — the finite-domain case owned for
    /// reachability so a duplicate covered row is flagged.</summary>
    private static bool HasBooleanLiteralPattern(TableExpr table)
    {
        foreach (var row in table.Rows)
            foreach (var p in row.Patterns)
                if (p is LiteralExpr { Kind: LiteralKind.Boolean })
                    return true;
        return false;
    }

    // A literal pattern, unwrapping a unary sign on a numeric literal.
    private static LiteralExpr? AsThresholdLiteral(AstNode pattern)
    {
        var node = pattern;
        if (node is UnaryExpr { Operator: "-" or "+" } u) node = u.Operand;
        return node as LiteralExpr;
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
            _encoder = new SmtExprEncoder(ctx, fallback: null, analysis.MemberBaseTypeName);
        }

        public void Bind(IReadOnlyList<Column> columns)
        {
            foreach (var c in columns)
            {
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
            }
        }

        /// <summary>
        /// Assert each numeric column's inherited refined-alias <c>check</c>
        /// clauses, bound to that column's const, so the discharge ranges over
        /// the refined domain. When <paramref name="harvestThresholds"/>, each
        /// clause's numeric literals are also recorded as thresholds so the
        /// bounded-vs-open tail probe accounts for refinement-provided bounds
        /// (otherwise a refinement that bounds an otherwise-open dimension would
        /// be misclassified). String columns are skipped: the hybrid already
        /// models strings abstractly and a length/format refinement neither
        /// bounds the (still infinite) domain nor affects literal overlap.
        /// </summary>
        public void AssertRefinements(Solver solver, IReadOnlyList<Column> columns, bool harvestThresholds)
        {
            foreach (var c in columns)
            {
                if (c.Kind == ColKind.StringHybrid) continue;
                var env = new Dictionary<string, Expr> { ["value"] = c.Const! };
                foreach (var clause in _analysis.CollectInheritedChecks(c.DeclaredType))
                {
                    solver.Assert(_encoder.EncodeBool(clause.Condition, env));
                    if (harvestThresholds)
                        HarvestConstants(clause.Condition, c);
                }
            }
        }

        // Record the effective bound constants a refinement condition compares
        // `value` against, so the bounded-vs-open tail probe accounts for them.
        // Harvests each *maximal constant sub-expression* — the largest subtree
        // that encodes with no free binding — so a compound bound like
        // `value <= 50 + 50` contributes the term `50 + 50` (which the solver
        // evaluates as 100), not the leaf `50`. Under-harvesting the leaf would
        // WIDEN "beyond all thresholds" and could misclassify a bounded gap as
        // open (softening a coverage error to a refusal). Over-harvesting (a
        // spurious inner constant like the `5` in `value + 5`) is sound: extra
        // thresholds only tighten the beyond-set, never hide an unbounded tail.
        private void HarvestConstants(AstNode node, Column col)
        {
            try
            {
                var encoded = _encoder.Encode(node, _empty);
                // A constant subtree (no free `value` / binding): harvest it and
                // do not descend — it is the effective bound term.
                if (encoded is ArithExpr)
                    RecordThreshold(col, Coerce(col, encoded));
                return;
            }
            catch (EncoderUnknownException)
            {
                // The subtree references `value` (or an unmodelled form): descend
                // to find the constant operands it is compared against.
            }
            switch (node)
            {
                case BinaryExpr b:
                    HarvestConstants(b.Left, col);
                    HarvestConstants(b.Right, col);
                    break;
                case UnaryExpr u:
                    HarvestConstants(u.Operand, col);
                    break;
            }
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
                RecordThreshold(col, threshold);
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
                    RecordThreshold(col, idExpr);
                    return _ctx.MkEq(col.Const!, idExpr);
                }
                throw new EncoderUnknownException(
                    $"non-string pattern on String column `{col.Label}` is not encoded");
            }

            // Numeric equality literal (int / decimal, possibly signed). A
            // variant identifier / call / string literal throws through the
            // shared encoder, refusing the table.
            var value = Coerce(col, _encoder.Encode(pattern, _empty));
            RecordThreshold(col, value);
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
                if (a.IsInt) return a;
                throw new EncoderUnknownException(
                    $"`{a.Sort}` does not match Integer column `{col.Label}`");
            }
            // Real column: keep a real term, lift an integer one.
            if (a.IsReal) return a;
            if (a.IsInt) return _ctx.MkInt2Real((IntExpr)a);
            throw new EncoderUnknownException(
                $"`{a.Sort}` does not match Decimal column `{col.Label}`");
        }

        private static void RecordThreshold(Column col, ArithExpr threshold)
        {
            if (col.ThresholdSeen.Add(threshold.ToString()))
                col.Thresholds.Add(threshold);
        }

        /// <summary>
        /// "There is an uncovered point where some encoded column is beyond
        /// every threshold constraining it":
        /// <c>⋁_j ((⋀_k colⱼ &gt; tₖ) ∨ (⋀_k colⱼ &lt; tₖ))</c>. A thresholdless
        /// encoded column is a free, unbounded dimension, so it contributes
        /// <c>true</c> (always beyond). Null only when there are no columns at
        /// all. Used to classify an already-found gap as open vs bounded.
        /// </summary>
        public BoolExpr? BeyondAllThresholds(IReadOnlyList<Column> columns)
        {
            var perColumn = new List<BoolExpr>();
            foreach (var c in columns)
            {
                if (c.Thresholds.Count == 0)
                {
                    // A free encoded dimension: any uncovered point extends to
                    // ±∞ in it, so the gap is unbounded.
                    perColumn.Add(_ctx.MkTrue());
                    continue;
                }
                var lhs = (ArithExpr)c.Const!;
                var above = new List<BoolExpr>(c.Thresholds.Count);
                var below = new List<BoolExpr>(c.Thresholds.Count);
                foreach (var t in c.Thresholds)
                {
                    above.Add(_ctx.MkGt(lhs, t));
                    below.Add(_ctx.MkLt(lhs, t));
                }
                var aboveAll = above.Count == 1 ? above[0] : _ctx.MkAnd(above.ToArray());
                var belowAll = below.Count == 1 ? below[0] : _ctx.MkAnd(below.ToArray());
                perColumn.Add(_ctx.MkOr(aboveAll, belowAll));
            }
            if (perColumn.Count == 0) return null;
            return perColumn.Count == 1 ? perColumn[0] : _ctx.MkOr(perColumn.ToArray());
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
            {
                if (value is IntNum n && n.Int >= 0 && col.StringById.TryGetValue(n.Int, out var s))
                    return $"\"{s}\"";
                return "<a string other than the listed literals>";
            }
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

    /// <summary>A table paired with the value scope visible at its position —
    /// the root's binding scope extended with any <c>let</c> locals in effect
    /// (so a column bound by <c>let s = state.Score</c> resolves to the field's
    /// type). The scope is snapshotted per table because the walk mutates it.</summary>
    private readonly record struct TableSite(
        TableExpr Table, IReadOnlyDictionary<string, string> Scope);

    private static class TableSites
    {
        public static List<TableSite> Collect(
            AstNode root, IReadOnlyDictionary<string, string> baseScope, ModuleAnalysis analysis)
        {
            var sites = new List<TableSite>();
            var scope = new Dictionary<string, string>(baseScope, System.StringComparer.Ordinal);
            Visit(root, scope, sites, analysis);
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
            return ResolveDeclaredType(PeelValueAccess(let.Value), scope, analysis);
        }

        private static void Visit(
            AstNode? node, Dictionary<string, string> scope, List<TableSite> sites, ModuleAnalysis analysis)
        {
            if (node is null) return;
            switch (node)
            {
                case TableExpr t:
                    sites.Add(new TableSite(
                        t, new Dictionary<string, string>(scope, System.StringComparer.Ordinal)));
                    foreach (var iv in t.InputVars) Visit(iv, scope, sites, analysis);
                    foreach (var row in t.Rows)
                    {
                        foreach (var p in row.Patterns) Visit(p, scope, sites, analysis);
                        Visit(row.Result, scope, sites, analysis);
                    }
                    break;
                case Block b:
                {
                    // A block introduces its own let scope; extend a copy so
                    // bindings don't leak to sibling blocks.
                    var local = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    foreach (var s in b.Statements)
                    {
                        if (s is LetStatement let)
                        {
                            Visit(let.Value, local, sites, analysis);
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
                        }
                        else
                        {
                            Visit(s, local, sites, analysis);
                        }
                    }
                    Visit(b.TrailingExpr, local, sites, analysis);
                    break;
                }
                case ReturnStatement r: Visit(r.Value, scope, sites, analysis); break;
                case LetStatement let2:
                    // A let reached outside a block statement list (defensive).
                    Visit(let2.Value, scope, sites, analysis);
                    break;
                case ExprStatement es: Visit(es.Expression, scope, sites, analysis); break;
                case RejectStatement rej: Visit(rej.Error, scope, sites, analysis); break;
                case EmitStatement em: Visit(em.Event, scope, sites, analysis); break;
                case IfStatement ifs:
                    Visit(ifs.Condition, scope, sites, analysis); Visit(ifs.ThenBlock, scope, sites, analysis);
                    if (ifs.ElseBlock is not null) Visit(ifs.ElseBlock, scope, sites, analysis);
                    break;
                case IfExpr ife:
                    Visit(ife.Condition, scope, sites, analysis);
                    Visit(ife.ThenBranch, scope, sites, analysis);
                    Visit(ife.ElseBranch, scope, sites, analysis);
                    break;
                case MatchExpr m:
                    Visit(m.Subject, scope, sites, analysis);
                    foreach (var arm in m.Arms)
                    {
                        if (arm.Guard is not null) Visit(arm.Guard, scope, sites, analysis);
                        Visit(arm.Body, scope, sites, analysis);
                    }
                    break;
                case BinaryExpr be: Visit(be.Left, scope, sites, analysis); Visit(be.Right, scope, sites, analysis); break;
                case UnaryExpr u: Visit(u.Operand, scope, sites, analysis); break;
                case CallExpr c:
                    Visit(c.Target, scope, sites, analysis);
                    foreach (var a in c.Arguments) Visit(a, scope, sites, analysis);
                    break;
                case MemberAccessExpr ma: Visit(ma.Object, scope, sites, analysis); break;
                case IndexExpr ix: Visit(ix.Collection, scope, sites, analysis); Visit(ix.Index, scope, sites, analysis); break;
                case WithExpr we:
                    Visit(we.Base, scope, sites, analysis);
                    foreach (var asn in we.Assignments) Visit(asn, scope, sites, analysis);
                    break;
                case FieldAssignment fa: Visit(fa.Value, scope, sites, analysis); break;
                case IndexedFieldAssignment ifa:
                    foreach (var seg in ifa.Segments)
                        if (seg.Index is not null) Visit(seg.Index, scope, sites, analysis);
                    Visit(ifa.Value, scope, sites, analysis);
                    break;
                case ConstructExpr ce:
                    foreach (var asn in ce.Assignments) Visit(asn, scope, sites, analysis);
                    break;
                case SomeExpr se: Visit(se.Value, scope, sites, analysis); break;
                case ListExpr le:
                    foreach (var e in le.Elements) Visit(e, scope, sites, analysis);
                    break;
                case LambdaExpr la: Visit(la.Body, scope, sites, analysis); break;
                case RoundedDivisionExpr rde:
                    Visit(rde.Left, scope, sites, analysis); Visit(rde.Right, scope, sites, analysis); break;
            }
        }
    }
}
