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

    /// <summary>A source is a pattern that binds (#744 with #1241, D16), so
    /// a payload pattern of binders is no longer reserved; one that tests a
    /// value still is, and points at the guard.</summary>
    [Fact]
    public void SourcePayloadPattern_Binds_AndOneThatTestsAValue_Produces_TRULIC1014()
    {
        const string source = """
            module Test.Reserved

            union Booking {
              Waiting(Id: Integer)
              Failed

              transitions {
                Timeout: Waiting(id) => Failed
              }
            }
            """;
        var (_, binds) = TrulicParser.TryParse(source);
        Assert.DoesNotContain(binds, d => d.Severity == DiagnosticSeverity.Error);

        var error = ParseError(source.Replace("Waiting(id)", "Waiting(7)", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal("a source pattern binds names; `7` tests a value, which is reserved", error.Message);
        Assert.Equal("bind it to a name and test it in a `when` guard: `... when name == ...`", error.Help);
    }

    /// <summary>A path or a nested destructure in a source binds, but reads
    /// into a field of the case, which a source does not read (§4.7.6): the
    /// reason says so, and the help binds the whole case.</summary>
    [Theory]
    [InlineData("Open { In.A: a }", "`In.A: a`")]
    [InlineData("Open { In: { A: a } }", "`{ A: a }`")]
    public void SourcePathOrNestedDestructure_Produces_TRULIC1014_WithItsReason(string pattern, string named)
    {
        var error = ParseError($$"""
            module Test.Reserved

            shape Inner {
              A: Integer
            }

            union Door {
              Open(In: Inner)
              Shut

              transitions {
                Close: {{pattern}} => Shut
              }
            }
            """);
        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal($"a source pattern reads no nested destructure or path, and {named} is one", error.Message);
        Assert.Equal("bind the whole case and read the field in a `when` guard: `Open s => … when s.…`", error.Help);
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

    private const string Events = """
        module Test.Retired

        union Ev {
          Tick
        }

        """;

    [Fact]
    public void AProjection_Produces_TRULIC2160_NamingTheShapeToMergeInto()
    {
        var hit = Assert.Single(Retired(Events + $$"""
            shape Dashboard {
              Count: Integer
            }

            {{RetiredTransitionSpellings.Projection}} Dashboard handles Ev {
              init {
                Count: 0,
              }

              when Tick(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """));
        Assert.Equal(
            $"`{RetiredTransitionSpellings.Projection}` is retired: a read model is a shape's `transitions` block that takes the facts of `Ev`",
            hit.Message);
        Assert.Equal("run `trulic compile fix` to merge it into `shape Dashboard`", hit.Help);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(new SourceLocation(10, 1), hit.Location);
    }

    [Fact]
    public void AProjectionWithNoShapeOfItsName_Produces_TRULIC2160_SayingWhatToDeclare()
    {
        var hit = Assert.Single(Retired(Events + $$"""
            {{RetiredTransitionSpellings.Projection}} Dashboard handles Ev {
              init {
                Count: 0,
              }

              when Tick(evt) {
                return state;
              }
            }
            """));
        Assert.Equal(
            "declare `shape Dashboard` with its fields in this module, then run `trulic compile fix` to merge it",
            hit.Help);
    }

    [Fact]
    public void AProjectionWhoseShapeHasABlock_Produces_TRULIC2160_SayingToMoveItsFacts()
    {
        var hit = Assert.Single(Retired(Events + $$"""
            shape Dashboard {
              Count: Integer

              transitions {
                init { Count: 0 }
                Reset: _ => with { Count: 0 }
              }
            }

            {{RetiredTransitionSpellings.Projection}} Dashboard handles Ev {
              init {
                Count: 0,
              }

              when Tick(evt) {
                return state;
              }
            }
            """));
        Assert.Equal(
            "`shape Dashboard` already has a `transitions` block: move its facts into that block's `Ev` group by hand",
            hit.Help);
    }

    /// <summary>
    /// A <c>rejects</c> row in a projection without a <c>rejects</c> contract
    /// parses, so the only refusal is TRULIC2160 and <c>compile fix</c> can
    /// merge it. The parser used to refuse it with advice to declare the
    /// contract on the retired <c>projection</c> header.
    /// </summary>
    [Fact]
    public void AProjectionsRejectsRowWithoutAContract_Parses_AndIsRefusedOnlyByTRULIC2160()
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(Events + $$"""
            error E {
              Bad
            }

            shape Dashboard {
              Count: Integer
            }

            {{RetiredTransitionSpellings.Projection}} Dashboard handles Ev {
              init {
                Count: 0,
              }

              when Tick(evt) {
                return state with { Count: state.Count + 1 };
              }

              verify "a rejection" {
                [Ev.Tick] rejects E.Bad
              }
            }
            """);
        Assert.Empty(parseDiagnostics);
        Assert.NotNull(module);
        var errors = SemanticAnalyzer.Analyze([module!]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code);
        Assert.Equal([DiagnosticCodes.RetiredTransitionSpelling], errors);
    }

    [Fact]
    public void AShapeThatHandlesItsEvents_IsSilent()
    {
        Assert.Empty(Retired(Events + """
            shape Dashboard {
              Count: Integer

              transitions {
                init { Count: 0 }

                Ev {
                  Tick: _ => with { Count: Count + 1 }
                }
              }
            }
            """));
    }
}
