using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The syntax PR 4 of #744 adds to a <c>transitions</c> block: a block with
/// no field on a shape (the whole record is the state), <c>init { … }</c>,
/// the <c>_</c> source, <c>=&gt; with { … }</c>, and <c>handles</c> groups
/// of facts.
/// </summary>
public class TransitionHandlesSyntaxTests
{
    private const string Profile = """
        module Test.Handles

        union ProfileEvent {
          Visited
          Ignored
        }

        error ProfileError {
          Closed
        }

        shape Profile {
          Name: String
          Visits: Integer

          transitions {
            init { Name: "", Visits: 0 }
            Rename(name: String): _ => with { Name: name }
            handles ProfileEvent rejects ProfileError {
              Visited: _ => with { Visits: Visits + 1 }
                check Name != "" rejects ProfileError.Closed
              Ignored: _ => unchanged
            }
          }
        }
        """;

    private static TransitionsBlock Block(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<ShapeDecl>().Single().Transitions!;

    private static Diagnostic ParseError(string source)
    {
        var (_, diagnostics) = TrulicParser.TryParse(source);
        return diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AShapesBlockWithNoField_GovernsTheWholeRecord()
    {
        var block = Block(Profile);

        Assert.True(block.WholeRecord);
        Assert.Null(block.TargetField);
        Assert.Null(block.InitState);
        Assert.Equal(["Name", "Visits"], block.InitRecord!.Select(f => f.Path[0]));
    }

    [Fact]
    public void ACommandOnTheWholeRecord_StartsFromAnyState_AndNamesNoTarget()
    {
        var rename = Assert.Single(Block(Profile).Entries);
        var arrow = Assert.Single(rename.Arrows);

        Assert.Equal("Rename", rename.Name);
        Assert.True(arrow.FromAny);
        Assert.Empty(arrow.SourceVariants);
        Assert.True(arrow.TargetOmitted);
        Assert.True(arrow.IsUnchanged);
        Assert.Equal(["Name"], arrow.WithUpdates.Select(w => w.Path[0]));
    }

    [Fact]
    public void AHandlesGroup_HoldsOneFactPerVariant_AndItsRejectsUnion()
    {
        var group = Assert.Single(Block(Profile).Handles);

        Assert.Equal("ProfileEvent", group.Union.Name);
        Assert.Equal("ProfileError", group.Rejects!.Name);
        Assert.Equal(["Visited", "Ignored"], group.Facts.Select(f => f.Name));
        Assert.All(group.Facts, f => Assert.Empty(f.Params));

        var visited = Assert.Single(group.Facts[0].Arrows);
        Assert.True(visited.FromAny);
        Assert.Equal(["Visits"], visited.WithUpdates.Select(w => w.Path[0]));
        Assert.Single(visited.Checks);

        var ignored = Assert.Single(group.Facts[1].Arrows);
        Assert.True(ignored.FromAny);
        Assert.True(ignored.IsUnchanged);
        Assert.False(ignored.TargetOmitted);
        Assert.Empty(ignored.WithUpdates);
    }

    [Fact]
    public void AFieldMachine_TakesARecordSeed()
    {
        var block = Block("""
            module Test.Handles

            union Status {
              Draft
              Paid
            }

            union OrderEvent {
              Paid
            }

            shape Order {
              Status: Status
              Total: Integer

              transitions on Status {
                init { Status: Draft, Total: 0 }
                Pay: Draft => Paid
                handles OrderEvent {
                  Paid {
                    Draft => Paid
                    Paid => unchanged
                  }
                }
              }
            }
            """);

        Assert.False(block.WholeRecord);
        Assert.Equal("Status", block.TargetField);
        Assert.Equal(["Status", "Total"], block.InitRecord!.Select(f => f.Path[0]));
        var paid = Assert.Single(Assert.Single(block.Handles).Facts);
        Assert.Equal(["Draft", "Paid"], paid.Arrows.SelectMany(a => a.SourceVariants));
    }

    [Fact]
    public void TheIssuesReadModel_FormatsAsWritten()
    {
        var formatted = Formatter.FormatOrThrow(Profile);

        Assert.Contains("""
                transitions {
                    init { Name: "", Visits: 0 }
                    Rename(name: String): _ => with { Name: name }
                    handles ProfileEvent rejects ProfileError {
                        Visited: _ => with { Visits: Visits + 1 }
                            check Name != "" rejects ProfileError.Closed
                        Ignored: _ => unchanged
                    }
                }
            """.Replace("\r\n", "\n", StringComparison.Ordinal), formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
    }

    [Fact]
    public void AFactsBinding_NamesTheWholeVariant_AndFormatsAsWritten()
    {
        const string source = """
            module Test.Handles

            union LockResult {
                Locked(Id: Integer)
            }

            union Booking {
                AwaitingFlightLock
                AwaitingHotel(LockId: Integer)

                transitions {
                    init AwaitingFlightLock
                    handles LockResult {
                        Locked(lock): AwaitingFlightLock => AwaitingHotel(lock.Id)
                        Locked(relock) {
                            AwaitingHotel => AwaitingHotel(relock.Id) when relock.Id > 0
                            _ => unchanged
                        }
                    }
                }
            }
            """;

        var facts = TrulicParser.Parse(source).Declarations.OfType<UnionDecl>().Single(u => u.Name == "Booking")
            .Transitions!.Handles.Single().Facts;
        Assert.Equal(["lock", "relock"], facts.Select(f => f.Binding));
        Assert.All(facts, f => Assert.Equal("Locked", f.Name));
        Assert.Equal(source.Replace("\r\n", "\n", StringComparison.Ordinal), Formatter.FormatOrThrow(source).TrimEnd('\n'));
    }

    [Fact]
    public void AnAnySourceOnACommand_OfAFieldMachine_IsReserved()
    {
        var error = ParseError("""
            module Test.Handles

            union Status {
              Draft
              Paid
            }

            shape Order {
              Status: Status

              transitions on Status {
                Touch: _ => unchanged
              }
            }
            """);

        Assert.Equal(DiagnosticCodes.ReservedTransitionForm, error.Code);
        Assert.Equal("a `_` source on a command is reserved", error.Message);
    }

    [Theory]
    [InlineData("Rename(name: String): Draft => with { Name: name }",
        "a whole-record `transitions` block has one state, so each arrow starts from `_`")]
    [InlineData("Rename(name: String): _ => Draft",
        "a whole-record `transitions` block has one state, so an arrow names no target")]
    [InlineData("init Draft",
        "a whole-record `transitions` block starts from a record, so its `init` sets every field")]
    [InlineData("Rename(name: String): _ => with { }",
        "an arrow that names no target sets fields with `with { ... }`")]
    public void AWholeRecordBlock_RefusesAStateItDoesNotHave(string member, string message)
    {
        var error = ParseError($$"""
            module Test.Handles

            shape Profile {
              Name: String

              transitions {
                {{member}}
              }
            }
            """);

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void ARecordSeed_OnAUnionsBlock_IsRefused()
    {
        var error = ParseError("""
            module Test.Handles

            union Status {
              Draft
              Paid

              transitions {
                init { Count: 0 }
                Pay: Draft => Paid
              }
            }
            """);

        Assert.Equal("a union's `transitions` block starts in a state, so its `init` names one", error.Message);
    }
}
