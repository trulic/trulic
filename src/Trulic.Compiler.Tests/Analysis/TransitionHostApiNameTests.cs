using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The names the host API of a <c>transitions</c> block takes (#744): a
/// transition named after a generated member (<c>Apply</c>, <c>Replay</c>,
/// <c>IsTerminal</c>, the nested <c>Command</c> union, another transition's
/// <c>Can</c> question) is TRULIC2104, and a status-column union's variant
/// named <c>Name</c> or <c>Parse</c> is TRULIC2058. Each fire has a silence.
/// </summary>
public class TransitionHostApiNameTests
{
    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static string Machine(string entry) => $$"""
        module Test.Names

        union Light {
          Red
          Green

          transitions {
            Go: Red => Green
            {{entry}}: Green => Red
          }
        }
        """;

    [Theory]
    [InlineData("Apply", "`Apply(state, command)`")]
    [InlineData("Replay", "`Replay(commands)`")]
    [InlineData("IsTerminal", "`IsTerminal(state)`")]
    [InlineData("Command", "the nested `Command` union")]
    [InlineData("CanGo", "`CanGo`, the question of `Go`")]
    [InlineData("LightTransitions", "the generated class `LightTransitions` its entries sit in")]
    public void ATransitionNamedAfterAGeneratedMember_IsTRULIC2104(string name, string member)
    {
        var error = Assert.Single(Errors(Machine(name)));

        Assert.Equal(DiagnosticCodes.TransitionNameCapturesEmittedType, error.Code);
        Assert.Equal(
            $"Transition 'Light.{name}' in union 'Light' takes the name of {member}, which the block generates beside its entries; rename the transition",
            error.Message);
        Assert.Equal(new SourceLocation(9, 5), error.Location);
    }

    [Fact]
    public void ATransitionWhoseNameOnlyStartsLikeAQuestion_IsSilent()
    {
        // `CanStop` would be the question of a `Stop` the block does not declare.
        Assert.Empty(Errors(Machine("CanStop")));
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Parse")]
    public void AStatusColumnVariantNamedAfterItsGeneratedMember_IsTRULIC2058(string name)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Names

            union Step {
              Start
              {{name}}

              transitions {
                Go: Start => {{name}}
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, error.Code);
        Assert.StartsWith($"union 'Step' declares a variant named '{name}'; a union whose states are a status column", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AVariantNamedName_IsReserved_WhenAShapeGovernsTheUnion()
    {
        var error = Assert.Single(Errors("""
            module Test.Names

            union Step {
              Start
              Name
            }

            shape Job {
              State: Step

              transitions on State {
                Go: Start => Name
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, error.Code);
    }

    [Fact]
    public void AVariantNamedName_IsSilent_WhereNoGraphGovernsTheUnion_OrAVariantCarriesAPayload()
    {
        Assert.Empty(Errors("""
            module Test.Names

            union Plain {
              Start
              Name
            }

            union Carrying {
              Start
              Name
              Other(Value: Integer)

              transitions {
                Go: Start => Name
              }
            }
            """));
    }
    [Fact]
    public void AVariantNamedCommand_IsTRULIC2058_WhereTheUnionsBlockGeneratesTheCommandUnion()
    {
        // The command union nests in the union (`Step.Command`), beside the
        // variants' factory members.
        var error = Assert.Single(Errors("""
            module Test.Names

            union Step {
              Start
              Command(Value: Integer)

              transitions {
                Go: Start => Command(1)
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, error.Code);
        Assert.Equal(
            "union 'Step' declares a variant named 'Command'; its transitions block generates the nested `Command` union (`Step.Command`) — rename the variant",
            error.Message);
        Assert.Equal(new SourceLocation(5, 3), error.Location);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void AFieldNamedCommand_IsTRULIC2058_WhereTheBlockGeneratesTheCommandUnion(string kind)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Names

            union Step {
              Start
              Done
            }

            {{kind}} Job {
              Id: Integer
              Command: String
              State: Step

              transitions on State {
                Go: Start => Done
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ReservedVariantsHolderName, error.Code);
        Assert.Equal(
            $"{kind} 'Job' declares a field named 'Command'; its transitions block generates the nested `Command` union (`Job.Command`) — rename the field",
            error.Message);
        Assert.Equal(new SourceLocation(10, 3), error.Location);
    }

    [Fact]
    public void ANameCommand_IsSilent_WhereNoCommandUnionIsGenerated()
    {
        // A generic block, and a type with no block, generate no command union.
        Assert.Empty(Errors("""
            module Test.Names

            union Plain {
              Start
              Command(Value: Integer)
            }

            union Box<T> {
              Empty
              Command(Value: T)

              transitions {
                Fill(value: T): Empty => Command(value)
              }
            }

            shape Job {
              Command: String
            }
            """));
    }
}
