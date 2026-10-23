using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

/// <summary>
/// Serializes <see cref="VerificationResult"/> records into Visual
/// Studio TRX format. Mapping (per-test <c>outcome</c> attribute):
/// <list type="bullet">
///   <item><see cref="VerificationState.Verified"/> → <c>Passed</c></item>
///   <item><see cref="VerificationState.Failed"/> → <c>Failed</c></item>
///   <item><see cref="VerificationState.Unverified"/> → <c>Failed</c>
///   (matches the CLI: unverified flips exit code)</item>
///   <item><see cref="VerificationState.Refused"/> → <c>NotExecuted</c>
///   (warning-level per ADR-0002; must not break CI)</item>
/// </list>
/// Counters align: <c>passed</c> = Verified, <c>failed</c> = Failed +
/// Unverified, <c>notExecuted</c> = Refused. Per-test outcome and
/// summary stay internally consistent and CI consumers see refusals as
/// skipped rather than build-breaking failures.
/// </summary>
public static class TrxExporter
{
    private static readonly XNamespace Ns =
        "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    // The state → outcome policy lives in VerificationPolicy.trulic
    // (TrxOutcome); this exporter only serializes what it decides.
    private static string OutcomeFor(VerificationState state) =>
        state.ToPolicy().TrxOutcome();

    /// <summary>
    /// Where a result points. A line at or below zero is the "unknown
    /// location" spelling the compiler's own renderer reads, and an entry
    /// that never ran — an aborted run's — has none: naming `(1,1)` would
    /// send a CI consumer to a position no failure occupies.
    /// </summary>
    private static string Where(VerificationResult r) =>
        r.Line > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{r.SourceFile}({r.Line},{r.Column})")
            : r.SourceFile;

    /// <summary>
    /// Emits a TRX-shaped XML document. Returns the serialized string;
    /// callers writing to disk should use UTF-8 without BOM.
    /// </summary>
    public static string ToTrx(IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var runId = Guid.NewGuid();
        var now = System.DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var testDefinitions = new XElement(Ns + "TestDefinitions",
            results.Select((r, i) => new XElement(Ns + "UnitTest",
                new XAttribute("name", r.EntryName),
                new XAttribute("id", DeterministicGuid(r.EntryName, i)),
                new XElement(Ns + "Description", Where(r)))));

        var resultsSection = new XElement(Ns + "Results",
            results.Select((r, i) => new XElement(Ns + "UnitTestResult",
                new XAttribute("testId", DeterministicGuid(r.EntryName, i)),
                new XAttribute("testName", r.EntryName),
                new XAttribute("outcome", OutcomeFor(r.State)),
                new XElement(Ns + "Output",
                    new XElement(Ns + "StdOut", BuildOutputMessage(r))))));

        // Counters are tallied from the same OutcomeFor mapping the individual
        // rows use, so the summary and the rows cannot tell different stories.
        // Summary is Failed iff any per-test outcome is Failed; Refused does
        // not flip the build status — same as the CLI's exit-code policy.
        var outcomes = results.Select(r => OutcomeFor(r.State)).ToList();
        var failedCount = outcomes.Count(o => o == "Failed");

        var summary = new XElement(Ns + "ResultSummary",
            new XAttribute("outcome", failedCount > 0 ? "Failed" : "Passed"),
            new XElement(Ns + "Counters",
                new XAttribute("total", results.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("passed", outcomes.Count(o => o == "Passed").ToString(CultureInfo.InvariantCulture)),
                new XAttribute("failed", failedCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("notExecuted", outcomes.Count(o => o == "NotExecuted").ToString(CultureInfo.InvariantCulture))),
            // `total="0"` with `outcome="Passed"` is a green a publisher
            // renders as a passing suite, so the run says in words what its
            // counters leave to inference.
            results.Count == 0
                ? new XElement(Ns + "Output",
                    new XElement(Ns + "StdOut", VerificationRunNotes.NoRowsEvaluated + "."))
                : null);

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(Ns + "TestRun",
                new XAttribute("id", runId),
                new XAttribute("name", $"Trulic verify {now}"),
                testDefinitions,
                resultsSection,
                summary));

        return doc.ToString(SaveOptions.None);
    }

    private static string BuildOutputMessage(VerificationResult r)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("State: ").Append(r.State).Append('\n');
        if (r.Message is not null) sb.Append("Message: ").Append(r.Message).Append('\n');
        if (r.Actual is not null) sb.Append("Actual: ").Append(r.Actual).Append('\n');
        if (r.Expected is not null) sb.Append("Expected: ").Append(r.Expected).Append('\n');
        sb.Append("Source: ").Append(Where(r));
        return sb.ToString();
    }

    /// <summary>
    /// Deterministic per-entry GUID — same entry across runs yields the
    /// same test-id so CI diff tooling can correlate failures across
    /// builds. The seed is the entry name + ordinal index; pure
    /// content-hash to avoid collisions when two manifests both have an
    /// entry of the same name.
    /// </summary>
    private static Guid DeterministicGuid(string entryName, int index)
    {
        // Truncate SHA-256 to 16 bytes. SHA-256 is overkill here — we're
        // identifying test cases for diff tooling, not a security primitive —
        // but it's the smallest CA-compliant hash that gives us determinism.
        var seed = $"{entryName}::{index}";
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(seed), hash);
        return new Guid(hash[..16]);
    }
}
