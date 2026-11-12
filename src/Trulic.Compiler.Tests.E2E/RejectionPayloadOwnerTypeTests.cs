using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A payload field's type is the one its error's module declares. A module
/// that imports the error and declares its own <c>shape Point</c> means its
/// own type by <c>Point</c>, so <c>E.Bad(Point { … })</c> there is a value of
/// another declared type at the field (TRULIC2147), at every position that
/// writes a rejection payload, positional or braced. Before, analysis passed
/// it and the host refused the emitted conversion (TRULIC0001). The owner's
/// spelling, <c>Lib.Point { … }</c>, builds the field's type and runs.
/// <para>
/// The positions, forms and spellings are hand-kept, not derived: a rejection
/// position the language adds is not crossed until a row names it.
/// </para>
/// </summary>
public sealed class RejectionPayloadOwnerTypeTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-payload-owner-" + Guid.NewGuid().ToString("N"));

    public RejectionPayloadOwnerTypeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Lib = """
        module Probe.Lib

        shape Point { X: Integer }
        error E { Blocked, Bad(Place: Point) }
        """;

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var position in new[] { "check", "reject", "row", "arrow check", "otherwise" })
            foreach (var form in new[] { "positional", "braced" })
                foreach (var spelling in new[] { "Point", "Lib.Point" })
                    cells.Add(position, form, spelling);
        return cells;
    }

    /// <summary>The axes are what the class says they are.</summary>
    [Fact]
    public void TheGrid_HasItsDeclaredSize() => Assert.Equal(5 * 2 * 2, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void APayloadField_TakesItsOwnersType(string position, string form, string spelling)
    {
        var value = $"{spelling} {{ X: 7 }}";
        var payload = form == "positional" ? $"E.Bad({value})" : $"E.Bad {{ Place: {value} }}";
        var use = Use(position, payload);
        if (spelling == "Point")
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib), TrulicParser.Parse(use)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            var error = Assert.Single(errors);
            Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
            Assert.StartsWith(
                "A value of type `Probe.Use.Point` cannot fill the `Probe.Lib.Point` slot required here by ",
                error.Message, StringComparison.Ordinal);
            // The value under test is the last one written: a row's check
            // spells the owner's type before it.
            var at = use.LastIndexOf(value, StringComparison.Ordinal);
            Assert.Equal(
                (use[..at].Count(c => c == '\n') + 1, at - use.LastIndexOf('\n', at)),
                (error.Location.Line, error.Location.Column));
            return;
        }

        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), Lib);
        File.WriteAllText(Path.Combine(_root, "Use.trulic"), use);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.NotEmpty(run.Results);
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    /// <summary>The using module, with <paramref name="payload"/> written at
    /// one position. The other positions spell the owner's type.</summary>
    private static string Use(string position, string payload)
    {
        const string head = "module Probe.Use\n\nimport Probe.Lib { E }\n\nshape Point { X: Integer }\n\n";
        // A row compares the payload, so the check it expects builds the same.
        var owned = position == "row" ? "E.Bad(Lib.Point { X: 7 })" : "E.Bad(Lib.Point { X: 200 })";
        return position switch
        {
            "check" or "row" =>
                head
                + "pure Outer(n: Integer): Integer\n"
                + "  rejects E\n"
                + "  check n >= 0 rejects E.Blocked\n"
                + $"  check n <= 100 rejects {(position == "check" ? payload : owned)}\n"
                + "  verify \"outer\" {\n"
                + "    (-1) rejects E.Blocked\n"
                + "    (0) == 0\n"
                + "    (100) == 100\n"
                + $"    (101) rejects {(position == "row" ? payload : "E.Bad")}\n"
                + "  }\n"
                + "{ return n; }\n",
            "reject" =>
                head
                + "pure Outer(n: Integer): Integer\n"
                + "  rejects E\n"
                + "  check n >= 0 rejects E.Blocked\n"
                + "  verify \"outer\" {\n"
                + "    (-1) rejects E.Blocked\n"
                + "    (0) == 0\n"
                + "    (100) == 100\n"
                + "    (101) rejects E.Bad\n"
                + "  }\n"
                + "{\n"
                + "  if (n > 100) {\n"
                + $"    reject {payload};\n"
                + "  }\n"
                + "  return n;\n"
                + "}\n",
            _ =>
                head
                + "union Status {\n"
                + "  Open\n"
                + "  Paid\n"
                + "\n"
                + "  transitions {\n"
                + "    init Open\n"
                + (position == "arrow check"
                    ? "    Go(n: Integer): Open => Paid\n"
                      + $"      check n > 0 rejects {payload}\n"
                    : "    Go(n: Integer) {\n"
                      + "      Open => Paid when n > 0\n"
                      + $"      otherwise rejects {payload}\n"
                      + "    }\n")
                + "\n"
                + "    verify \"go\" {\n"
                + "      Go(Open, 1) == Paid\n"
                + "      Go(Open, 0) rejects E.Bad\n"
                + "    }\n"
                + "  }\n"
                + "}\n",
        };
    }
}
