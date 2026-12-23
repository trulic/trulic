using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>An edit to the limit that a module constant derives from (#1674), in another module than the rule that
/// reads it: the next <c>trulic compile</c> runs the reader's rows again, measures its variants again, and shows the
/// new value in the guide, whether the rule reads the constant in an expression or as a comparison pattern operand
/// (#1965). A declaration that does not read the constant keeps its evidence.</summary>
[Collection("CliConsole")]
public sealed class ConstantThresholdEditTests : IDisposable
{
    private readonly string _dir;

    public ConstantThresholdEditTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-const-edit-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private void Write(string relativePath, string content) =>
        File.WriteAllText(Path.Combine(_dir, relativePath), content);

    private (int ExitCode, string Output) Compile(params string[] args) =>
        CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", args);

    private static string MutationSummary(string output) =>
        output.ReplaceLineEndings("\n").Split('\n').Single(line => line.StartsWith("Mutation: ", StringComparison.Ordinal)
            && line.Contains("survivor", StringComparison.Ordinal));

    private static string Limits(int baseLimit, string approval = "BaseLimit * 2") => $$"""
        module Demo.Limits

        const BaseLimit: Integer = {{baseLimit}}

        const ApprovalLimit: Integer = {{approval}}

        """;

    private static string Policy(string reader) => $$"""
        module Demo.Policy

        import Demo.Limits as L { ApprovalLimit }

        pure NeedsApproval(total: Integer): Boolean
        {
          return {{reader}}

          verify "the limit" {
            (19) == false
            (20) == false
            (21) == true
          }
        }

        pure Unrelated(total: Integer): Boolean
        {
          return total > 5

          verify "fixed" {
            (5) == false
            (6) == true
          }
        }
        """;

    [Theory]
    [InlineData("total > L.ApprovalLimit", 1)]
    [InlineData("match total {\n    > L.ApprovalLimit => true\n    _ => false\n  }", 3)]
    [InlineData("match total {\n    > ApprovalLimit => true\n    _ => false\n  }", 3)]
    public void An_edit_to_a_constants_source_reaches_the_readers_rows_variants_and_guide(string reader, int variants)
    {
        var policy = Policy(reader);
        var rowLine = policy.ReplaceLineEndings("\n").Split('\n').ToList().FindIndex(line => line.Contains("(21) == true")) + 1;
        Write("trulic.json", """{ "docs": { "formats": ["markdown"] } }""");
        Write("Limits.trulic", Limits(10));
        Write("Policy.trulic", policy);

        var cold = Compile("--update-baseline");
        var warm = Compile();
        Write("Limits.trulic", Limits(10, "BaseLimit + BaseLimit"));
        var redefined = Compile("--update-baseline", "-v");
        Write("Limits.trulic", Limits(11, "BaseLimit + BaseLimit"));
        var edited = Compile();

        Assert.Equal((0, 0, 0, 1), (cold.ExitCode, warm.ExitCode, redefined.ExitCode, edited.ExitCode));
        Assert.Equal(
            $"Mutation: {variants + 1} variant(s) from 2 changed declaration(s) with variants, 0 survivor(s).",
            MutationSummary(cold.Output));
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).",
            MutationSummary(warm.Output));
        Assert.Equal(
            $"Mutation: {variants} variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).",
            MutationSummary(redefined.Output));
        Assert.Contains($"  Demo.Policy.NeedsApproval, {variants} variant(s)", redefined.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("  Demo.Policy.Unrelated, ", redefined.Output, StringComparison.Ordinal);
        Assert.Contains(
            $"  FAIL Policy.trulic({rowLine},5) NeedsApproval \"the limit\" row 3 (total = 21)\n       expected true\n       actual   false\n",
            edited.Output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(
            "**Reads constants:** [Demo.Limits.ApprovalLimit](Demo.Limits.md#/declarations/const/417070726f76616c4c696d6974) = `22`\n",
            File.ReadAllText(Path.Combine(_dir, "docs", "generated", "Demo.Policy.md")).ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
    }
}
