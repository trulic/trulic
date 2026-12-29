using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Verification.Smt;

internal static class DecisionTableGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile,
        BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var root in hir.CodeRoots())
        {
            if (root.Copy) continue;
            foreach (var site in hir.SitesIn(root, node =>
                node is MatchExpressionSyntax || (hir.Node(node) is { } existing
                    ? existing is BoundTable || existing is BoundExpr e && HirBinder.Unwrap(e) is BoundTable
                    : HirBinder.Unwrap(hir.Bind(node)) is BoundTable)))
            {
                var decision = HirBinder.Unwrap(hir.Bind(site.Node));
                if (decision is BoundMatch match)
                {
                    CollectMatch(sourceFile, hir, root, site, match, subjects);
                    continue;
                }
                var table = (BoundTable)decision;
                CollectDecision(sourceFile, hir, root, site,
                    new Decision(table, table.Inputs, table.Rows,
                        table.View is TableExpressionSyntax syntax
                            ? MatchArmSubsumption.ClosingRowIndex(syntax, hir.Analysis) : -1), subjects);
            }
        }
        return subjects;
    }

    private sealed record Decision(BoundExpr Expression, ImmutableArray<BoundExpr> Inputs,
        ImmutableArray<BoundTableRow> Rows, int ClosingIndex)
    {
        public bool Closed => ClosingIndex >= 0;
        public bool IsMatch => Expression is BoundMatch;
        public SourceLocation Location => Expression.Location;
    }

    private static void CollectMatch(string sourceFile, BoundModule hir, CodeRoot root, BoundSite site,
        BoundMatch match, List<ModuleVcSubject> subjects)
    {
        if (match.Handled is not null || match.Arms.Any(a => a.Guard is not null)) return;
        var domain = match.Decision.Coverage;
        var variants = hir.GuardCoverSubjectOf(match, site)?.Variants;
        var closed = hir.ClosedByUnguardedArms(match, variants?.Select(v => v.Name).ToList(), domain);
        if (closed && (match.Subject.WrittenName is null || domain?.Kind == CoverageKind.Option
            || variants?.Any(v => !v.IsPayloadFree) == true)) return;

        var rows = match.Arms.Select(arm => new BoundTableRow(arm.Syntax, [arm.Pattern], arm.Body)).ToImmutableArray();
        var closingIndex = closed && match.View is MatchExpressionSyntax syntax
            ? MatchArmSubsumption.ClosingArmIndexFor(syntax, hir.Analysis) : -1;
        if (closed && closingIndex < 0) closingIndex = rows.Length - 1;
        CollectDecision(sourceFile, hir, root, site,
            new Decision(match, [match.Subject], rows, closingIndex), subjects);
    }

    private static void CollectDecision(string sourceFile, BoundModule hir, CodeRoot root, BoundSite site,
        Decision table, List<ModuleVcSubject> subjects)
    {
        var context = root.ContextName;
        var named = root.EntryScope ?? context;
        var targetFqn = root.TargetFqn;
        var lets = site.Lets.ToDictionary(pair => pair.Key, pair => hir.Bind(pair.Value), StringComparer.Ordinal);

        ModuleVcSubject Coverage() => new(
            EntryName: $"vc.table.coverage.{named}.{table.Location.Line}_{table.Location.Column}",
            SourceFile: sourceFile,
            Line: table.Location.Line,
            Column: table.Location.Column,
            TargetFunction: targetFqn,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Tier: VcTier.Fast,
            Discharge: (s, ctx) => DischargeCoverage(s, hir, site, context, table, lets, ctx.Diagnostics));

        var columns = PlanColumns(table, site.Scope, hir, out var refusal);
        var checkClosedTable = !table.IsMatch && (refusal is not null || columns is not null
            && (!root.SyntacticExhaustiveness || columns.Any(c => c.Kind != ColKind.Bool)));
        if (!table.Closed || checkClosedTable)
            subjects.Add(Coverage());

        for (var i = 0; i < table.Rows.Length; i++)
        {
            if (table.Closed && i > table.ClosingIndex && !root.SyntacticExhaustiveness)
            {
                var location = table.Rows[i].Location;
                var index = i;
                subjects.Add(new ModuleVcSubject($"vc.table.reach.{named}.{location.Line}_{location.Column}",
                    sourceFile, location.Line, location.Column, targetFqn, ModuleVcClaim.DecisionTableReachability,
                    VcTier.Fast, (s, _) => PostWildcardUnreachable(s, context, index)));
                continue;
            }
            if (columns is null && refusal is null) continue;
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
                Discharge: (s, ctx) => DischargeReachability(s, hir, site, context, table, rowIndex, lets, ctx.Diagnostics)));
        }
    }

    private static VerificationResult DischargeCoverage(
        ModuleVcSubject subject,
        BoundModule hir,
        BoundSite site,
        string context,
        Decision table,
        IReadOnlyDictionary<string, BoundExpr> lets,
        List<Diagnostic> diagnostics)
    {
        try
        {
            if (table.Closed)
                return Verified(subject, ModuleVcClaim.DecisionTableCoverage);

            var columns = PlanColumns(table, site.Scope, hir, out var refusal);
            if (columns is null)
            {
                if (table.Expression.View is TableExpressionSyntax syntax
                    && MatchArmSubsumption.CoversResolvedInputs(syntax, hir.Analysis))
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                throw new EncoderUnknownException(refusal ?? "table columns could not be resolved to encodable types");
            }

            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });

            var enc = new Encoding(ctx, hir, site, columns);
            enc.Bind(columns, lets);
            var coverage = enc.Coverage(table, columns);

            using var solver = SolverBounds.NewSolver(ctx);

            var constraints = new List<BoolExpr>();
            enc.CollectRefinements(columns, constraints);
            enc.CollectGuards(columns, site.Guards, lets, site.Scope, constraints);
            enc.CollectStringLengthFacts(columns, constraints);
            enc.CollectDomainAxioms(constraints);
            foreach (var c in constraints) solver.Assert(c);

            solver.Assert(ctx.MkNot(coverage));
            switch (enc.CheckWitness(solver, columns))
            {
                case Status.UNSATISFIABLE:
                    return Verified(subject, ModuleVcClaim.DecisionTableCoverage);
                case Status.SATISFIABLE:
                    return CoverageGapFailed(subject, enc.WitnessFrom(solver.Model, columns), context, table.IsMatch);
                default:
                    return SolverUnknownResult(subject, ModuleVcClaim.DecisionTableCoverage, solver,
                        "decision-table coverage");
            }
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            return Refused(subject, ModuleVcClaim.DecisionTableCoverage,
                ModuleVcGenerator.RefusalReasonFor(ex), ex.Message);
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "decision-table coverage", subject.TargetFunction, ex.Message, table.Location, subject.SourceFile));
            return EncoderError(subject, ModuleVcClaim.DecisionTableCoverage, ex.Message);
        }
    }

    private static VerificationResult CoverageGapFailed(
        ModuleVcSubject subject, (WitnessModel Model, string Rendered) witness, string context, bool isMatch) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: VerificationState.Failed,
            Message: isMatch
                ? $"match in `{context}` is not exhaustive: no arm matches {witness.Rendered}"
                : $"decision table in `{context}` is not exhaustive: no row matches {witness.Rendered}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.DecisionTableCoverage,
            Reason: VerificationFailureReason.TableCoverageGap,
            Witness: witness.Model,
            Tier: VcTier.Fast);

    private static VerificationResult DischargeReachability(
        ModuleVcSubject subject,
        BoundModule hir,
        BoundSite site,
        string context,
        Decision table,
        int rowIndex,
        IReadOnlyDictionary<string, BoundExpr> lets,
        List<Diagnostic> diagnostics)
    {
        try
        {
            var columns = PlanColumns(table, site.Scope, hir, out var refusal)
                ?? throw new EncoderUnknownException(refusal ?? "table columns could not be resolved to encodable types");
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var enc = new Encoding(ctx, hir, site, columns);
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
            enc.CollectGuards(columns, site.Guards, lets, site.Scope, constraints);
            var constrained = constraints.Count != 0;
            enc.CollectStringLengthFacts(columns, constraints);
            enc.CollectDomainAxioms(constraints);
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
                    // Closure alone cannot rule out shadowing, for example when two columns read the same input.
                    if (rowIndex > 0 && row.IsTrue && constrained
                        && !hir.RemovableRows(table.Expression, [rowIndex]).Contains(rowIndex)
                        && enc.CanMissEarlierRows(columns, prior))
                        return Verified(subject, ModuleVcClaim.DecisionTableReachability) with
                        {
                            Message = "No admitted input selects this arm. The decision needs it to cover the full input domain.",
                        };
                    return new VerificationResult(
                        EntryName: subject.EntryName,
                        SourceFile: subject.SourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: VerificationState.Failed,
                        Message: table.IsMatch
                            ? $"match arm {rowIndex + 1} in `{context}` is unreachable: no admitted input selects it"
                            : rowIndex == 0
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

    private enum ColKind { Int, Real, StringHybrid, Bool, Union }

    private sealed class Column
    {
        public Column(int index, string label, ColKind kind, string declaredType)
        {
            Index = index;
            Label = label;
            Kind = kind;
            DeclaredType = declaredType;
        }

        public IReadOnlyList<EffectiveVariant>? Variants { get; init; }
        public string? Union { get; init; }
        public int Index { get; }
        public string Label { get; }
        public ColKind Kind { get; }

        // Declared (possibly refined-alias) type name, for inherited checks.
        public string DeclaredType { get; }

        // Bound at encoding time.
        public Expr? Const { get; set; }

        public BoundExpr? Field { get; init; }
        public ArithExpr? Length { get; set; }
        public HashSet<string>? Literals { get; set; }
    }

    private static List<Column>? PlanColumns(
        Decision table, IReadOnlyDictionary<string, string> scope, BoundModule hir, out string? refusal)
    {
        refusal = null;
        // A row with the wrong arity is malformed AST — refuse the table.
        foreach (var row in table.Rows)
        {
            if (row.Patterns.Length != table.Inputs.Length) return null;
        }

        var columns = new List<Column>(table.Inputs.Length);
        var byInput = new Dictionary<string, Column>(StringComparer.Ordinal);
        for (var j = 0; j < table.Inputs.Length; j++)
        {
            var input = table.Inputs[j];
            if (table.IsMatch && input.WrittenName is null) return null;
            var (declaredType, label) = ResolveColumn(input, scope, hir);
            if (declaredType is null) return null;
            if (input.Type is { } type && hir.Analysis.InputReadRefusal(type) is { } reason)
            {
                refusal = reason;
                return null;
            }
            if (byInput.TryGetValue(label, out var prior))
            {
                columns.Add(prior);
                continue;
            }
            var baseType = hir.Analysis.BaseTypeName(declaredType);
            var kind = ClassifyColumn(baseType);
            if (kind is not null)
                columns.Add(new Column(j, label, kind.Value, declaredType)
                {
                    Field = HirBinder.Unwrap(input) is BoundMemberAccess or BoundPath
                        && !scope.ContainsKey(label) ? input : null,
                });
            else if (MatchVariantModel.DecisionVariants(hir.Analysis, baseType, input.Type) is { Count: > 0 } variants
                && variants.All(v => v.IsPayloadFree))
                columns.Add(new Column(j, label, ColKind.Union, declaredType) { Union = baseType, Variants = variants });
            else return null;
            byInput.Add(label, columns[^1]);
        }
        return columns;
    }

    private static (string? DeclaredType, string Label) ResolveColumn(
        BoundExpr input, IReadOnlyDictionary<string, string> scope, BoundModule hir)
        => hir.TableColumn(input.Syntax, scope);

    private static ColKind? ClassifyColumn(string baseType) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(baseType) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ColKind.Int,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ColKind.Real,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => ColKind.Bool,
            SmtEncodingPolicy.SmtSort.Variants.Uninterpreted when baseType == "String" => ColKind.StringHybrid,
            _ => null,
        };

    private sealed class Encoding
    {
        private readonly Context _ctx;
        private readonly BoundModule _hir;
        private readonly SmtExprEncoder _encoder;
        private bool _completeWitness;
        private List<BoolExpr>? _definitions;
        private readonly Dictionary<string, Expr> _literals = new(StringComparer.Ordinal);
        private readonly BoundSite _site;
        private readonly Dictionary<string, Expr> _witnessTerms = new(System.StringComparer.Ordinal);

        public Expr[] WitnessTerms(IReadOnlyList<Column> columns) =>
            [.. columns.Select(column => column.Const!), .. _witnessTerms.Values,
                .. _literals.Values, .. columns.Select(c => c.Length).OfType<ArithExpr>(),
                .. columns.SelectMany(c => (c.Variants ?? []).Select(v =>
                    _ctx.MkApp(_encoder.RecogniserFor(c.Const!, c.Union!, v.Name), c.Const!)))];

        public Status CheckWitness(BoundedSolver solver, IReadOnlyList<Column> columns) =>
            _encoder.CheckWitness(solver, _encoder.DomainAxioms, WitnessTerms(columns));

        public bool CanMissEarlierRows(IReadOnlyList<Column> columns, BoolExpr prior)
        {
            // Drop input restrictions but keep the definitions that relate the columns.
            var domain = new List<BoolExpr>();
            if (_definitions is not null) domain.AddRange(_definitions);
            domain.AddRange(_encoder.DomainWithoutProjectionChecks);
            CollectStringLengthFacts(columns, domain);
            using var solver = SolverBounds.NewSolver(_ctx);
            foreach (var fact in domain) solver.Assert(fact);
            solver.Assert(_ctx.MkNot(prior));
            if (_encoder.CheckWitness(solver, domain, WitnessTerms(columns)) != Status.SATISFIABLE) return false;
            RequireCompleteWitness();
            return true;
        }

        public void RequireCompleteWitness()
        {
            if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, false, _completeWitness))
                throw new EncoderUnknownException("The verifier cannot determine which inputs reach this decision.");
        }

        private readonly Dictionary<string, Expr> _empty = new();

        private readonly bool _hasStrings;
        private Dictionary<string, string>? _distinctTexts;

        public Encoding(Context ctx, BoundModule hir, BoundSite site, IReadOnlyList<Column> columns)
        {
            _hasStrings = columns.Any(c => c.Kind == ColKind.StringHybrid);
            // The element type does not establish which elements reach the callback.
            _completeWitness = !site.UnrecordedCondition && !site.InLambda;
            _ctx = ctx;
            _hir = hir;
            _site = site;
            _encoder = SmtEncoder.ForModuleVc(
                ctx,
                hir,
                (declaringType, member) =>
                {
                    var parts = declaringType.Split('.');
                    return parts.Length >= 3 && parts[parts.Length - 2] == "Variants"
                        ? hir.Analysis.VariantFieldBaseTypeName(parts[parts.Length - 3], parts[parts.Length - 1], member)
                        : hir.Analysis.MemberBaseTypeName(declaringType, member);
                },
                withMemberChecks: _hasStrings);
            if (_hasStrings)
                _encoder.StringProjectionCheck = (condition, term, name) =>
                    EncodeStringRefinement(condition, new Column(-1, name, ColKind.StringHybrid, "String") { Const = term });
        }

        private IReadOnlyDictionary<string, BoundExpr> _lets = new Dictionary<string, BoundExpr>();

        public void Bind(IReadOnlyList<Column> columns, IReadOnlyDictionary<string, BoundExpr> lets)
        {
            _lets = lets;
            if (_hasStrings) _encoder.Encoded += CheckStringComparison;
            foreach (var c in columns)
            {
                if (c.Const is not null) continue;
                var sort = c.Kind switch
                {
                    ColKind.Union => SmtTypeMapping.SortFor(_ctx, c.Union!),
                    ColKind.StringHybrid => SmtTypeMapping.SortFor(_ctx, "String"),
                    ColKind.Int => (Sort)_ctx.IntSort,
                    ColKind.Real => _ctx.RealSort,
                    ColKind.Bool => _ctx.BoolSort,
                    _ => _ctx.IntSort,
                };
                c.Const = _ctx.MkConst($"__col{c.Index}", sort);
                if (lets.ContainsKey(c.Label))
                {
                    _encoder.SeedBaseType(c.Const, _hir.Analysis.BaseTypeName(c.DeclaredType));
                    _encoder.SeedIntWidth(c.Const, SmtExprEncoder.WidthForBaseType(_hir.Analysis.BaseTypeName(c.DeclaredType)));
                }
                else _encoder.NoteInput(c.Const, _hir.Analysis.BaseTypeName(c.DeclaredType));
                if (c.Variants is { } variants)
                    _encoder.AssertVariantDomain(c.Const, c.Union!, variants);
            }
        }

        private void CheckStringComparison(BoundExpr expression, Expr _)
        {
            if (expression is not BoundBinary { Operator: "==" or "!=" or SmtExprEncoder.SameInEachField } comparison)
                return;
            // Equality of two records can require distinct texts even when the guard never names the fields.
            _distinctTexts ??= new(StringComparer.Ordinal);
            var owner = _hir.Owning(comparison.Left);
            if ((owner.TypeAt(comparison.Left) ?? comparison.Left.Type) is { } type
                && owner.Analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "String" })
                throw StringGuardUnmodelled();
        }

        public void CollectRefinements(IReadOnlyList<Column> columns, List<BoolExpr> into)
        {
            foreach (var c in columns)
            {
                var declaredType = c.DeclaredType;
                if (_lets.ContainsKey(c.Label))
                {
                    if (c.Kind != ColKind.StringHybrid) continue;
                    if (!_site.BindingInitializers.TryGetValue(c.Label, out var source)
                        || HirBinder.Unwrap(_hir.Bind(source)) is not (BoundReference or BoundMemberAccess or BoundPath)
                        || _hir.TableColumn(source, _site.Scope).TypeName is not { } sourceType)
                        throw new EncoderUnknownException($"cannot establish the checks on the String input `{c.Label}`");
                    declaredType = sourceType;
                }
                var env = new Dictionary<string, Expr> { ["value"] = c.Const! };
                foreach (var clause in _hir.Checks(_hir.Analysis.CollectInheritedChecks(declaredType)))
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

        private Expr StringLiteral(Column column, string value)
        {
            (column.Literals ??= new(StringComparer.Ordinal)).Add(value);
            if (!_literals.TryGetValue(value, out var text))
            {
                text = _ctx.MkConst($"__table_text_{_literals.Count}", SmtTypeMapping.SortFor(_ctx, "String"));
                _literals.Add(value, text);
            }
            return text;
        }

        private ArithExpr LengthOf(Column column) =>
            column.Length ??= (ArithExpr)_encoder.Project(column.Const!, "Length");

        public void CollectStringLengthFacts(IReadOnlyList<Column> columns, List<BoolExpr> into)
        {
            if (_literals.Count > 1) into.Add(_ctx.MkDistinct(_literals.Values.ToArray()));
            if (!_encoder.UsesStringLength) return;
            foreach (var (value, text) in _literals)
                into.Add(_ctx.MkEq(_encoder.Project(text, "Length"), _ctx.MkInt(TrulicString.Length(value))));
            for (var i = 0; i < columns.Count; i++)
            {
                var col = columns[i];
                if (col.Index != i || col.Kind != ColKind.StringHybrid) continue;
                var length = LengthOf(col);
                into.Add(_ctx.MkGe(length, _ctx.MkInt(0)));
                if (_literals.TryGetValue("", out var empty))
                    into.Add(_ctx.MkIff(_ctx.MkEq(length, _ctx.MkInt(0)), _ctx.MkEq(col.Const!, empty)));
            }
        }

        private static (string Subject, bool OnLeft)? LengthProjection(BoundBinary b) =>
            LengthReceiver(b.Left) is { } left ? (left, true)
            : LengthReceiver(b.Right) is { } right ? (right, false)
            : null;

        private static string? LengthReceiver(BoundExpr node) => HirBinder.Unwrap(node) switch
        {
            BoundMemberAccess { Member: "Length", Object: var obj } when HirBinder.Unwrap(obj).WrittenName is { } name => name,
            BoundPath { Parts.Length: 2 } q
                when string.Equals(q.Parts[1], "Length", StringComparison.Ordinal) => q.Parts[0],
            BoundFieldReference { WrittenWithSelf: true, Name: "Length" } => "self",
            _ => null,
        };

        private BoolExpr? LengthComparison(BoundBinary b, Column col, bool projectionOnLeft)
        {
            if (b.Operator is not ("==" or "!=" or "<" or "<=" or ">" or ">=")) return null;

            var op = b.Operator;
            var other = HirBinder.Unwrap(projectionOnLeft ? b.Right : b.Left);
            if (!projectionOnLeft)
            {
                // The projection sits on the right, so the ordering flips with it.
                op = op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };
            }

            if (other is not BoundLiteral { Kind: LiteralKind.Integer } lit
                || !long.TryParse(lit.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return null;
            }

            var length = LengthOf(col);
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

        private BoolExpr? LengthRefinement(BoundBinary b, Column col)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!string.Equals(projection.Subject, "value", StringComparison.Ordinal)) return null;
            return LengthComparison(b, col, projection.OnLeft);
        }

        private BoolExpr EncodeStringRefinement(BoundExpr node, Column col)
        {
            switch (HirBinder.Unwrap(node))
            {
                case BoundBinary { Operator: "&&" } b:
                    return _ctx.MkAnd(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BoundBinary { Operator: "||" } b:
                    return _ctx.MkOr(EncodeStringRefinement(b.Left, col), EncodeStringRefinement(b.Right, col));
                case BoundBinary cmp when LengthRefinement(cmp, col) is { } length:
                    return length;
                case BoundBinary { Operator: "==" or "!=" } b:
                {
                    var literal = StringEqualityLiteral(b.Left, b.Right, col);
                    var eq = _ctx.MkEq(col.Const!, StringLiteral(col, literal));
                    return b.Operator == "==" ? eq : _ctx.MkNot(eq);
                }
                case BoundUnary { Operator: "!" } u:
                    return _ctx.MkNot(EncodeStringRefinement(u.Operand, col));
                default:
                    throw StringRefinementUnmodelled(col);
            }
        }

        private static string StringEqualityLiteral(BoundExpr left, BoundExpr right, Column col)
        {
            var l = HirBinder.Unwrap(left);
            var r = HirBinder.Unwrap(right);
            if (IsValueRef(l) && r is BoundLiteral { Kind: LiteralKind.String } rs) return rs.Value;
            if (IsValueRef(r) && l is BoundLiteral { Kind: LiteralKind.String } ls) return ls.Value;
            throw StringRefinementUnmodelled(col);
        }

        private static EncoderUnknownException StringRefinementUnmodelled(Column col) =>
            new($"string column `{col.Label}`'s refinement cannot be modeled by the string-hybrid " +
                "solver (equality / membership over string literals, and `.Length` against an " +
                "integer literal, are what it models; format, `matches`, `startsWith`, ordering, " +
                "cross-column and non-literal comparisons are not)");

        private static bool IsValueRef(BoundExpr node) => node.WrittenName == "value";

        private static void CollectHeads(BoundNode? root, bool selfAsField, HashSet<string> into)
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
                if (selfAsField)
                {
                    if (node is BoundFieldReference { WrittenWithSelf: true } sf) { into.Add(sf.Name); continue; }
                    if (node is BoundPath { Parts.Length: >= 2 } sp && sp.Parts[0] == "self") { into.Add(sp.Parts[1]); continue; }
                    if (node is BoundMemberAccess { Object: var obj, Member: var m } && HirBinder.Unwrap(obj).WrittenName == "self") { into.Add(m); continue; }
                }
                else if (node is BoundFieldReference { WrittenWithSelf: true })
                {
                    into.Add("self");
                    continue;
                }
                switch (node)
                {
                    case BoundReference reference:
                        into.Add(reference.Name);
                        continue;
                    case BoundBinderPattern binder:
                        into.Add(binder.Name);
                        continue;
                    case BoundPath { Parts.Length: > 0 } path:
                        into.Add(path.Parts[0]);
                        continue;
                }
                scratch.Clear();
                HirWalk.AppendChildren(node, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }

        private static bool ReferencesAny(BoundNode? root, bool selfAsField, Func<string, bool> predicate)
        {
            var heads = new HashSet<string>(StringComparer.Ordinal);
            CollectHeads(root, selfAsField, heads);
            foreach (var head in heads)
                if (predicate(head)) return true;
            return false;
        }

        public void CollectGuards(
            IReadOnlyList<Column> columns, IReadOnlyList<PathGuard> guards,
            IReadOnlyDictionary<string, BoundExpr> lets, IReadOnlyDictionary<string, string> scope,
            List<BoolExpr> into)
        {
            // Where no `self` is in scope, a guard or a binding that reads `self.Field` reads the field `Field`.
            using var selfFields = scope.ContainsKey("self") ? null : _encoder.ReadingSelfFieldsAsFields();
            var selfAsField = selfFields is not null;

            var bindingEnv = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var byLabel = new Dictionary<string, Column>(StringComparer.Ordinal);
            foreach (var c in columns) { bindingEnv[c.Label] = c.Const!; byLabel[c.Label] = c; }
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            var work = new Stack<string>();
            foreach (var c in columns) work.Push(c.Label);
            var guardHeads = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in guards)
            {
                if (g.SubjectVar is null && g.RowPatterns is null) CollectHeads(_hir.Bind(g.Node), selfAsField, guardHeads);
                if (g.SubjectVar is { } subjectName) guardHeads.Add(subjectName);
                foreach (var pair in g.RowPatterns ?? []) guardHeads.Add(pair.Var);
                if (g.CompanionGuard is { } comp) CollectHeads(_hir.Bind(comp), selfAsField, guardHeads);
            }
            foreach (var name in guardHeads) work.Push(name);
            var heads = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in byLabel.Values)
                if (_hasStrings && c.Field is { } field) CollectHeads(field, selfAsField, heads);
            foreach (var name in heads) work.Push(name);
            while (work.Count > 0)
            {
                var name = work.Pop();
                if (!referenced.Add(name)) continue;
                if (!lets.TryGetValue(name, out var init))
                {
                    if (_hasStrings && _site.BindingInitializers.ContainsKey(name))
                        throw new EncoderUnknownException($"a name in the initializer of `{name}` has been shadowed");
                    continue;
                }
                heads.Clear();
                CollectHeads(init, selfAsField, heads);
                foreach (var head in heads) work.Push(head);
            }
            // Only live links can identify a guard on an intermediate name with a column.
            foreach (var c in columns)
            {
                if (c.Kind != ColKind.StringHybrid) continue;
                var name = c.Label;
                while (lets.TryGetValue(name, out var source)
                    && HirBinder.Unwrap(source) is BoundReference reference
                    && byLabel.TryAdd(reference.Name, c))
                    name = reference.Name;
            }
            foreach (var name in referenced)
            {
                if (bindingEnv.ContainsKey(name) || !scope.TryGetValue(name, out var type)) continue;
                var baseType = _hir.Analysis.BaseTypeName(type) ?? type;
                var bindConst = _ctx.MkConst($"__bind_{name}", SmtTypeMapping.SortFor(_ctx, baseType));
                bindingEnv[name] = bindConst;
                if (lets.ContainsKey(name))
                {
                    _encoder.SeedBaseType(bindConst, baseType);
                    _encoder.SeedIntWidth(bindConst, SmtExprEncoder.WidthForBaseType(baseType));
                    continue;
                }
                _encoder.NoteInput(bindConst, baseType);
                if (byLabel.TryGetValue(name, out var alias) && alias.Kind == ColKind.StringHybrid) continue;
                var checkEnv = new Dictionary<string, Expr> { ["value"] = bindConst };
                foreach (var clause in _hir.Checks(_hir.Analysis.CollectInheritedChecks(type)))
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
            HashSet<string>? unlinkedReceivers = null;
            void KeepStandaloneField(BoundExpr field)
            {
                // Two unmodelled reads from the same input can constrain each other, such as a date's month and day.
                heads.Clear();
                CollectHeads(field, selfAsField, heads);
                unlinkedReceivers ??= new(StringComparer.Ordinal);
                if (heads.Count != 1 || heads.Overlaps(guardHeads) || !unlinkedReceivers.Add(heads.Single())
                    || referenced.Any(lets.ContainsKey)
                    || columns.Any(c => c.Field is { } input && HirBinder.Unwrap(input) is
                        BoundMemberAccess { Member: "Length" } or BoundPath { Parts: [.., "Length"] }))
                    _completeWitness = false;
            }
            void Initializer(string name, BoundExpr initializer, bool directField = false)
            {
                if (!bindingEnv.TryGetValue(name, out var nameConst)) return;
                var isColumn = byLabel.ContainsKey(name);
                Expr encoded;
                var depth = _encoder.PathDepth;
                _encoder.PushPathGuard(_ctx.MkAnd(into.ToArray()));
                try { encoded = _encoder.Encode(initializer, bindingEnv); }
                catch (EncoderUnknownException ex) when (ex is not EncoderResourceException && (!isColumn || directField))
                {
                    if (directField) KeepStandaloneField(initializer);
                    else _completeWitness = false;
                    return;
                }
                finally { _encoder.TrimPath(depth); }
                if (encoded.Sort == nameConst.Sort)
                {
                    // Preserve the actual receiver through aliases so its projections have one identity.
                    if (_hasStrings && encoded.Sort is UninterpretedSort)
                        bindingEnv[name] = encoded;
                    var definition = _ctx.MkEq(nameConst, encoded);
                    into.Add(definition);
                    (_definitions ??= []).Add(definition);
                }
                else if (directField) KeepStandaloneField(initializer);
                else if (isColumn)
                    throw new EncoderUnknownException(
                        $"decision-table input '{name}' encodes to sort {encoded.Sort} but the column is {nameConst.Sort}");
                else _completeWitness = false;
            }

            foreach (var (name, term) in bindingEnv)
                if (!byLabel.ContainsKey(name) && (!_hasStrings || term.Sort is not UninterpretedSort))
                    _witnessTerms[name] = term;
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
                        try { pe = PathPattern(var, _hir.BindPattern(pat), bindingEnv, byLabel, bind: false, out _); }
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
                        var pattern = PathPattern(v, _hir.BindPattern(g.Node), bindingEnv, byLabel, !g.Negated, out var patternEnv);
                        if (g.CompanionGuard is { } companion)
                        {
                            var patternDepth = _encoder.PathDepth;
                            _encoder.PushPathGuard(pattern);
                            BoolExpr companionPredicate;
                            try { companionPredicate = EncodeGuardBool(_hir.Bind(companion), patternEnv, byLabel); }
                            finally { _encoder.TrimPath(patternDepth); }
                            pattern = _ctx.MkAnd(pattern, companionPredicate);
                        }
                        into.Add(g.Negated ? _ctx.MkNot(pattern) : pattern);
                    }
                    catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException) { _completeWitness = false; }
                    continue;
                }
                var guardExpr = _hir.Bind(g.Node);
                if (ReferencesAny(guardExpr, selfAsField, byLabel.ContainsKey))
                {
                    var pred = EncodeGuardBool(guardExpr, bindingEnv, byLabel); // may throw → Refused
                    into.Add(g.Negated ? _ctx.MkNot(pred) : pred);
                }
                else
                {
                    BoolExpr pred;
                    try { pred = EncodeGuardBool(guardExpr, bindingEnv, byLabel); }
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
            if (!_hasStrings) return;
            foreach (var c in byLabel.Values)
                if (c.Field is { } field) Initializer(c.Label, field, directField: true);

            // Missing constraints invalidate a witness, but a proof over the wider domain still holds.
            if (_encoder.UnreadCheck is not null) _completeWitness = false;
        }

        private BoolExpr PathPattern(string name, BoundPattern pattern, Dictionary<string, Expr> env,
            Dictionary<string, Column> columns, bool bind, out Dictionary<string, Expr> bindings)
        {
            bindings = new Dictionary<string, Expr>(env, StringComparer.Ordinal);
            if (columns.TryGetValue(name, out var column)) return EncodePattern(column, pattern);
            if (!env.TryGetValue(name, out var subject))
                throw new EncoderUnknownException($"path subject `{name}` has no encoded input");
            var predicate = _encoder.PatternPredicate(pattern, subject, bindings);
            var definesName = false;
            if (bind)
                foreach (var (binding, value) in bindings)
                    if (env.TryGetValue(binding, out var known) && !known.Equals(value))
                    {
                        definesName = true;
                        predicate = _ctx.MkAnd(predicate, _ctx.MkEq(known, value));
                    }
            // The payload has this value only on the constructor that binds it.
            if (definesName) (_definitions ??= []).Add(predicate);
            return predicate;
        }

        private BoolExpr EncodeGuardBool(
            BoundExpr node, IReadOnlyDictionary<string, Expr> env, Dictionary<string, Column> byLabel)
        {
            var unwrapped = HirBinder.Unwrap(node);
            switch (unwrapped)
            {
                case BoundBinary { Operator: "&&" or "||" } b:
                {
                    var left = EncodeGuardBool(b.Left, env, byLabel);
                    var isAnd = b.Operator == "&&";
                    _encoder.PushPathGuard(isAnd ? left : _ctx.MkNot(left), [b.Left.Location.Line]);
                    BoolExpr right;
                    try { right = EncodeGuardBool(b.Right, env, byLabel); }
                    finally { _encoder.PopPathGuard(); }
                    return isAnd ? _ctx.MkAnd(left, right) : _ctx.MkOr(left, right);
                }
                case BoundUnary { Operator: "!" } u:
                    return _ctx.MkNot(EncodeGuardBool(u.Operand, env, byLabel));
                case BoundBinary cmp when LengthGuard(cmp, byLabel) is { } length:
                    return length;
                case BoundBinary { Operator: "==" or "!=" } b when TouchesAnyStringColumn(b, byLabel):
                {
                    var (col, literal) = StringGuardEquality(b, byLabel);
                    var eq = _ctx.MkEq(col.Const!, StringLiteral(col, literal));
                    return b.Operator == "==" ? eq : _ctx.MkNot(eq);
                }
                default:
                    if (TouchesAnyStringColumn(unwrapped, byLabel)) throw StringGuardUnmodelled();
                    return _encoder.EncodeBool(unwrapped, env); // may throw → Refused
            }
        }

        private BoolExpr? LengthGuard(BoundBinary b, Dictionary<string, Column> byLabel)
        {
            if (LengthProjection(b) is not { } projection) return null;
            if (!byLabel.TryGetValue(projection.Subject, out var col)) return null;
            if (col.Kind != ColKind.StringHybrid) return null;
            return LengthComparison(b, col, projection.OnLeft);
        }

        private static (Column Col, string Literal) StringGuardEquality(
            BoundBinary b, Dictionary<string, Column> byLabel)
        {
            var left = HirBinder.Unwrap(b.Left);
            var right = HirBinder.Unwrap(b.Right);
            if (StringColumn(left, byLabel) is { } lcol && right is BoundLiteral { Kind: LiteralKind.String } rs)
                return (lcol, rs.Value);
            if (StringColumn(right, byLabel) is { } rcol && left is BoundLiteral { Kind: LiteralKind.String } ls)
                return (rcol, ls.Value);
            throw StringGuardUnmodelled();
        }

        private static bool TouchesAnyStringColumn(BoundNode node, Dictionary<string, Column> byLabel) =>
            ReferencesAny(node, selfAsField: false,
                n => byLabel.TryGetValue(n, out var c) && c.Kind == ColKind.StringHybrid);

        // The StringHybrid column a bare identifier names, or null.
        private static Column? StringColumn(BoundExpr node, Dictionary<string, Column> byLabel) =>
            node.WrittenName is { } name && byLabel.TryGetValue(name, out var c) && c.Kind == ColKind.StringHybrid
                ? c
                : null;

        private static EncoderUnknownException StringGuardUnmodelled() =>
            new("a String-column guard cannot be modeled by the string-hybrid solver beyond " +
                "equality / inequality against a string literal and `.Length` against an integer " +
                "literal; format, `matches`, `startsWith`, ordering, and cross-column comparisons " +
                "are not modelled");

        public BoolExpr Coverage(Decision table, IReadOnlyList<Column> columns)
        {
            var disjuncts = new List<BoolExpr>(table.Rows.Length);
            foreach (var row in table.Rows)
                disjuncts.Add(RowConstraint(row, columns));
            return disjuncts.Count == 1 ? disjuncts[0] : _ctx.MkOr(disjuncts.ToArray());
        }

        public BoolExpr RowConstraint(BoundTableRow row, IReadOnlyList<Column> columns)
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

        private BoolExpr EncodePattern(Column col, BoundPattern pattern)
        {
            if (pattern is BoundWildcardPattern or BoundBinderPattern) return _ctx.MkTrue();
            if (col.Kind == ColKind.Union)
                return _encoder.SubjectMatches(pattern, col.Const!);

            if (col.Kind == ColKind.Bool)
            {
                if (pattern is BoundLiteralPattern { Value: var bv } && HirBinder.Unwrap(bv) is BoundLiteral { Kind: LiteralKind.Boolean } bl)
                    return _ctx.MkEq((BoolExpr)col.Const!, (BoolExpr)_encoder.Encode(bl, _empty));
                throw new EncoderUnknownException(
                    $"non-Boolean pattern on Boolean column `{col.Label}` is not encoded");
            }

            if (pattern is BoundComparisonPattern { Subject.WrittenName: "_" } comparison)
            {
                if (col.Kind == ColKind.StringHybrid)
                {
                    throw new EncoderUnknownException(
                        $"comparison predicate on String column `{col.Label}` is not encoded");
                }
                var threshold = Coerce(col, _encoder.Encode(comparison.Operand, _empty));
                var lhs = (ArithExpr)col.Const!;
                return comparison.Operator switch
                {
                    "<" => _ctx.MkLt(lhs, threshold),
                    "<=" => _ctx.MkLe(lhs, threshold),
                    ">" => _ctx.MkGt(lhs, threshold),
                    ">=" => _ctx.MkGe(lhs, threshold),
                    _ => throw new EncoderUnknownException($"relational operator `{comparison.Operator}` is not encoded"),
                };
            }

            if (col.Kind == ColKind.StringHybrid)
            {
                if (pattern is BoundRecordPattern { Fields: [{ Path: ["Length"], Pattern: var lengthPattern }] })
                {
                    if (lengthPattern is BoundWildcardPattern or BoundBinderPattern) return _ctx.MkTrue();
                    var length = LengthOf(col);
                    _encoder.NoteInput(length, "Integer");
                    return _encoder.SubjectMatches(lengthPattern, length);
                }
                if (pattern is BoundLiteralPattern { Value: var sv } && HirBinder.Unwrap(sv) is BoundLiteral { Kind: LiteralKind.String } s)
                {
                    return _ctx.MkEq(col.Const!, StringLiteral(col, s.Value));
                }
                throw new EncoderUnknownException(
                    $"non-string pattern on String column `{col.Label}` is not encoded");
            }

            var patternExpr = pattern switch
            {
                BoundLiteralPattern lit => lit.Value,
                BoundValuePattern val => val.Value,
                _ => _hir.ValueOf(pattern),
            };
            var value = Coerce(col, _encoder.Encode(patternExpr, _empty));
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
                fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, term));
            var parts = new List<string>(columns.Count);
            foreach (var c in columns)
            {
                var raw = model.Eval(c.Const!);
                var rendered = c.Variants is { } variants
                    ? MatchVariantModel.WitnessOwner(_hir.Analysis, c.Union!, c.DeclaredType)
                        + "." + (_encoder.VariantInModel(model, c.Const!, c.Union!, variants)
                            ?? throw new EncoderUnknownException("no case identifies the decision input"))
                    : RenderValue(c, raw, model);
                var key = c.Label;
                for (var n = 2; fields.ContainsKey(key); n++)
                    key = $"{c.Label}#{n}";
                fields[key] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: rendered);
                parts.Add($"{c.Label} = {rendered}");
            }
            var witness = new WitnessModel(WitnessKind.Shape, Fields: fields);
            return (witness, string.Join(", ", parts));
        }

        private string RenderValue(Column col, string value, RemoteModel model)
        {
            if (col.Kind != ColKind.StringHybrid) return Z3Values.Render(value);
            // An independent column need not inherit a literal chosen for a different column.
            foreach (var (literal, text) in _literals)
                if ((_definitions is not null || _distinctTexts is not null || col.Literals?.Contains(literal) == true)
                    && model.Eval(text) == value) return TreeDocBuilder.Quote(literal);

            if (_distinctTexts is not null && _distinctTexts.TryGetValue(value, out var prior)) return prior;
            var length = 1;
            if (col.Length is { } measured
                && (!int.TryParse(model.Eval(measured), CultureInfo.InvariantCulture, out length)
                    || length is < 0 or > 4096))
                throw new EncoderUnknownException("the string witness exceeds the rendering limit");
            var limit = col.Length is null ? 4096 : length;
            for (; length <= limit; length++)
            {
                for (var c = 'a'; c <= 'z'; c++)
                {
                    var candidate = new string(c, length);
                    if (_literals.ContainsKey(candidate)) continue;
                    var quoted = $"\"{candidate}\"";
                    if (_distinctTexts is not null)
                    {
                        if (_distinctTexts.ContainsValue(quoted)) continue;
                        _distinctTexts.Add(value, quoted);
                    }
                    return quoted;
                }
            }
            throw new EncoderUnknownException("no unlisted string witness was constructed at the required length");
        }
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
