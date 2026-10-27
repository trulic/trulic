using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One owner of types (#1241, AC4). The typed table
/// (<c>TypedModule.TypeOf</c>) answers every reader; the APIs that derived a
/// type again for each question are gone, and only the typing pass calls its
/// own synthesis rules (<c>ExpressionTypes.Synthesize</c>). The population is
/// every C# file of the shipped projects under <c>src/</c>, read from disk, so
/// a new file is in it without a list to keep.
/// </summary>
public class OneTypeOwnerGateTests
{
    /// <summary>The removed APIs. A name here may not appear in shipped code,
    /// not even in a comment that points a reader at it. The slot owners
    /// whose slots the typing pass now checks and records (AC4) are among
    /// them: the row alignment (<c>TypedModule.RowSlotsOf</c>), the branch
    /// join and its disagreements (<c>TypedModule.JoinAt</c>,
    /// <c>DisagreementsBelow</c>), the scalar and declared slot fit
    /// (<c>ConversionLattice</c>), the own results of a value no slot
    /// types (<c>ResultFlow.Results</c> with <c>TypedModule.TypeOf</c>), and
    /// the union a bare variant value names (<c>BareVariants</c>, which reads
    /// the pass's <c>Symbol.Variant</c>).</summary>
    internal static readonly string[] RemovedApis =
    [
        "ResolveBoundType",
        "ResolveDeclaredType",
        "ResolveDeclaredTypeRef",
        "HostArithmeticType",
        "ResolveBaseTypeName",
        "ResultTerms",
        "RowInputSlots",
        "RowInputSlot",
        "RowInputSlotKind",
        "TransitionRowHead",
        "BranchResultAgreement",
        "ScalarSlotFit",
        "DeclaredTypeFit",
        "ResultSites",
        "PatternSlots",
        "OwnResult",
        "TypeChecker.BareVariantValues",
    ];

    /// <summary>The files that may call the typing pass's synthesis rules:
    /// the rules themselves and the pass.</summary>
    private static readonly string[] SynthesisOwners =
    [
        Path.Combine("Trulic.Compiler", "Analysis", "Binding", "ExpressionTypes.cs"),
        Path.Combine("Trulic.Compiler", "Analysis", "Binding", "Typer.cs"),
    ];

    [Fact]
    public void NoShippedCode_NamesARemovedTypeApi()
    {
        var removed = new Regex(@"\b(" + string.Join("|", RemovedApis.Select(Regex.Escape)) + @")\b", RegexOptions.CultureInvariant);
        var hits = Offenders(removed, _ => true);
        Assert.True(hits.Count == 0,
            "Shipped code names a removed type API; read the typed table (TypedModule.TypeOf, "
            + "ExpressionTypes.Read) instead:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void OnlyTheTypingPass_CallsItsSynthesisRules()
    {
        var synthesis = new Regex(@"\bSynthesize\(", RegexOptions.CultureInvariant);
        var hits = Offenders(synthesis, relative => !SynthesisOwners.Contains(relative));
        Assert.True(hits.Count == 0,
            "Code outside the typing pass calls its synthesis rules; read the typed table "
            + "(ExpressionTypes.Read) instead:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void ThePopulation_IsTheShippedSources()
    {
        var files = ShippedSources().ToList();
        Assert.Contains(files, file => file.Relative == SynthesisOwners[1]);
        Assert.True(files.Count > 300, $"only {files.Count} shipped C# files were read");
    }

    private static List<string> Offenders(Regex pattern, Func<string, bool> inScope) =>
        [.. ShippedSources()
            .Where(file => inScope(file.Relative))
            .SelectMany(file => File.ReadLines(file.Path)
                .Select((line, index) => (line, index))
                .Where(entry => pattern.IsMatch(entry.line))
                .Select(entry => $"{file.Relative}:{entry.index + 1}: {entry.line.Trim()}"))];

    /// <summary>Every C# file of a shipped project: each project directory
    /// under <c>src/</c> that is not a test project or the benchmarks.</summary>
    private static IEnumerable<(string Path, string Relative)> ShippedSources()
    {
        var src = Path.Combine(GoldenFile.RepoRoot(), "src");
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateDirectories(src)
            .Where(project =>
            {
                var name = Path.GetFileName(project);
                return !name.Contains(".Tests", StringComparison.Ordinal)
                    && !name.EndsWith(".Benchmarks", StringComparison.Ordinal);
            })
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Select(path => (path, Path.GetRelativePath(src, path)))
            .OrderBy(file => file.Item2, StringComparer.Ordinal);
    }
}
