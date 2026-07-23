using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #280 deliverable C: <c>verify</c> blocks on <c>extern</c> declarations
/// execute against the bundled implementation during the library build.
/// Bytes are compared structurally; a Result-returning extern unwraps to its
/// success value. Each test writes an extern module + companion impl to a temp
/// dir and runs <see cref="VerifyRunner"/> end-to-end.
/// </summary>
public class ExternVerifyExecutionTests : IDisposable
{
    private readonly string _tempDir;

    public ExternVerifyExecutionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-externverify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private void Write(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);

    [Fact]
    public void BytesReturningExtern_KnownAnswerVector_ExecutesAndPasses()
    {
        // SHA-256("")  = e3b0c442…  SHA-256("abc") = ba7816bf…
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "NIST known-answer" {
                (Bytes.Empty)             == Bytes.FromHex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
                (Bytes.FromString("abc")) == Bytes.FromHex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
              }
            """);
        Write("M.impl.cs", """
            using System;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial byte[] Sha256__Impl(byte[] data) =>
                    System.Security.Cryptography.SHA256.HashData(data);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var results = run.Results.Where(r => r.TargetFunction == "Test.Ext.Sha256").ToList();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void BytesVector_Mismatch_IsAFailure()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "wrong" {
                (Bytes.Empty) == Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000ff")
              }
            """);
        Write("M.impl.cs", """
            using System;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial byte[] Sha256__Impl(byte[] data) =>
                    System.Security.Cryptography.SHA256.HashData(data);
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Results, r => r.TargetFunction == "Test.Ext.Sha256" && r.State == VerificationState.Failed);
    }

    [Fact]
    public void NullReturningImpl_BytesVector_IsAFailure_NotUnverified()
    {
        // A buggy impl returning null must fail the vector cleanly, not
        // surface as Unverified. Since #475 the wrapper's Result.Ok factory
        // rejects null inside the facade's try/catch, so the vector's actual
        // is ExternFault.Unexpected naming the ArgumentNullException — the
        // null never reaches the comparison.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "wrong" {
                (Bytes.Empty) == Bytes.FromHex("00ff")
              }
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial byte[] Sha256__Impl(byte[] data) => null!;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var result = Assert.Single(run.Results, r => r.TargetFunction == "Test.Ext.Sha256");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.StartsWith("Unexpected { Extern = Test.Ext.Sha256", result.Actual, StringComparison.Ordinal);
        Assert.Contains("System.ArgumentNullException", result.Actual, StringComparison.Ordinal);
        // The unexpected-error arm of the generated harness reports the
        // error against the "<value>" placeholder, not the vector literal.
        Assert.Equal("<value>", result.Expected);
    }

    [Fact]
    public void ResultReturningExtern_UnwrapsSuccessValue_ForEqualityVector()
    {
        // FromHex round-trips: decoding "616263" yields the bytes of "abc".
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            error DecodeError { Bad(Position: Integer) }

            public extern FromHex(text: String): Result<Bytes, DecodeError>
              verify "decodes abc" {
                ("616263") == Bytes.FromString("abc")
              }
            """);
        Write("M.impl.cs", """
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<byte[], DecodeError> FromHex__Impl(string text) =>
                    Result.Ok<byte[], DecodeError>(System.Convert.FromHexString(text));
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(run.Results, r => r.TargetFunction == "Test.Ext.FromHex");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    [Fact]
    public void ThrowingExternImpl_ProducesFailedVector_NotUnverified()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "impl throw" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        Write("M.impl.cs", """
            using System;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial byte[] Sha256__Impl(byte[] data) =>
                    throw new InvalidOperationException("boom");
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var result = Assert.Single(run.Results, r => r.TargetFunction == "Test.Ext.Sha256");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("InvalidOperationException", result.Actual);
        Assert.DoesNotContain(run.Results, r => r.State == VerificationState.Unverified);
    }
}
