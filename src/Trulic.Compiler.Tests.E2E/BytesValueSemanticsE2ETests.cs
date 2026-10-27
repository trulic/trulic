using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for <c>Bytes</c> as a VALUE. A host array that builds a
/// Trulic value is copied, so a later write to that array cannot change the
/// value, its equality, or its hash. The emitted code runs; a pin that only
/// read the emitted text would not see the aliasing it is about.
/// </summary>
public sealed class BytesValueSemanticsE2ETests
{
    [Fact]
    public void AShapeFieldBuiltFromAHostArray_DoesNotChangeWhenThatArrayChanges()
    {
        var assembly = LoadAssembly("""
            module Test.BytesValue

            shape Blob {
              Data: Bytes
            }
            """);

        var blob = assembly.GetType("Test.BytesValue.Blob")!;
        var source = new byte[] { 1, 2, 3 };
        var one = Construct(blob, TrulicBytes.From(source));
        var same = Construct(blob, TrulicBytes.From(new byte[] { 1, 2, 3 }));
        var hashBefore = one.GetHashCode();

        source[0] = 0xFF;

        Assert.True(one.Equals(same));
        Assert.Equal(hashBefore, one.GetHashCode());
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void AWithCloneAndItsOriginal_DoNotShareTheirBytes()
    {
        var assembly = LoadAssembly("""
            module Test.BytesWith

            shape Blob {
              Data: Bytes
              Tag: String

              example Blank {
                Data: Bytes.Empty
                Tag: "a"
              }
            }

            pure Retag(b: Blob, label: String): Blob
              verify "the clone keeps the payload" {
                (Blob.Blank, "a") == Blob.Blank
              }
            {
              return b with { Tag: label };
            }
            """);

        var blob = assembly.GetType("Test.BytesWith.Blob")!;
        var functions = assembly.GetType("Test.BytesWith.BytesWithFunctions")!;
        var payload = new byte[] { 1, 2, 3 };
        var original = Construct(blob, TrulicBytes.From(payload), "a");

        var clone = functions.GetMethod("Retag", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [original, "b"])!;

        payload[0] = 0xFF;

        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2, 3 }),
            blob.GetProperty("Data")!.GetValue(clone));
        Assert.Equal(
            blob.GetProperty("Data")!.GetValue(original),
            blob.GetProperty("Data")!.GetValue(clone));
    }

    [Fact]
    public void AFunctionReturningItsBytesParameter_HandsBackAValue()
    {
        var functions = LoadFunctions("""
            module Test.BytesSame

            pure Same(d: Bytes): Bytes
              verify "the value passes through" {
                (Bytes.FromHex("00ff")) == Bytes.FromHex("00ff")
              }
            {
              return d;
            }
            """, "Test.BytesSame.BytesSameFunctions");

        var source = new byte[] { 0x00, 0xFF };
        var returned = (TrulicBytes)functions
            .GetMethod("Same", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [TrulicBytes.From(source)])!;

        source[0] = 0x7F;

        Assert.Equal(TrulicBytes.From(new byte[] { 0x00, 0xFF }), returned);
    }

    /// <summary>
    /// The members a <c>Bytes</c> receiver carries, each one returning the
    /// type <c>Analysis.BytesMembers</c> states for it and never a list — the
    /// emitted <c>TrulicList.From(…)</c> did not convert to the declared return
    /// and reached Roslyn as CS0029 on a program analysis accepted.
    /// </summary>
    [Fact]
    public void TheBytesMembers_CompileAndRunOverAByteString()
    {
        var functions = LoadFunctions("""
            module Test.BytesMembers

            pure Head(d: Bytes): Bytes
              verify "keeps the first two bytes" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("00ff")
              }
            {
              return d.take(2);
            }

            pure Tail(d: Bytes): Bytes
              verify "drops the first byte" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("ff7f")
              }
            {
              return d.drop(1);
            }

            pure Flip(d: Bytes): Bytes
              verify "reverses the byte order" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("7fff00")
              }
            {
              return d.reverse();
            }

            pure FlipParenless(d: Bytes): Bytes
              verify "the parenless spelling reverses too" {
                (Bytes.FromHex("00ff7f")) == Bytes.FromHex("7fff00")
              }
            {
              return d.reverse;
            }

            pure Size(d: Bytes): Integer
              verify "counts the bytes" {
                (Bytes.FromHex("00ff7f")) == 3
              }
            {
              return d.length;
            }

            pure Holds(d: Bytes, b: Integer): Boolean
              verify "answers by content" {
                (Bytes.FromHex("00ff7f"), 255) == true
              }
            {
              return d.contains(b);
            }

            pure At(d: Bytes, i: Integer): Option<Integer>
              verify "reads the byte at an index" {
                (Bytes.FromHex("00ff7f"), 1) == Some(255)
              }
            {
              return d.get(i);
            }
            """, "Test.BytesMembers.BytesMembersFunctions");

        var value = TrulicBytes.FromHex("00ff7f");

        Assert.Equal(TrulicBytes.FromHex("00ff"), Call(functions, "Head", value));
        Assert.Equal(TrulicBytes.FromHex("ff7f"), Call(functions, "Tail", value));
        Assert.Equal(TrulicBytes.FromHex("7fff00"), Call(functions, "Flip", value));
        Assert.Equal(TrulicBytes.FromHex("7fff00"), Call(functions, "FlipParenless", value));
        Assert.Equal(3L, Call(functions, "Size", value));
        Assert.Equal(true, Call(functions, "Holds", value, 0xFFL));
        Assert.Equal(Option.Some<long>(0xFF), Call(functions, "At", value, 1L));
    }

    /// <summary>An alias over <c>Bytes</c> that bounds its length: the check
    /// runs against the byte count, and the wrapper carries the value.</summary>
    [Fact]
    public void AnAliasOverBytes_ChecksItsLength()
    {
        var assembly = LoadAssembly("""
            module Test.BytesAlias

            type Digest: Bytes
              check value.length == 4 rejects InvalidDigest("a digest is four bytes")
            """);

        var digest = assembly.GetType("Test.BytesAlias.Digest")!;
        var create = digest.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;

        // `Create` answers with a Result (#751); the constructor throws.
        var result = create.Invoke(null, [TrulicBytes.FromHex("deadbeef")])!;
        Assert.True((bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!);
        var ok = result.GetType().GetProperty("Value")!.GetValue(result);
        Assert.Equal(TrulicBytes.FromHex("deadbeef"), digest.GetProperty("Value")!.GetValue(ok));
        Assert.Equal("deadbeef", ok!.ToString());

        var refused = create.Invoke(null, [TrulicBytes.FromHex("dead")])!;
        Assert.False((bool)refused.GetType().GetProperty("IsOk")!.GetValue(refused)!);
        Assert.Throws<TargetInvocationException>(
            () => Activator.CreateInstance(digest, TrulicBytes.FromHex("dead")));
    }

    /// <summary>
    /// A known-answer row on an extern whose declared return is an alias over
    /// <c>Bytes</c>. The differential twin states a wrong-length expectation on
    /// the same fixture, so a row that passes for a reason other than the
    /// content shows up.
    /// </summary>
    [Fact]
    public void AVerifyRowOverAnAliasReturn_PassesOnTheContentAndFailsOffIt()
    {
        var entries = CompileManifest([
            ("""
            module App.Digests

            type Sha256Digest: Bytes
              check value.length == 32
                rejects InvalidSha256Digest("a SHA-256 digest is 32 bytes")
            """, false),
            ("""
            extern module Lib.Hashing impl "Hashing.impl.cs"

            import App.Digests

            public extern Hash(data: Bytes): Sha256Digest
              verify "the vector matches" {
                (Bytes.Empty) == Bytes.FromHex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
              }
              verify "a wrong vector does not match" {
                (Bytes.Empty) == Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")
              }
            """, true),
        ], """
            using System.Security.Cryptography;
            using Trulic.Runtime;
            namespace Lib.Hashing;
            public static partial class HashingFunctions
            {
                private static partial App.Digests.Sha256Digest Hash__Impl(TrulicBytes data) =>
                    TrulicBytes.From(SHA256.HashData(data.AsSpan()));
            }
            """);

        Assert.Equal(2, entries.Count);
        Assert.Equal(VerifyOutcome.Pass, Run(entries[0]).Outcome);

        var twin = Run(entries[1]);
        Assert.Equal(VerifyOutcome.Fail, twin.Outcome);
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            twin.Actual);
        Assert.Equal(
            "0000000000000000000000000000000000000000000000000000000000000000",
            twin.Expected);
    }

    /// <summary>
    /// The differential twin of the row above: an expectation whose LENGTH the
    /// alias check refuses. The lift into the alias throws, so the row compares
    /// the RAW vector instead — no digest this function returns is four bytes
    /// long, so the equality is false and the row reports Failed with that
    /// vector rendered as hex, the same rendering the mismatch above uses.
    /// This is the one position with no cast type, so the two operands are a
    /// boxed alias and a boxed base and equality answers by TYPE as well as by
    /// content — sound here, because a value the check refuses is a value the
    /// function cannot return.
    /// <c>AliasExpectationRefusalE2ETests</c> holds the scalar-alias half of
    /// the same rule, the other operators, and the cell that keeps a row which
    /// cannot RUN Unverified.
    /// </summary>
    [Fact]
    public void AVerifyRowWhoseVectorIsNotADigest_ReportsFailedWithTheRawVector()
    {
        var entries = CompileManifest([
            ("""
            module App.ShortDigests

            type Sha256Digest: Bytes
              check value.length == 32
                rejects InvalidSha256Digest("a SHA-256 digest is 32 bytes")
            """, false),
            ("""
            extern module Lib.ShortHashing impl "Hashing.impl.cs"

            import App.ShortDigests

            public extern Hash(data: Bytes): Sha256Digest
              verify "a four-byte vector is not a digest" {
                (Bytes.Empty) == Bytes.FromHex("deadbeef")
              }
            """, true),
        ], """
            using System.Security.Cryptography;
            using Trulic.Runtime;
            namespace Lib.ShortHashing;
            public static partial class ShortHashingFunctions
            {
                private static partial App.ShortDigests.Sha256Digest Hash__Impl(TrulicBytes data) =>
                    TrulicBytes.From(SHA256.HashData(data.AsSpan()));
            }
            """);

        var row = Run(Assert.Single(entries));
        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            row.Actual);
        Assert.Equal("deadbeef", row.Expected);
    }

    /// <summary>
    /// The manifest lifts a row's expectation into the alias the function
    /// returns, and it reads the aliases the module can SEE. A module nobody
    /// imports declares the same name over a two-hop chain; a lift scope drawn
    /// from the whole project set binds the outer name to that declaration,
    /// drops this row's alias out of the liftable set, and the row then
    /// compares an alias-typed actual against a base-typed expected and reports
    /// Failed against its own value.
    /// <para>
    /// The corpus entry <c>probes/961-alias-name-collision-lift</c> holds the
    /// same fixture, and it cannot see this: the unlifted expectation COMPILES,
    /// so the probe classifies <c>clean</c> on both sides. The defect is the
    /// row's verdict, so the verdict is what this cell reads.
    /// </para>
    /// </summary>
    [Fact]
    public void AVerifyRowOverAnAliasANonImportedModuleAlsoNames_StillPasses()
    {
        var entries = CompileManifest([
            ("""
            module Probe.AOther

            type Inner: Bytes

            type Tag: Inner
            """, false),
            ("""
            module Probe.Types

            type Tag: Bytes
            """, false),
            ("""
            module Probe.Cell

            import Probe.Types { Tag }

            pure Make(d: Bytes): Tag
              verify "the tag is the bytes" {
                (Bytes.FromHex("00ff")) == Bytes.FromHex("00ff")
              }
            {
              return d;
            }
            """, true),
        ], null);

        var row = Run(Assert.Single(entries));
        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// The boundary parser's ingest contract: a host <c>byte[]</c> is COPIED
    /// into the value, and a Base64 string is accepted.
    /// </summary>
    [Fact]
    public void TheBoundaryParser_CopiesAHostArrayAndReadsBase64()
    {
        var assembly = LoadAssembly("""
            module Test.BytesIngest

            shape Payload {
              Data: Bytes
            }
            """);

        var payload = assembly.GetType("Test.BytesIngest.Payload")!;
        var parse = payload.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Parse"
                && m.GetParameters() is [{ ParameterType: var p }]
                && p == typeof(IReadOnlyDictionary<string, object?>));

        var source = new byte[] { 1, 2, 3 };
        var fromArray = parse.Invoke(null, [Map(("Data", (object?)source))])!;
        var fromBase64 = parse.Invoke(null, [Map(("Data", (object?)"AQID"))])!;

        source[0] = 0xFF;

        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2, 3 }),
            payload.GetProperty("Data")!.GetValue(Value(fromArray)));
        Assert.Equal(
            TrulicBytes.From(new byte[] { 1, 2, 3 }),
            payload.GetProperty("Data")!.GetValue(Value(fromBase64)));
    }

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);

    private static object Value(object parseResult) =>
        parseResult.GetType().GetProperty("Value")!.GetValue(parseResult)!;

    private static object Construct(Type type, params object[] arguments) =>
        Activator.CreateInstance(type, arguments)!;

    private static object? Call(Type functions, string name, params object[] arguments) =>
        functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, arguments);

    private static RecordingRunContext Run(VerifyEntry entry)
    {
        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        return ctx;
    }

    private static Type LoadFunctions(string source, string functionsTypeName)
    {
        var functions = LoadAssembly(source).GetType(functionsTypeName);
        Assert.NotNull(functions);
        return functions!;
    }

    private static Assembly LoadAssembly(string source) =>
        Load([(source, false)], null);

    private static IReadOnlyList<VerifyEntry> CompileManifest(
        IReadOnlyList<(string Source, bool WithManifest)> modules, string? impl) =>
        EmittedManifest.EntriesIn(Load(modules, impl));

    private static Assembly Load(
        IReadOnlyList<(string Source, bool WithManifest)> modules, string? impl)
    {
        var parsed = modules.Select(m => TrulicParser.Parse(m.Source)).ToList();
        var analysisErrors = SemanticAnalyzer.Analyze(parsed).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = new List<(string HintName, string SourceText)>();
        for (var i = 0; i < parsed.Count; i++)
        {
            emitted.AddRange(CSharpEmitter.Emit(parsed[i], parsed));
            if (modules[i].WithManifest)
                emitted.AddRange(ManifestEmitter.Emit(parsed[i], parsed));
        }
        Assert.NotEmpty(emitted);

        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        if (impl is not null)
            trees.Add(CSharpSyntaxTree.ParseText(impl, path: "Impl.cs"));

        var compilation = CSharpCompilation.Create(
            "BytesValue_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "Bytes emitted C# that does not compile");
        return Assembly.Load(peStream.ToArray());
    }
}
