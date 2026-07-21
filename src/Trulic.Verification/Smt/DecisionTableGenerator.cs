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
/// <para><b>Scope.</b> Columns are resolved through their function parameter to
/// a base type. Integer / Decimal / Money columns encode to Z3
/// <c>Int</c>/<c>Real</c> sorts (linear arithmetic — decidable); String columns
/// use a syntactic hybrid — each distinct string literal is a fresh integer
/// id, so equal literals overlap and distinct literals are disjoint, and the
/// unbounded string domain is modelled by the unbounded integer. A column of
/// any other sort (Boolean, union, enum, shape, date, or an unresolved type)
/// is <b>unencodable</b>: the whole table's coverage VC <c>Refuses</c> via the
/// four-state contract (ADR-0003) rather than silently passing.</para>
///
/// <para><b>Discharge shapes</b>, reusing
/// <see cref="MatchExhaustivenessGenerator"/>'s negated-disjunction idiom:</para>
/// <list type="bullet">
///   <item><b>Coverage</b>: <c>¬(⋁ rowᵢ)</c> UNSAT ⇒ total (Verified). SAT ⇒ a
///   gap; if every uncovered point is inside the range the thresholds bound
///   (the negated-coverage model conjoined with "beyond all thresholds" is
///   UNSAT) it is a bounded hole ⇒ <c>Failed</c> with the model as witness;
///   otherwise the uncovered region has an unbounded tail ⇒ <c>Refused</c>
///   (<see cref="VerificationFailureReason.TableDomainOpen"/>), the
///   wildcard-required case §4.7.3 keeps a TRULIC2014 warning.</item>
///   <item><b>Reachability</b> (per row <c>i ≥ 1</c>):
///   <c>rowᵢ ∧ ¬(⋁ rows&lt;ᵢ)</c> UNSAT ⇒ the row is fully shadowed ⇒
///   <c>Failed</c>. Partial overlap stays SAT and permitted (first-match).</item>
/// </list>
/// </summary>
internal static class DecisionTableGenerator
{
    private const uint SolverTimeoutMs = 5000;

    /// <summary>
    /// Enumerate the decision-table VC obligations for <paramref name="module"/>
    /// without invoking Z3 — one coverage subject per encodable-or-refusing
    /// table, plus one reachability subject per row after the first when the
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
            if (decl is not FunctionDecl fn) continue;
            if (fn.Body is null) continue;

            foreach (var table in TableSites.Collect(fn.Body))
            {
                CollectTable(module, sourceFile, analysis, fn, table, subjects);
            }
        }
        return subjects;
    }

    private static void CollectTable(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        TableExpr table,
        List<ModuleVcSubject> subjects)
    {
        // This family owns tables whose classification is numeric/string —
        // i.e. tables carrying at least one comparison predicate or a
        // non-Boolean literal threshold. A purely Boolean / union-variant /
        // wildcard table is a different family's concern (the syntactic
        // boolean-enumeration and TRULIC2013/2014 tier), so it is not
        // enumerated here — leaving it out is not a silent pass, that tier
        // still covers it.
        if (!IsLiteralThresholdTable(table)) return;

        var target = $"{module.Name}.{fn.Name}";

        // Coverage subject — always present for an owned table. When a column
        // is unencodable the discharge Refuses; otherwise it proves totality.
        subjects.Add(new ModuleVcSubject(
            EntryName: $"vc.table.coverage.{fn.Name}.{table.Location.Line}_{table.Location.Column}",
            SourceFile: sourceFile,
            Line: table.Location.Line,
            Column: table.Location.Column,
            TargetFunction: target,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeCoverage(s, analysis, fn, table, ctx.Diagnostics)));

        // Reachability subjects — one per row after the first, but only when
        // every column encodes. If a column is unencodable the reachability
        // predicate cannot be built, so the single coverage Refusal is the
        // honest signal and no reachability rows are emitted (they would each
        // duplicate the same refusal).
        if (PlanColumns(table, fn, analysis) is null) return;
        for (var i = 1; i < table.Rows.Count; i++)
        {
            var rowIndex = i;
            var row = table.Rows[i];
            subjects.Add(new ModuleVcSubject(
                EntryName: $"vc.table.reach.{fn.Name}.{row.Location.Line}_{row.Location.Column}",
                SourceFile: sourceFile,
                Line: row.Location.Line,
                Column: row.Location.Column,
                TargetFunction: target,
                Claim: ModuleVcClaim.DecisionTableReachability,
                Tier: VcTier.Fast,
                Discharge: (s, ctx) => DischargeReachability(s, analysis, fn, table, rowIndex, ctx.Diagnostics)));
        }
    }

    // ------------------------------------------------------------------
    // Coverage
    // ------------------------------------------------------------------

    private static VerificationResult DischargeCoverage(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        FunctionDecl fn,
        TableExpr table,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, fn, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");
            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns);

            var coverage = enc.Coverage(table, columns);

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);
            solver.Assert(ctx.MkNot(coverage));
            var status = solver.Check();

            switch (status)
            {
                case Status.UNSATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                case Status.SATISFIABLE:
                    return ClassifyGap(subject, ctx, solver, enc, columns, table, fn);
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
    /// A coverage gap (¬coverage SAT). Decide bounded vs open by asking whether
    /// an uncovered point exists <em>beyond every threshold</em> of some column
    /// — "greater than all" (above the max) or "less than all" (below the min).
    /// Because a column's predicates are all comparisons/equalities to
    /// constants, coverage's truth is constant past the extreme thresholds, so
    /// such a point witnesses an unbounded uncovered tail (open domain). If no
    /// such point exists the uncovered set is inside the bounded threshold box —
    /// a genuine hole, an error under §4.7.3.
    /// </summary>
    private static VerificationResult ClassifyGap(
        ModuleVcSubject subject,
        Context ctx,
        Solver solver,
        Encoding enc,
        IReadOnlyList<Column> columns,
        TableExpr table,
        FunctionDecl fn)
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
                    $"decision table in `{fn.Name}` has an open (unbounded) uncovered domain; " +
                    "add a wildcard (_) catch-all row or bound the domain (TRULIC2014)");
            }
        }

        return new VerificationResult(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: $"decision table in `{fn.Name}` is not exhaustive: no row matches {witness.Rendered}",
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
        FunctionDecl fn,
        TableExpr table,
        int rowIndex,
        List<Diagnostic> diagnostics)
    {
        try
        {
            using var ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
            var columns = PlanColumns(table, fn, analysis)
                ?? throw new EncoderUnknownException(
                    "table columns could not be resolved to encodable types");
            var enc = new Encoding(ctx, analysis);
            enc.Bind(columns);

            var row = enc.RowConstraint(table.Rows[rowIndex], columns);
            var priors = new List<BoolExpr>();
            for (var k = 0; k < rowIndex; k++)
                priors.Add(enc.RowConstraint(table.Rows[k], columns));
            var prior = priors.Count == 1 ? priors[0] : ctx.MkOr(priors.ToArray());

            using var solver = ctx.MkSolver();
            SetTimeout(ctx, solver);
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
                        Message: $"decision-table row {rowIndex + 1} in `{fn.Name}` is unreachable: " +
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

    private enum ColKind { Int, Real, StringHybrid }

    private sealed class Column
    {
        public Column(int index, string label, ColKind kind)
        {
            Index = index;
            Label = label;
            Kind = kind;
        }

        public int Index { get; }
        public string Label { get; }
        public ColKind Kind { get; }

        // Bound at encoding time.
        public Expr? Const { get; set; }

        // String-literal → id assignment (StringHybrid only), and the reverse
        // for witness rendering.
        public readonly Dictionary<string, int> StringIds = new(System.StringComparer.Ordinal);
        public readonly Dictionary<int, string> StringById = new();

        // Distinct threshold terms seen while encoding, used for the
        // bounded-vs-open tail probe.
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
        TableExpr table, FunctionDecl fn, ModuleAnalysis analysis)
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
            var (baseType, label) = ResolveColumn(input, fn, analysis);
            if (baseType is null) return null;
            var kind = ClassifyColumn(baseType);
            if (kind is null) return null;
            columns.Add(new Column(j, label, kind.Value));
        }
        return columns;
    }

    private static (string? BaseType, string Label) ResolveColumn(
        AstNode input, FunctionDecl fn, ModuleAnalysis analysis)
    {
        if (input is IdentifierExpr id)
        {
            foreach (var param in fn.Params)
            {
                if (param.Name == id.Name)
                    return (analysis.ResolveBaseTypeName(param.Type.Name), id.Name);
            }
        }
        // A non-parameter column expression (member access, literal, call)
        // is not resolved by this day-one scope — treat as unencodable.
        return (null, DescribeInput(input));
    }

    private static string DescribeInput(AstNode input) => input switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        _ => "column",
    };

    private static ColKind? ClassifyColumn(string baseType) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(baseType) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ColKind.Int,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ColKind.Real,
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
        private readonly SmtExprEncoder _encoder;
        private readonly Dictionary<string, Expr> _empty = new();

        public Encoding(Context ctx, ModuleAnalysis analysis)
        {
            _ctx = ctx;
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
                    // A String column rides on an unbounded integer whose named
                    // points are the distinct string literals.
                    _ => _ctx.IntSort,
                };
                c.Const = _ctx.MkConst($"__col{c.Index}", sort);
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
            return (col.Kind, encoded) switch
            {
                (ColKind.Int, IntExpr i) => i,
                (ColKind.Real, RealExpr r) => r,
                (ColKind.Real, IntExpr i) => _ctx.MkInt2Real(i),
                _ => throw new EncoderUnknownException(
                    $"literal `{encoded.Sort}` does not match column `{col.Label}` sort"),
            };
        }

        private static void RecordThreshold(Column col, ArithExpr threshold)
        {
            if (col.ThresholdSeen.Add(threshold.ToString()))
                col.Thresholds.Add(threshold);
        }

        /// <summary>
        /// "There is an uncovered point beyond every threshold of some column":
        /// <c>⋁_j ((⋀_k colⱼ &gt; tₖ) ∨ (⋀_k colⱼ &lt; tₖ))</c>. Null when no
        /// column carries a threshold (a pure-wildcard table, which never
        /// gaps). Used only to classify an already-found gap as open vs bounded.
        /// </summary>
        public BoolExpr? BeyondAllThresholds(IReadOnlyList<Column> columns)
        {
            var perColumn = new List<BoolExpr>();
            foreach (var c in columns)
            {
                if (c.Thresholds.Count == 0) continue;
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
                fields[c.Label] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: rendered);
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
    // Table-site collection (function body walk)
    // ------------------------------------------------------------------

    private static class TableSites
    {
        public static List<TableExpr> Collect(AstNode root)
        {
            var sites = new List<TableExpr>();
            Visit(root, sites);
            return sites;
        }

        private static void Visit(AstNode? node, List<TableExpr> sites)
        {
            if (node is null) return;
            switch (node)
            {
                case TableExpr t:
                    sites.Add(t);
                    foreach (var iv in t.InputVars) Visit(iv, sites);
                    foreach (var row in t.Rows)
                    {
                        foreach (var p in row.Patterns) Visit(p, sites);
                        Visit(row.Result, sites);
                    }
                    break;
                case Block b:
                    foreach (var s in b.Statements) Visit(s, sites);
                    Visit(b.TrailingExpr, sites);
                    break;
                case ReturnStatement r: Visit(r.Value, sites); break;
                case LetStatement let: Visit(let.Value, sites); break;
                case ExprStatement es: Visit(es.Expression, sites); break;
                case RejectStatement rej: Visit(rej.Error, sites); break;
                case EmitStatement em: Visit(em.Event, sites); break;
                case IfStatement ifs:
                    Visit(ifs.Condition, sites); Visit(ifs.ThenBlock, sites);
                    if (ifs.ElseBlock is not null) Visit(ifs.ElseBlock, sites);
                    break;
                case IfExpr ife:
                    Visit(ife.Condition, sites); Visit(ife.ThenBranch, sites); Visit(ife.ElseBranch, sites);
                    break;
                case MatchExpr m:
                    Visit(m.Subject, sites);
                    foreach (var arm in m.Arms)
                    {
                        if (arm.Guard is not null) Visit(arm.Guard, sites);
                        Visit(arm.Body, sites);
                    }
                    break;
                case BinaryExpr be: Visit(be.Left, sites); Visit(be.Right, sites); break;
                case UnaryExpr u: Visit(u.Operand, sites); break;
                case CallExpr c:
                    Visit(c.Target, sites);
                    foreach (var a in c.Arguments) Visit(a, sites);
                    break;
                case MemberAccessExpr ma: Visit(ma.Object, sites); break;
                case IndexExpr ix: Visit(ix.Collection, sites); Visit(ix.Index, sites); break;
                case WithExpr we:
                    Visit(we.Base, sites);
                    foreach (var asn in we.Assignments) Visit(asn, sites);
                    break;
                case FieldAssignment fa: Visit(fa.Value, sites); break;
                case ConstructExpr ce:
                    foreach (var asn in ce.Assignments) Visit(asn, sites);
                    break;
                case SomeExpr se: Visit(se.Value, sites); break;
                case ListExpr le:
                    foreach (var e in le.Elements) Visit(e, sites);
                    break;
                case LambdaExpr la: Visit(la.Body, sites); break;
                case RoundedDivisionExpr rde: Visit(rde.Left, sites); Visit(rde.Right, sites); break;
            }
        }
    }
}
