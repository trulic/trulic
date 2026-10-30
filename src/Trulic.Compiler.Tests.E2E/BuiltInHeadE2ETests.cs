using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A compile-time constructor lowers only where its head IS the built-in
/// (#706, #976). <c>Analysis.Binding.BuiltInHeadedQualifiedNames</c> answers
/// that per site, and the analysis and the emitter both read it. Each program
/// runs its verify rows, because a head read wrongly still compiles: the
/// emitted value is only wrong.
/// </summary>
public sealed class BuiltInHeadE2ETests
{
    /// <summary>
    /// A parameter or a lambda parameter named <c>Bytes</c> is a value, so
    /// <c>Bytes.Empty</c> reads its field and is not the empty byte string.
    /// </summary>
    [Fact]
    public void AValueNamedBytes_ReadsItsOwnField()
    {
        AssertEveryRowPasses(2, """
            module Test.ValueHead

            shape Blob {
              Empty: Bytes
            }

            pure Field(bytes: Blob): Bytes
              verify "reads the field" {
                (Blob { Empty: Bytes.FromHex("00ff") }) == Bytes.FromHex("00ff")
              }
            {
              return bytes.Empty;
            }

            pure Fields(xs: List<Blob>): List<Bytes>
              verify "reads each field" {
                ([Blob { Empty: Bytes.FromHex("00ff") }]) == [Bytes.FromHex("00ff")]
              }
            {
              return xs.map(bytes => bytes.Empty);
            }
            """);
    }

    /// <summary>
    /// A value whose declared type is the built-in keeps the static reading
    /// (Color Color), so <c>Uuid.Empty</c> is the empty identifier and not a
    /// static member read through the parameter.
    /// </summary>
    [Fact]
    public void AValueOfTheBuiltInTypeNamedLikeIt_KeepsTheStaticReading()
    {
        AssertEveryRowPasses(2, """
            module Test.ColorColor

            pure Keep(bytes: Bytes): Bytes
              verify "the empty byte string" {
                (Bytes.FromHex("00ff")) == Bytes.Empty
              }
            {
              return Bytes.Empty;
            }

            pure Blank(uuid: Uuid): Uuid
              verify "the empty identifier" {
                (Uuid("6f9619ff-8b86-d011-b42d-00cf4fc964ff")) == Uuid.Empty
              }
            {
              return Uuid.Empty;
            }
            """);
    }

    /// <summary>
    /// An import spelled like a built-in owns a call to a function it
    /// declares, so a computed argument is legal and the function runs.
    /// </summary>
    [Fact]
    public void AnImportNamedLikeABuiltIn_OwnsItsFunctions()
    {
        AssertEveryRowPasses(2, """
            module Test.Importer

            import Test.Hex as Bytes
            import Test.Zones as Zone

            pure Size(s: String): Integer
              verify "calls the imported function" {
                ("abcd") == 4
              }
            {
              return Bytes.FromHex(s);
            }

            pure Label(s: String): String
              verify "calls the imported function" {
                ("UTC") == "zone UTC"
              }
            {
              return Zone.Named(s);
            }
            """,
            """
            module Test.Hex

            pure FromHex(s: String): Integer
              verify "the length" {
                ("ab") == 2
              }
            {
              return s.Length;
            }
            """,
            """
            module Test.Zones

            pure Named(s: String): String
              verify "a label" {
                ("x") == "zone x"
              }
            {
              return "zone " + s;
            }
            """);
    }

    /// <summary>
    /// The binder types a call an import function owns as that function's
    /// result, also when the function rejects. The built-in reading would make
    /// <c>n * 2</c> a <c>Bytes * Integer</c> and refuse the program with
    /// TRULIC2117.
    /// </summary>
    [Fact]
    public void ARejectingImportFunction_IsTypedAsItsOwnResult()
    {
        AssertEveryRowPasses(1, """
            module Test.Strict

            import Test.StrictHex as Bytes

            pure Twice(s: String): Integer
              rejects HexError
              verify "doubles the length" {
                ("abcd") == 8
              }
            {
              let n = Bytes.FromHex(s);
              return n * 2;
            }
            """,
            """
            module Test.StrictHex

            error HexError {
              Odd(Why: String)
            }

            pure FromHex(s: String): Integer
              rejects HexError
              verify "the length" {
                ("ab") == 2
                ("abc") rejects HexError.Odd
              }
            {
              if (s == "abc") {
                reject HexError.Odd("odd");
              }
              return s.Length;
            }
            """);
    }

    /// <summary>
    /// A <c>Zone</c> value named <c>Zone</c> keeps the static reading, so the
    /// constructors run as the built-in.
    /// </summary>
    [Fact]
    public void AZoneValueNamedZone_KeepsTheStaticReading()
    {
        AssertEveryRowPasses(2, """
            module Test.ZoneColor

            pure Utc(zone: Zone): String
              verify "the UTC zone" {
                (Zone.Of("Europe/Stockholm")) == "UTC"
              }
            {
              return Zone.Utc.Text;
            }

            pure Named(zone: Zone): Zone
              verify "the named zone" {
                (Zone.Utc) == Zone.Of("Europe/Stockholm")
              }
            {
              return Zone.Of("Europe/Stockholm");
            }
            """);
    }

    /// <summary>
    /// Runs every verify row of the FIRST module and asserts the exact row
    /// count, so a row that is not emitted cannot pass by absence.
    /// </summary>
    internal static void AssertEveryRowPasses(int rows, string main, params string[] imports)
    {
        var parsed = new[] { main }.Concat(imports).Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(parsed).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Semantic analysis reported errors:\n" + string.Join("\n", errors));

        var emitted = parsed.SelectMany(module => CSharpEmitter.Emit(module, parsed))
            .Concat(ManifestEmitter.Emit(parsed[0], parsed))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "BuiltInHead_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "the emitted C# does not compile");

        var entries = EmittedManifest.EntriesIn(System.Reflection.Assembly.Load(peStream.ToArray()));
        Assert.Equal(rows, entries.Count);
        foreach (var entry in entries)
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.True(context.Outcome == VerifyOutcome.Pass,
                $"'{entry.Name}': {context.Outcome}, actual {context.Actual}, expected {context.Expected}");
        }
    }
}
