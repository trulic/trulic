using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

public static class TrxExporter
{
    private static readonly XNamespace Ns =
        "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    private static string OutcomeFor(VerificationState state) =>
        state.ToPolicy().TrxOutcome();

    private static string Where(VerificationResult r) =>
        r.Line > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{r.SourceFile}({r.Line},{r.Column})")
            : r.SourceFile;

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

        var outcomes = results.Select(r => OutcomeFor(r.State)).ToList();
        var failedCount = outcomes.Count(o => o == "Failed");

        var summary = new XElement(Ns + "ResultSummary",
            new XAttribute("outcome", failedCount > 0 ? "Failed" : "Passed"),
            new XElement(Ns + "Counters",
                new XAttribute("total", results.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("passed", outcomes.Count(o => o == "Passed").ToString(CultureInfo.InvariantCulture)),
                new XAttribute("failed", failedCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("notExecuted", outcomes.Count(o => o == "NotExecuted").ToString(CultureInfo.InvariantCulture))),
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

    private static Guid DeterministicGuid(string entryName, int index)
    {
        var seed = $"{entryName}::{index}";
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(seed), hash);
        return new Guid(hash[..16]);
    }
}
