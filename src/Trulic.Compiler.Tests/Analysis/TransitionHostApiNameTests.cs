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

    /// <summary>
    /// <c>Replay(commands)</c> folds from a seed or a creation entry, so a
    /// union block with an <c>init</c> state emits it and a transition may not
    /// take its name; a block with neither emits no <c>Replay</c>
    /// (<see cref="Trulic.Compiler.CodeGen.TransitionEmitter.PlanOf"/>), and
    /// there the name is free.
    /// </summary>
    [Fact]
    public void ATransitionNamedReplay_IsTRULIC2104_OnlyWhereTheBlockReplays()
    {
        var seeded = Machine("Replay").Replace("    Go: Red => Green", "    init Red\n    Go: Red => Green", StringComparison.Ordinal)
            .ReplaceLineEndings("\n");
        var error = Assert.Single(Errors(seeded));
        Assert.Equal(DiagnosticCodes.TransitionNameCapturesEmittedType, error.Code);
        Assert.Equal(
            "Transition 'Light.Replay' in union 'Light' takes the name of `Replay(commands)`, which the block generates beside its entries; rename the transition",
            error.Message);
        Assert.Equal(new SourceLocation(10, 5), error.Location);

        Assert.Empty(Errors(Machine("Replay")));
    }

    /// <summary>
    /// A record block that seeds a record (<c>init { … }</c>) generates
    /// <c>Initial</c>, the record it seeds, beside its entries, so a
    /// transition named <c>Initial</c> takes that name (Codex 4404134736;
    /// before, the generated C# failed with CS0102). A whole record, a field
    /// machine and an entity's block each generate it.
    /// </summary>
    [Theory]
    [InlineData("shape", "transitions", "", "_ => with { Id: 1 }")]
    [InlineData("shape", "transitions on State", ", State: Step.Start", "Start => Done")]
    [InlineData("entity", "transitions on State", ", State: Step.Start", "Start => Done")]
    public void ATransitionNamedInitial_IsTRULIC2104_WhereTheBlockSeedsARecord(string kind, string header, string seed, string arrow)
    {
        var errors = Errors($$"""
            module Test.Names

            union Step {
              Start
              Done
            }

            {{kind}} Job {
              Id: Integer
              State: Step

              {{header}} {
                init { Id: 0{{seed}} }
                Initial: {{arrow}}
              }
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
        Assert.Equal(
            $"Transition 'Job.Initial' in {kind} 'Job' takes the name of `Initial`, the record its `init` seeds, " +
                "which the block generates beside its entries; rename the transition",
            error.Message);
        Assert.Equal(new SourceLocation(14, 5), error.Location);
    }

    /// <summary>A block that generates no <c>Initial</c> leaves the name
    /// free: a union's block (its seed is a state), a record block with no
    /// record seed, and a generic one (its type arguments are the host's).</summary>
    [Fact]
    public void ATransitionNamedInitial_IsSilent_WhereNoInitialIsGenerated()
    {
        var errors = Errors("""
            module Test.Names

            union Light {
              Red
              Green

              transitions {
                init Red
                Initial: Green => Red
              }
            }

            shape Job {
              Id: Integer

              transitions {
                Initial: _ => with { Id: 1 }
              }
            }

            shape Box<T> {
              Id: Integer

              transitions {
                init { Id: 0 }
                Initial: _ => with { Id: 1 }
              }
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.TransitionNameCapturesEmittedType);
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
