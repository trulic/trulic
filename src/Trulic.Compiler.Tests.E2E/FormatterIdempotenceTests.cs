using System.IO;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The formatter's most dangerous failure mode is a silent round-trip bug:
/// <c>format(x) != format(format(x))</c> (#218). This data-driven test walks
/// every <c>.trulic</c> file under <c>examples/</c> and <c>stdlib/</c>, formats
/// it twice, and asserts byte-exact equality — one test, zero maintenance,
/// catching the bulk of real bugs.
/// </summary>
public class FormatterIdempotenceTests
{
    public static IEnumerable<object[]> AllCorpusFiles()
    {
        var root = GoldenFile.RepoRoot();
        var dirs = new[] { Path.Combine(root, "examples"), Path.Combine(root, "stdlib") };
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir))
                continue;
            foreach (var file in Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories)
                         .OrderBy(f => f, System.StringComparer.Ordinal))
            {
                yield return new object[] { file };
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllCorpusFiles))]
    public void Format_IsIdempotent(string path)
    {
        var source = File.ReadAllText(path);

        var once = Formatter.Format(source);
        Assert.True(once.Output is not null,
            $"Formatting failed for {Path.GetFileName(path)}: " +
            (once.Diagnostics.Count > 0 ? once.Diagnostics[0].Message : "unknown error"));

        var twice = Formatter.Format(once.Output!);
        Assert.True(twice.Output is not null,
            $"Re-formatting failed for {Path.GetFileName(path)}: " +
            (twice.Diagnostics.Count > 0 ? twice.Diagnostics[0].Message : "unknown error"));

        Assert.Equal(once.Output, twice.Output);
    }
}
