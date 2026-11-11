using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One whole number (#1246, ADR-0038). <c>Integer</c> is the only whole-number
/// type, so every position that holds one emits a <c>long</c>; a narrower range
/// is a <c>check</c> clause, and the host adapter casts where a host API needs
/// an <c>int</c>. A <c>Bytes</c> literal's elements are the one place a whole
/// number is judged against a narrower range, 0..255.
/// </summary>
public partial class ValueSlotTypingE2ETests
{
    /// <summary>
    /// A module that puts an <c>Integer</c> at every position kind: a field, a
    /// list, an option and a map element, a variant payload, an alias base, a
    /// parameter, a return, an annotated and an unannotated <c>let</c>, a fold
    /// seed, a count, a sum, a constant past 32 bits and the 32-bit minimum, a
    /// hexadecimal literal, a rounded whole result, a table and a match result,
    /// and the byte a <c>Bytes.get</c> gives.
    /// </summary>
    private const string EveryIntegerPosition = """
        module Test.OneWhole

        type WireId: Integer
          check value >= 0 && value <= 2147483647 rejects WireIdOutOfRange("a wire id is 32 bits")

        union Event {
          Seen(Count: Integer)
          Idle
        }

        shape Row {
          N: Integer
          Ns: List<Integer>
          On: Option<Integer>
          M: Map<String, Integer>
          Id: WireId
        }

        pure Total(r: Row, k: Integer, d: Decimal, b: Bytes, e: Event): Integer
          verify "totals" {
            (Row { N: 1, Ns: [2, 3], On: Some(4), M: Map<String, Integer> { "a": 5 }, Id: 6 }, 7, 2.5, Bytes.FromHex("00ff"), Event.Seen(8)) == 550
          }
          verify "the other arms" {
            (Row { N: 0, Ns: [0], On: None, M: Map<String, Integer> { "a": 0 }, Id: 0 }, 1, 2.5, Bytes.FromHex("00"), Event.Idle) == 256
          }
        {
          let folded: Integer = r.Ns.fold(0, acc => x => acc + x);
          let past = 2147483647 + 1;
          let low = -2147483648;
          let o = match r.On {
            Some(v) => v
            None => 0
          };
          let seen = match e {
            Seen(c) => c
            Idle => 0
          };
          let byte = match b.get(1) {
            Some(x) => x
            None => 0
          };
          let banded = table (k) {
            (7) => (d rounded HalfUp to 0).toIntegerExact()
            (_) => 0
          };
          let head = r.N + folded + o + r.M.count(kv => kv.Value > 0) + r.Ns.sum(x => x);
          return head + seen + byte + 0xFF + banded + r.Id + past + low + low + past + k;
        }
        """;

    /// <summary>
    /// AC3 of #1246: every <c>Integer</c> slot, field, parameter and return
    /// emits <c>long</c>, and the emitted code holds no <c>int</c> or
    /// <c>byte</c> type and no <c>(int)</c> cast. The C# is read as a syntax
    /// tree rather than as text, so a comment or a name that spells a keyword
    /// does not count. The host-defined <c>int</c>s the emitter writes are
    /// named and skipped: the sign an ordering or a hash returns, which the
    /// host's interfaces fix (<see cref="IsHostInterfaceReturn"/>), the index
    /// of a loop over a host list (<see cref="IsHostListIndex"/>), and the
    /// boundary reader, which widens every host width it is handed to a
    /// <c>long</c>. Anything else fails.
    /// </summary>
    [Fact]
    public void EveryIntegerPosition_EmitsALong_AndNoNarrowerHostWidth()
    {
        var module = TrulicParser.Parse(EveryIntegerPosition);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

        var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module, [module])).ToList();
        var narrow = new List<string>();
        foreach (var (hint, text) in emitted)
        {
            // The boundary reader matches each host width a caller may hand
            // in (`case int i`, `case byte b`) and widens it to `long`; it
            // stores nothing narrower, so it is not an Integer position.
            if (hint.EndsWith(EmittedTypeNames.ParseSupportClass + ".g.cs", StringComparison.Ordinal))
                continue;
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            foreach (var type in root.DescendantNodes().OfType<PredefinedTypeSyntax>())
            {
                var keyword = type.Keyword.Kind();
                if (keyword is not (SyntaxKind.IntKeyword or SyntaxKind.ByteKeyword or SyntaxKind.ShortKeyword
                    or SyntaxKind.UIntKeyword or SyntaxKind.ULongKeyword or SyntaxKind.SByteKeyword
                    or SyntaxKind.UShortKeyword))
                    continue;
                if (IsHostInterfaceReturn(type) || IsHostListIndex(type))
                    continue;
                var line = type.GetLocation().GetLineSpan().StartLinePosition.Line;
                narrow.Add($"{hint}:{line + 1}: {type.Parent}");
            }
            foreach (var cast in root.DescendantNodes().OfType<CastExpressionSyntax>())
            {
                if (cast.Type is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.IntKeyword })
                    narrow.Add($"{hint}: a cast to int: {cast}");
            }
        }

        Assert.True(narrow.Count == 0,
            "an Integer position emitted a narrower host width:" + Environment.NewLine
            + string.Join(Environment.NewLine, narrow));

        var rows = EmittedManifest.EntriesIn(CompileModules([EveryIntegerPosition], null));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            var outcome = new RecordingRunContext();
            row.Run(outcome);
            Assert.True(outcome.Outcome == VerifyOutcome.Pass, $"{outcome.Outcome}: {outcome.Actual}");
        });
    }

    /// <summary>The index of a <c>for</c> loop over a host list the parser
    /// reads, which <c>IList.Count</c> types.</summary>
    private static bool IsHostListIndex(PredefinedTypeSyntax type) =>
        type.Parent is VariableDeclarationSyntax { Parent: ForStatementSyntax };

    /// <summary><c>int GetHashCode()</c>, <c>int CompareTo(T)</c> and the
    /// comparers a union's <c>CompareTo</c> calls (<c>CompareVariant0</c>),
    /// and the locals that build their result:
    /// the sign of an ordering, whose type the host's <c>object</c> and
    /// <c>IComparable</c> fix. No <c>Integer</c> value flows through it.</summary>
    private static bool IsHostInterfaceReturn(PredefinedTypeSyntax type)
    {
        var name = type.Parent switch
        {
            MethodDeclarationSyntax method when method.ReturnType == type => method.Identifier.Text,
            LocalFunctionStatementSyntax local when local.ReturnType == type => local.Identifier.Text,
            // The partial sign such a method builds (`int hash`, `int
            // comparison0`, `int leftRank`), spelled rather than inferred
            // under #1241's no-inference gate.
            VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax } =>
                type.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.Text,
            _ => null,
        };
        return name is not null
            && (name == "GetHashCode" || name.StartsWith("Compare", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------- AC4

    private const string Wire = """
        module App.Wire

        type WireId: Integer
          check value >= 0 && value <= 2147483647 rejects WireIdOutOfRange("a wire id is 32 bits")

        shape Customer {
          Name: String
        }
        """;

    private const string Repo = """
        extern module App.Repo impl "Repo.impl.cs"

        import App.Wire

        public extern Lookup(id: WireId): Option<Customer>
          verify "the repository finds seven" {
            (7) == Some(Customer { Name: "seven" })
          }
          verify "and nothing else" {
            (8) == None
          }
        """;

    /// <summary>
    /// The host adapter of a 32-bit repository: it casts, and the cast is safe
    /// because <c>WireId</c>'s check has bounded the value before the adapter
    /// runs. <c>Find</c> stands for a host API that takes an <c>int</c>.
    /// </summary>
    private const string RepoAdapter = """
        using Trulic.Runtime;
        namespace App.Repo;
        public static partial class RepoFunctions
        {
            private static partial Option<App.Wire.Customer> Lookup__Impl(App.Wire.WireId id) =>
                Find(checked((int)id.Value));

            private static Option<App.Wire.Customer> Find(int key) =>
                key == 7 ? Option.Some(new App.Wire.Customer("seven")) : Option.None<App.Wire.Customer>();
        }
        """;

    /// <summary>
    /// AC4 of #1246: a 32-bit bound is a <c>check</c> clause. The alias wraps a
    /// <c>long</c>, its constructor runs the check, and an extern whose adapter
    /// casts the value to <c>int</c> runs its rows.
    /// </summary>
    [Fact]
    public void AWireId_WrapsALong_ChecksInItsConstructor_AndAnAdapterCastsItToInt()
    {
        var assembly = CompileModules([Wire, Repo], RepoAdapter, withManifest: [false, true]);
        var wireId = assembly.GetType("App.Wire.WireId")!;

        Assert.Equal(typeof(long), wireId.GetProperty("Value")!.PropertyType);
        Assert.Equal(2147483647L, wireId.GetProperty("Value")!.GetValue(Activator.CreateInstance(wireId, 2147483647L)));
        var past = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(wireId, 2147483648L));
        Assert.IsType<AliasValidationException>(past.InnerException);
        Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(wireId, -1L));

        var rows = EmittedManifest.EntriesIn(assembly);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            var outcome = new RecordingRunContext();
            row.Run(outcome);
            Assert.True(outcome.Outcome == VerifyOutcome.Pass, $"{outcome.Outcome}: {outcome.Actual}");
        });
    }

    // ------------------------------------------------------------- AC5

    /// <summary>
    /// AC5 of #1246: an element of a <c>Bytes</c> literal is one byte, so a
    /// constant outside 0..255 is <c>TRULIC2142</c>, which names that range,
    /// where the host refused <c>new byte[] { 256 }</c> (CS0031).
    /// </summary>
    [Theory]
    [InlineData("[256]", "256", 5, 11)]
    [InlineData("[0x00, -1]", "-1", 5, 17)]
    [InlineData("[0, 255 + 1]", "255 + 1", 5, 14)]
    public void ABytesLiteralElementOutsideAByte_IsRefusedNamingTheRange(
        string literal, string element, int line, int column)
    {
        var folded = element == "255 + 1" ? " (its value is 256)" : string.Empty;
        AssertRefused(
            "module M\npure F(): Bytes\n  verify \"the row\" { () == Bytes.FromHex(\"00\") }\n{\n"
            + $"  return {literal};\n}}\n",
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"`{element}`{folded} cannot be an element of the `Bytes` slot required here: an element of a "
            + "`Bytes` literal is one byte, which holds 0 to 255. Write a value in that range.",
            (line, column));
    }

    /// <summary>
    /// N1 of #1246's review: an element of a <c>Bytes</c> literal is a
    /// constant, so a parameter, a <c>let</c>, a <c>String</c> or a
    /// <c>Decimal</c> there is <c>TRULIC2142</c>, which names the range and the
    /// constructors that build a <c>Bytes</c> from a value, where analysis let
    /// it through and the host refused it in <c>new byte[] { n }</c> (CS0266,
    /// CS0029).
    /// </summary>
    [Theory]
    [InlineData("pure F(n: Integer): Bytes\n  verify \"the row\" { (1) == Bytes.FromHex(\"01\") }\n{\n  return [n];\n}\n", "n", 5, 11)]
    [InlineData("pure F(): Bytes\n  verify \"the row\" { () == Bytes.FromHex(\"0001\") }\n{\n  let b = 1;\n  return [0, b];\n}\n", "b", 6, 14)]
    [InlineData("pure F(): Bytes\n  verify \"the row\" { () == Bytes.FromHex(\"61\") }\n{\n  return [\"a\"];\n}\n", "\"a\"", 5, 11)]
    [InlineData("pure F(): Bytes\n  verify \"the row\" { () == Bytes.FromHex(\"01\") }\n{\n  return [1.5];\n}\n", "1.5", 5, 11)]
    public void ABytesLiteralElementThatIsNoConstant_IsRefusedNamingTheConstructors(
        string function, string element, int line, int column) =>
        AssertRefused(
            "module M\n" + function,
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"`{element}` cannot be an element of the `Bytes` slot required here: an element of a "
            + "`Bytes` literal is one byte, a constant from 0 to 255. Write a constant in that range, or build "
            + "the value with `Bytes.FromHex` or `Bytes.FromString`.",
            (line, column));

    /// <summary>The constant twin: an element that folds to a byte is one,
    /// whether it is spelled as a literal or as constant arithmetic.</summary>
    [Fact]
    public void ABytesLiteralElementThatFoldsToAByte_Runs() =>
        AssertRowsPass("""
            module Test.ByteFold

            pure Folded(): Bytes
              verify "constant arithmetic" { () == Bytes.FromHex("ff0f") }
            {
              return [255 + 0, 0x0f * 1];
            }
            """);

    /// <summary>
    /// N6 of #1246's recheck: a <c>Bytes</c> literal inside a <c>Some</c> at
    /// an <c>Option</c> of <c>Bytes</c>, or of an alias over it, is judged at
    /// the payload as the bare literal is, where analysis let
    /// <c>Some([256])</c> and <c>Some([n])</c> through and the host refused
    /// them (CS0031, CS0266).
    /// </summary>
    [Theory]
    [InlineData("Option<Bytes>", "[256]", "256", "Bytes", false)]
    [InlineData("Option<Key>", "[256]", "256", "Key", false)]
    [InlineData("Option<Bytes>", "[n]", "n", "Bytes", true)]
    [InlineData("Option<Key>", "[n]", "n", "Key", true)]
    public void ABytesLiteralInsideASome_IsJudgedAtThePayload(
        string slot, string literal, string element, string payload, bool notAConstant) =>
        AssertRefused(
            $"module M\ntype Key: Bytes\npure F(n: Integer): {slot}\n  verify \"the row\" {{ (1) == None }}\n{{\n"
            + $"  return Some({literal});\n}}\n",
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            notAConstant
                ? $"`{element}` cannot be an element of the `{payload}` slot required here: an element of a "
                  + "`Bytes` literal is one byte, a constant from 0 to 255. Write a constant in that range, or build "
                  + "the value with `Bytes.FromHex` or `Bytes.FromString`."
                : $"`{element}` cannot be an element of the `{payload}` slot required here: an element of a "
                  + "`Bytes` literal is one byte, which holds 0 to 255. Write a value in that range.",
            (6, 16));

    /// <summary>The in-range twin of a <c>Bytes</c> literal inside a
    /// <c>Some</c>: it compiles and runs at both slots.</summary>
    [Fact]
    public void ABytesLiteralAtTheEdgesOfAByte_InsideASome_Runs() =>
        AssertRowsPass("""
            module Test.SomeBytes

            type Key: Bytes

            pure Wrapped(): Option<Bytes>
              verify "the bytes" { () == Some(Bytes.FromHex("00ff")) }
            {
              return Some([0x00, 0xff]);
            }

            pure WrappedKey(): Option<Key>
              verify "the key" { () == Some(Bytes.FromHex("00ff")) }
            {
              return Some([0x00, 0xff]);
            }
            """);

    /// <summary>The in-range twin: the edges of a byte compile and run, and
    /// <c>Bytes.get</c> gives each one back as an <c>Integer</c>.</summary>
    [Fact]
    public void ABytesLiteralAtTheEdgesOfAByte_RunsAndReadsBackAsIntegers() =>
        AssertRowsPass("""
            module Test.ByteEdges

            pure Edges(): Bytes
              verify "the edges" { () == Bytes.FromHex("00ff") }
            {
              return [0x00, 0xff];
            }

            pure Last(d: Bytes): Option<Integer>
              verify "the last byte" { (Bytes.FromHex("00ff")) == Some(255) }
            {
              return d.get(1);
            }

            pure Decimal255(): Bytes
              verify "decimal spellings" { () == Bytes.FromHex("00ff") }
            {
              return [0, 255];
            }
            """);

    // ------------------------------------------------------- hex operands

    /// <summary>
    /// A hexadecimal literal is an <c>Integer</c> now that the widths are gone,
    /// and beside a <c>Decimal</c> it is the number it spells, as a decimal
    /// literal is (<c>ExpressionTypes.HexOperandBesideANumber</c>): an
    /// equality and an arithmetic operator over a <c>Decimal</c> and a hex
    /// operand, on either side and negated, compile and run.
    /// </summary>
    [Theory]
    [InlineData("Boolean", "d == 0xFF", "(255.0) == true")]
    [InlineData("Boolean", "0xFF != d", "(255.0) == false")]
    [InlineData("Rational", "d + 0x01", "(1.5) == 2.5")]
    [InlineData("Rational", "-0x01 + d", "(1.5) == 0.5")]
    public void AHexOperandBesideADecimal_IsTheDecimalItSpells(string result, string expression, string row) =>
        AssertRowsPass($$"""
            module Test.HexBesideDecimal

            pure F(d: Decimal): {{result}}
              verify "the row" { {{row}} }
            {
              return {{expression}};
            }
            """);

    /// <summary>The error path: beside a value that is no number, a hex
    /// operand is the <c>Integer</c> it is, and the equality is refused.</summary>
    [Fact]
    public void AHexOperandBesideAString_IsAnIntegerAndTheEqualityIsRefused() =>
        AssertRefused("""
            module M
            pure Same(s: String): Boolean
              verify "the row" { ("x") == false }
            {
              return s == 0xFF;
            }
            """,
            DiagnosticCodes.MismatchedScalarEquality,
            "`String == Integer` is not an equality this language defines. A `String` is not an "
            + "`Integer`, and this language defines no conversion between them.",
            (5, 10));

    // ------------------------------------------------------------- AC6

    /// <summary>
    /// AC6 of #1246: <c>LocalDateTime</c> is ADR-0029's zoneless label under
    /// its new name. It lowers to <c>System.DateTime</c>, the boundary parser
    /// accepts the same ISO 8601 forms and gives <c>Kind.Unspecified</c>, and a
    /// value of it at an <c>Instant</c> slot stays <c>TRULIC2115</c> with the
    /// zone named.
    /// </summary>
    [Theory]
    [InlineData("2026-01-01T09:30")]
    [InlineData("2026-01-01 09:30")]
    [InlineData("2026-01-01T09:30:15")]
    [InlineData("2026-01-01T09:30:15.1234567")]
    [InlineData("2026-01-01 09:30:15")]
    public void ALocalDateTimeField_IsAnUnspecifiedHostDateTime_ParsedFromEveryIsoForm(string text)
    {
        var assembly = CompileModules(["""
            module Test.Label

            shape Booking {
              Local: LocalDateTime
            }
            """], null);
        var booking = assembly.GetType("Test.Label.Booking")!;
        Assert.Equal(typeof(System.DateTime), booking.GetProperty("Local")!.PropertyType);

        var parse = booking.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Parse"
                && m.GetParameters() is [{ ParameterType: var p }]
                && p == typeof(IReadOnlyDictionary<string, object?>));
        var result = parse.Invoke(null, [new Dictionary<string, object?> { ["Local"] = text }])!;
        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        var local = (System.DateTime)booking.GetProperty("Local")!.GetValue(value)!;

        Assert.Equal(DateTimeKind.Unspecified, local.Kind);
        Assert.Equal(
            System.DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
            local);
    }

    [Fact]
    public void ALocalDateTimeAtAnInstantSlot_IsRefusedWithTheZoneNamed() =>
        AssertRefused(
            """
            module M
            pure F(local: LocalDateTime): Instant
              verify "the row" { (LocalDateTime("2026-01-01T09:30")) == Instant("2026-01-01T09:30:00Z") }
            {
              return local;
            }
            """,
            DiagnosticCodes.ScalarSlotTypeMismatch,
            "a `LocalDateTime` cannot fill the `Instant` slot required here: a `LocalDateTime` carries no zone, so "
            + "it names no point on the timeline. The host would convert it by reading the machine's zone, "
            + "which moves the value. Write `.at(zone)` with a `Zone` the caller supplies and declare "
            + "`rejects DaylightSavingFault`, which carries the two kinds a gap label and an overlap label "
            + "produce. `.atEarlier(zone)` and `.atLater(zone)` state a policy instead and are total.",
            (5, 10));

    // -------------------------------------------------------------------------

    private static Assembly CompileModules(
        IReadOnlyList<string> sources, string? impl, IReadOnlyList<bool>? withManifest = null)
    {
        var parsed = sources.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(parsed).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

        var emitted = new List<(string HintName, string SourceText)>();
        for (var i = 0; i < parsed.Count; i++)
        {
            emitted.AddRange(CSharpEmitter.Emit(parsed[i], parsed));
            if (withManifest?[i] ?? true)
                emitted.AddRange(ManifestEmitter.Emit(parsed[i], parsed));
        }
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        if (impl is not null)
            trees.Add(CSharpSyntaxTree.ParseText(impl, path: "Impl.cs"));
        var compilation = CSharpCompilation.Create(
            "OneWhole_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "the emitted C# does not compile");
        return Assembly.Load(pe.ToArray());
    }
}
