using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The convergence test of the one-owner step (#1241, P1.4): moving every
/// reader onto the typed table changes the check verdict of no corpus
/// program, except for the flips listed with their reason. The verdict of a
/// program is each diagnostic's severity, code and place. The baseline was
/// captured once, before the readers moved; it is not regenerated to make
/// the test pass. A flip is listed as <c>+</c> (a new diagnostic) or
/// <c>-</c> (a diagnostic gone), with a reason after <c>#</c>.
/// </summary>
public class CheckVerdictConvergenceTests
{
    private static readonly string Folder =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "Convergence");

    private static readonly Lazy<ILookup<string, string>> Baseline = new(() => Read("check-verdicts.txt")
        .Select(line => line.Split('\t', 2))
        .ToLookup(parts => parts[0], parts => parts[1], StringComparer.Ordinal));

    private static readonly Lazy<IReadOnlyList<Flip>> Flips = new(() => Read("check-verdict-flips.txt")
        .Select(Flip.Parse)
        .ToList());

    public static TheoryData<string> Programs()
    {
        var data = new TheoryData<string>();
        foreach (var name in TypingCorpus.Names())
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void TheVerdict_IsTheBaselines_ButTheListedFlips(string name)
    {
        var actual = Verdict(TypingCorpus.Sources(name));
        var expected = Baseline.Value[name].ToList();
        var flips = Flips.Value.Where(flip => flip.Program == name).ToList();
        foreach (var flip in flips.Where(flip => !flip.Added))
            Assert.True(expected.Remove(flip.Line), $"'{name}': the listed flip '- {flip.Line}' is not in the baseline");
        expected.AddRange(flips.Where(flip => flip.Added).Select(flip => flip.Line));
        expected.Sort(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal),
            $"'{name}' changed its verdict:\n  baseline and flips: {string.Join(" | ", expected)}\n  actual:             {string.Join(" | ", actual)}");
    }

    [Fact]
    public void EveryListedFlip_NamesACorpusProgram_AndGivesAReason()
    {
        var names = TypingCorpus.Names().ToHashSet(StringComparer.Ordinal);
        Assert.All(Flips.Value, flip =>
        {
            Assert.Contains(flip.Program, names);
            Assert.False(string.IsNullOrWhiteSpace(flip.Reason), $"the flip '{flip}' gives no reason");
        });
        Assert.All(Baseline.Value.Select(group => group.Key), name => Assert.Contains(name, names));
    }

    /// <summary>
    /// The comparison can go red: a verdict with one diagnostic more than its
    /// baseline differs from it.
    /// </summary>
    [Fact]
    public void AVerdictWithANewDiagnostic_DiffersFromItsBaseline()
    {
        const string clean = """
            module Test.Convergence
            pure F(n: Integer): Integer
              verify "the same number" { (1) == 1 }
            { return n; }
            """;
        const string refused = """
            module Test.Convergence
            pure F(n: Integer): Integer
              verify "the same number" { (1) == 1 }
            { return "n"; }
            """;
        var before = Verdict([("a.trulic", clean)]);
        var after = Verdict([("a.trulic", refused)]);
        Assert.Empty(before);
        Assert.NotEmpty(after);
        Assert.False(before.SequenceEqual(after, StringComparer.Ordinal));
    }

    /// <summary>Writes the baseline. Run once, on the commit before the
    /// readers move, with CONVERGENCE_WRITE_BASELINE=1.</summary>
    [Fact]
    public void WriteBaseline_WhenAsked()
    {
        if (Environment.GetEnvironmentVariable("CONVERGENCE_WRITE_BASELINE") != "1") return;
        var text = new StringBuilder();
        foreach (var name in TypingCorpus.Names())
            foreach (var line in Verdict(TypingCorpus.Sources(name)))
                text.Append(name).Append('\t').Append(line).Append('\n');
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "check-verdicts.txt"), text.ToString());
    }

    internal static List<string> Verdict(IReadOnlyList<(string Path, string Source)> sources)
    {
        var parsed = new List<ModuleDecl>();
        var diagnostics = new List<CompilerDiagnostic>();
        foreach (var (_, source) in sources)
        {
            var (module, parseDiagnostics) = TrulicParser.TryParse(source);
            diagnostics.AddRange(parseDiagnostics);
            if (module is not null) parsed.Add(module);
        }
        if (!diagnostics.Exists(d => d.Severity == CompilerSeverity.Error))
            diagnostics.AddRange(SemanticAnalyzer.Analyze(parsed).Diagnostics);
        return diagnostics
            .Select(d => $"{d.Severity} {d.Code} {d.Location.Line}:{d.Location.Column}")
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> Read(string file)
    {
        var path = Path.Combine(Folder, file);
        return File.Exists(path)
            ? File.ReadAllLines(path).Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
            : [];
    }

    private sealed record Flip(bool Added, string Program, string Line, string Reason)
    {
        public static Flip Parse(string text)
        {
            var reasonAt = text.IndexOf(" # ", StringComparison.Ordinal);
            var body = reasonAt < 0 ? text : text[..reasonAt];
            var parts = body[2..].Split('\t', 2);
            return new Flip(text[0] == '+', parts[0], parts[1].Trim(), reasonAt < 0 ? "" : text[(reasonAt + 3)..].Trim());
        }

        public override string ToString() => $"{(Added ? '+' : '-')} {Program}\t{Line} # {Reason}";
    }
}
