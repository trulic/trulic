using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Smt;

internal static partial class LandingProofGenerator
{
    private static IEnumerable<ModuleVcSubject> SeedSubjects(
        string sourceFile, BoundModule hir)
    {
        foreach (var declaration in hir.Declarations)
        {
            if (declaration is not BoundRecordDecl
                {
                    TypeParameters.Length: > 0,
                    Transitions.InitRecord: { Length: > 0 } seed,
                } record
                || record.Checked is null
                || CoreJudge.For(hir.Analysis).Record(CoreJudge.TypeOf(record, hir), seed, hir) is not null)
                continue;
            var at = seed[0].Location;
            var target = $"{hir.Name}.{record.Name}";
            var proved = new Lazy<string?>(
                () => ProveSeed(record, seed, hir),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            yield return new ModuleVcSubject(
                EntryName: $"vc.seed.{target}",
                SourceFile: sourceFile,
                Line: at.Line,
                Column: at.Column,
                TargetFunction: target,
                Claim: ModuleVcClaim.AliasLanding,
                Tier: VcTier.Fast,
                Discharge: (subject, ctx) =>
                {
                    string? unproven;
                    var reason = VerificationFailureReason.RefusedOperator;
                    try { unproven = proved.Value; }
                    catch (EncoderResourceException exception)
                    {
                        unproven = "the mandatory landing proof could not complete: " + exception.Message;
                        reason = VerificationFailureReason.OperationalResourceFailure;
                    }
                    if (unproven is not null && reason != VerificationFailureReason.OperationalResourceFailure
                        && hir.Protected.Reach([.. seed, .. record.Checks.Select(check => check.Condition)]))
                        unproven = "Z3 does not prove that its checks accept it";
                    if (unproven is not null)
                        ctx.Diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.UnprovenLanding,
                            $"the `init {{ … }}` seed could not be evaluated when the build ran: {UnreadSeed(record.Name)}, "
                            + $"and {unproven}.",
                            DiagnosticSeverity.Error, at)
                        {
                            Help = reason == VerificationFailureReason.OperationalResourceFailure
                                ? "the landing still requires proof; samples cannot replace an aborted encoding"
                                : $"seed the {record.Name} with constants, which the build judges, "
                                    + "or with values Z3 proves its checks accept.",
                        });
                    return new VerificationResult(
                        EntryName: subject.EntryName,
                        SourceFile: subject.SourceFile,
                        Line: subject.Line,
                        Column: subject.Column,
                        State: unproven is null ? VerificationState.Verified : VerificationState.Unverified,
                        Message: unproven is null ? $"Z3 proves the seed is a valid {record.Name}" : unproven,
                        TargetFunction: subject.TargetFunction,
                        Claim: ModuleVcClaim.AliasLanding,
                        Reason: unproven is null ? null : reason,
                        Tier: VcTier.Fast);
                });
        }
    }

    internal static string UnreadSeed(string owner) =>
        $"`{owner}` is generic, so no `Initial` builds its seed, and the build cannot read it";

    private static string? ProveSeed(
        BoundRecordDecl record, ImmutableArray<BoundFieldInit> seed,
        BoundModule hir)
    {
        if (SyntaxView.Of(record.Syntax) is not DeclarationSyntax recordDecl)
            return "Z3 reads no code of the seed";
        var roots = CodeRootEnumerator.Enumerate(hir.Syntax, recordDecl, hir.Analysis.BuiltOver)
            .Where(r => r.Kind == CodeRootKind.TransitionInit)
            .Take(1)
            .ToList();
        if (roots.Count == 0)
            return "Z3 reads no code of the seed";
        var root = roots[0];
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var sites = RootSites.Collect(root, hir);
            return new RootProof(ctx, root, sites, hir).ProveSeed(record, seed);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or EncoderResourceException))
        {
            return $"Z3 does not read the seed (the gate failed to encode it: {ex.Message})";
        }
    }

    private sealed partial class RootProof
    {
        public string? ProveSeed(BoundRecordDecl record, ImmutableArray<BoundFieldInit> seed)
        {
            var definitionMark = _encoder.OverflowObligations.Count;
            var facts = new List<BoolExpr>(_baseFacts);
            var fields = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var unread = new Dictionary<string, string>(StringComparer.Ordinal);
            _encoder.PathFactRecorded = facts.Add;
            try
            {
                foreach (var assignment in seed)
                {
                    if (assignment.Path.Length != 1)
                    {
                        unread.TryAdd(assignment.Path[0], $"the nested field `{string.Join(".", assignment.Path)}`");
                        continue;
                    }
                    var type = record.Fields.FirstOrDefault(f => f.Name == assignment.Path[0])?.Type;
                    if (TryEncode(assignment.Value, new Dictionary<string, Expr>(StringComparer.Ordinal),
                            type is null ? null : BaseTypeName(type), out var term, out var failure))
                        fields[assignment.Path[0]] = term!;
                    else
                        unread[assignment.Path[0]] = failure!;
                }
            }
            finally
            {
                _encoder.PathFactRecorded = null;
            }

            var fieldNames = record.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var check in record.Checks)
            {
                var read = new HashSet<string>(StringComparer.Ordinal);
                CollectEvaluatedHeads(check.Condition, read);
                read.IntersectWith(fieldNames);
                if (read.FirstOrDefault(unread.ContainsKey) is { } lost)
                    return $"Z3 does not read {unread[lost]}";
                if (read.FirstOrDefault(field => !fields.ContainsKey(field)) is { } unset)
                    return $"Z3 does not read the field `{unset}`";

                BoolExpr holds;
                var depth = _encoder.PathDepth;
                try
                {
                    holds = _encoder.EncodeBool(check.Condition, fields);
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    _encoder.TrimPath(depth);
                    return $"Z3 does not read {Unreadable(check.Condition, ex.Message, _hir.Protected)}";
                }

                try { _encoder.EnsureDefined(facts.Concat(StandingAxioms()), definitionMark); }
                catch (EncoderUnknownException exception) when (exception is not EncoderResourceException) { return "Z3 does not establish operation definedness: " + exception.Message; }

                using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
                foreach (var fact in facts.Concat(StandingAxioms()))
                    solver.Assert(fact);
                solver.Assert(_ctx.MkNot(holds));
                switch (solver.Check())
                {
                    case Status.UNSATISFIABLE:
                        continue;
                    case Status.SATISFIABLE:
                        return $"Z3 does not prove that it passes `{Written(check.Condition, _hir.Protected)}`";
                    default:
                        return $"Z3 does not prove that it passes `{Written(check.Condition, _hir.Protected)}` in its bounds"
                            + SolverUnknown.Describe(solver.ReasonUnknown);
                }
            }
            return null;
        }
    }
}
