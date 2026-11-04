using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The axes are hand-kept regression cases, not a derived language inventory.
/// A new call form or expression position needs an explicit addition to <see cref="Cells"/>.
/// </summary>
public class TransitionCapabilityThreadingTests
{
    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void Transition_PreservesHostCapabilitiesOnSuccessAndRejection(string host)
    {
        var source = $$"""
            module App
            union Status {
              Draft
              Live(At: Instant)
            }
            error GoError { Bad(At: Instant) }
            contextual Stamp(item: Item): Instant using [Moment]
              verify "stamp" { (Item.Start, Moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
            { return Moment; }
            contextual Identify(n: Integer): Uuid using [CauseId]
              verify "identify" { (1, CauseId: "11111111-1111-1111-1111-111111111111") == "11111111-1111-1111-1111-111111111111" }
            { return CauseId; }
            {{host}} Item {
              {{(host == "entity" ? "Id: Uuid" : "")}}
              Status: Status
              At: Instant
              Cause: Uuid
              transitions on Status {
                using [CauseId, Moment]
                Go(n: Integer) {
                  Draft => Live(self.Stamp())
                    check n > 0 && self.Stamp() == Moment && Identify(n) == CauseId
                      rejects GoError.Bad(self.Stamp())
                    with { At: self.Stamp(), Cause: n.Identify() }
                }
                verify "go" {
                  Go(Item.Start, 1) is { Status: Status.Live }
                  Go(Item.Start, 0) rejects GoError.Bad
                }
              }
              example Start {
                {{(host == "entity" ? "Id: \"11111111-1111-1111-1111-111111111111\"" : "")}}
                Status: Status.Draft
                At: "2026-01-01T00:00:00Z"
                Cause: "11111111-1111-1111-1111-111111111111"
              }
            }
            """;
        var modules = new[] { TrulicParser.Parse(source) };
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create("TransitionRuntime_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, host);
        var assembly = System.Reflection.Assembly.Load(pe.ToArray());
        var start = assembly.GetType("App.Item")!.GetProperty("Start")!.GetValue(null);
        var go = assembly.GetType("App.ItemTransitions")!.GetMethod("Go")!;
        foreach (var moment in new[] { DateTimeOffset.Parse("2030-02-03T04:05:06Z"), DateTimeOffset.Parse("2040-06-07T08:09:10+02:00") })
        foreach (var cause in new[] { Guid.Parse("22222222-2222-2222-2222-222222222222"), Guid.Parse("33333333-3333-3333-3333-333333333333") })
        {
            var accepted = go.Invoke(null, [start, 1L, cause, moment])!;
            Assert.Equal(true, Property(accepted, "IsOk"));
            var item = Property(accepted, "Value");
            Assert.Equal(moment.ToUniversalTime(), Property(item, "At"));
            Assert.Equal(cause, Property(item, "Cause"));
            Assert.Equal(moment.ToUniversalTime(), Property(Property(item, "Status"), "At"));
            var rejected = go.Invoke(null, [start, 0L, cause, moment])!;
            Assert.Equal(false, Property(rejected, "IsOk"));
            Assert.Equal(moment.ToUniversalTime(), Property(Property(Property(rejected, "Error"), "RejectedError"), "At"));
        }
    }

    private static object Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;

    public static TheoryData<string, string, string, string, bool> Cells()
    {
        var cells = new TheoryData<string, string, string, string, bool>();
        foreach (var host in new[] { "shape", "entity" })
        foreach (var position in new[] { "check", "rejection", "target", "update", "all" })
        foreach (var relation in new[] { "held", "missing", "empty" })
        foreach (var spelling in new[] { "bare", "ufcs", "qualified", "self", "trait", "withdrawn-name-trait" })
        foreach (var targetSharesFunctionName in new[] { false, true })
            cells.Add(host, position, relation, spelling, targetSharesFunctionName);
        return cells;
    }

    [Fact]
    public void Grid_HasEveryCombinationOfItsDeclaredAxes() => Assert.Equal(360, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryTransitionPosition_ThreadsOrRefuses(
        string host, string position, string relation, string spelling, bool targetSharesFunctionName)
    {
        var isTrait = spelling is "trait" or "withdrawn-name-trait";
        var traitName = spelling == "withdrawn-name-trait" ? "Money" : "HasN";
        var numberType = spelling == "withdrawn-name-trait" ? "Decimal" : "Integer";
        var call = spelling switch
        {
            "ufcs" => "n.Read()",
            "qualified" => "Lib.Read(n)",
            "self" or "trait" or "withdrawn-name-trait" => "self.Read()",
            _ => "Read(n)",
        };
        var callee = $$"""
            contextual Read({{(spelling == "self" ? "item: Item" : isTrait ? $"item: {traitName}" : $"n: {numberType}")}}): {{numberType}}
              {{(relation == "empty" ? "" : "using [Moment, CauseId]")}}
              verify "reads" { ({{(spelling == "self" || isTrait ? "Item.Start" : "1")}}) == 1 }
            {
              return {{(spelling == "self" || isTrait ? "item.N" : "n")}};
            }
            """;
        var source = $$"""
            module App
            {{(spelling == "qualified" ? "import Lib" : callee)}}

            {{(targetSharesFunctionName ? $"contextual Live(n: {numberType}): {numberType} using [Collation] verify \"live\" {{ (1) == 1 }} {{ return n; }}" : "")}}

            {{(isTrait ? $"trait {traitName} {{ N: {numberType} }}" : "")}}

            union Status {
              Draft
              Live(Value: {{numberType}})
            }
            error GoError { Bad(Value: {{numberType}}) }

            {{host}} Item {{(isTrait ? $": {traitName}" : "")}} {
              {{(host == "entity" ? "Id: Uuid" : "")}}
              N: {{numberType}}
              Status: Status

              transitions on Status {
                {{(relation == "missing" ? "using [Moment]" : "using [CauseId, Moment]")}}
                Go(n: {{numberType}}) {
                  Draft => Live({{(position is "target" or "all" ? call : "n")}})
                    check n > 0 && {{(position is "check" or "all" ? call : "n")}} > 0
                      rejects GoError.Bad({{(position is "rejection" or "all" ? call : "n")}})
                    with { N: {{(position is "update" or "all" ? call : "n")}} }
                }
                verify "go" {
                  Go(Item.Start, 1) is { N: 1 }
                  Go(Item.Start, 0) rejects GoError.Bad
                }
              }
              example Start {
                {{(host == "entity" ? "Id: \"11111111-1111-1111-1111-111111111111\"" : "")}}
                N: 1
                Status: Status.Draft
              }
            }
            """;
        var modules = new[] { source }.Concat(spelling == "qualified" ? ["module Lib\n" + callee] : [])
            .Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).ToArray();
        if (relation == "missing")
        {
            Assert.Equal(position == "all" ? 4 : 1, errors.Length);
            var sourceLines = source.Split('\n');
            var expectedLocations = sourceLines.Select((line, index) =>
                    (Line: index + 1, Column: line.IndexOf(call, StringComparison.Ordinal) + 1))
                .Where(location => location.Column > 0).OrderBy(location => location.Line).ToArray();
            Assert.Equal(expectedLocations,
                errors.Select(error => (error.Location.Line, error.Location.Column)).OrderBy(location => location.Line).ToArray());
            foreach (var error in errors)
            {
                Assert.Equal("TRULIC2119", error.Code);
                Assert.Equal("Transitions on 'Item.Status' call contextual function 'Read', which requires capability 'CauseId'. "
                    + "The block declares `using [Moment]`.", error.Message);
                Assert.Equal("Add 'CauseId' to the `using [...]` clause of 'Item.Status', or call a function that requires no capability.", error.Help);
            }
            return;
        }

        Assert.Empty(errors);
        var emitted = CodeGenPipeline.EmitProject(modules,
            modules.Select(m => m.Name + ".trulic").ToArray(), config: null).ToList();
        var compilation = CSharpCompilation.Create("TransitionCapabilities_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"{host}/{position}/{relation}/{spelling}");
    }
}
