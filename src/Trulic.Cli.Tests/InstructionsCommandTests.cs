using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class InstructionsCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private string DefaultFile => Path.Combine(_root, "AGENTS.md");

    public InstructionsCommandTests() => File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Run(int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(_root, ["instructions", .. args]);
        Assert.True(result.Exit == exit, result.Output);
        return result.Output.ReplaceLineEndings("\n").TrimEnd();
    }

    private static string Token(string output) => Assert.Single(Regex.Matches(output, @"(?<=--apply )[0-9A-F]{64}")).Value;

    private const string Block = """

        <!-- trulic:instructions -->
        ## Trulic

        - Use the project tool. Run `dotnet trulic --help` for available commands and `dotnet trulic guide` for syntax.
        - Before an edit, use the rule review if the installed help offers it. Run `dotnet trulic decisions list` and inspect each relevant decision with `dotnet trulic decisions show ID`. Read the rule, open questions and independent examples.
        - Derive each expected result from an agreed requirement or an independent example. Never copy the result from the implementation. Preserve existing checks unless the policy requires a change.
        - If plausible policies disagree, ask the author about an input that separates them. Wait for the answer before you change the rule or its examples.
        - Run `dotnet trulic check` for focused feedback. Finish with `dotnet trulic compile` for the full build. A focused pass or `dotnet build` cannot replace it.
        <!-- /trulic:instructions -->

        """;

    [Fact]
    public void NewFileRequiresThePreviewForThisDestination()
    {
        var preview = Run(0);
        var token = Token(preview);
        Assert.Equal($"File: {DefaultFile}\nAppend this block:\n{Block.ReplaceLineEndings("\n")}No files changed. Repeat this command with --apply {token}", preview);
        Assert.Equal($"File: {Path.Combine(_root, "other.md")}\nInstructions stopped. Preview expired. Preview the instructions again.",
            Run(1, "other.md", "--apply", token));
        Assert.Single(Directory.GetFiles(_root));
        Assert.Equal($"File: {DefaultFile}\nAdded Trulic instructions.", Run(0, "--apply", token));
        Assert.Equal(Encoding.UTF8.GetBytes(Block.ReplaceLineEndings("\n")), File.ReadAllBytes(DefaultFile));
        Assert.Equal($"File: {DefaultFile}\nTrulic instructions already present. No change.", Run(0));
    }

    [Theory]
    [InlineData("Local instructions", "\n")]
    [InlineData("One\r\nTwo\r\n", "\r\n")]
    public void RemovalPreservesSurroundingEditsAndBom(string before, string newline)
    {
        const string name = "My [guide].md";
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, before, Encoding.UTF8);
        var token = Token(Run(0, name));
        Run(0, name, "--apply", token);
        var block = Block.ReplaceLineEndings(newline);
        Assert.Equal(before + block, File.ReadAllText(path));
        var preview = Run(0, name, "--remove");
        var remove = Token(preview);
        Assert.Equal($"File: {path}\nRemove this block:\n{block.ReplaceLineEndings("\n")}No files changed. Repeat this command with --apply {remove}", preview);
        File.AppendAllText(path, "Later");
        Assert.Equal($"File: {path}\nInstructions stopped. Preview expired. Preview the instructions again.",
            Run(1, name, "--remove", "--apply", remove));
        Assert.Equal(before + block + "Later", File.ReadAllText(path));
        Assert.Equal($"File: {path}\nRemoved Trulic instructions.",
            Run(0, name, "--remove", "--apply", Token(Run(0, name, "--remove"))));
        var preserved = before.EndsWith('\n') ? before : before + newline;
        Assert.Equal(Encoding.UTF8.GetBytes("\uFEFF" + preserved + "Later"), File.ReadAllBytes(path));
        Assert.Equal($"File: {path}\nNo Trulic block. No change.", Run(0, name, "--remove"));
    }

    [Fact]
    public void RefuseLocalChangesPartialMarkersAndDuplicates()
    {
        foreach (var text in new[] { Block.Replace("## Trulic", "## Local"), Block + Block, Block[..40], Block[40..] })
        {
            File.WriteAllText(DefaultFile, text);
            var expected = $"File: {DefaultFile}\nInstructions stopped. The Trulic block is edited, incomplete, repeated or from another release. Resolve the markers and text by hand.";
            Assert.Equal(expected, Run(1));
            Assert.Equal(expected, Run(1, "--remove"));
            Assert.Equal(text, File.ReadAllText(DefaultFile));
        }
    }

    [Fact]
    public void RefuseNonTextAndPathsOutsideTheProject()
    {
        File.WriteAllBytes(DefaultFile, [0xff]);
        Assert.Equal($"File: {DefaultFile}\nInstructions stopped. Choose a UTF-8 text file.", Run(1));
        Assert.Equal("Instructions stopped. Choose a file inside the project.", Run(1, "../other.md"));
        Assert.Equal("Instructions stopped. Choose a file inside the project.", Run(1, DefaultFile));
        if (OperatingSystem.IsWindows()) return;
        File.CreateSymbolicLink(Path.Combine(_root, "link.md"), DefaultFile);
        Assert.Equal("Instructions stopped. Choose a file without links in its path.", Run(1, "link.md"));
    }
}
