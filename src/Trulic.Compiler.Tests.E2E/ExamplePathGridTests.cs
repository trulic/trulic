using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>example</c> builds its record from its fields, so it sets each field
/// whole: a path such as <c>H.P</c> there is <c>TRULIC2010</c> at the path,
/// and an indexed or keyed path does not parse (language reference §5.6).
/// Before the fix a dotted path passed analysis and the emitter wrote it as a
/// C# named argument, which the host refused (TRULIC0001). The grid crosses
/// each path shape with each host kind and each kind of value the path sets.
/// A legal cell is compiled and a row that reads the example runs; a refused
/// cell pins each diagnostic and where it stands.
/// <para>
/// The path shapes, host kinds and value kinds are hand-kept, not derived: a
/// host kind or a kind of value the language adds is not crossed until a row
/// names it. <c>FieldNameGridTests</c> crosses the same rule with every other
/// list of field names that builds a record.
/// </para>
/// </summary>
public sealed class ExamplePathGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-example-path-" + Guid.NewGuid().ToString("N"));

    public ExamplePathGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>The kind of value the path sets: the type of the field
    /// <c>P</c> it ends at, and the value written there.</summary>
    private sealed record ValueKind(string Name, string Type, string Value);

    private static readonly ValueKind[] Values =
    [
        new("scalar", "Integer", "1"),
        new("local record", "Spot", "Spot { X: 1 }"),
        new("imported record", "Point", "Lib.Point { X: 1 }"),
        new("variant", "Status", "Status.Done"),
    ];

    private static readonly string[] Hosts = ["shape", "entity", "generic shape"];

    /// <summary>The paths, each with the outcome the language gives it: the
    /// legal whole field, the dotted paths <c>TRULIC2010</c> refuses at each
    /// path, and the indexed and keyed paths no example parses.</summary>
    private static readonly string[] Paths = ["whole", "nested", "shared prefix", "deep", "indexed", "map key"];

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var path in Paths)
            foreach (var host in Hosts)
                foreach (var value in Values)
                    cells.Add(path, host, value.Name);
        return cells;
    }

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(6, Paths.Length);
        Assert.Equal(3, Hosts.Length);
        Assert.Equal(4, Values.Length);
        Assert.Equal(6 * 3 * 4, Cells().Count);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnExamplePath_IsWholeOrRefusedAtThePath(string path, string host, string valueName)
    {
        var value = Values.Single(v => v.Name == valueName);
        var source = Module(path, host, value);

        if (path is "indexed" or "map key")
        {
            // The parser's recovery may report the line after the path too;
            // the first error is the path's.
            var (_, parse) = TrulicParser.TryParse(source);
            Assert.All(parse, d => Assert.Equal(DiagnosticCodes.UnexpectedToken, d.Code));
            var error = parse.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).First();
            Assert.Equal("expected `:` between the field name and its value, found `[`", error.Message);
            var marker = path == "indexed" ? "    Items[" : "    ByName[";
            Assert.Equal(LocationOf(source, marker, marker.Length - 1), (error.Location.Line, error.Location.Column));
            return;
        }

        if (path != "whole")
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            string[] written = path switch
            {
                "nested" => ["H.P"],
                "shared prefix" => ["H.P", "H.Q"],
                _ => ["O.H.P"],
            };
            Assert.Equal(written.Length, errors.Count);
            foreach (var (error, spelled) in errors.OrderBy(e => e.Location.Line).Zip(written))
            {
                Assert.Equal(DiagnosticCodes.InvalidFieldAccess, error.Code);
                Assert.Equal(
                    $"Example 'Ex' sets '{spelled}', a path; it builds the record, so it sets each field whole.",
                    error.Message);
                Assert.Equal(LocationOf(source, $"    {spelled}: ", 4), (error.Location.Line, error.Location.Column));
                var shortForm = spelled == "O.H.P" ? "O: { H: { P: … } }" : $"H: {{ {spelled[2..]}: … }}";
                Assert.Equal(
                    $"write '{shortForm}' (the short form sets '{spelled[0]}' whole); only a `with` sets a field through a path",
                    error.Help);
            }
            return;
        }

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib);
        File.WriteAllText(Path.Combine(_root, "Paths.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        var row = Assert.Single(run.Results, r => r.EntryName.Contains("Leaf", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, row.State);
    }

    /// <summary>The control for a seed: a whole example read in an
    /// <c>init { … }</c> builds and a row of facts reads it.</summary>
    [Fact]
    public void AnExample_SeedsATransitionsBlock()
    {
        const string source = """
            module Test.PathSeed

            union Ev {
              Added(By: Integer)
            }

            shape Holder {
              P: Integer
              Q: Integer

              example Ex {
                P: 1
                Q: 0
              }
            }

            shape Counter {
              Count: Integer
              H: Holder

              transitions {
                init { Count: 0, H: Holder.Ex }

                Ev {
                  Added evt: _ => with { Count: evt.By }
                }

                verify "seeds from the example" {
                  [
                    Ev.Added(4),
                  ] is { Count: 4, H.P: 1 }
                }
              }
            }
            """;
        File.WriteAllText(Path.Combine(_root, "Seed.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.NotEmpty(run.Results);
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    private const string Lib = """
        module Test.PathLib

        shape Point {
          X: Integer
        }
        """;

    private static string Module(string path, string host, ValueKind value)
    {
        var generic = host == "generic shape";
        var keyword = host == "entity" ? "entity" : "shape";
        var head = generic ? "Box<T>" : "Box";
        var instance = generic ? "Box<Integer>" : "Box";
        var hostFields = (host == "entity" ? "  Id: Integer\n" : "") + (generic ? "  Payload: T\n" : "");
        var hostValues = (host == "entity" ? "    Id: 1\n" : "") + (generic ? "    Payload: 0\n" : "");
        var v = value.Value;
        var h = path switch
        {
            "nested" => $"    H.P: {v}\n",
            "shared prefix" => $"    H.P: {v}\n    H.Q: 0\n",
            _ => $"    H: Holder {{ P: {v}, Q: 0 }}\n",
        };
        var o = path == "deep" ? $"    O.H.P: {v}\n" : $"    O: Outer {{ H: Holder {{ P: {v}, Q: 0 }} }}\n";
        var items = path == "indexed" ? $"    Items[0]: {v}\n" : $"    Items: [{v}]\n";
        var byName = path == "map key"
            ? $"    ByName[\"k\"]: {v}\n"
            : $"    ByName: Map<String, {value.Type}> {{ \"k\": {v} }}\n";
        return "module Test.Paths\n\n"
            + "import Test.PathLib as Lib { Point }\n\n"
            + "shape Spot {\n  X: Integer\n}\n\n"
            + "union Status {\n  Draft\n  Done\n}\n\n"
            + $"shape Holder {{\n  P: {value.Type}\n  Q: Integer\n}}\n\n"
            + "shape Outer {\n  H: Holder\n}\n\n"
            + $"{keyword} {head} {{\n{hostFields}  H: Holder\n  O: Outer\n  Items: List<{value.Type}>\n"
            + $"  ByName: Map<String, {value.Type}>\n\n"
            + $"  example Ex{(generic ? ": Box<Integer>" : "")} {{\n{hostValues}{h}{o}{items}{byName}  }}\n}}\n\n"
            + $"pure Leaf(b: {instance}): {value.Type}\n"
            + $"  verify \"reads the example\" {{\n    (Box.Ex) == {v}\n  }}\n"
            + "{\n  return b.H.P;\n}\n";
    }

    private static (int Line, int Column) LocationOf(string source, string marker, int offset)
    {
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == source.LastIndexOf(marker, StringComparison.Ordinal), $"'{marker}' is written once.");
        at += offset;
        return (source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at));
    }
}
