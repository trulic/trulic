using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call of a built-in's constructor, <c>Instant("…")</c>, is a value of
/// that built-in wherever its slot is not a union that lists the built-in
/// as a case (#1241, D8; found in #744's ship-plan). A union that listed
/// <c>Instant</c> made every <c>Instant("…")</c> in the module read as that
/// union's case: the lookup of a bare case name by the unions in view took
/// the call over at any slot that was not itself a union, so a function
/// returning an <c>Instant</c>, a row expecting one and a case's payload
/// slot refused it (TRULIC2147). A type case is entered only at a slot of
/// its union.
/// </summary>
public class TypeCaseConstructorCallTests
{
    private static IReadOnlyList<string> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")];

    /// <summary>Each built-in a string constructor spells, with a value.</summary>
    public static TheoryData<string, string> Constructors() => new()
    {
        { "Instant", "Instant(\"2026-01-01T00:00:00Z\")" },
        { "Date", "Date(\"2026-01-01\")" },
        { "Time", "Time(\"10:00:00\")" },
        { "LocalDateTime", "LocalDateTime(\"2026-01-01T10:00:00\")" },
        { "Uuid", "Uuid(\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\")" },
        { "Duration", "Duration(\"PT1H\")" },
    };

    private static string Module(string type, string value) => $$"""
        module Tc.Names

        union Seat({{type}}) {
          Idle
        }

        pure Make(): {{type}}
          verify "make" {
            () == {{value}}
          }
        {
          return {{value}};
        }

        pure Same(): Boolean
          verify "same" {
            () == true
          }
        {
          let v: {{type}} = {{value}};
          return v == {{value}};
        }

        pure Held(): Seat
          verify "held" {
            () == Seat.{{type}}({{value}})
          }
        {
          return {{value}};
        }
        """;

    /// <summary>
    /// At a return, an annotated <c>let</c>, an operand and a row's expected
    /// side the call is the built-in's value; at the union's own slot, and
    /// as the payload of the case spelled <c>Seat.Instant(…)</c>, it fills
    /// the case.
    /// </summary>
    [Theory]
    [MemberData(nameof(Constructors))]
    public void ABuiltInsConstructorCall_IsItsOwnValue_BesideAUnionListingIt(string type, string value)
    {
        Assert.Equal([], Errors(Module(type, value)));
    }

    /// <summary>
    /// The same with two unions that list the built-in, and with the union
    /// declared after the function: no union in view decides the call.
    /// </summary>
    [Fact]
    public void ABuiltInsConstructorCall_IsItsOwnValue_BesideTwoUnionsListingIt()
    {
        Assert.Equal([], Errors("""
            module Tc.Names

            pure Make(): Instant
              verify "make" {
                () == Instant("2026-01-01T00:00:00Z")
              }
            {
              return Instant("2026-01-01T00:00:00Z");
            }

            union Seat(Instant) {
              Idle
            }

            union Stamp(Instant, Date) {
              Unset
            }
            """));
    }

    /// <summary>
    /// A bare name of a type case at its union's slot still enters the case,
    /// and a slot of another union that does not list it is still refused
    /// with the value's own type named.
    /// </summary>
    [Fact]
    public void AConstructorCall_AtASlotOfAnotherUnion_IsRefusedAsTheBuiltIn()
    {
        var errors = Errors("""
            module Tc.Names

            union Seat(Instant) {
              Idle
            }

            union Day(Date) {
              Unset
            }

            pure Wrong(): Day
              verify "wrong" {
                () == Day.Unset
              }
            {
              return Instant("2026-01-01T00:00:00Z");
            }
            """);

        var error = Assert.Single(errors);
        Assert.StartsWith("TRULIC2147 16:10 A value of type `Instant` cannot fill the `Day` slot", error, StringComparison.Ordinal);
    }
}
