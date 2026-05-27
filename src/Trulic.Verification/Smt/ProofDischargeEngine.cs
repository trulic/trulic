using System;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Single entry point for discharging a Trulic <c>proof</c>:
/// runs the #268 refusal predicate first, then dispatches surviving proofs
/// to the SMT encoder. Returns one of the four verification states
/// (verified / failed / unverified / refused) plus a human-readable detail.
///
/// <para>The engine is intentionally a thin orchestrator. The interesting
/// invariants (which expressions refuse, how Decimal is encoded) live in
/// <see cref="ProofRefusalPredicate"/> and <see cref="SmtEncoder"/>, where
/// they are testable in isolation.</para>
/// </summary>
public static class ProofDischargeEngine
{
    public enum Outcome
    {
        Verified,
        Failed,
        Unverified,
        Refused,
    }

    public readonly record struct Result(Outcome Outcome, string? Detail, SourceLocation? RefusedAt);

    public static Result Discharge(ProofBlock proof, FunctionDecl enclosingFunction, ModuleDecl module)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);

        var refusal = ProofRefusalPredicate.Check(
            proof.Where, proof.Assertions, enclosingFunction, module);
        if (refusal is not null)
        {
            return new Result(Outcome.Refused, refusal.Reason, refusal.Location);
        }

        using var encoder = new SmtEncoder(enclosingFunction, module);
        var discharge = encoder.Discharge(proof);

        return discharge.Status switch
        {
            SmtEncoder.DischargeStatus.Verified => new Result(Outcome.Verified, null, null),
            SmtEncoder.DischargeStatus.Failed => new Result(Outcome.Failed, discharge.Detail, null),
            _ => new Result(Outcome.Unverified, discharge.Detail, null),
        };
    }
}
