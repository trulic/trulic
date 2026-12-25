using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Trulic.Compiler.Formatting;

using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

public static class JUnitExporter
{
    public static string ToJUnitXml(IReadOnlyList<VerificationResult> results) =>
        ToJUnitXml(results, []);

    internal static string ToJUnitXml(IReadOnlyList<VerificationResult> results, IReadOnlyList<BuildProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(results);

        var errors = problems.Count(p => p.Outcome.JUnit == "error");
        var excluded = problems.Count(p => p.Outcome.JUnit == "skipped");
        var failures = results.Count(r => r.State.ToPolicy().CountsAsFailure()) + problems.Count - errors - excluded;
        var skipped = results.Count(r => r.State.ToPolicy().CountsAsSkipped()) + excluded;
        var now = System.DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("testsuite",
                new XAttribute("name", "Trulic"),
                new XAttribute("tests", (results.Count + problems.Count).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("failures", failures.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("skipped", skipped.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("errors", errors),
                new XAttribute("timestamp", now),
                results.Select(BuildCase),
                problems.Select(BuildCase),
                results.Count == 0 && problems.Count == 0
                    ? new XElement("system-out", VerificationRunNotes.NoRowsEvaluated + ".")
                    : null));

        return ReportXml.Text(doc);
    }

    private static XElement BuildCase(BuildProblem p)
    {
        return new XElement("testcase",
            new XAttribute("name", p.Name),
            new XAttribute("classname", "Trulic.Build"),
            new XAttribute("file", p.File),
            p.Line > 0 ? new XAttribute("line", p.Line) : null,
            new XElement(p.Outcome.JUnit,
                new XAttribute("message", p.Message),
                new XAttribute("type", p.Outcome.JUnitType),
                $"{p.Message}\nSource:   {p.Location}"));
    }

    private static XElement BuildCase(VerificationResult r)
    {
        var element = new XElement("testcase",
            new XAttribute("name", r.EntryName),
            new XAttribute("classname", r.SourceFile),
            new XAttribute("file", r.SourceFile),
            r.Line > 0
                ? new XAttribute("line", r.Line.ToString(CultureInfo.InvariantCulture))
                : null);

        switch (r.State.ToPolicy().JUnitOutcome())
        {
            case "failure":
                var failureMessage = r.State == VerificationState.Failed && (r.Actual is not null || r.Expected is not null)
                    ? $"actual: {Shown(r.Actual)}; expected: {Shown(r.Expected)}"
                    : (r.Message ?? "unverified");
                element.Add(new XElement("failure",
                    new XAttribute("message", failureMessage),
                    new XAttribute("type", r.State.ToString()),
                    BuildFailureBody(r)));
                break;
            case "skipped":
                element.Add(new XElement("skipped",
                    new XAttribute("message", r.Message ?? "refused")));
                break;
            // "passed": no child element
        }

        return element;
    }

    private static string? Shown(string? value) => value is null ? null : ShownText.Value(value);

    private static string BuildFailureBody(VerificationResult r)
    {
        var sb = new System.Text.StringBuilder();
        if (r.Message is not null) sb.Append(r.Message).Append('\n');
        if (r.Actual is not null) sb.Append("Actual:   ").Append(Shown(r.Actual)).Append('\n');
        if (r.Expected is not null) sb.Append("Expected: ").Append(Shown(r.Expected)).Append('\n');
        sb.Append("Source:   ").Append(r.SourceFile);
        if (r.Line > 0)
            sb.Append('(').Append(r.Line).Append(',').Append(r.Column).Append(')');
        return sb.ToString();
    }
}
