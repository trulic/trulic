using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// A generic owner's <c>init { … }</c> seed is a landing of its record
/// (#751, plan H). The build reads every other seed the constant judge cannot
/// decide in its row run, through the owner's <c>Initial</c>; a generic owner
/// has none, since its type arguments are the host's to name. Its seed's
/// fields cannot involve those parameters, so the gate models the seed as it
/// does any landing: each field is the value the seed sets it to, and Z3
/// proves each of the record's checks over them. A seed Z3 cannot prove is
/// <see cref="DiagnosticCodes.UnprovenLanding"/> at the seed.
/// </summary>
internal static partial class LandingProofGenerator
{
    /// <summary>The seed proof's subjects for <paramref name="module"/>: one
    /// per generic owner whose seed the constant judge cannot decide.</summary>
    private static IEnumerable<ModuleVcSubject> SeedSubjects(
        ModuleDecl module, string sourceFile, ModuleAnalysis analysis)
    {
        foreach (var declaration in module.Declarations)
        {
            var (name, typeParams, transitions) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.TypeParams, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.TypeParams, entity.Transitions),
                _ => (null, null, null),
            };
            if (name is null || typeParams is not { Count: > 0 }
                || transitions?.InitRecord is not { Count: > 0 } seed
                || CheckedType.OfRecord(declaration) is not { } record
                || !LandingConstantJudge.NeedsRunJudgement(declaration, seed, analysis))
                continue;
            var at = seed[0].Location;
            var target = $"{module.Name}.{name}";
            var owner = declaration;
            var proved = new Lazy<string?>(
                () => ProveSeed(module, owner, record, seed, analysis),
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

    /// <summary>Why a generic owner's seed is not read when the build runs.</summary>
    internal static string UnreadSeed(string owner) =>
        $"`{owner}` is generic, so no `Initial` builds its seed, and the build cannot read it";

    /// <summary>
    /// Proves each check of <paramref name="record"/> over the fields the
    /// seed sets. Returns null when Z3 proves them all, else why it did not,
    /// as "Z3 …".
    /// </summary>
    private static string? ProveSeed(
        ModuleDecl module, AstNode owner, CheckedType record, IReadOnlyList<FieldAssignment> seed,
        ModuleAnalysis analysis)
    {
        var roots = CodeRootEnumerator.Enumerate(module, owner, analysis.BuiltOver)
            .Where(r => r.Kind == CodeRootKind.TransitionInit)
            .Take(1)
            .ToList();
        if (roots.Count == 0)
            return "Z3 reads no code of the seed";
        var root = roots[0];
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var sites = RootSites.Collect(root, analysis);
            return new RootProof(ctx, root, sites, analysis, module).ProveSeed(record, seed);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or EncoderResourceException))
        {
            return $"Z3 does not read the seed (the gate failed to encode it: {ex.Message})";
        }
    }

    private sealed partial class RootProof
    {
        /// <summary>
        /// The seed's proof: each field is the term of the value the seed
        /// sets it to, read with no names in scope, and each check must hold
        /// over them. A seed starts from no state, so no check is assumed.
        /// </summary>
        public string? ProveSeed(CheckedType record, IReadOnlyList<FieldAssignment> seed)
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
                    if (assignment.Path.Count != 1)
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
                FreeIdentifiers.CollectEvaluatedHeads(check.Condition, read);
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
                    return $"Z3 does not read {Unreadable(check.Condition, ex)}";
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
                        return $"Z3 does not prove that it passes `{Written(check.Condition)}`";
                    default:
                        return $"Z3 does not prove that it passes `{Written(check.Condition)}` in its bounds"
                            + SolverUnknown.Describe(solver.ReasonUnknown);
                }
            }
            return null;
        }
    }
}
