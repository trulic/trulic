using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace Trulic.Verification;

/// <summary>
/// Serializes <see cref="VerificationResult"/> records into Visual
/// Studio TRX format. TRX has a binary pass/fail vocabulary so the
/// four-state model collapses to <c>Passed</c> for <c>Verified</c> and
/// <c>Failed</c> for everything else; the underlying state is preserved
/// in the message text so CI surface tooling still sees the detail.
/// </summary>
public static class TrxExporter
{
    private static readonly XNamespace Ns =
        "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <summary>
    /// Emits a TRX-shaped XML document. Returns the serialized string;
    /// callers writing to disk should use UTF-8 without BOM.
    /// </summary>
    public static string ToTrx(IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var runId = Guid.NewGuid();
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var testDefinitions = new XElement(Ns + "TestDefinitions",
            results.Select((r, i) => new XElement(Ns + "UnitTest",
                new XAttribute("name", r.EntryName),
                new XAttribute("id", DeterministicGuid(r.EntryName, i)),
                new XElement(Ns + "Description", $"{r.SourceFile}({r.Line},{r.Column})"))));

        var resultsSection = new XElement(Ns + "Results",
            results.Select((r, i) => new XElement(Ns + "UnitTestResult",
                new XAttribute("testId", DeterministicGuid(r.EntryName, i)),
                new XAttribute("testName", r.EntryName),
                new XAttribute("outcome", r.State == VerificationState.Verified ? "Passed" : "Failed"),
                new XElement(Ns + "Output",
                    new XElement(Ns + "StdOut", BuildOutputMessage(r))))));

        var summary = new XElement(Ns + "ResultSummary",
            new XAttribute("outcome", results.Any(r => r.State != VerificationState.Verified) ? "Failed" : "Passed"),
            new XElement(Ns + "Counters",
                new XAttribute("total", results.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("passed", results.Count(r => r.State == VerificationState.Verified).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("failed", results.Count(r => r.State == VerificationState.Failed).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("notExecuted", results.Count(r => r.State is VerificationState.Refused or VerificationState.Unverified).ToString(CultureInfo.InvariantCulture))));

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
        sb.Append("Source: ").Append(r.SourceFile).Append('(').Append(r.Line).Append(',').Append(r.Column).Append(')');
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
