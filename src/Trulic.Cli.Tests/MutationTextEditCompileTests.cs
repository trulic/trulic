using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>A mutation variant is an edit of the module's text (ADR 0051). The build measures it as it measured the
/// Ast rewrite it replaced: an edit next to a comment keeps the comment a comment, and the variant's text is not held
/// to the rules the parser applies to code an author wrote.</summary>
[Collection("CliConsole")]
public sealed class MutationTextEditCompileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-text-edit-" + Guid.NewGuid().ToString("N"));

    public MutationTextEditCompileTests() => CliCommandHarness.MakeRoot(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private JsonNode[] Measure(string source)
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), source);
        var (exitCode, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--update-baseline");
        Assert.True(exitCode == 0, output);
        return [.. JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")))!["Declarations"]!.AsObject()
            .SelectMany(d => d.Value!["Variants"]!.AsArray()).Select(v => v!)];
    }

    [Fact]
    public void An_operator_swap_beside_a_block_comment_keeps_the_comment()
    {
        var variants = Measure("""
            module Probe.CommentedScale
            pure Scale(x: Decimal): Rational
              verify "scale" {
                (1.0) == 2.0
                (3.0) == 6.0
              }
            { return x*/* scale */2.0; }
            """);

        var swap = Assert.Single(variants, v => v["Edit"]!.GetValue<string>() == "* -> /");
        Assert.Equal("DistinguishedByRowFailure", swap["Verdict"]!.GetValue<string>());
    }

    [Fact]
    public void A_rounded_division_by_one_that_a_swap_writes_is_measured()
    {
        var variants = Measure("""
            module Probe.RoundedOne
            pure Round(x: Decimal): Rational
              verify "round" {
                (1.25) == 1.3
                (2.04) == 2.0
              }
            { return x * 1.0 rounded HalfUp to 1; }
            """);

        var swap = Assert.Single(variants, v => v["Edit"]!.GetValue<string>() == "* -> /");
        Assert.Equal("EquivalentBySampling", swap["Verdict"]!.GetValue<string>());
    }
}
