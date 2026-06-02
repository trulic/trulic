using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Diagnostics;

/// <summary>
/// Snapshot harness for rendered diagnostic messages (#263). Every case feeds
/// a source fragment through the pipeline, renders all diagnostics with
/// <see cref="DiagnosticRenderer"/>, and compares the result to a committed
/// golden under <c>Diagnostics/MessageSnapshots/</c>.
/// <para>
/// Regenerate intentionally-changed goldens with <c>UPDATE_GOLDENS=1</c>.
/// Diagnostic <em>codes</em> are contract (see <c>DiagnosticCodeContractTests</c>);
/// rendered <em>messages</em> are not — but they are quality, and this harness is
/// what makes message regressions visible in review.
/// </para>
/// </summary>
public class MessageSnapshotTests
{
    private static bool UpdateGoldens =>
        Environment.GetEnvironmentVariable("UPDATE_GOLDENS") is { } v
        && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Named syntax-error cases. Each produces at least one parser or lexer
    /// diagnostic whose rendered form is locked by a golden file.
    /// </summary>
    public static TheoryData<string> SyntaxCaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in SyntaxCases.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    internal static readonly IReadOnlyDictionary<string, string> SyntaxCases =
        new Dictionary<string, string>
        {
            ["missing-semicolon-after-return"] = """
                module Test.Pay

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a + b
                }
                """,

            ["missing-semicolon-after-let"] = """
                module Test.Pay

                pure Calc(x: Integer): Integer
                {
                  let y = x + 1
                  return y;
                }
                """,

            ["missing-module-header"] = """
                shape Order {
                  Id: String
                }
                """,

            ["module-without-name"] = "module",

            ["shape-missing-closing-brace"] = """
                module Test.Bad

                shape Order {
                  Id: String
                """,

            ["shape-missing-colon-in-field"] = """
                module Test.Bad

                shape Order {
                  Id String
                }
                """,

            ["function-missing-return-type"] = """
                module Test.Bad

                pure Process(input: String)
                {
                  return input;
                }
                """,

            ["if-without-parentheses"] = """
                module Test.Bad

                pure Max(a: Integer, b: Integer): Integer
                {
                  if a > b {
                    return a;
                  } else {
                    return b;
                  }
                }
                """,

            ["incomplete-expression"] = """
                module Test.Bad

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a +;
                }
                """,

            ["unterminated-string"] = """
                module Test.Bad

                pure Greet(name: String): String
                {
                  return "hello;
                }
                """,

            ["namespace-without-name"] = """
                module Test.Orders
                namespace
                """,

            ["match-missing-arrow"] = """
                module Test.Bad
                pure Fn(x: String): Integer
                {
                  return match x {
                    "a" 1
                  };
                }
                """,

            ["union-empty"] = """
                module Test.Bad

                union Status {
                }
                """,

            ["let-missing-equals"] = """
                module Test.Bad
                pure Fn(x: Integer): Integer
                {
                  let y x + 1;
                  return y;
                }
                """,

            ["multiple-errors-in-one-file"] = """
                module Test.Bad

                shape Order {
                  Id String
                }

                pure Add(a: Integer, b: Integer): Integer
                {
                  return a + b
                }

                union Status {
                }
                """,
        };

    [Theory]
    [MemberData(nameof(SyntaxCaseNames))]
    public void SyntaxDiagnostic_RenderedMessage_MatchesSnapshot(string caseName)
    {
        var source = SyntaxCases[caseName];
        var (_, diagnostics) = TrulicParser.TryParse(source);

        Assert.NotEmpty(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            diagnostics, source, $"{caseName}.trulic");

        AssertMatchesSnapshot(caseName, rendered);
    }

    /// <summary>
    /// Semantic (2xxx) messages get the same snapshot discipline. Two
    /// representative cases establish the pattern; new semantic diagnostics
    /// should add cases here.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> SemanticCases =
        new Dictionary<string, string>
        {
            ["semantic-undefined-type"] = """
                module Test.Sem

                shape Order {
                  Id: DoesNotExist
                }
                """,

            ["semantic-duplicate-declaration"] = """
                module Test.Sem

                shape Order {
                  Id: String
                }

                shape Order {
                  Id: String
                }
                """,
        };

    public static TheoryData<string> SemanticCaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in SemanticCases.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(SemanticCaseNames))]
    public void SemanticDiagnostic_RenderedMessage_MatchesSnapshot(string caseName)
    {
        var source = SemanticCases[caseName];
        var (module, parseDiags) = TrulicParser.TryParse(source);

        Assert.NotNull(module);
        Assert.Empty(parseDiags);

        var result = SemanticAnalyzer.Analyze(new[] { module! });
        Assert.NotEmpty(result.Diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(
            result.Diagnostics, source, $"{caseName}.trulic");

        AssertMatchesSnapshot(caseName, rendered);
    }

    // -----------------------------------------------------------------------
    // Golden-file plumbing (same pattern as DiagnosticCodeContractTests)
    // -----------------------------------------------------------------------

    private static void AssertMatchesSnapshot(string caseName, string rendered)
    {
        // Normalize to LF and ensure a single trailing newline so goldens are
        // stable across platforms and editors.
        var actual = rendered.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

        var snapshotDir = Path.Combine(
            RepoRoot(), "src", "Trulic.Compiler.Tests", "Diagnostics", "MessageSnapshots");
        var snapshotPath = Path.Combine(snapshotDir, caseName + ".snap");

        if (UpdateGoldens)
        {
            Directory.CreateDirectory(snapshotDir);
            File.WriteAllText(snapshotPath, actual);
            return;
        }

        Assert.True(File.Exists(snapshotPath),
            $"Snapshot missing: {snapshotPath}. Run with UPDATE_GOLDENS=1 to create it.\n" +
            $"Rendered output was:\n{actual}");

        var expected = File.ReadAllText(snapshotPath).Replace("\r\n", "\n");
        if (expected != actual)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Rendered diagnostic drift for case '{caseName}'.");
            sb.AppendLine("If the new message is intentional, re-run with UPDATE_GOLDENS=1 and review the diff.");
            sb.AppendLine("--- expected ---");
            sb.AppendLine(expected);
            sb.AppendLine("--- actual ---");
            sb.AppendLine(actual);
            Assert.Fail(sb.ToString());
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "docs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing both 'src' and 'docs').");
    }
}
