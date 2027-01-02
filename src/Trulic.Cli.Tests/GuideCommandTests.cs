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
    private const int TopicBudget = 10 * 1024;

    private readonly string _root = Directory.CreateTempSubdirectory("trulic-guide-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly string[] Names =
    [
        "modules", "types", "aliases", "inference", "functions", "rejections", "arithmetic",
        "rounding", "collections", "options", "branching", "updates", "reuse", "transitions", "machines",
        "events", "transactions", "capabilities", "time", "text", "stdlib", "verification", "failures",
        "exploration", "decisions", "mutation", "coverage", "evidence", "documentation",
        "tags", "governance", "host", "traps",
    ];

    public static TheoryData<string> Topics => [.. Names];

    private const string TopicList = """
        - `trulic guide modules`: how do two files share a rule?
        - `trulic guide types`: which type fits a value?
        - `trulic guide aliases`: when can I pass one number as another type?
        - `trulic guide inference`: when do I need to name the type?
        - `trulic guide functions`: how does a rule compute a result or refuse?
        - `trulic guide rejections`: how can a caller handle one refusal and pass on another?
        - `trulic guide arithmetic`: when should I round a share?
        - `trulic guide rounding`: how much cash changes hands at a tie?
        - `trulic guide collections`: what if a lookup finds nothing?
        - `trulic guide options`: how do I tell a missing name from a request to clear it?
        - `trulic guide branching`: how does a rule choose between cases?
        - `trulic guide updates`: how do I change one item in a record?
        - `trulic guide reuse`: how can two types share a rule? How do I count every package in a tree?
        - `trulic guide transitions`: which state changes are allowed?
        - `trulic guide machines`: how does a record add checks to a lifecycle?
        - `trulic guide events`: how does a read model follow a payment?
        - `trulic guide transactions`: how does one payment change the right order?
        - `trulic guide capabilities`: how does a rule read the clock?
        - `trulic guide time`: when does a monthly renewal fall due?
        - `trulic guide text`: which name comes first?
        - `trulic guide stdlib`: how do I read a binary label?
        - `trulic guide verification`: what does a passing build establish?
        - `trulic guide failures`: where did the answer go wrong?
        - `trulic guide exploration`: what can fuzzing find beyond my examples?
        - `trulic guide decisions`: how do I turn a question into an approved example?
        - `trulic guide mutation`: would the checks notice a mutation?
        - `trulic guide coverage`: why can a fully covered rule fail the build?
        - `trulic guide evidence`: did the gate open or did someone just try the ticket?
        - `trulic guide documentation`: how do I find the rule behind a requirement?
        - `trulic guide tags`: how do I keep a rule out of generated documentation?
        - `trulic guide governance`: which values can appear on a public badge?
        - `trulic guide host`: how does C# call a rule?
        - `trulic guide traps`: which mistakes are common?
        """;

    /// <summary>The file, without the flags that address the documentation gates.</summary>
    private static string Source(string name) =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "guide", "language", name + ".md")).ReplaceLineEndings("\n")
            .Replace("```trulic emit\n", "```trulic\n", StringComparison.Ordinal)
            .Replace("```trulic ignore\n", "```trulic\n", StringComparison.Ordinal);

    internal static (int Exit, string Output) Guide(params string[] args)
    {
        var (exit, output) = CliCommandHarness.Run<GuideCommand>("guide", args);
        return (exit, output.ReplaceLineEndings("\n"));
    }

    internal static string[] Blocks(string text) =>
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

    [Fact]
    public void TheIntroduction_ListsEachTopicWithTheQuestionOfItsHeading()
    {
        var questions = Names.Select(name => $"- `trulic guide {name}`: {Guide(name).Output.Split('\n')[0].Split(": ", 2)[1]}\n");
        Assert.Contains($"\n## Topics\n\n{string.Concat(questions)}\n", Guide().Output, StringComparison.Ordinal);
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
        Assert.All(modules, Assert.NotEmpty);

        var (exit, output) = Compile([.. modules.SelectMany(page => page)]);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("TRULIC", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheClaimAboutTheCartLimit_HasSampleEvidence()
    {
        var rule = Assert.Single(Blocks(Guide("verification").Output), block => block.StartsWith("pure CartLimit", StringComparison.Ordinal));
        var (exit, output) = Compile("module Shop.Limits\n\n" + rule);

        Assert.Equal(0, exit);
        Assert.Equal(["TRULIC3006"], Regex.Matches(output, "TRULIC[0-9]+").Select(match => match.Value));
        Assert.Contains("it held on 200 sampled case(s)", Words(output), StringComparison.Ordinal);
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
    }

    private static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
