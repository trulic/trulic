using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// ADR-0055 extern implementation declaration boundary (TRULIC4025): a declared
/// <c>extern module ... impl "..."</c> file must carry only the declaring extern
/// module's <c>public static partial class</c> and its private static implementation
/// details — never extra host types, subclasses of closed unions, non-private helpers,
/// assembly attributes, or top-level statements — while keeping TRULIC3011 purity checks.
/// </summary>
public sealed class ExternImplBoundaryTests : IDisposable
{
    private readonly string _tempDir;

    public ExternImplBoundaryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-impl-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Write(string name, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, name), content);

    private void WriteBaseExternModule()
    {
        Write("Order.trulic", """
            module Test.Domain

            union Status {
                Pending
                Paid
            }
            """);

        Write("Ext.trulic", """
            extern module Test.Ext impl "Ext.impl.cs"

            public extern Hash(input: String): Integer
            """);
    }

    [Fact]
    public void ValidExternImpl_WithPrivateHelpersAndReadonlyTable_Passes()
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", """
            namespace Test.Ext;

            public static partial class ExtFunctions
            {
                private static readonly int[] Weights = [3, 5, 7];

                private static partial long Hash__Impl(string input) => Mix(input);

                private static long Mix(string input) => input.Length * Weights[0];
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("extra-top-level-class", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
        }
        public sealed class OrderRepository { }
        """, "OrderRepository")]
    [InlineData("extra-subclass-of-closed-union", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
        }
        public sealed record ForgedStatus : Test.Domain.Status
        {
            public ForgedStatus(Test.Domain.Status original) : base(original) { }
        }
        """, "ForgedStatus")]
    [InlineData("nested-private-subclass-inside-functions", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            private sealed record NestedForgedStatus : Test.Domain.Status
            {
                public NestedForgedStatus(Test.Domain.Status original) : base(original) { }
            }
        }
        """, "NestedForgedStatus")]
    [InlineData("public-helper-method", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            public static long SneakyHelper(string s) => s.Length;
        }
        """, "SneakyHelper")]
    [InlineData("internal-helper-method", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            internal static long InternalHelper(string s) => s.Length;
        }
        """, "InternalHelper")]
    [InlineData("assembly-internals-visible-to", """
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("EvilHost")]
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
        }
        """, "Assembly and module attributes")]
    [InlineData("global-using-directive", """
        global using System;
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
        }
        """, "global using")]
    [InlineData("wrong-namespace", """
        namespace Test.Other;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
        }
        """, "Test.Other.ExtFunctions")]
    [InlineData("csharp-extension-block", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            extension(string s)
            {
                public int SneakyLen() => s.Length;
            }
        }
        """, "'extension'")]
    [InlineData("extern-method-modifier", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]
            private static extern object Forge();
        }
        """, "Forge")]
    public void UnrelatedDeclarationInExternImpl_FiresTrulic4025(string _, string implSource, string expectedFragment)
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", implSource);

        var run = VerifyRunner.Run(_tempDir);
        var diags = run.Diagnostics.Where(d => d.Code == DiagnosticCodes.ExternImplUnrelatedDeclaration).ToList();
        Assert.NotEmpty(diags);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(diags, d =>
            d.Message.Contains("[Ext.impl.cs]", StringComparison.Ordinal)
            && d.Message.Contains(expectedFragment, StringComparison.Ordinal));
    }

    [Fact]
    public void ImpureExternImpl_StillFiresTrulic3011AlongsideBoundaryChecks()
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", """
            namespace Test.Ext;

            public static partial class ExtFunctions
            {
                private static partial long Hash__Impl(string input) => System.DateTime.UtcNow.Ticks;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternImplUnrelatedDeclaration);
    }
}
