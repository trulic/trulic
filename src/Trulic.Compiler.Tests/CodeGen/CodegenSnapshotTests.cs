using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins the whole C# that <see cref="CSharpEmitter"/> emits for each
/// <c>Snapshots/*.trulic</c> module against its committed <c>.cs</c> golden.
/// A diff in a name, member order, marker interface, nullability annotation,
/// or attribute changes the host ABI, so it must be a reviewed golden update.
/// </summary>
public class CodegenSnapshotTests
{
    private static readonly string SnapshotsDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots");

    public static TheoryData<string> Forms()
    {
        var data = new TheoryData<string>();
        foreach (var form in Directory.GetFiles(SnapshotsDir, "*.trulic")
                     .Select(p => Path.GetFileNameWithoutExtension(p))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            data.Add(form);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void EmittedCSharp_MatchesGolden(string form)
    {
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(SnapshotsDir, form + ".trulic")));
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, $"Snapshot fixture {form} failed analysis:\n" + string.Join("\n", errors));

        GoldenFile.AssertMatches(
            Path.Combine(SnapshotsDir, form + ".cs"), Format(CSharpEmitter.Emit(module)),
            $"Emitted C# drift for Snapshots/{form}.trulic (a host ABI change).");
    }

    /// <summary>
    /// Joins every emitted file into one golden. A header with the hint name
    /// starts each file, so a change to the set of emitted files shows in the diff.
    /// </summary>
    private static string Format(IEnumerable<(string HintName, string SourceText)> outputs)
    {
        var rule = "// " + new string('=', 74);
        var sb = new StringBuilder();
        foreach (var (hintName, sourceText) in outputs)
        {
            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(rule).Append('\n')
              .Append("// ").Append(hintName).Append('\n')
              .Append(rule).Append('\n')
              .Append(sourceText.ReplaceLineEndings("\n"));
            if (!sourceText.EndsWith('\n'))
                sb.Append('\n');
        }
        return sb.ToString();
    }
}
