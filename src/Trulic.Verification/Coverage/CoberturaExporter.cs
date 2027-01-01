using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Trulic.Verification.CoveragePolicy;

namespace Trulic.Verification.Coverage;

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

    private static IEnumerable<LineCoverage> Reported(FunctionCoverage fn) =>
        fn.Lines.Where(line => Report(line) != LineReport.Omit);

    private static LineReport Report(LineCoverage line) =>
        CoveragePolicyFunctions.ReportLine(CoverageEvidencePolicy.ToPolicy(line.Evidence));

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
        var attribute = Report(line) switch
        {
            LineReport.Proven => "proven",
            LineReport.Sampled => "sampled",
            LineReport.Unverified => "unverified",
            _ => null,
        };
        if (attribute is not null) element.Add(new XAttribute(attribute, "true"));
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
