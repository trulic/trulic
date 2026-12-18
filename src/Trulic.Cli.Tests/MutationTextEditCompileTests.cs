using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>A mutation variant is an edit of the module's text (ADR 0051). The build measures it as it measured the
/// Ast rewrite it replaced: an edit next to a comment keeps the comment a comment and itself, an operand moved to a
/// receiver reads as that operand, and the variant's text is not held to the rules the parser applies to code an
/// author wrote.</summary>
[Collection("CliConsole")]
public sealed class MutationTextEditCompileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-text-edit-" + Guid.NewGuid().ToString("N"));

    public MutationTextEditCompileTests() => CliCommandHarness.MakeRoot(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private JsonNode[] Measure(string source, int expectedExit = 0)
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), source);
        var (exitCode, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--update-baseline");
        Assert.True(exitCode == expectedExit, output);
        return [.. JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")))!["Declarations"]!.AsObject()
            .SelectMany(d => d.Value!["Variants"]!.AsArray()).Select(v => v!)];
    }

    [Fact]
    public void An_operator_swap_beside_a_block_comment_keeps_the_comment()
    {
        var variants = Measure("""
            module Probe.CommentedScale
            pure Scale(x: Decimal): Rational
            {
              return x*/* scale */2.0

              verify "scale" {
                (1.0) == 2.0
                (3.0) == 6.0
              }
            }
            """);

        var swap = Assert.Single(variants, v => v["Edit"]!.GetValue<string>() == "* -> /");
        Assert.Equal("DistinguishedByRowFailure", swap["Verdict"]!.GetValue<string>());
    }

    // A `/` written against a block comment that runs over a line end would start a line comment that ends there:
    // the build would refuse the variant's text, as it did before the operator was checked to lex as itself.
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void An_operator_swap_before_a_block_comment_over_two_lines_is_measured(string lineEnd)
    {
        var variants = Measure(string.Join(lineEnd,
            "module Probe.CommentedScale",
            "pure Scale(x: Decimal): Rational",
            "{",
            "  return x*/* outer",
            "/* end */2.0;",
            "",
            "  verify \"scale\" {",
            "    (1.0) == 2.0",
            "    (3.0) == 6.0",
            "  }",
            "}"));

        var swap = Assert.Single(variants);
        Assert.Equal("* -> /", swap["Edit"]!.GetValue<string>());
        Assert.Equal("DistinguishedByRowFailure", swap["Verdict"]!.GetValue<string>());
    }

    // `Ready.Choose(a)` written bare would call `Choose` of a type named `Ready`, which analysis refuses and records
    // as distinguished with no row; the variant is `(Ready).Choose(a)`, which the row tells apart.
    [Fact]
    public void A_case_name_moved_to_the_receiver_is_measured_as_a_call_on_the_case()
    {
        var variants = Measure("""
            module Probe.Transposed

            enum Status { Ready, Pending }

            pure Choose(a: Status, b: Status): Status
            {
              return a

              verify "choose" {
                (Ready, Pending) == Ready
              }
            }

            pure WithReady(a: Status): Status
            {
              return a.Choose(Ready)

              verify "with ready" {
                (Pending) == Pending
              }
            }
            """);

        var transposition = Assert.Single(variants, v => v["Edit"]!.GetValue<string>() == "a.Choose(Ready) -> Ready.Choose(a)");
        Assert.Equal("DistinguishedByRowFailure", transposition["Verdict"]!.GetValue<string>());
    }

    [Fact]
    public void A_rounded_division_by_one_that_a_swap_writes_is_measured()
    {
        var variants = Measure("""
            module Probe.RoundedOne
            pure Round(x: Decimal): Rational
            {
              return x * 1.0 rounded HalfUp to 1

              verify "round" {
                (1.25) == 1.3
                (2.04) == 2.0
              }
            }
            """, expectedExit: 1);

        var swap = Assert.Single(variants, v => v["Edit"]!.GetValue<string>() == "* -> /");
        Assert.Equal("Indistinguishable", swap["Verdict"]!.GetValue<string>());
    }
}
