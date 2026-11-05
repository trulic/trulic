using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Trulic.Verification.Coverage;

/// <summary>
/// Serializes <see cref="FunctionCoverage"/> rows into Cobertura XML — the
/// interchange format .NET coverage tooling (ReportGenerator,
/// Codecov/Coveralls/GitLab/Azure DevOps ingesters) already consumes, so
/// Trulic source coverage folds into an adopter's existing coverage pipeline
/// next to their C# reports.
///
/// <para>Layout: one <c>&lt;package&gt;</c> per Trulic module, one
/// <c>&lt;class&gt;</c> per function (named by its target FQN, filename
/// relative to <c>sourcesRoot</c>). Decision lines carry
/// <c>branch="true"</c> with a <c>condition-coverage</c> summary. The
/// document is deterministic — <c>timestamp</c> is fixed at 0 because the
/// report is a pure function of the verification run.</para>
///
/// <para>Evidence (#1276): a line's <c>hits</c> counts the rows (an
/// <c>Unverified</c> one included, #1281), the proven claims and the sampled
/// claims that reach it, so a tool that reads only <c>hits</c> reads no false
/// red; a line no row reaches carries <c>proven="true"</c> when a proof
/// reaches it, else <c>sampled="true"</c> when a sample ran it, else
/// <c>unverified="true"</c> when only an <c>Unverified</c> row ran it (#1281),
/// so a reader can tell why the line counts. An outcome is
/// covered when the report counts its evidence
/// (<see cref="OutcomeCoverage.CountsInReport"/>). A dead line (Z3 proves no input reaches it) is
/// omitted, and a dead outcome is in neither <c>branches-valid</c> nor a
/// line's <c>condition-coverage</c>.</para>
/// </summary>
public static class CoberturaExporter
{
    public static string ToCoberturaXml(IReadOnlyList<FunctionCoverage> functions, string sourcesRoot)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(sourcesRoot);

        var packages = new XElement("packages",
            functions
                .GroupBy(f => f.ModuleName, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => BuildPackage(g.Key, [.. g], sourcesRoot)));

        var (lineRate, branchRate, linesCovered, linesValid, branchesCovered, branchesValid) =
            Tally(functions.SelectMany(Reported));

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("coverage",
                new XAttribute("line-rate", Rate(lineRate)),
                new XAttribute("branch-rate", Rate(branchRate)),
                new XAttribute("lines-covered", linesCovered),
                new XAttribute("lines-valid", linesValid),
                new XAttribute("branches-covered", branchesCovered),
                new XAttribute("branches-valid", branchesValid),
                new XAttribute("complexity", functions.Sum(Complexity)),
                new XAttribute("version", "trulic"),
                new XAttribute("timestamp", 0),
                new XElement("sources", new XElement("source", sourcesRoot)),
                packages));

        return doc.Declaration + Environment.NewLine + doc.ToString(SaveOptions.None);
    }

    private static int Complexity(FunctionCoverage owner) => owner.CyclomaticComplexity
        ?? throw new InvalidOperationException($"Source complexity is unavailable for '{owner.Target}'.");

    private static XElement BuildPackage(string moduleName, IReadOnlyList<FunctionCoverage> functions, string sourcesRoot)
    {
        var (lineRate, branchRate, _, _, _, _) = Tally(functions.SelectMany(Reported));
        return new XElement("package",
            new XAttribute("name", moduleName),
            new XAttribute("line-rate", Rate(lineRate)),
            new XAttribute("branch-rate", Rate(branchRate)),
            new XAttribute("complexity", functions.Sum(Complexity)),
            new XElement("classes",
                functions
                    .OrderBy(f => f.Target, StringComparer.Ordinal)
                    .Select(f => BuildClass(f, sourcesRoot))));
    }

    private static XElement BuildClass(FunctionCoverage fn, string sourcesRoot)
    {
        var (lineRate, branchRate, _, _, _, _) = Tally(Reported(fn));
        return new XElement("class",
            new XAttribute("name", fn.Target),
            new XAttribute("filename", Relativize(fn.SourceFile, sourcesRoot)),
            new XAttribute("line-rate", Rate(lineRate)),
            new XAttribute("branch-rate", Rate(branchRate)),
            new XAttribute("complexity", Complexity(fn)),
            new XElement("methods"),
            new XElement("lines", Reported(fn).Select(BuildLine)));
    }

    /// <summary>The lines the report states: every line but a dead one.</summary>
    private static IEnumerable<LineCoverage> Reported(FunctionCoverage fn) =>
        fn.Lines.Where(l => l.Evidence != CoverageEvidence.Dead);

    private static int Hits(LineCoverage line) => line.Hits + line.UnverifiedHits + line.ProofHits + line.SampledHits;

    private static XElement BuildLine(LineCoverage line)
    {
        var element = new XElement("line",
            new XAttribute("number", line.Line),
            new XAttribute("hits", Hits(line)),
            new XAttribute("branch", line.IsBranchLine ? "true" : "false"));
        if (line.IsBranchLine)
        {
            var reported = line.ReportedOutcomes;
            var percent = (int)(100L * reported / line.TotalOutcomes);
            element.Add(new XAttribute(
                "condition-coverage",
                $"{percent.ToString(CultureInfo.InvariantCulture)}% ({reported.ToString(CultureInfo.InvariantCulture)}/{line.TotalOutcomes.ToString(CultureInfo.InvariantCulture)})"));
        }
        if (line.Evidence == CoverageEvidence.ByProofOnly)
            element.Add(new XAttribute("proven", "true"));
        else if (line.Evidence == CoverageEvidence.SampledOnly)
            element.Add(new XAttribute("sampled", "true"));
        else if (line.Evidence == CoverageEvidence.UnverifiedOnly)
            element.Add(new XAttribute("unverified", "true"));
        return element;
    }

    private static (double LineRate, double BranchRate, int LinesCovered, int LinesValid, int BranchesCovered, int BranchesValid)
        Tally(IEnumerable<LineCoverage> lines)
    {
        int linesValid = 0, linesCovered = 0, branchesValid = 0, branchesCovered = 0;
        foreach (var line in lines)
        {
            linesValid++;
            if (Hits(line) > 0) linesCovered++;
            branchesValid += line.TotalOutcomes;
            branchesCovered += line.ReportedOutcomes;
        }
        // An empty report (or one with no decisions) rates 1.0: nothing was
        // required, so nothing is uncovered — mirrors dotnet-coverage.
        var lineRate = linesValid == 0 ? 1.0 : (double)linesCovered / linesValid;
        var branchRate = branchesValid == 0 ? 1.0 : (double)branchesCovered / branchesValid;
        return (lineRate, branchRate, linesCovered, linesValid, branchesCovered, branchesValid);
    }

    private static string Rate(double rate) =>
        rate.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Relativize(string path, string sourcesRoot)
    {
        var relative = Path.GetRelativePath(sourcesRoot, path);
        // Cobertura consumers expect forward slashes regardless of platform.
        return relative.Replace('\\', '/');
    }
}
