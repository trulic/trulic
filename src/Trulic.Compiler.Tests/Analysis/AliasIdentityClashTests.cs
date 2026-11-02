using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An alias's checks and its chain are read off the type a name binds to,
/// never off a name this module also declares (Codex round 3 on #1286). An
/// imported <c>Top: Mid</c> widens to its own module's <c>Mid</c>, and from
/// there to its <c>Base</c>, beside a local <c>Mid</c> of another chain; an
/// imported union's type case <c>Years</c> is its module's positive
/// <c>Years</c>, beside a local <c>Years</c> that admits zero. Read by name,
/// each took the local declaration: a legal widening was refused as a mix of
/// distinct aliases, and a divisor the case's own check keeps nonzero was
/// refused as one that may be zero.
/// </summary>
public class AliasIdentityClashTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string lib, string app) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(lib), TrulicParser.Parse(app)]).Diagnostics;

    private const string ChainLib = """
        module Ch.Lib

        type Base: Integer
          check value > 0 rejects NotPositive

        type Mid: Base
          check value < 100 rejects TooBig

        type Top: Mid
          check value < 50 rejects TooHigh

        pure Take(b: Base): Integer
          verify "takes" {
            (1) == 1
          }
        {
          return b;
        }
        """;

    private const string ChainApp = """
        module Ch.App

        import Ch.Lib { Base, Take, Top }

        type Mid: Integer
          check value > 7 rejects Small

        pure Pass(t: Top): Integer
          verify "passes" {
            (1) == 1
          }
        {
          return Take(t);
        }

        pure Same(t: Top, b: Base): Boolean
          verify "compares" {
            (1, 1) == true
          }
        {
          return t == b;
        }
        """;

    [Fact]
    public void AnImportedAliasChain_IsWalkedThroughItsOwnModulesLinks()
    {
        var mixing = Analyze(ChainLib, ChainApp)
            .Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing)
            .ToList();
        Assert.Empty(mixing);
    }

    [Fact]
    public void ASiblingOfTheLocalName_IsStillADistinctAlias()
    {
        // The control: the local `Mid` is no link of `Top`'s chain.
        var app = ChainApp.Replace(
            "pure Pass(t: Top): Integer",
            "pure Local(m: Mid): Integer\n  verify \"locals\" {\n    (8) == 8\n  }\n{\n  return Take(m);\n}\n\npure Pass(t: Top): Integer",
            StringComparison.Ordinal);
        var line = Array.FindIndex(app.ReplaceLineEndings("\n").Split('\n'), l => l.Contains("return Take(m);", StringComparison.Ordinal)) + 1;
        Assert.Contains(Analyze(ChainLib, app),
            d => d.Severity == DiagnosticSeverity.Error && d.Location.Line == line);
    }

    private const string CaseLib = """
        module Dv.Lib

        type Years: Integer
          check value > 0 rejects NotPositive

        union Pick(Years) {
          Empty
        }
        """;

    private const string CaseApp = """
        module Dv.App

        import Dv.Lib { Pick }

        type Years: Integer
          check value >= 0 rejects Negative

        shape Meter {
          N: Decimal

          transitions {
            init { N: 0.0 }
            Pick {
              Years y: _ => with { N: 100 / y }
              Empty: _ => unchanged
            }

            verify "meter" {
              [Pick.Empty] is { N: 0.0 }
              [4] is { N: 25.0 }
            }
          }
        }
        """;

    [Fact]
    public void ADivisorAnImportedTypeCaseBinds_ReadsThatCasesChecks()
    {
        var unguarded = Analyze(CaseLib, CaseApp)
            .Where(d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded)
            .ToList();
        Assert.Empty(unguarded);
    }
}
