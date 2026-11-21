using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A shape's or an entity's check may name a rejection of its own (#751,
/// ADR-0041), which is a real error member scoped to the record:
/// <c>Account.Negative</c>, bare where one visible type declares it. Its name
/// may not be one the record already has (a field, the record itself, the
/// members its emitted type holds), an error type, or a member of a declared
/// error: a spelling would name two things (TRULIC2003), as for an alias.
/// </summary>
public class RecordRejectionNameTests
{
    private const string Header = """
        module Rr.Test

        error AccountError {
          Frozen
        }

        """;

    private static IReadOnlyList<Diagnostic> Analyze(string body) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics;

    private static List<Diagnostic> Errors(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    [Fact]
    public void AShapesInlineRejection_NamedInAClauseARejectAndARow_IsClean()
    {
        var diagnostics = Analyze("""
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative("a balance is never negative")
            }

            pure Open(balance: Integer): Integer
              rejects Account.Negative
              verify "opens or rejects" {
                (1) == 1
                (-1) rejects Account.Negative
              }
            {
              if (balance < 0) {
                reject Account.Negative;
              }
              return balance;
            }
            """);

        Assert.Empty(Errors(diagnostics));
    }

    public static TheoryData<string, string, string> Clashes() => new()
    {
        {
            "a field",
            """
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Balance("a balance is never negative")
            }
            """,
            "Shape 'Account' names the rejection 'Balance', which is a name the shape already has."
        },
        {
            "the record itself",
            """
            entity Account {
              Id: String
              Balance: Integer

              check Balance >= 0 rejects Account("a balance is never negative")
            }
            """,
            "Entity 'Account' names the rejection 'Account', which is a name the entity already has."
        },
        {
            "the rejections' own type",
            """
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Rejection("a balance is never negative")
            }
            """,
            "Shape 'Account' names the rejection 'Rejection', which is a name the shape already has."
        },
        {
            "a host member",
            """
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Parse("a balance is never negative")
            }
            """,
            "Shape 'Account' names the rejection 'Parse', which is a name the shape already has."
        },
        {
            "an error type",
            """
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects AccountError("a balance is never negative")
            }
            """,
            "Shape 'Account' names the rejection 'AccountError', which is also an error type."
        },
        {
            "a declared error member",
            """
            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Frozen("a balance is never negative")
            }
            """,
            "Shape 'Account' names the rejection 'Frozen', which is also a member of error 'AccountError'."
        },
    };

    /// <summary>A field named like a nested type its record's checks generate
    /// is the field's refusal (TRULIC2169, at the field), not a clash of the
    /// rejection's name.</summary>
    [Fact]
    public void AFieldNamedLikeTheRejectionsType_IsTheFieldsRefusal()
    {
        var error = Assert.Single(Errors(Analyze("""
            shape Account {
              Balance: Integer
              Variants: Integer

              check Balance >= 0 rejects Negative("a balance is never negative")
            }
            """)));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(8, error.Location.Line);
    }

    [Theory]
    [MemberData(nameof(Clashes))]
    public void ARecordsInlineRejection_ThatNamesTwoThings_IsTRULIC2003(string _, string source, string message)
    {
        var duplicates = Analyze(source).Where(d => d.Code == DiagnosticCodes.DuplicateDeclaration).ToList();

        var diagnostic = Assert.Single(duplicates);
        Assert.Equal(message, diagnostic.Message);
    }

    /// <summary>
    /// A name no class that holds the rejection declares is free. The record
    /// implements <c>IComparable&lt;T&gt;.CompareTo</c> explicitly, so
    /// <c>rejects CompareTo</c> sits beside no member <c>CompareTo</c>; the
    /// rejection's own record has no positional parameters, so it declares no
    /// <c>Deconstruct</c>, and a generic record's <c>Deconstruct</c> is not on
    /// the companion that holds its rejections.
    /// </summary>
    [Theory]
    [InlineData("shape Box {\n  K: Integer\n  check K > 0 rejects CompareTo\n}\n")]
    [InlineData("entity Box {\n  Id: Integer\n  K: Integer\n  check K > 0 rejects CompareTo\n}\n")]
    [InlineData("shape Box<T> {\n  K: Integer\n  V: T\n  check K > 0 rejects Deconstruct\n}\n")]
    [InlineData("entity Box<T> {\n  Id: Integer\n  K: Integer\n  V: T\n  check K > 0 rejects Deconstruct\n}\n")]
    public void AnInlineRejectionNamedLikeAMemberNoHoldingClassDeclares_IsClean(string declaration)
    {
        var errors = Errors(Analyze(declaration));

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    [Fact]
    public void ARecordWithoutAnInlineRejection_KeepsAFieldNamedVariants()
    {
        var diagnostics = Analyze("""
            shape Account {
              Balance: Integer
              Variants: Integer

              check Balance >= 0 rejects AccountError.Frozen
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    // Review N7: `rejects Neg("…")` beside a function `Neg` read as a call
    // to the function, a misleading TRULIC2115 at the message. It is a name
    // clash, for a shape and an alias alike.
    [Theory]
    [InlineData("shape Account {\n  Balance: Integer\n\n  check Balance >= 0 rejects Neg(\"a balance is never negative\")\n}", "Shape 'Account'")]
    [InlineData("type Room: Integer check value >= 0 rejects Neg(\"room is never negative\")", "Alias 'Room'")]
    [InlineData("shape Account {\n  Balance: Integer\n\n  check Balance >= 0 rejects Neg\n}", "Shape 'Account'")]
    public void AnInlineRejectionNamedLikeAFunction_IsTheClash_NotACallError(string declaration, string owner)
    {
        var diagnostics = Analyze("""
            pure Neg(n: Integer): Integer
              verify "negates" {
                (1) == -1
              }
            {
              return 0 - n;
            }

            """ + declaration + "\n");

        var clash = Assert.Single(Errors(diagnostics));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, clash.Code);
        Assert.Equal($"{owner} names the rejection 'Neg', which is also a function.", clash.Message);
    }

    /// <summary>An inline rejection named like its own owner is the clash
    /// alone: <c>Low("…")</c> beside an alias <c>Low</c> reads as a
    /// conversion to the alias too, and its text is not reported again as a
    /// value the alias's base cannot take.</summary>
    [Theory]
    [InlineData("type Low: Integer\n  check value >= 0 rejects Low(\"a level is never negative\")\n", "Alias 'Low' names the rejection 'Low', which is a name the alias already has as a type.")]
    [InlineData("type Low: Integer\n  check value >= 0 rejects Low\n", "Alias 'Low' names the rejection 'Low', which is a name the alias already has as a type.")]
    [InlineData("shape Low {\n  N: Integer\n  check N >= 0 rejects Low(\"a level is never negative\")\n}\n", "Shape 'Low' names the rejection 'Low', which is a name the shape already has.")]
    public void AnInlineRejectionNamedLikeItsOwner_IsTheClashAlone(string declaration, string message)
    {
        var clash = Assert.Single(Errors(Analyze(declaration)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, clash.Code);
        Assert.Equal(message, clash.Message);
    }
}

