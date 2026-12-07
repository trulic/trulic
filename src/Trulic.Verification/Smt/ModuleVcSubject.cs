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
    Func<ModuleVcSubject, ModuleVcDischargeContext, VerificationResult> Discharge);

internal sealed record ModuleVcDischargeContext(
    IReadOnlyDictionary<string, VerificationResult> VerifiedProofs,
    IReadOnlySet<string> WitnessedVariants,
    List<Diagnostic> Diagnostics);
