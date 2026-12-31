using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>A value with a redacting tag stays out of each text a run records: the arguments and results of its calls, a
/// failed row and a failed check. The record or the case that holds it shows <c>&lt;redacted&gt;</c> for its field, and a
/// type alias over it shows its own name. The evaluator and the emitted C# give the same text.</summary>
public sealed class ValueRedactionTests
{
    private const string Vault = """
        module Demo.Vault

        tag Credential redacts

        shape Key {
          @Credential
          Code: Integer
          N: Integer
        }

        type ImportedChain: Key
        """;

    private const string Secrets = """
        module Demo.Secrets

        import Demo.Vault { Key, ImportedChain }

        tag Secret redacts
        tag PII redacts
        tag Public

        error Bad {
          Low
          Denied(@Secret Pin: Integer)
        }

        shape Cred {
          @Secret
          Pin: Integer
          N: Integer
        }

        @Secret
        shape Whole {
          Pin: Integer
        }

        shape Person {
          @PII
          Pin: Integer
        }

        shape Open {
          @Public
          Pin: Integer
        }

        union Token {
          Held(@Secret Pin: Integer)
          Free
        }

        shape Box<T> {
          Item: T
        }

        shape Node {
          Next: Option<Node>
          Held: Token
        }

        type Field: Cred
        type Chain: Field
        type Tagged: Whole
        type Personal: Person
        type Case: Token
        type Fault: Bad
        type Many: List<Cred>
        type Generic: Box<Cred>
        type Recursive: Node
        type Imported: Key
        type Shown: Open
        type Number: Integer

        shape Holder {
          Inner: Field
          N: Integer
        }

        type Strong: Cred
          check value.N > 5 rejects Bad.Low

        type StrongOpen: Open
          check value.Pin > 5 rejects Bad.Low

        """;

    private static (IReadOnlyList<CoreEvaluatorParity.EvaluatedRow> Rows, CoreEvaluatorParity.Comparison Comparison) Run(string rule)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("vault.trulic", Vault), ("secrets.trulic", Secrets + rule)]);
        return (CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default),
            CoreEvaluatorParity.Compare(modules, paths, config: null));
    }

    [Fact]
    public void ParameterTraceKeepsAllNamesAndHidesOnlyProtectedValues()
    {
        var (rows, comparison) = Run("""
            tag Label
            pure Read(s: @Public @Label Integer, p: @CredentialLocal Integer): Integer {
              return s

              verify "row" { (17, 9813) == 2 }
            }
            tag CredentialLocal redacts
            """);

        Assert.True(comparison is { Ran: true, Compared: 1, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);
        var trace = Assert.Single(rows).Result!.Trace;
        Assert.Equal(["values:", "  s = 17  @Public @Label", "  p = [redacted]  @CredentialLocal"], ExecutionTraceRenderer.Render(trace));
    }

    [Theory]
    [InlineData("Field", "Cred { Pin: 9150, N: 1 }", "<redacted Field>")]
    [InlineData("Chain", "Cred { Pin: 9150, N: 1 }", "<redacted Chain>")]
    [InlineData("Tagged", "Whole { Pin: 9150 }", "<redacted Tagged>")]
    [InlineData("Personal", "Person { Pin: 9150 }", "<redacted Personal>")]
    [InlineData("Case", "Token.Held(9150)", "<redacted Case>")]
    [InlineData("Fault", "Bad.Denied(9150)", "<redacted Fault>")]
    [InlineData("Many", "[Cred { Pin: 9150, N: 1 }]", "<redacted Many>")]
    [InlineData("Generic", "Box<Cred> { Item: Cred { Pin: 9150, N: 1 } }", "<redacted Generic>")]
    [InlineData("Recursive", "Node { Next: None, Held: Token.Held(9150) }", "<redacted Recursive>")]
    [InlineData("Imported", "Key { Code: 9150, N: 1 }", "<redacted Imported>")]
    [InlineData("ImportedChain", "Key { Code: 9150, N: 1 }", "<redacted ImportedChain>")]
    [InlineData("Holder", "Holder { Inner: Cred { Pin: 9150, N: 1 }, N: 1 }", "Holder { Inner = <redacted Field>, N = 1 }")]
    [InlineData("Option<Field>", "Some(Cred { Pin: 9150, N: 1 })", "Some(<redacted Field>)")]
    [InlineData("Cred", "Cred { Pin: 9150, N: 1 }", "Cred { Pin = <redacted>, N = 1 }")]
    [InlineData("Whole", "Whole { Pin: 9150 }", "Whole { Pin = <redacted> }")]
    [InlineData("Person", "Person { Pin: 9150 }", "Person { Pin = <redacted> }")]
    [InlineData("Key", "Key { Code: 9150, N: 1 }", "Key { Code = <redacted>, N = 1 }")]
    [InlineData("Token", "Token.Held(9150)", "Held(<redacted>)")]
    [InlineData("Bad", "Bad.Denied(9150)", "Denied(<redacted>)")]
    [InlineData("Box<Cred>", "Box<Cred> { Item: Cred { Pin: 9150, N: 1 } }", "Box { Item = Cred { Pin = <redacted>, N = 1 } }")]
    [InlineData("List<Token>", "[Token.Held(9150), Token.Free]", "[Held(<redacted>), Free]")]
    [InlineData("Shown", "Open { Pin: 9150 }", "Open { Pin = 9150 }")]
    [InlineData("Number", "9150", "9150")]
    public void ATaggedValue_IsLeftOutOfEachText(string type, string value, string recorded)
    {
        var (rows, comparison) = Run($$"""
            pure Read(input: {{type}}): {{type}} {
              return input

              verify "row" { ({{value}}) != {{value}} }
            }
            """);

        Assert.True(comparison is { Ran: true, Compared: 1, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);
        var row = Assert.Single(rows).Result!;
        var call = Assert.Single(row.Calls!, call => call.Function == "Demo.Secrets.Read");
        Assert.Equal((VerificationState.Failed, recorded, recorded, recorded), (row.State, call.Arguments.Single(), call.Result, row.Actual));
    }

    [Theory]
    [InlineData("Cred", "Strong", "Cred { Pin: 9150, N: 1 }", "Not a valid Strong (Parameter 'value')")]
    [InlineData("Open", "StrongOpen", "Open { Pin: 1 }", "Value 'Open { Pin = 1 }' is not a valid StrongOpen (Parameter 'value')")]
    public void AFailedCheckOfAnAliasOverATaggedValue_LeavesTheValueOut(string from, string alias, string value, string message)
    {
        var (rows, comparison) = Run($$"""
            pure Land(input: {{from}}): Integer {
              let landed = {{alias}}(input)
              return landed.Pin

              verify "row" { ({{value}}) == 1 }
            }
            """);

        Assert.True(comparison is { Ran: true, Compared: 1, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);
        Assert.Equal(message, Assert.Single(rows).Result!.Message);
    }
}
