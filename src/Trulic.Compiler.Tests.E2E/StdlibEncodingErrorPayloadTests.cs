using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Regression locks for #435: <c>Standard.Encoding.FromBase64</c> must report
/// every failure mode with an accurate, contract-shaped payload — never the
/// whole input string in the single-character <c>Character</c> field or a
/// fabricated position. Compiles the real <c>stdlib/Encoding.trulic</c> +
/// <c>Encoding.impl.cs</c> pair (ADR-0005) and invokes the loaded functions,
/// asserting the exact variant and payload values per branch:
/// <list type="bullet">
///   <item><description>invalid alphabet character → <c>InvalidBase64Character(Position, Character)</c>
///   with <c>Character</c> the single offending character at <c>Position</c>;</description></item>
///   <item><description>data length ≡ 1 (mod 4) → <c>InvalidBase64Length(Length)</c>;</description></item>
///   <item><description>wrong '=' count → <c>InvalidBase64Padding(Expected, Actual)</c>.</description></item>
/// </list>
/// The <c>FormatException</c> safety net in the impl is defensively unreachable
/// after these checks (any pure-alphabet input with a valid data length and
/// exact padding decodes); its payload is locked indirectly by the sweep below,
/// which asserts no reachable path ever yields a multi-character
/// <c>Character</c> payload.
/// </summary>
public class StdlibEncodingErrorPayloadTests
{
    private static readonly string StdlibDir = Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static readonly Lazy<Assembly> EncodingAssembly = new(CompileEncodingModule);

    private static Assembly CompileEncodingModule()
    {
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(StdlibDir, "Encoding.trulic")));

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var implText = File.ReadAllText(Path.Combine(StdlibDir, "Encoding.impl.cs"));
        trees.Add(CSharpSyntaxTree.ParseText(implText, path: "Encoding.impl.cs"));

        var compilation = CSharpCompilation.Create(
            "TrulicEncodingPayloadTest_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static MethodInfo GetFunction(string name)
    {
        var type = EncodingAssembly.Value.GetType("Standard.Encoding.EncodingFunctions")
            ?? throw new InvalidOperationException(
                "Type 'Standard.Encoding.EncodingFunctions' not found in emitted assembly");
        return type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                $"Method '{name}' not found on 'Standard.Encoding.EncodingFunctions'");
    }

    /// <summary>Invokes <c>FromBase64</c> and returns the Result object.</summary>
    private static object FromBase64(string text) =>
        GetFunction("FromBase64").Invoke(null, [text])!;

    private static bool IsError(object result) =>
        (bool)result.GetType().GetProperty("IsError")!.GetValue(result)!;

    private static byte[] OkValue(object result)
    {
        Assert.False(IsError(result), "Expected Ok, got Error: " + ErrorOrNull(result));
        return ((Trulic.Runtime.TrulicBytes)result.GetType()
            .GetProperty("Value")!.GetValue(result)!).ToArray();
    }

    private static object ErrorValue(object result)
    {
        Assert.True(IsError(result), "Expected Error, got Ok");
        return result.GetType().GetProperty("Error")!.GetValue(result)!;
    }

    private static object? ErrorOrNull(object result) =>
        IsError(result) ? result.GetType().GetProperty("Error")!.GetValue(result) : null;

    private static T Payload<T>(object error, string property)
    {
        var prop = error.GetType().GetProperty(property)
            ?? throw new InvalidOperationException(
                $"Variant '{error.GetType().Name}' has no '{property}' payload field");
        return (T)Convert.ChangeType(prop.GetValue(error), typeof(T),
            System.Globalization.CultureInfo.InvariantCulture)!;
    }

    // -----------------------------------------------------------------
    // Round-trip success cases: valid input decodes, with or without
    // padding, and re-encodes to the canonical padded form.
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("", "")]
    [InlineData("YWJj", "abc")]      // no padding needed
    [InlineData("YWJjZA==", "abcd")] // canonical padding
    [InlineData("YWJjZA", "abcd")]   // unpadded input accepted
    [InlineData("YWJjZGU=", "abcde")]
    [InlineData("YWJjZGU", "abcde")]
    public void FromBase64_ValidInput_DecodesToExpectedBytes(string input, string expectedText)
    {
        var bytes = OkValue(FromBase64(input));
        Assert.Equal(System.Text.Encoding.ASCII.GetBytes(expectedText), bytes);
    }

    [Theory]
    [InlineData("abc", "YWJj")]
    [InlineData("abcd", "YWJjZA==")]
    public void ToBase64_FromBase64_RoundTrips(string text, string encoded)
    {
        var toBase64 = GetFunction("ToBase64");
        var bytes = System.Text.Encoding.ASCII.GetBytes(text);
        // The public facade of a non-Result extern wraps the value in
        // Result<string, ExternFault>; unwrap it before comparing.
        var encodeResult = toBase64.Invoke(null, [Trulic.Runtime.TrulicBytes.From(bytes)])!;
        Assert.False(IsError(encodeResult));
        Assert.Equal(encoded,
            (string)encodeResult.GetType().GetProperty("Value")!.GetValue(encodeResult)!);
        Assert.Equal(bytes, OkValue(FromBase64(encoded)));
    }

    // -----------------------------------------------------------------
    // Branch 1 — genuine invalid character: Position is the index of the
    // first offending character and Character is that single character.
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("@@", 0, "@")]
    [InlineData("AB@D", 2, "@")]
    [InlineData("AA=A", 2, "=")] // '=' inside the data portion is a character error at its index
    public void FromBase64_InvalidCharacter_ReportsPositionAndSingleCharacter(
        string input, long expectedPosition, string expectedCharacter)
    {
        var error = ErrorValue(FromBase64(input));

        Assert.Equal("InvalidBase64Character", error.GetType().Name);
        Assert.Equal(expectedPosition, Payload<long>(error, "Position"));
        Assert.Equal(expectedCharacter, Payload<string>(error, "Character"));
    }

    // -----------------------------------------------------------------
    // Branch 2 — structurally impossible data length (≡ 1 mod 4): reported
    // as InvalidBase64Length carrying the data length, not as a character
    // error with the whole input string (#435).
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("A", 1)]
    [InlineData("AAAAA", 5)]
    [InlineData("AAAAA==", 5)] // trailing '=' run is not part of the data length
    public void FromBase64_LengthCongruentToOneMod4_ReportsInvalidBase64Length(
        string input, long expectedLength)
    {
        var error = ErrorValue(FromBase64(input));

        Assert.Equal("InvalidBase64Length", error.GetType().Name);
        Assert.Equal(expectedLength, Payload<long>(error, "Length"));
    }

    // -----------------------------------------------------------------
    // Branch 3 — wrong padding count: reported as InvalidBase64Padding
    // carrying the expected vs supplied '=' count, not as a character
    // error with the whole input string (#435).
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("AA=", 2, 1)]    // the issue's example: needs "==", got "="
    [InlineData("AAA==", 1, 2)]  // needs "=", got "=="
    [InlineData("AAAA=", 0, 1)]  // complete quantum, stray '='
    [InlineData("====", 0, 4)]   // no data at all, four stray '='
    public void FromBase64_WrongPaddingCount_ReportsExpectedVsActual(
        string input, long expectedPad, long actualPad)
    {
        var error = ErrorValue(FromBase64(input));

        Assert.Equal("InvalidBase64Padding", error.GetType().Name);
        Assert.Equal(expectedPad, Payload<long>(error, "Expected"));
        Assert.Equal(actualPad, Payload<long>(error, "Actual"));
    }

    // -----------------------------------------------------------------
    // Contract sweep — the InvalidBase64Character payload invariant that
    // #435 was about: whenever FromBase64 reports InvalidBase64Character,
    // Character is exactly one character and it is the character of the
    // input at Position. A regression that stuffs the whole input into
    // Character (or fabricates a position) on any reachable path —
    // including a re-broken FormatException fallback — fails here.
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("@@")]
    [InlineData("AB@D")]
    [InlineData("A")]
    [InlineData("AAAAA")]
    [InlineData("AA=")]
    [InlineData("AAAA=")]
    [InlineData("====")]
    [InlineData("YWJj!")]
    [InlineData("Y WJj")]
    [InlineData("AA==AA==")]
    [InlineData("\n")]
    public void FromBase64_AnyRejectedInput_NeverLeaksWholeInputAsCharacter(string input)
    {
        var result = FromBase64(input);
        Assert.True(IsError(result), $"Sweep input '{input}' unexpectedly decoded");
        var error = ErrorValue(result);

        Assert.Contains(error.GetType().Name,
            new[] { "InvalidBase64Character", "InvalidBase64Length", "InvalidBase64Padding" });

        if (error.GetType().Name == "InvalidBase64Character")
        {
            var position = Payload<long>(error, "Position");
            var character = Payload<string>(error, "Character");

            Assert.Equal(1, character.Length);
            Assert.InRange(position, 0, input.Length - 1);
            Assert.Equal(input[(int)position].ToString(), character);
        }
    }
}
