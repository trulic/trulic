using System;
using System.Collections.Generic;
using System.Globalization;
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

    public static string ToTrx(IReadOnlyList<VerificationResult> results) =>
        ToTrx(results, []);

    internal static string ToTrx(IReadOnlyList<VerificationResult> results, IReadOnlyList<BuildProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(results);

        var runId = Guid.NewGuid();
        var now = System.DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var testDefinitions = new XElement(Ns + "TestDefinitions");
        var resultsSection = new XElement(Ns + "Results");
        var passed = 0;
        var failed = 0;
        var errors = 0;
        var skipped = 0;
        var total = 0;

        void Add(string name, string location, string outcome, string message)
        {
            var id = DeterministicGuid(name, total++);
            testDefinitions.Add(new XElement(Ns + "UnitTest",
                new XAttribute("name", name),
                new XAttribute("id", id),
                new XElement(Ns + "Description", location)));
            resultsSection.Add(new XElement(Ns + "UnitTestResult",
                new XAttribute("testId", id),
                new XAttribute("testName", name),
                new XAttribute("outcome", outcome),
                new XElement(Ns + "Output", new XElement(Ns + "StdOut", message))));
            switch (outcome)
            {
                case "Passed": passed++; break;
                case "Failed": failed++; break;
                case "Error": errors++; break;
                case "NotExecuted": skipped++; break;
                default: throw new InvalidOperationException(outcome);
            }
        }

        foreach (var r in results)
            Add(r.EntryName, Where(r), OutcomeFor(r.State), BuildOutputMessage(r));
        foreach (var p in problems)
        {
            var outcome = p.Kind switch
            {
                BuildProblemKind.Excluded => "NotExecuted",
                BuildProblemKind.Error => "Error",
                _ => "Failed",
            };
            var prefix = p.Kind == BuildProblemKind.Aborted ? "State: Unverified\nMessage: " : "";
            Add(p.Name, p.Location, outcome, $"{prefix}{p.Message}\nSource: {p.Location}");
        }

        var summary = new XElement(Ns + "ResultSummary",
            new XAttribute("outcome", failed + errors > 0 ? "Failed" : "Passed"),
            new XElement(Ns + "Counters",
                new XAttribute("total", total),
                new XAttribute("passed", passed),
                new XAttribute("failed", failed),
                new XAttribute("error", errors),
                new XAttribute("notExecuted", skipped)),
            total == 0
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
