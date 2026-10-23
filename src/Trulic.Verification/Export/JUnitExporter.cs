using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

/// <summary>
/// Serializes <see cref="VerificationResult"/> records into JUnit XML
/// (Jenkins/Sun/maven format). The format supports three outcomes —
/// passing (no child), failure, and skipped — mapping naturally onto
/// the four-state model: <c>Verified</c> = pass, <c>Failed</c>/<c>Unverified</c>
/// = failure, <c>Refused</c> = skipped.
/// </summary>
public static class JUnitExporter
{
    /// <summary>
    /// Emits a JUnit-shaped XML document. Returns the serialized string;
    /// callers writing to disk should use UTF-8 without BOM.
    /// </summary>
    public static string ToJUnitXml(IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        // The state → outcome policy lives in VerificationPolicy.trulic
        // (JUnitOutcome / CountsAs*); this exporter only serializes it.
        var failures = results.Count(r => r.State.ToPolicy().CountsAsFailure());
        var skipped = results.Count(r => r.State.ToPolicy().CountsAsSkipped());
        var now = System.DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("testsuite",
                new XAttribute("name", "Trulic"),
                new XAttribute("tests", results.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("failures", failures.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("skipped", skipped.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("errors", "0"),
                new XAttribute("timestamp", now),
                results.Select(BuildCase),
                // `tests="0"` with no failure is a green a publisher renders
                // as a passing suite, so the run says in words what its
                // counts leave to inference.
                results.Count == 0
                    ? new XElement("system-out", VerificationRunNotes.NoRowsEvaluated + ".")
                    : null));

        return doc.ToString(SaveOptions.None);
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
                var failureMessage = r.State == VerificationState.Failed
                    ? $"actual: {r.Actual}; expected: {r.Expected}"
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

    private static string BuildFailureBody(VerificationResult r)
    {
        var sb = new System.Text.StringBuilder();
        if (r.Message is not null) sb.Append(r.Message).Append('\n');
        if (r.Actual is not null) sb.Append("Actual:   ").Append(r.Actual).Append('\n');
        if (r.Expected is not null) sb.Append("Expected: ").Append(r.Expected).Append('\n');
        // A line at or below zero is "unknown location": an entry that never
        // ran, such as an aborted run's, occupies no position.
        sb.Append("Source:   ").Append(r.SourceFile);
        if (r.Line > 0)
            sb.Append('(').Append(r.Line).Append(',').Append(r.Column).Append(')');
        return sb.ToString();
    }
}
