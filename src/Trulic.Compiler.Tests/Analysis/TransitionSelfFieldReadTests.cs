using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>self.Field</c> reads the host's field <c>Field</c>, as the emitted code reads it. The analysis reads the written
/// <c>self.Field</c> as that field, and keeps what a presence test narrows it to.
/// </summary>
public class TransitionSelfFieldReadTests
{
    [Theory]
    [InlineData("self.F != None ? self.F.Value : 0")]
    [InlineData("F != None ? self.F.Value : 0")]
    [InlineData("self.F.Value", 26)]
    [InlineData("self.G != None ? self.F.Value : 0", 43)]
    public void ExplicitOptionReadRequiresAGuardForTheSameField(string value, int column = 0)
    {
        var errors = Errors($$"""
            module Test.Presence
            union Light { Off, On(N: Integer) }
            shape Lamp {
              State: Light
              F: Option<Integer>
              G: Option<Integer>
              transitions on State {
                Go: Off => On({{value}})
              }
            }
            """);
        if (column == 0)
            Assert.Empty(errors);
        else
        {
            var error = Assert.Single(errors);
            Assert.Equal(("TRULIC2186", 8, column), (error.Code, error.Location.Line, error.Location.Column));
            Assert.Contains("self.F.Value", error.Message);
        }
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    /// <summary>
    /// A <c>self.F</c> a presence test narrows holds the option's value, so it fills an <c>Integer</c> payload.
    /// </summary>
    [Fact]
    public void ASelfFieldAPresenceTestNarrows_FillsAPayloadSlot()
    {
        Assert.Empty(Errors("""
            module Test.Reads
            union State {
              Open
              Closed(N: Integer)
            }
            shape Host {
              S: State
              F: Option<Integer>
              transitions on S {
                Go: Open => Closed(self.F != None ? self.F : 0)
                verify "present" {
                  Go(Host { S: State.Open, F: Some(7) }) is { S: State.Closed(7) }
                  Go(Host { S: State.Open, F: None }) is { S: State.Closed(0) }
                }
              }
            }
            """));
    }

    /// <summary>
    /// A <c>self.F</c> a presence test narrows holds the option's value, so it fills an <c>Integer</c> field a
    /// <c>with</c> updates.
    /// </summary>
    [Fact]
    public void ASelfFieldAPresenceTestNarrows_FillsAWithSlot()
    {
        Assert.Empty(Errors("""
            module Test.Reads
            union State {
              Open
              Closed
            }
            shape Host {
              S: State
              F: Option<Integer>
              N: Integer
              transitions on S {
                Go: Open => Closed with { N: self.F != None ? self.F : 0 }
                verify "present" {
                  Go(Host { S: State.Open, F: Some(7), N: 0 }) is { N: 7 }
                  Go(Host { S: State.Open, F: None, N: 1 }) is { N: 0 }
                }
              }
            }
            """));
    }
}
