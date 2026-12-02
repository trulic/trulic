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
/// A bare rejection head (<c>Zero</c>, <c>Neg(a)</c>, <c>Range { … }</c>) in a
/// function's or an extern's check or in a <c>reject</c> takes the one channel
/// of the declared clause that carries the member (language reference §4.2):
/// two channels that carry it are TRULIC2170, none is TRULIC3004, and a call
/// whose name is also a function's is TRULIC2003. The grid crosses each
/// clause shape with both positions and the three forms. A legal cell is
/// compiled and its rows run; a refused cell pins its one diagnostic and where
/// it stands. The transition positions, which refuse every bare form, are
/// <c>BareRejectionMemberTests</c>' analysis grid.
/// <para>
/// The clause shapes, positions and forms are hand-kept, not derived: a clause
/// shape the language adds is not crossed until a row names it, so a channel
/// kind it reads differently would go unjudged here.
/// </para>
/// </summary>
public sealed class BareRejectionHeadGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-bare-head-" + Guid.NewGuid().ToString("N"));

    public BareRejectionHeadGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>One bare form: the member's declaration, the head as written,
    /// and the row that expects it, payload included.</summary>
    private sealed record Form(string Name, string Declaration, string Written, string Row);

    private static readonly Form[] Forms =
    [
        new("Zero", "Zero", "Zero", "Zero"),
        new("Neg", "Neg(At: Integer)", "Neg(a)", "Neg(-1)"),
        new("Range", "Range(Lo: Integer, Hi: Integer)", "Range { Lo: a, Hi: 0 }", "Range { Lo: -1, Hi: 0 }"),
    ];

    private static readonly string[] Shapes =
    [
        "one channel", "first of two", "second of two", "both of two", "both of two, reversed",
        "member clause", "alias and error", "not in clause", "function of the same name",
    ];

    /// <summary>An extern's channel is its <c>Result</c>'s error: one that
    /// carries the member, and one that does not, written bare or under the
    /// other error that declares it.</summary>
    private static readonly string[] ExternShapes = ["extern", "extern, not in channel", "extern, other error"];

    public static TheoryData<string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var shape in Shapes)
            foreach (var position in new[] { "check", "reject" })
                foreach (var form in Forms)
                    cells.Add(shape, position, form.Name);
        foreach (var shape in ExternShapes)
            foreach (var form in Forms)
                cells.Add(shape, "check", form.Name);
        return cells;
    }

    /// <summary>The code a cell is refused with, or null for a legal cell,
    /// whose head is the member of <c>E</c>.</summary>
    private static string? CodeOf(string shape, Form form) => shape switch
    {
        "both of two" or "both of two, reversed" => DiagnosticCodes.AmbiguousRejection,
        "not in clause" or "extern, not in channel" or "extern, other error" => DiagnosticCodes.ClosedRejectionSetViolation,
        "function of the same name" when form.Written.Contains('(') => DiagnosticCodes.DuplicateDeclaration,
        _ => null,
    };

    /// <summary>The axes are what the class says they are: a shape lost from
    /// the table fails here rather than shrinking the grid.</summary>
    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(3, Forms.Length);
        Assert.Equal(9, Shapes.Length);
        Assert.Equal(3, ExternShapes.Length);
        Assert.Equal(9 * 2 * 3 + 3 * 3, Cells().Count);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ABareHead_TakesTheOneChannelThatCarriesIt(string shape, string position, string formName)
    {
        var form = Forms.Single(f => f.Name == formName);
        var (source, impl) = Module(shape, position, form);
        if (CodeOf(shape, form) is { } code)
        {
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            var error = Assert.Single(errors, d => d.Code != DiagnosticCodes.DeadContractMember);
            Assert.Equal(code, error.Code);
            var unusedKinds = shape.StartsWith("both of two", StringComparison.Ordinal) ? 2
                : shape == "function of the same name" ? 1 : 0;
            Assert.Equal(unusedKinds, errors.Count - 1);
            // A bare member outside the closed set is judged at the function,
            // a member of another error at the head; an ambiguous `reject`
            // is reported at the statement.
            var at = shape == "extern, other error"
                ? LocationOf(source, $"check a >= 0 rejects Other.{form.Written}", "check a >= 0 rejects ".Length)
                : code == DiagnosticCodes.ClosedRejectionSetViolation
                ? LocationOf(source, shape.StartsWith("extern", StringComparison.Ordinal) ? "public extern F(" : "pure F(")
                : position == "check"
                    ? LocationOf(source, $"check a >= 0 rejects {form.Written}", "check a >= 0 rejects ".Length)
                    : LocationOf(source, $"reject {form.Written};",
                        code == DiagnosticCodes.DuplicateDeclaration ? "reject ".Length : 0);
            Assert.Equal(at, (error.Location.Line, error.Location.Column));
            return;
        }

        File.WriteAllText(Path.Combine(_root, "Rejection.trulic"), source);
        if (impl is not null)
            File.WriteAllText(Path.Combine(_root, "Rejection.impl.cs"), impl);
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.NotEmpty(run.Results);
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    private static (int Line, int Column) LocationOf(string source, string marker, int offset = 0)
    {
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == source.LastIndexOf(marker, StringComparison.Ordinal), $"'{marker}' is written once.");
        at += offset;
        return (source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at));
    }

    private static (string Source, string? Impl) Module(string shape, string position, Form form)
    {
        var errors = shape switch
        {
            "both of two" or "both of two, reversed" => $"error Late {{\n  {form.Declaration}\n}}",
            "first of two" or "second of two" or "not in clause" => "error Late {\n  Spare\n}",
            // Another error that declares the member: only the clause decides.
            _ => $"error Other {{\n  {form.Declaration}\n}}",
        };
        var clause = shape switch
        {
            "first of two" or "both of two" => "E | Late",
            "second of two" or "both of two, reversed" => "Late | E",
            "member clause" => $"E.{form.Name}",
            "alias and error" => "WireId.OutOfRange | E",
            "not in clause" => "Late",
            _ => "E",
        };
        var (extraCheck, extraRow) = shape switch
        {
            "first of two" or "second of two" or "not in clause" => ("  check a != 5 rejects Late.Spare\n", "    (5) rejects Late.Spare\n"),
            "alias and error" => ("  check a != 7 rejects WireId.OutOfRange\n", "    (7) rejects WireId.OutOfRange\n"),
            _ => ("", ""),
        };
        var declarations = shape switch
        {
            "alias and error" => """
                type WireId: Integer
                  check value >= 0 rejects OutOfRange("a wire id is not negative")
                  verify "w" {
                    (1) == 1
                    (-1) rejects OutOfRange
                  }

                """,
            "function of the same name" => $"pure {form.Name}(x: Integer): Integer\n  verify \"n\" {{\n    (1) == 1\n    (2) == 2\n  }}\n{{ return x; }}\n\n",
            _ => "",
        };
        var check = position == "check" ? $"  check a >= 0 rejects {form.Written}\n" : "";
        var rows = $"  verify \"f\" {{\n    (1) == 1\n    (2) == 2\n    (-1) rejects E.{form.Row}\n{extraRow}  }}\n";

        if (shape.StartsWith("extern", StringComparison.Ordinal))
        {
            // Outside the channel, `E` declares another member, and the
            // check names one only `Other` declares.
            var inChannel = shape == "extern";
            var externCheck = shape == "extern, other error" ? $"  check a >= 0 rejects Other.{form.Written}\n" : check;
            var externRows = inChannel ? rows : "  verify \"f\" {\n    (1) == 1\n    (2) == 2\n  }\n";
            var externSource =
                "extern module Test.Rejection impl \"Rejection.impl.cs\"\n\n"
                + $"error E {{\n  {(inChannel ? form.Declaration : "Keep")}\n}}\n\n{errors}\n\n"
                + $"public extern F(a: Integer): Result<Integer, E>\n{externCheck}{externRows}";
            const string impl = """
                using Trulic.Runtime;
                namespace Test.Rejection;
                public static partial class RejectionFunctions
                {
                    private static partial Result<long, E> F__Impl(long a) => Result.Ok<long, E>(a);
                }
                """;
            return (externSource, impl);
        }

        var body = position == "check"
            ? "{ return a; }\n"
            : $"{{\n  if (a < 0) {{\n    reject {form.Written};\n  }}\n  return a;\n}}\n";
        var source =
            "module Test.Rejection\n\n"
            + $"error E {{\n  {form.Declaration}\n}}\n\n{errors}\n\n{declarations}"
            + $"pure F(a: Integer): Integer\n  rejects {clause}\n{check}{extraCheck}{rows}{body}";
        return (source, null);
    }
}
