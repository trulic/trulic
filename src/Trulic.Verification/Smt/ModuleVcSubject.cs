using System;
using System.Collections.Generic;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

internal sealed record ModuleVcSubject(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    string TargetFunction,
    ModuleVcClaim Claim,
    VcTier Tier,
    Func<ModuleVcSubject, ModuleVcDischargeContext, VerificationResult> Discharge)
{
    internal static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    internal static void RunAll(
        IReadOnlyList<ModuleVcSubject> subjects,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics,
        IReadOnlySet<string>? witnessedVariants = null)
    {
        var ctx = new ModuleVcDischargeContext(verifiedProofs, witnessedVariants ?? EmptyWitnesses, diagnostics);
        foreach (var subject in subjects)
            results.Add(subject.Discharge(subject, ctx));
    }
}

internal sealed record ModuleVcDischargeContext(
    IReadOnlyDictionary<string, VerificationResult> VerifiedProofs,
    IReadOnlySet<string> WitnessedVariants,
    List<Diagnostic> Diagnostics);
