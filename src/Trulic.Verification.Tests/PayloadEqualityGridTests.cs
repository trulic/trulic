using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A verify expectation that supplies a value must pin the value the code
/// produced, at every depth that value can carry a <c>Bytes</c> (#589).
///
/// <para>The grid crosses the payload's VALUE SHAPE with the module that
/// DECLARES it. Both axes are derived from the axis values below, so a new
/// shape crosses every module position automatically. Clean is the default:
/// each cell asserts the matching row Verifies and the differing row Fails.
/// A cell that cannot hold that is listed in <see cref="KnownExceptions"/>
/// against the issue that explains it.</para>
/// </summary>
public class PayloadEqualityGridTests : IDisposable
{
    private readonly string _tempDir;

    public PayloadEqualityGridTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-payload-grid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// One value shape a payload field can take. <paramref name="Declarations"/>
    /// are the type declarations the shape needs; <paramref name="Same"/> and
    /// <paramref name="Other"/> are two values of it that must not be equal.
    /// </summary>
    public sealed record Shape(
        string Key, string Declarations, string Type, string Same, string Other);

    /// <summary>Where the payload's type is DECLARED, relative to the module
    /// writing the verify row.</summary>
    public enum Where { Local, Imported, ThirdModule }

    public static readonly IReadOnlyList<Shape> Shapes =
    [
        new("scalar-string", "", "String", "\"a\"", "\"b\""),
        new("scalar-integer", "", "Integer", "1", "2"),
        new("bytes", "", "Bytes", Hex("00ff"), Hex("01")),
        new("alias1-bytes", "type Digest: Bytes", "Digest", Hex("00ff"), Hex("01")),
        new("alias2-bytes", "type Raw: Bytes\ntype Digest: Raw", "Digest", Hex("00ff"), Hex("01")),
        new("alias1-string", "type Code: String", "Code", "\"a\"", "\"b\""),
        new("shape-bytes", "shape Blob {\n  Content: Bytes\n}", "Blob",
            $"Blob {{ Content: {Hex("00ff")} }}", $"Blob {{ Content: {Hex("01")} }}"),
        new("shape-scalar", "shape Label {\n  Text: String\n}", "Label",
            "Label { Text: \"a\" }", "Label { Text: \"b\" }"),
        new("union-bytes", "union U {\n  A(D: Bytes)\n  B\n}", "U",
            $"U.A({Hex("00ff")})", $"U.A({Hex("01")})"),
        new("list-string", "", "List<String>", "[\"a\"]", "[\"b\"]"),
        new("list-bytes", "", "List<Bytes>",
            $"[{Hex("00ff")}, {Hex("aa")}]", $"[{Hex("01")}, {Hex("aa")}]"),
        new("shape-list-bytes", "shape Bundle {\n  Parts: List<Bytes>\n}", "Bundle",
            $"Bundle {{ Parts: [{Hex("00ff")}] }}", $"Bundle {{ Parts: [{Hex("01")}] }}"),
        new("option-bytes", "", "Option<Bytes>", $"Some({Hex("00ff")})", $"Some({Hex("01")})"),
    ];

    /// <summary>A <c>Bytes</c> value. The list-literal spelling
    /// (<c>[0x00, 0xff]</c>) is target-typed in a field or example position but
    /// not in a call argument, where it stays a <c>List&lt;Integer&gt;</c> and
    /// emits C# that does not compile — classified in
    /// <c>probes/722-byte-list-literal-argument/</c>, so this grid uses the
    /// spelling that works rather than measuring that defect here.</summary>
    private static string Hex(string hex) => $"Bytes.FromHex(\"{hex}\")";

    /// <summary>The types <paramref name="declarations"/> declares, so a cell
    /// can tell whether its VALUE names one — which decides if the consuming
    /// module needs a direct import of the declaring module.</summary>
    private static IEnumerable<string> DeclaredNames(string declarations) =>
        declarations
            .Split('\n')
            .Select(line => line.Split(' '))
            .Where(parts => parts.Length >= 2
                && parts[0] is "type" or "shape" or "union" or "entity")
            .Select(parts => parts[1].TrimEnd(':', '{', ' '));

    /// <summary>A cell is expressible when the payload's type can actually sit
    /// where the axis says. A built-in type declares nothing, so no module can
    /// be its declaring module — those cells are dropped, and
    /// <see cref="TheDroppedCells_AreExactlyTheBuiltInTypes"/> pins which.</summary>
    private static bool Expressible(Shape shape, Where where) =>
        where == Where.Local || shape.Declarations.Length > 0;

    public static TheoryData<string, Where> Cells()
    {
        var data = new TheoryData<string, Where>();
        foreach (var shape in Shapes)
            foreach (var where in Enum.GetValues<Where>())
                if (Expressible(shape, where))
                    data.Add(shape.Key, where);
        return data;
    }

    [Fact]
    public void TheDroppedCells_AreExactlyTheBuiltInTypes()
    {
        var dropped = Shapes
            .SelectMany(s => Enum.GetValues<Where>().Select(w => (s, w)))
            .Where(cell => !Expressible(cell.s, cell.w))
            .Select(cell => $"{cell.s.Key}/{cell.w}")
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                "bytes/Imported", "bytes/ThirdModule",
                "list-bytes/Imported", "list-bytes/ThirdModule",
                "list-string/Imported", "list-string/ThirdModule",
                "option-bytes/Imported", "option-bytes/ThirdModule",
                "scalar-integer/Imported", "scalar-integer/ThirdModule",
                "scalar-string/Imported", "scalar-string/ThirdModule",
            ],
            dropped);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void APayloadPinsItsValue(string shapeKey, Where where)
    {
        var shape = Shapes.Single(s => s.Key == shapeKey);
        WriteCell(shape, where);

        var run = VerifyRunner.Run(_tempDir);

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.Equal(VerificationState.Verified, SingleRow(run, "the same value").State);
        Assert.Equal(VerificationState.Failed, SingleRow(run, "a different value").State);
    }

    private void WriteCell(Shape shape, Where where)
    {
        var declarations = shape.Declarations;
        var errorDecl = $"error E {{\n  Bad(P: {shape.Type})\n}}";

        switch (where)
        {
            case Where.Local:
                WriteSource("app.trulic", $"""
                    module Test.App

                    {declarations}

                    {errorDecl}

                    {Function(shape)}
                    """);
                break;

            case Where.Imported:
                WriteSource("lib.trulic", $"""
                    module Test.Lib

                    {declarations}

                    {errorDecl}
                    """);
                WriteSource("app.trulic", $"""
                    module Test.App

                    import Test.Lib

                    {Function(shape)}
                    """);
                break;

            case Where.ThirdModule:
                // The consuming module imports the DECLARING module only when
                // its value names the type. An alias payload is written as a
                // base-typed value, so the app needs no import of Test.Types —
                // and a verdict that changes when one is added would say the
                // field's type resolved in the reader's scope, not its own.
                var namesType = DeclaredNames(declarations)
                    .Any(n => shape.Same.Contains(n, StringComparison.Ordinal));
                WriteSource("types.trulic", $"""
                    module Test.Types

                    {declarations}
                    """);
                WriteSource("lib.trulic", $"""
                    module Test.Lib

                    import Test.Types

                    {errorDecl}
                    """);
                WriteSource("app.trulic", $"""
                    module Test.App

                    import Test.Lib
                    {(namesType ? "import Test.Types" : "")}

                    {Function(shape)}
                    """);
                break;
        }
    }

    private static string Function(Shape shape) => $$"""
        pure F(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Bad({{shape.Same}})
          verify "the happy path" {
            (5) == 5
          }
          verify "the same value" {
            (-1) rejects E.Bad({{shape.Same}})
          }
          verify "a different value" {
            (-1) rejects E.Bad({{shape.Other}})
          }
        {
          return n;
        }
        """;

    private static VerificationResult SingleRow(VerifyRun run, string nameFragment) =>
        run.Results.Single(r =>
            r.EntryName.Contains(
                nameFragment.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
