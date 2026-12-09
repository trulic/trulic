using System.Collections.Generic;
using System.Globalization;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Verification.Smt;

internal static class DecisionTableGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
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

        if (PlanColumns(table, scope, analysis) is not { } columns)
        {
            if (!HasAllWildcardRow(table))
                subjects.Add(Coverage()); // discharge → Refused (unencodable columns)
            var closingRow = MatchArmSubsumption.ClosingRowIndex(table, analysis);
            if (closingRow >= 0 && !syntacticExhaustiveness)
            {
                for (var i = closingRow + 1; i < table.Rows.Count; i++)
                    subjects.Add(PostWildcardUnreachableSubject(i));
            }
            return;
        }

        var booleanOnly = true;
        foreach (var c in columns)
            if (c.Kind != ColKind.Bool) { booleanOnly = false; break; }
        if (!(booleanOnly && syntacticExhaustiveness))
            subjects.Add(Coverage());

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
            if (HasAllWildcardRow(table))
                return Verified(subject, ModuleVcClaim.DecisionTableCoverage);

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

            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            enc.CollectDomainAxioms(constraints);
            enc.CollectStringLengthFacts(columns, constraints);
            foreach (var c in constraints) solver.Assert(c);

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
                "decision-table coverage", subject.TargetFunction, ex.Message, table.Location, subject.SourceFile));
            return EncoderError(subject, ModuleVcClaim.DecisionTableCoverage, ex.Message);
        }
    }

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

    private static GapBoundedness ColumnBoundedness(
        Context ctx, IReadOnlyList<BoolExpr> region, ArithExpr col, bool maximize)
    {
        using var opt = SolverBounds.NewOptimize(ctx);
        foreach (var c in region) opt.Assert(c);
        var handle = maximize ? opt.MkMaximize(col) : opt.MkMinimize(col);
        var status = opt.Check();
        if (status == Status.UNKNOWN) return GapBoundedness.Undecided;
        var bound = maximize ? handle.Upper : handle.Lower;
        return IsInfinite(bound) ? GapBoundedness.Open : GapBoundedness.Bounded;
    }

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
            var priors = new BoolExpr[rowIndex];
            for (var k = 0; k < rowIndex; k++)
                priors[k] = enc.RowConstraint(table.Rows[k], columns);
            var prior = priors.Length switch
            {
                0 => ctx.MkFalse(),
                1 => priors[0],
                _ => ctx.MkOr(priors),
            };

            using var solver = SolverBounds.NewSolver(ctx);
            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, guards, lets, scope, constraints);
            enc.CollectDomainAxioms(constraints);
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
                table.Rows[rowIndex].Location, subject.SourceFile));
            return EncoderError(subject, ModuleVcClaim.DecisionTableReachability, ex.Message);
        }
    }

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

        public Dictionary<string, int> StringIds { get; private set; } = new(System.StringComparer.Ordinal);
        public Dictionary<int, string> StringById { get; private set; } = new();

        public FuncDecl? LengthOf { get; set; }

        public int StringId(string raw)
        {
            if (StringIds.TryGetValue(raw, out var id)) return id;
            id = StringIds.Count;
            StringIds[raw] = id;
            StringById[id] = raw;
            return id;
        }

        public void ShareWith(Column other)
        {
            Const = other.Const;
            StringIds = other.StringIds;
            StringById = other.StringById;
            LengthOf = other.LengthOf;
        }
    }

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

    private static bool HasAllWildcardRow(TableExpr table) =>
        FirstAllWildcardRowIndex(table) >= 0;

    private static int FirstAllWildcardRowIndex(TableExpr table)
    {
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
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

        public void CollectRefinements(IReadOnlyList<Column> columns, List<BoolExpr> into)
        {
            foreach (var c in columns)
            {
                if (_lets.ContainsKey(c.Label)) continue;
                var env = new Dictionary<string, Expr> { ["value"] = c.Const! };
                foreach (var clause in _analysis.CollectInheritedChecks(c.DeclaredType))
                {
                    into.Add(c.Kind == ColKind.StringHybrid
                        ? EncodeStringRefinement(clause.Condition, c)
                        : _encoder.EncodeBool(clause.Condition, env));
                }
            }
        }

        public void CollectDomainAxioms(List<BoolExpr> into)
        {
            foreach (var axiom in _encoder.DomainAxioms)
                into.Add(axiom);
        }

        private FuncDecl LengthFuncFor(Column col) =>
            col.LengthOf ??= _ctx.MkFuncDecl($"len_col{col.Index}", _ctx.IntSort, _ctx.IntSort);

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

        private static (string Subject, bool OnLeft)? LengthProjection(BinaryExpr b) =>
            LengthReceiver(b.Left) is { } left ? (left, true)
            : LengthReceiver(b.Right) is { } right ? (right, false)
            : null;

        private static string? LengthReceiver(AstNode node) => node switch
        {
            MemberAccessExpr { MemberName: "Length", Object: IdentifierExpr id } => id.Name,
            QualifiedIdentifierExpr { Parts.Count: 2 } q
                when string.Equals(q.Parts[1], "Length", System.StringComparison.Ordinal) => q.Parts[0],
            _ => null,
        };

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

        private BoolExpr? LengthRefinement(BinaryExpr b, Column col)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!string.Equals(projection.Subject, "value", System.StringComparison.Ordinal)) return null;
            return LengthComparison(b, col, projection.OnLeft);
        }

        private BoolExpr EncodeStringRefinement(AstNode node, Column col)
        {
            switch (node)
            {
                case BinaryExpr { Operator: "&&" } b:
                    return _ctx.MkAnd(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BinaryExpr { Operator: "||" } b:
                    return _ctx.MkOr(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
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

        private static string StringEqualityLiteral(AstNode left, AstNode right, Column col)
        {
            if (IsValueRef(left) && right is LiteralExpr { Kind: LiteralKind.String } rs) return rs.RawValue;
            if (IsValueRef(right) && left is LiteralExpr { Kind: LiteralKind.String } ls) return ls.RawValue;
            throw StringRefinementUnmodelled(col);
        }

        private static EncoderUnknownException StringRefinementUnmodelled(Column col) =>
            new($"string column `{col.Label}`'s refinement cannot be modeled by the string-hybrid " +
                "solver (equality / membership over string literals, and `.Length` against an " +
                "integer literal, are what it models; format, `matches`, `startsWith`, ordering, " +
                "cross-column and non-literal comparisons are not)");

        private static bool IsValueRef(AstNode node) => node is IdentifierExpr { Name: "value" };

        public void CollectGuards(
            IReadOnlyList<Column> columns, IReadOnlyList<PathGuard> guards,
            IReadOnlyDictionary<string, AstNode> lets, IReadOnlyDictionary<string, string> scope,
            List<BoolExpr> into)
        {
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

            var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            var byLabel = new Dictionary<string, Column>(System.StringComparer.Ordinal);
            foreach (var c in columns) { env[c.Label] = c.Const!; byLabel[c.Label] = c; }
            var bindingEnv = new Dictionary<string, Expr>(env, System.StringComparer.Ordinal);
            var referenced = new HashSet<string>(System.StringComparer.Ordinal);
            var work = new Stack<string>();
            foreach (var c in columns) work.Push(c.Label);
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
            foreach (var g in guards)
            {
                InitializersBefore(g.Node.WrittenLocation ?? g.Node.Location);
                var depth = _encoder.PathDepth;
                _encoder.PushPathGuard(_ctx.MkAnd(into.ToArray()));
                try
                {
                if (g.RowPatterns is { } rowPairs)
                {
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
                case BinaryExpr cmp when LengthGuard(cmp, byLabel) is { } length:
                    return length;
                case BinaryExpr { Operator: "==" or "!=" } b when TouchesAnyStringColumn(b, byLabel):
                {
                    var (col, literal) = StringGuardEquality(b, byLabel);
                    var eq = _ctx.MkEq(col.Const!, _ctx.MkInt(col.StringId(literal)));
                    return b.Operator == "==" ? eq : _ctx.MkNot(eq);
                }
                default:
                    if (TouchesAnyStringColumn(node, byLabel)) throw StringGuardUnmodelled();
                    return _encoder.EncodeBool(node, env); // may throw → Refused
            }
        }

        private BoolExpr? LengthGuard(BinaryExpr b, Dictionary<string, Column> byLabel)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!byLabel.TryGetValue(projection.Subject, out var col)) return null;
            if (col.Kind != ColKind.StringHybrid) return null;
            return LengthComparison(b, col, projection.OnLeft);
        }

        private static (Column Col, string Literal) StringGuardEquality(
            BinaryExpr b, Dictionary<string, Column> byLabel)
        {
            if (StringColumn(b.Left, byLabel) is { } lcol && b.Right is LiteralExpr { Kind: LiteralKind.String } rs)
                return (lcol, rs.RawValue);
            if (StringColumn(b.Right, byLabel) is { } rcol && b.Left is LiteralExpr { Kind: LiteralKind.String } ls)
                return (rcol, ls.RawValue);
            throw StringGuardUnmodelled();
        }

        private static bool TouchesAnyStringColumn(AstNode node, Dictionary<string, Column> byLabel) =>
            FreeIdentifiers.ReferencesAny(node,
                n => byLabel.TryGetValue(n, out var c) && c.Kind == ColKind.StringHybrid);

        // The StringHybrid column a bare identifier names, or null.
        private static Column? StringColumn(AstNode node, Dictionary<string, Column> byLabel) =>
            node is IdentifierExpr id && byLabel.TryGetValue(id.Name, out var c) && c.Kind == ColKind.StringHybrid
                ? c
                : null;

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

            var value = Coerce(col, _encoder.Encode(pattern, _empty));
            return _ctx.MkEq(col.Const!, value);
        }

        private ArithExpr Coerce(Column col, Expr encoded)
        {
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
