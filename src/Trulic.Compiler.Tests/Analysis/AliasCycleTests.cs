using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2127 (#968): an alias chain that returns to an alias it has passed is
/// refused at each alias on the cycle, and only there.
/// </summary>
public class AliasCycleTests
{
    private static string Message(string alias, string path) =>
        $"Type alias '{alias}' is part of an alias cycle: {path}. An alias chain must end " +
        "at a type that is not an alias. Change the base type of one alias in the cycle.";

    private static List<(string? Module, int Line, string Message)> Cycles(params string[] sources)
    {
        var result = SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList());
        var cycles = result.ModuleDiagnostics
            .Where(m => m.Diagnostic.Code == DiagnosticCodes.AliasCycle)
            .ToList();
        Assert.All(cycles, m => Assert.Equal(DiagnosticSeverity.Error, m.Diagnostic.Severity));
        return cycles
            .Select(m => (m.ModuleName, m.Diagnostic.Location.Line, m.Diagnostic.Message))
            .ToList();
    }

    [Fact]
    public void SelfAlias_IsRefusedAtTheAlias()
    {
        var cycles = Cycles("""
            module Probe.Cycle

            type A: A
            """);

        Assert.Equal([("Probe.Cycle", 3, Message("A", "A → A"))], cycles);
    }

    [Fact]
    public void TwoAliasCycle_IsRefusedAtEachAlias()
    {
        var cycles = Cycles("""
            module Probe.Cycle

            type A: B
            type B: A
            """);

        Assert.Equal(
            [
                ("Probe.Cycle", 3, Message("A", "A → B → A")),
                ("Probe.Cycle", 4, Message("B", "B → A → B")),
            ],
            cycles);
    }

    [Fact]
    public void ThreeAliasCycle_IsRefusedAtEachAlias()
    {
        var cycles = Cycles("""
            module Probe.Cycle

            type A: B
            type B: C
            type C: A

            pure Id(n: A): A
              verify "id" {
                (1) == 1
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            [
                ("Probe.Cycle", 3, Message("A", "A → B → C → A")),
                ("Probe.Cycle", 4, Message("B", "B → C → A → B")),
                ("Probe.Cycle", 5, Message("C", "C → A → B → C")),
            ],
            cycles);
    }

    [Fact]
    public void AliasLeadingIntoACycle_IsNotOnIt()
    {
        // D's chain never ends either, but the fault is the cycle, reported at
        // its members; D names no cycle of its own.
        var cycles = Cycles("""
            module Probe.Cycle

            type D: A
            type A: B
            type B: A
            """);

        Assert.Equal(
            [
                ("Probe.Cycle", 4, Message("A", "A → B → A")),
                ("Probe.Cycle", 5, Message("B", "B → A → B")),
            ],
            cycles);
    }

    [Fact]
    public void CycleAcrossModules_IsRefusedInEachModule()
    {
        // Only an import cycle lets two modules' aliases name each other, so
        // TRULIC2081 fires as well; each rule reports its own fault.
        var cycles = Cycles(
            """
            module Alpha

            import Beta

            type A: B
            """,
            """
            module Beta

            import Alpha

            type B: A
            """);

        Assert.Equal(
            [
                ("Alpha", 5, Message("A", "A → B → A")),
                ("Beta", 5, Message("B", "B → A → B")),
            ],
            cycles);
    }

    [Fact]
    public void AliasNamedAfterABuiltIn_IsLeftToTheReservedNameRule()
    {
        // `Integer` binds to the alias itself, so the chain is a cycle as
        // bound; TRULIC2003 is the one report for that declaration.
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe.Reserved

            type Integer: Integer
            """)]);

        Assert.Equal(
            [DiagnosticCodes.DuplicateDeclaration],
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).ToArray());
    }

    [Fact]
    public void AcyclicChains_AreSilent()
    {
        // A three-hop chain, two aliases over one base, and an alias over a
        // shape: every chain ends.
        var cycles = Cycles("""
            module Probe.Chains

            type Flag: Bit
            type Bit: Toggle
            type Toggle: Boolean
            type Low: Integer
            type High: Integer
            shape Point { X: Integer }
            type Origin: Point
            """);

        Assert.Empty(cycles);
    }
}
