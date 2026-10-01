using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2127 (#968): an alias chain that returns to an alias it has passed is
/// refused at each alias on the cycle, and only there. Each cell pins every
/// diagnostic the program draws, so a cascade from the cycle fails it.
/// </summary>
public class AliasCycleTests
{
    private static string Cycle(string alias, string path) =>
        $"Type alias '{alias}' is part of an alias cycle: {path}. An alias chain must end " +
        "at a type that is not an alias. Change the base type of one alias in the cycle.";

    /// <summary>Every diagnostic, in source order. The message is kept for
    /// TRULIC2127 only; other rules own their own text.</summary>
    private static List<(string? Module, string Code, DiagnosticSeverity Severity, int Line, int Column, string? Message)>
        Diagnostics(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).ModuleDiagnostics
            .Select(m => (m.ModuleName, m.Diagnostic.Code, m.Diagnostic.Severity,
                m.Diagnostic.Location.Line, m.Diagnostic.Location.Column,
                m.Diagnostic.Code == DiagnosticCodes.AliasCycle ? m.Diagnostic.Message : null))
            .OrderBy(d => d.ModuleName, StringComparer.Ordinal)
            .ThenBy(d => d.Line).ThenBy(d => d.Column).ThenBy(d => d.Code, StringComparer.Ordinal)
            .ToList();

    private const DiagnosticSeverity Error = DiagnosticSeverity.Error;
    private const string AliasCycle = DiagnosticCodes.AliasCycle;

    [Fact]
    public void SelfAlias_IsRefusedAtTheAlias()
    {
        var diagnostics = Diagnostics("""
            module Probe.Cycle

            type A: A
            """);

        Assert.Equal([("Probe.Cycle", AliasCycle, Error, 3, 1, Cycle("A", "A → A"))], diagnostics);
    }

    [Fact]
    public void TwoAliasCycle_IsRefusedAtEachAlias()
    {
        var diagnostics = Diagnostics("""
            module Probe.Cycle

            type A: B
            type B: A
            """);

        Assert.Equal(
            [
                ("Probe.Cycle", AliasCycle, Error, 3, 1, Cycle("A", "A → B → A")),
                ("Probe.Cycle", AliasCycle, Error, 4, 1, Cycle("B", "B → A → B")),
            ],
            diagnostics);
    }

    [Fact]
    public void ThreeAliasCycle_IsRefusedAtEachAlias()
    {
        var diagnostics = Diagnostics("""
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
                ("Probe.Cycle", AliasCycle, Error, 3, 1, Cycle("A", "A → B → C → A")),
                ("Probe.Cycle", AliasCycle, Error, 4, 1, Cycle("B", "B → C → A → B")),
                ("Probe.Cycle", AliasCycle, Error, 5, 1, Cycle("C", "C → A → B → C")),
            ],
            diagnostics);
    }

    [Fact]
    public void AliasLeadingIntoACycle_IsNotOnIt()
    {
        // D's chain never ends either, but the fault is the cycle, reported at
        // its members; D names no cycle of its own.
        var diagnostics = Diagnostics("""
            module Probe.Cycle

            type D: A
            type A: B
            type B: A
            """);

        Assert.Equal(
            [
                ("Probe.Cycle", AliasCycle, Error, 4, 1, Cycle("A", "A → B → A")),
                ("Probe.Cycle", AliasCycle, Error, 5, 1, Cycle("B", "B → A → B")),
            ],
            diagnostics);
    }

    [Fact]
    public void CycleAcrossModules_IsRefusedInEachModule()
    {
        // Only an import cycle lets two modules' aliases name each other, so
        // TRULIC2081 fires as well; each rule reports its own fault.
        var diagnostics = Diagnostics(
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
                ("Alpha", DiagnosticCodes.ImportCycle, Error, 3, 1, null),
                ("Alpha", AliasCycle, Error, 5, 1, Cycle("A", "A → B → A")),
                ("Beta", DiagnosticCodes.ImportCycle, Error, 3, 1, null),
                ("Beta", AliasCycle, Error, 5, 1, Cycle("B", "B → A → B")),
            ],
            diagnostics);
    }

    [Fact]
    public void AliasNamedAfterABuiltIn_IsLeftToTheReservedNameRule()
    {
        // `Integer` binds to the alias itself, so the chain is a cycle as
        // bound; TRULIC2003 is the one report for that declaration.
        var diagnostics = Diagnostics("""
            module Probe.Reserved

            type Integer: Integer
            """);

        Assert.Equal(
            [("Probe.Reserved", DiagnosticCodes.DuplicateDeclaration, Error, 3, 1, null)],
            diagnostics);
    }

    [Fact]
    public void DuplicateAlias_IsReported_NotACrash()
    {
        // Two declarations of one alias name crashed ModuleAnalysis.Build with
        // a duplicate dictionary key before any rule reported them.
        var diagnostics = Diagnostics("""
            module Probe.Duplicate

            type B: Integer
            type B: Integer
            """);

        Assert.Equal(
            [("Probe.Duplicate", DiagnosticCodes.DuplicateDeclaration, Error, 4, 1, null)],
            diagnostics);
    }

    [Fact]
    public void DuplicateOfACycleAlias_IsNotOnTheCycle()
    {
        // The name binds to the first declaration, which is on the cycle; the
        // second is a duplicate and TRULIC2003's alone.
        var diagnostics = Diagnostics("""
            module Probe.Duplicate

            type A: A
            type A: Integer
            """);

        Assert.Equal(
            [
                ("Probe.Duplicate", AliasCycle, Error, 3, 1, Cycle("A", "A → A")),
                ("Probe.Duplicate", DiagnosticCodes.DuplicateDeclaration, Error, 4, 1, null),
            ],
            diagnostics);
    }

    [Fact]
    public void AcyclicChains_AreSilent()
    {
        // A three-hop chain, two aliases over one base, and an alias over a
        // shape: every chain ends.
        var diagnostics = Diagnostics("""
            module Probe.Chains

            type Flag: Bit
            type Bit: Toggle
            type Toggle: Boolean
            type Low: Integer
            type High: Integer
            shape Point { X: Integer }
            type Origin: Point
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AcyclicChain_ResolvesEveryHopAtTheSharedOwner()
    {
        var module = TrulicParser.Parse("""
            module Probe.Chains

            type Flag: Bit
            type Bit: Toggle
            type Toggle: Boolean
            """);
        var analysis = ModuleAnalysis.Build(module);
        var head = Assert.IsType<BoundType>(analysis.BindType(TypeRef.Simple("Flag")));

        var resolved = Assert.IsType<ResolvedBoundType>(analysis.ResolveBaseType(head));

        Assert.Equal(
            ["Flag", "Bit", "Toggle", "Boolean"],
            resolved.AliasPath.Select(type => type.Type.Name).ToArray());
        Assert.Equal("Boolean", resolved.Base.Type.Name);
    }
}
