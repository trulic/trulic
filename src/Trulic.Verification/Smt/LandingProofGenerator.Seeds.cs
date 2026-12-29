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
                } record)
                continue;
            var (judgement, constants) = CoreJudge.For(hir.Analysis).RecordWithConstants(CoreJudge.TypeOf(record, hir), seed, hir);
            if (judgement is { Whole: true })
                continue;
            var at = seed[0].Location;
            var target = $"{hir.Name}.{record.Name}";
            var proved = new Lazy<string?>(
                () => ProveSeed(record, seed, hir, constants, judgement is null ? record.Checks : []),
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
                    catch (EncoderRefusalException exception)
                    {
                        reason = exception.Reason;
                        unproven = reason == VerificationFailureReason.DefectFreedomUnproven
                            ? "Z3 cannot rule out overflow, division by zero or an inexact conversion"
                            : exception.Message;
                    }
                    if (unproven is not null && reason != VerificationFailureReason.OperationalResourceFailure
                        && hir.Protected.DecidesAt(at))
                        unproven = "Z3 does not prove that the seed is valid";
                    if (unproven is not null)
                        ctx.Diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.UnprovenLanding,
                            $"`{record.Name}` is generic and has no `Initial` for its `init {{ … }}` seed. {unproven}.",
                            DiagnosticSeverity.Error, at)
                        {
                            Help = reason == VerificationFailureReason.OperationalResourceFailure
                                ? "the landing still requires proof; samples cannot replace an aborted encoding"
                                : $"seed the {record.Name} with constants, which the build judges, "
                                    + "or use values that Z3 proves safe.",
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

    private static string? ProveSeed(
        BoundRecordDecl record, ImmutableArray<BoundFieldInit> seed,
        BoundModule hir, IReadOnlyDictionary<string, object?> constants, ImmutableArray<BoundCheck> checks)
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
            return new RootProof(ctx, root, sites, hir).ProveSeed(record, seed, constants, checks);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or EncoderRefusalException))
        {
            return $"Z3 does not read the seed (the gate failed to encode it: {ex.Message})";
        }
    }

    private sealed partial class RootProof
    {
        public string? ProveSeed(
            BoundRecordDecl record, ImmutableArray<BoundFieldInit> seed,
            IReadOnlyDictionary<string, object?> constants, ImmutableArray<BoundCheck> checks)
        {
            var definitionMark = _encoder.OverflowObligations.Count;
            var facts = new List<BoolExpr>(_baseFacts);
            var fields = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var read = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in checks)
                CollectEvaluatedHeads(check.Condition, read);
            read.IntersectWith(record.Fields.Select(f => f.Name));
            _encoder.PathFactRecorded = facts.Add;
            try
            {
                foreach (var assignment in seed)
                {
                    if (assignment.Path.Length != 1)
                        return $"Z3 does not read the nested field `{string.Join(".", assignment.Path)}`";
                    var name = assignment.Path[0];
                    if (constants.ContainsKey(name) && !read.Contains(name))
                        continue;
                    var type = record.Fields.FirstOrDefault(f => f.Name == name)?.Type;
                    if (!TryEncode(assignment.Value, new Dictionary<string, Expr>(StringComparer.Ordinal),
                            type is null ? null : BaseTypeName(type), out var term, out var failure))
                        return $"Z3 does not read {failure}";
                    fields[name] = term!;
                }
            }
            finally
            {
                _encoder.PathFactRecorded = null;
            }

            _encoder.EnsureDefined(facts.Concat(StandingAxioms()), definitionMark);
            if (read.FirstOrDefault(field => !fields.ContainsKey(field)) is { } unset)
                return $"Z3 does not read the field `{unset}`";

            foreach (var check in checks)
            {
                definitionMark = _encoder.OverflowObligations.Count;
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

                _encoder.EnsureDefined(facts.Concat(StandingAxioms()), definitionMark);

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
