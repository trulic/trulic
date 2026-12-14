using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A fact head written <c>Case(x)</c> where its author meant the whole value is TRULIC2160, and the analysis reads it
/// as <c>Case x</c>: the module's only error is the one that names the spelling, not an arity or member error of the
/// payload reading it no longer means.
/// </summary>
public class RetiredFactHeadTests
{
    private static string Lamp(string events, string facts, string extra = "") => $$"""
        module Test.Lamp

        {{extra}}

        union PowerEvent {
        {{events}}
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Toggle {
              Off => On
              On => Off
            }
            PowerEvent {
        {{facts}}
            }
          }
        }
        """;

    private const string Retired = "A fact's head is a pattern now, so ";

    private static List<string> Errors(string source) =>
    [
        .. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"),
    ];

    [Fact]
    public void AHeadOverACaseOfTwoFields_IsOnlyTheRetiredSpelling()
    {
        Assert.Equal(
            [$"TRULIC2160 22:7 {Retired}`Surge(s)` no longer binds the whole value: `Surge` carries 2 payload fields, which a pattern binds by name. Write `Surge s` to bind it"],
            Errors(Lamp(
                "  Surge(Volts: Integer, Phase: Integer)\n  Restored",
                "      Surge(s): _ => Broken when s.Volts > 3\n      Surge: _ => unchanged\n      Restored: _ => unchanged")));
    }

    [Theory]
    [InlineData("      Surge: _ => unchanged\n      Restored(r): _ => unchanged")]
    [InlineData("      Surge: _ => unchanged\n      Restored(r): [Off, On] => Broken when r == r\n      Restored: _ => unchanged")]
    public void AHeadOverACaseWithNoPayload_IsOnlyTheRetiredSpelling(string facts)
    {
        Assert.Equal(
            [$"TRULIC2160 23:7 {Retired}`Restored(r)` no longer binds the whole value: `Restored` carries no payload for a positional pattern to bind. Write `Restored r` to bind it"],
            Errors(Lamp("  Surge(Volts: Integer)\n  Restored", facts)));
    }

    [Fact]
    public void AHeadWhoseArrowsReadTheCasesOwnField_IsOnlyTheRetiredSpelling()
    {
        Assert.Equal(
            [$"TRULIC2160 24:7 {Retired}`Surge(s)` no longer binds the whole value: a positional pattern binds `Surge`'s payload field, and the arrows read `s` as the whole value. Write `Surge s` to bind it"],
            Errors(Lamp(
                "  Surge(Reading: Reading)\n  Restored",
                "      Surge(s): _ => Broken when s.Reading.Volts > 3\n      Surge: _ => unchanged\n      Restored: _ => unchanged",
                "shape Reading {\n  Volts: Integer\n}")));
    }

    [Fact]
    public void AHeadWhoseArrowsReadOnlyAsTheWholeValueTypes_IsOnlyTheRetiredSpelling()
    {
        Assert.Equal(
            [$"TRULIC2160 22:7 {Retired}`Surge(s)` no longer binds the whole value: a positional pattern binds `Surge`'s payload field, and the arrows read `s` as the whole value. Write `Surge s` to bind it"],
            Errors(Lamp(
                "  Surge(Volts: Integer)\n  Restored",
                "      Surge(s): _ => Broken when s.Volts > 3\n      Surge: _ => unchanged\n      Restored: _ => unchanged")));
    }

    [Fact]
    public void AHeadThatBindsThePayloadField_IsNotRetired()
    {
        Assert.Empty(Errors(Lamp(
            "  Surge(Reading: Reading)\n  Restored",
            "      Surge(s): _ => Broken when s.Volts > 3\n      Surge: _ => unchanged\n      Restored: _ => unchanged",
            "shape Reading {\n  Volts: Integer\n}")));
    }

    [Fact]
    public void AHeadOverATypeCase_IsOnlyTheRetiredSpelling()
    {
        var source = Lamp(
                "  Spike\n  Restored",
                "      Spike(s): _ => Broken when s.Volts > 3\n      Spike: _ => unchanged\n      Calm: _ => unchanged",
                "shape Spike {\n  Volts: Integer\n}")
            .Replace("union PowerEvent {\n  Spike\n  Restored\n}", "union PowerEvent(Spike, Calm)\n\nshape Calm {\n  Level: Integer\n}");
        Assert.Equal(
            [$"TRULIC2160 25:7 {Retired}`Spike(s)` no longer binds the whole value: `Spike` is a type case, which has no positional pattern (bind it whole or by its fields). Write `Spike s` to bind it"],
            Errors(source));
    }
}
