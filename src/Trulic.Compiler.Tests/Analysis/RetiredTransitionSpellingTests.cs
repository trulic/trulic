using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2160 (#744): each spelling the new <c>transitions</c> grammar
/// retires parses, so <c>compile fix</c> can rewrite it, and analysis refuses
/// it with the rewrite it needs. TRULIC1014: a reserved form is refused at
/// parse. Every message is pinned whole, and each fire test has a silence
/// test in the current spelling.
/// </summary>
public class RetiredTransitionSpellingTests
{
    private static List<Diagnostic> Retired(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.RetiredTransitionSpelling)];

    private const string Union = """
        module Test.Retired

        union Status {
          Draft
          Active
          Shipped
        }

        """;

    [Fact]
    public void RetiredBanKeyword_OneLine_Produces_TRULIC2160_NamingTheNeverLine()
    {
        var hit = Assert.Single(Retired(Union + $$"""
            shape Order {
              Status: Status
              transitions on Status {
                Ship: Draft => Shipped
                {{RetiredTransitionSpellings.Forbidden}} Shipped => Draft because "audit"
              }
            }
            """));
        Assert.Equal(
            $"`{RetiredTransitionSpellings.Forbidden}` is now `never`: write `never Shipped => Draft`, "
            + "or `never ever` to rule out every route",
            hit.Message);
        Assert.Equal("run `trulic compile fix` to rewrite it", hit.Help);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(new SourceLocation(12, 5), hit.Location);
    }

    [Fact]
    public void RetiredBanKeyword_BlockForm_Produces_TRULIC2160_PerClaim()
    {
        var hits = Retired(Union + $$"""
            shape Order {
              Status: Status
              transitions on Status {
                Ship: Draft => Shipped
                {{RetiredTransitionSpellings.Forbidden}} {
                  Shipped => Draft
                  [Shipped, Active] => Draft
                }
              }
            }
            """);
        Assert.Equal(
            [
                $"`{RetiredTransitionSpellings.Forbidden}` is now `never`: write `never Shipped => Draft`, or `never ever` to rule out every route",
                $"`{RetiredTransitionSpellings.Forbidden}` is now `never`: write `never [Shipped, Active] => Draft`, or `never ever` to rule out every route",
            ],
            hits.Select(h => h.Message));
    }

    [Fact]
    public void NeverClaim_IsSilent()
    {
        Assert.Empty(Retired(Union + """
            shape Order {
              Status: Status
              transitions on Status {
                Ship: Draft => Shipped
                never Shipped => Draft because "audit"
                never ever Shipped => Active
              }
            }
            """));
    }

    [Fact]
    public void EmptyParentheses_Produce_TRULIC2160()
    {
        var hit = Assert.Single(Retired(Union + """
            shape Order {
              Status: Status
              transitions on Status {
                Ship(): Draft => Shipped
              }
            }
            """));
        Assert.Equal("Transition 'Ship' takes no parameters, so it is written `Ship`, not `Ship()`", hit.Message);
        Assert.Equal(new SourceLocation(11, 5), hit.Location);
    }

    [Fact]
    public void EmptyWith_Produces_TRULIC2160()
    {
        var hit = Assert.Single(Retired(Union + """
            shape Order {
              Status: Status
              transitions on Status {
                Ship {
                  Draft => Shipped
                    with { }
                }
              }
            }
            """));
        Assert.Equal(
            "An arrow of transition 'Ship' writes an empty `with { }`; an arrow that updates nothing writes no `with`",
            hit.Message);
    }

    [Fact]
    public void BareTransitionWithoutParentheses_AndArrowWithoutWith_AreSilent()
    {
        Assert.Empty(Retired(Union + """
            shape Order {
              Status: Status
              transitions on Status {
                Ship: Draft => Shipped
                Activate {
                  Draft => Active
                  Shipped => Active
                }
              }
            }
            """));
    }

    [Theory]
    [InlineData("")]
    [InlineData("OrderError.")]
    public void RowNamingTheRetiredInjectedMember_Produces_TRULIC2160(string qualifier)
    {
        var hit = Assert.Single(Retired(Union + $$"""
            error OrderError {
              Refused
            }

            shape Order {
              Status: Status

              example Shipped {
                Status: Status.Shipped
              }

              transitions on Status {
                Ship: Draft => Shipped
                verify "refusal" {
                  Ship(Order.Shipped) rejects {{qualifier}}{{RetiredTransitionSpellings.InjectedMember}}
                }
              }
            }
            """));
        Assert.Equal(
            $"A transition row rejects `{qualifier}{RetiredTransitionSpellings.InjectedMember}`, which is no longer added "
            + "to the error union; a transition refuses a state it lists no arrow from with the block's own `NotAllowed`",
            hit.Message);
        Assert.Equal("write `rejects NotAllowed`, or run `trulic compile fix` to rewrite it", hit.Help);
    }

    [Fact]
    public void RowNamingNotAllowed_IsSilent()
    {
        Assert.Empty(Retired(Union + """
            shape Order {
              Status: Status

              example Shipped {
                Status: Status.Shipped
              }

              transitions on Status {
                Ship: Draft => Shipped
                verify "refusal" {
                  Ship(Order.Shipped) rejects NotAllowed
                }
              }
            }
            """));
    }

    // ---- TRULIC1014: reserved forms --------------------------------------

    private static Diagnostic ParseError(string source)
    {
        var (_, diagnostics) = TrulicParser.TryParse(source);
        return Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void SourcePayloadPattern_Produces_TRULIC1014()
    {
        var error = ParseError("""
            module Test.Reserved

            union Booking {
              Waiting(Id: Integer)
              Failed

              transitions {
                Timeout: Waiting(id) => Failed
              }
            }
            """);
        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal("a payload pattern on the source state `Waiting` is reserved", error.Message);
        Assert.Equal("name the source state without a payload: `Waiting => ...`", error.Help);
    }

    [Fact]
    public void InitWithPayload_Produces_TRULIC1014()
    {
        var error = ParseError("""
            module Test.Reserved

            union Booking {
              Waiting(Id: Integer)
              Failed

              transitions {
                init Waiting(1)
                Timeout: Waiting => Failed
              }
            }
            """);
        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal("an `init` state names a variant without a payload, found a payload after `Waiting`", error.Message);
    }

    [Fact]
    public void InitRecordSeed_Produces_TRULIC1014()
    {
        var error = ParseError("""
            module Test.Reserved

            union Booking {
              Waiting
              Failed

              transitions {
                init { Count: 0 }
                Timeout: Waiting => Failed
              }
            }
            """);
        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal(
            "`init { ... }` seeds a whole-record state, which a `transitions` block does not take yet",
            error.Message);
    }

    [Fact]
    public void BareSourceAndBareInit_ParseClean()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Reserved

            union Booking {
              Waiting(Id: Integer)
              Failed

              transitions {
                init Failed
                Timeout: Waiting => Failed
              }
            }
            """);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
