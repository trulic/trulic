using System;
using System.Collections.Generic;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// One enumerated whole-module verification-condition obligation (ADR-0003,
/// #311). Produced by each generator's <c>CollectSubjects</c> walk — the same
/// walk the generator's <c>Run</c> performs — but <b>without invoking Z3</b>:
/// it carries only the obligation's identity (entry name, source file,
/// location), its target FQN, claim family, and scheduling
/// <see cref="VcTier"/>. The SMT discharge lives behind
/// <see cref="Discharge"/> and runs only for the subjects a caller actually
/// requested.
///
/// <para>The identity fields here are the single source of truth: the
/// <see cref="Discharge"/> closure reuses this subject's
/// <see cref="EntryName"/> / <see cref="SourceFile"/> / <see cref="Line"/> /
/// <see cref="Column"/> / <see cref="TargetFunction"/> / <see cref="Claim"/>
/// when building its <see cref="VerificationResult"/>, so a descriptor
/// published by <c>IncrementalDriver.ListEntries</c> and the row produced by
/// discharge cannot drift.</para>
///
/// <para><see cref="Tier"/> is the <em>scheduling</em> tier, computed without
/// the solver and without executing verify rows. For every claim family it
/// equals the discharged result's tier, with one inherent exception: a
/// rejection variant with a construction site is enumerated <c>Fast</c>
/// (it may need the symbolic solver) but discharges to the <c>Instant</c>
/// witness tier when a passing verify row witnesses it — a fact knowable only
/// after executing that row, i.e. on the async lane. Discharging with an
/// empty witness set (as enumeration assumes) reproduces the enumerated tier
/// exactly.</para>
/// </summary>
internal sealed record ModuleVcSubject(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    string TargetFunction,
    ModuleVcClaim Claim,
    VcTier Tier,
    Func<ModuleVcSubject, ModuleVcDischargeContext, VerificationResult> Discharge);

/// <summary>
/// Runtime inputs a <see cref="ModuleVcSubject.Discharge"/> closure needs but
/// that enumeration deliberately lacks: the index of proven claims (no
/// discharge reads it yet, ADR-0003), the witnessed rejection variants
/// (witness-first, ADR-0010), and a sink for encoder-failure diagnostics
/// (<c>TRULIC8001</c>).
/// </summary>
internal sealed record ModuleVcDischargeContext(
    IReadOnlyDictionary<string, VerificationResult> VerifiedProofs,
    IReadOnlySet<string> WitnessedVariants,
    List<Diagnostic> Diagnostics);
