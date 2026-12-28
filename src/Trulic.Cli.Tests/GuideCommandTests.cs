using System.Text;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>The short guide to the language that the CLI prints offline (#2111).</summary>
public sealed class GuideCommandTests : IDisposable
{
    private const int TopicBudget = 5 * 1024;

    private readonly string _root = Directory.CreateTempSubdirectory("trulic-guide-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly string[] Names =
        ["types", "functions", "decisions", "transitions", "capabilities", "verification", "mutation", "host", "traps"];

    public static TheoryData<string> Topics => [.. Names];

    private const string TopicList = """
        - `trulic guide types`: which type fits a value?
        - `trulic guide functions`: how does a rule compute a result or refuse?
        - `trulic guide decisions`: how does a rule choose between cases?
        - `trulic guide transitions`: which state changes are allowed?
        - `trulic guide capabilities`: how does a rule read the clock?
        - `trulic guide verification`: what does a passing build establish?
        - `trulic guide mutation`: why does the build ask for another example?
        - `trulic guide host`: how does C# call a rule?
        - `trulic guide traps`: which mistakes are common?
        """;

    private static string Folder => Path.Combine(GoldenFile.RepoRoot(), "docs", "guide");

    /// <summary>The file, without the flags that address the documentation gates.</summary>
    private static string Source(string name) =>
        File.ReadAllText(Path.Combine(Folder, name + ".md")).ReplaceLineEndings("\n")
            .Replace("```trulic emit\n", "```trulic\n", StringComparison.Ordinal)
            .Replace("```trulic ignore\n", "```trulic\n", StringComparison.Ordinal);

    private static (int Exit, string Output) Guide(params string[] args)
    {
        var (exit, output) = CliCommandHarness.Run<GuideCommand>("guide", args);
        return (exit, output.ReplaceLineEndings("\n"));
    }

    private static string[] Blocks(string text) =>
        [.. Regex.Matches(text, "^```trulic\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline).Select(m => m.Groups[1].Value)];

    private (int Exit, string Output) Compile(params string[] modules)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        for (var i = 0; i < modules.Length; i++)
            File.WriteAllText(Path.Combine(_root, $"M{i}.trulic"), modules[i]);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        return (exit, output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void WithoutATopic_PrintsTheIntroduction()
    {
        var (exit, output) = Guide();

        Assert.Equal(0, exit);
        Assert.Equal(
            Source("README") + $"\nTrulic {TrulicVersion.Current}. The full language reference is online:\n"
                + $"{DocumentationLinks.For("docs/language-reference.md", TrulicVersion.Current)}\n",
            output);
        Assert.True(Encoding.UTF8.GetByteCount(output) <= TopicBudget);
    }

    [Theory]
    [MemberData(nameof(Topics))]
    public void ATopic_PrintsItsTextAndTheVersion(string topic)
    {
        var (exit, output) = Guide(topic.ToUpperInvariant());

        Assert.Equal(0, exit);
        Assert.Equal(Source(topic).TrimEnd() + $"\n\nTrulic {TrulicVersion.Current}. For the other topics, run `trulic guide`.\n", output);
        Assert.True(Encoding.UTF8.GetByteCount(output) <= TopicBudget);
    }

    /// <summary>The introduction repeats the question in the heading of each topic.</summary>
    [Fact]
    public void TheIntroduction_ListsEachTextOfTheGuideWithItsQuestion()
    {
        var files = Directory.EnumerateFiles(Folder).Select(file => Path.GetFileNameWithoutExtension(file));
        Assert.Equal(Names.Append("README").Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));

        var questions = Names.Select(name => $"- `trulic guide {name}`: {Source(name).Split('\n')[0].Split(": ", 2)[1]}");
        Assert.Equal(TopicList.ReplaceLineEndings("\n").Split('\n'), questions);
        Assert.EndsWith("\n## Topics\n\n" + TopicList.ReplaceLineEndings("\n") + "\n", Source("README"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("[red]")]
    public void AnUnknownTopic_ListsTheTopicsAndFails(string topic)
    {
        var (exit, output) = Guide(topic);

        Assert.Equal(1, exit);
        Assert.Equal($"Error: The guide has no topic '{topic}'. Its topics are:\n{TopicList}\n".ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void AFolderWithoutAProject_StaysEmpty()
    {
        var (exit, _) = CliCommandHarness.RunIn<GuideCommand>(_root, "guide", "types");

        Assert.Equal(0, exit);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    /// <summary>The documentation gate skips the mutation and exploration steps, and a reader does not.</summary>
    [Fact]
    public void EveryModuleThatTheGuidePrints_PassesTheWholeBuild()
    {
        string[][] modules = [.. Names.Select(topic => Guide(topic)).Append(Guide())
            .Select(page => Blocks(page.Output).Where(block => block.StartsWith("module ", StringComparison.Ordinal)).ToArray())];
        Assert.All(modules, page => Assert.Single(page));

        var (exit, output) = Compile([.. modules.SelectMany(page => page)]);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("TRULIC", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTrapOfEntityEquality_PassesTheBuildAsTheTopicSays()
    {
        var blocks = Blocks(Guide("traps").Output);
        var module = blocks[1];
        var trap = module[..module.IndexOf("pure Pay", StringComparison.Ordinal)] + blocks[0];
        // The trap names the paid order, and the corrected module has no use for one.
        trap = trap.Replace("    }\n}\n\npure", """
                }

                example Paid {
                    Id: "11111111-1111-1111-1111-111111111111"
                    Status: OrderStatus.Paid
                }
            }

            pure
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        var (exit, output) = Compile(trap);
        Assert.True(exit == 0, output);

        (exit, output) = Compile(trap.Replace("== Order.Paid", "is { Status: OrderStatus.Paid }", StringComparison.Ordinal));
        Assert.Equal(1, exit);
        Assert.Contains("a draft becomes paid", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGapInTheExamples_GivesTheMessageThatTheTopicShows()
    {
        var text = Guide("mutation").Output;
        var shown = Regex.Match(text, "^```text\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value;

        var (exit, output) = Compile("module Shop.Parcels\n\n" + Blocks(text)[0]);

        Assert.Equal(1, exit);
        Assert.Contains(Words(shown), Words(output).Replace("M0.trulic", "Parcels.trulic", StringComparison.Ordinal), StringComparison.Ordinal);

        static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
