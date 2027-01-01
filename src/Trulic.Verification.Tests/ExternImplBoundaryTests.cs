using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// ADR-0058 extern implementation declaration boundary (TRULIC4025): a declared
/// <c>extern module ... impl "..."</c> file must carry only the declaring extern
/// module's <c>static partial class</c> and its private static implementation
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

    [Theory]
    [InlineData("", "", true)]
    [InlineData("", "internal ", true)]
    [InlineData("public ", "", true)]
    [InlineData("public ", "public ", true)]
    [InlineData("", "public ", false)]
    [InlineData("public ", "internal ", false)]
    public void PartialClassCanOmitAccessOrMatchTheModule(string export, string access, bool valid)
    {
        Write("Ext.trulic", $$"""
            extern module Test.Ext impl "Ext.impl.cs"
            {{export}}extern Scale(n: Integer): Integer
              because "identity"
              verify "one" { (1) == 1 }
            """);
        Write("Ext.impl.cs", $$"""
            namespace Test.Ext;
            {{access}}static partial class ExtFunctions
            {
                private static partial long Scale__Impl(long n) => n;
            }
            """);
        var errors = VerifyRunner.Run(_tempDir).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
        if (valid)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.ExternImplUnrelatedDeclaration, error.Code);
        Assert.Equal($"[Ext.impl.cs] Remove '{access.Trim()}' from 'Test.Ext.ExtFunctions' to match the generated class.", error.Message);
        Assert.Equal(2, error.Location.Line);
        Assert.Equal(access.Length + 22, error.Location.Column);
    }

    [Fact]
    public void ValidExternImpl_WithPrivateHelpersAndReadonlyTable_Passes()
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", """
            namespace Test . /* formatted */ Ext;

            public static partial class @ExtFunctions
            {
                private const long Offset = 1;
                private static readonly int[] Weights = [3, 5, 7];
                private static long ExprProp => 2;
                private static long GetOnlyProp { get; } = 3;

                private static partial long Hash__Impl(string input) => Mix(input) + Offset + ExprProp + GetOnlyProp;

                [global::System.Runtime.CompilerServices.MethodImplAttribute(
                    System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
                private static long Mix(string input) => input.Length * Weights[0];
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public partial class ExtFunctions", "must be declared 'static partial class ExtFunctions'.")]
    [InlineData("public unsafe static partial class ExtFunctions", "has disallowed modifiers; declare it as 'static partial class ExtFunctions'.")]
    [InlineData("public static partial class ExtFunctions : Base", "must not declare a base type or interface list.")]
    [InlineData("public static partial class ExtFunctions<T>", "must not declare type parameters or a primary constructor.")]
    public void InvalidHeaderReportsTheProblemAtTheClassName(string header, string problem)
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", $$"""
            namespace Test.Ext;
            {{header}}
            {
                private static partial long Hash__Impl(string input) => input.Length;
            }
            """);

        var error = Assert.Single(VerifyRunner.Run(_tempDir).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal(DiagnosticCodes.ExternImplUnrelatedDeclaration, error.Code);
        Assert.Equal($"[Ext.impl.cs] Extern implementation class 'Test.Ext.ExtFunctions' {problem}", error.Message);
        Assert.Equal(2, error.Location.Line);
        Assert.Equal(header.IndexOf("ExtFunctions", StringComparison.Ordinal) + 1, error.Location.Column);
    }

    [Fact]
    public void EachInvalidMemberReportsItsFirstViolationAtTheWrittenDeclaration()
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial long Hash__Impl(string input) => input.Length;
                public extern long Helper();
                private unsafe int counter;
                private int Current { get; set; }
                private static int total;
                private static int Count { get; set; }
                private static extern long Read();
                internal static int Visible;
            }
            """);

        var errors = VerifyRunner.Run(_tempDir).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message));
        const string code = DiagnosticCodes.ExternImplUnrelatedDeclaration;
        Assert.Equal(
        [
            (code, 5, 24, "[Ext.impl.cs] Extern implementation method 'Helper' must be private; unrelated public or internal helpers are not allowed."),
            (code, 6, 5, "[Ext.impl.cs] Extern implementation field 'counter' must not use the 'unsafe' modifier."),
            (code, 7, 17, "[Ext.impl.cs] Extern implementation property 'Current' must be static."),
            (code, 8, 5, "[Ext.impl.cs] Extern implementation field 'total' must be 'private const' or 'private static readonly'."),
            (code, 9, 24, "[Ext.impl.cs] Extern implementation property 'Count' must be get-only; mutable static properties are not allowed."),
            (code, 10, 32, "[Ext.impl.cs] Extern implementation method 'Read' must not use the C# 'extern' modifier."),
            (code, 11, 5, "[Ext.impl.cs] Extern implementation field 'Visible' must be private."),
        ], errors);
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
    [InlineData("private-static-event", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static event System.Action? Changed;
            private static partial long Hash__Impl(string input) { Changed?.Invoke(); return input.Length; }
        }
        """, "Changed")]
    [InlineData("static-constructor", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            static ExtFunctions() { }
            private static partial long Hash__Impl(string input) => input.Length;
        }
        """, "constructor ExtFunctions")]
    [InlineData("unsafe-method-modifier", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static unsafe partial long Hash__Impl(string input) => input.Length;
        }
        """, "'unsafe'")]
    [InlineData("conditional-compilation", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
        #if DEBUG
            private static partial long Hash__Impl(string input) => input.Length;
        #else
            private static partial long Hash__Impl(string input) => input.Length + 1;
        #endif
        }
        """, "Conditional compilation")]
    [InlineData("aliased-attribute", """
        using MethodImpl = System.Runtime.CompilerServices.CompilerGeneratedAttribute;
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            [MethodImpl]
            private static partial long Hash__Impl(string input) => input.Length;
        }
        """, "'using' aliases")]
    [InlineData("parameter-attribute", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => Line();
            private static long Line([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;
        }
        """, "CallerLineNumber")]
    [InlineData("accessor-attribute", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static int Seed { [System.Runtime.CompilerServices.CompilerGenerated] get => 3; }
            private static partial long Hash__Impl(string input) => Seed + input.Length;
        }
        """, "CompilerGenerated")]
    [InlineData("disallowed-library-import-attribute", """
        namespace Test.Ext;
        public static partial class ExtFunctions
        {
            private static partial long Hash__Impl(string input) => input.Length;
            [System.Runtime.InteropServices.LibraryImport("libc")]
            private static partial int NativeCall();
        }
        """, "LibraryImport")]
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

    [Fact]
    public void SymlinkedDirectoryEscapingSourceTree_IsRejectedWithTrulic3012()
    {
        var outsideDir = Path.Combine(Path.GetTempPath(), "trulic-outside-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "Ext.impl.cs"), """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial long Hash__Impl(string input) => input.Length;
            }
            public sealed class EscapedHostClass { }
            """);

        var linkDir = Path.Combine(_tempDir, "Link");
        try
        {
            Directory.CreateSymbolicLink(linkDir, outsideDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            try { Directory.Delete(outsideDir, recursive: true); } catch { }
            return;
        }

        try
        {
            Write("Ext.trulic", """
                extern module Test.Ext impl "Link/Ext.impl.cs"

                public extern Hash(input: String): Integer
                """);

            var run = VerifyRunner.Run(_tempDir);
            Assert.Contains(run.Diagnostics, d =>
                d.Code == DiagnosticCodes.ExternImplFileNotFound
                && d.Message.Contains("symbolic link", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(outsideDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExecuteFalse_StillReportsTrulic4025()
    {
        WriteBaseExternModule();
        Write("Ext.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial long Hash__Impl(string input) => input.Length;
            }
            public sealed class ExtraHostType { }
            """);

        var sources = Directory.GetFiles(_tempDir, "*.trulic")
            .Select(p => ParsedSource.Parse(p, File.ReadAllText(p)))
            .ToList();
        var run = VerifyRunner.RunParsed(
            sources,
            cacheRoot: null,
            config: Trulic.Compiler.Config.TrulicProjectConfig.Empty,
            configDirectory: _tempDir,
            proofClaimSink: null,
            cancellationToken: default,
            execute: false);

        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternImplUnrelatedDeclaration);
    }
}
