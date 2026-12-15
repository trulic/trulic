using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// ADR-0005 purity gate (TRULIC3011): the verify pipeline ingests the host C#
/// implementation bound to an extern module via its <c>impl "…"</c> clause and
/// rejects impure constructs. Each test writes an extern module + a companion
/// <c>.cs</c> impl to a temp dir and runs <see cref="VerifyRunner"/> end-to-end.
/// </summary>
public class PurityGateTests : IDisposable
{
    private readonly string _tempDir;

    public PurityGateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-purity-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>
    /// Writes a single-extern module bound to a body and runs verify.
    /// <para>
    /// The body keeps the host's own vocabulary — it takes a <c>byte[]</c> and
    /// returns one — and a one-line partial lifts it into the value type the
    /// extern boundary now carries. The gate reads the WHOLE impl file, so a
    /// body in a helper is checked exactly as one in the partial is.
    /// </para>
    /// </summary>
    private VerifyRun RunWithImpl(string returnType, string body, string usings = "")
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): RETURN
            """.Replace("RETURN", returnType));

        var (implType, bodyType, lift) = returnType switch
        {
            "Bytes" => ("TrulicBytes", "byte[]", "TrulicBytes.From(Body(data.ToArray()))"),
            "Integer" => ("int", "int", "Body(data.ToArray())"),
            "String" => ("string", "string", "Body(data.ToArray())"),
            _ => (returnType, returnType, "Body(data.ToArray())"),
        };

        Write("M.impl.cs", $$"""
            using Trulic.Runtime;
            {{usings}}
            namespace Test.Ext;

            public static partial class ExtFunctions
            {
                private static partial {{implType}} Run__Impl(TrulicBytes data) => {{lift}};

                private static {{bodyType}} Body(byte[] data)
                {
                    {{body}}
                }
            }
            """);

        return VerifyRunner.Run(_tempDir);
    }

    private static int CountPurity(VerifyRun run) =>
        run.Diagnostics.Count(d => d.Code == DiagnosticCodes.ImpureExternImplementation);

    // =========================================================================
    // Happy path — pure BCL impl passes the gate
    // =========================================================================

    [Fact]
    public void PureCryptoImpl_PassesGate()
    {
        var run = RunWithImpl(
            "Bytes",
            "return System.Security.Cryptography.SHA256.HashData(data);");

        // A purity count of zero is only worth reading over the program the
        // cell means to test. Two ways it is not: a run that never reached the
        // gate (an unresolved import, `StdlibExternModule_PassesPurityGate`),
        // and a run that reached it over a program that never compiled — the
        // gate reads a semantic model of a compilation WITH errors, so it
        // still answers, about a shape the extern boundary had already
        // rejected. Both read exactly like a pass, so the cell states which
        // errors it expects before it reads the count.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(0, CountPurity(run));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC0001");
    }

    [Fact]
    public void StaticReadonlyLookupTable_IsAllowed()
    {
        // The canonical crypto S-box shape: a `static readonly` array used as a
        // constant table must NOT trip the mutable-static rule.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static readonly int[] Table = { 1, 2, 3 };
                private static partial long Run__Impl(TrulicBytes data) => Table[data.Length % 3];
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // A purity count of zero is only worth reading over the program the
        // cell means to test. Two ways it is not: a run that never reached the
        // gate (an unresolved import, `StdlibExternModule_PassesPurityGate`),
        // and a run that reached it over a program that never compiled — the
        // gate reads a semantic model of a compilation WITH errors, so it
        // still answers, about a shape the extern boundary had already
        // rejected. Both read exactly like a pass, so the cell states which
        // errors it expects before it reads the count.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(0, CountPurity(run));
    }

    // =========================================================================
    // The boundary type — an impl cannot take or hold a writable array
    // =========================================================================

    /// <summary>
    /// The purity gate bans ambient reads, <c>unsafe</c> and mutable statics,
    /// and it does not check argument mutation. The TYPE closes that half: a
    /// <c>Bytes</c> parameter is a <c>TrulicBytes</c>, so an impl written
    /// against a <c>byte[]</c> does not bind to the declaration at all.
    /// </summary>
    [Fact]
    public void AnImplTakingAWritableArray_DoesNotCompile()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Bytes
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial byte[] Run__Impl(byte[] data) => data;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var failures = run.Diagnostics.Where(d => d.Code == "TRULIC0001").ToList();
        Assert.Equal(2, failures.Count);
        Assert.Contains(failures, d => d.Message.Contains(
            "Partial method 'ExtFunctions.Run__Impl(TrulicBytes)' must have an implementation part",
            StringComparison.Ordinal));
        Assert.Contains(failures, d => d.Message.Contains(
            "No defining declaration found for implementing declaration of partial method "
            + "'ExtFunctions.Run__Impl(byte[])'",
            StringComparison.Ordinal));

        // Same shape as the clean cells: every error must be one this cell
        // named, or the purity count below is read off a run that stopped for
        // an unrelated reason.
        Assert.All(
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error),
            d => Assert.Equal("TRULIC0001", d.Code));
        Assert.Equal(0, CountPurity(run));
    }

    /// <summary>
    /// Three mutating bodies, none of them representable against the value:
    /// it grants no write.
    /// </summary>
    [Theory]
    [InlineData(
        "data[0] = 0; return data;",
        "Property or indexer 'TrulicBytes.this[long]' cannot be assigned to -- it is read only")]
    [InlineData(
        "System.Array.Reverse(data); return data;",
        "Argument 1: cannot convert from 'Trulic.Runtime.TrulicBytes' to 'System.Array'")]
    [InlineData(
        "System.Array.Clear(data, 0, data.Length); return data;",
        "Argument 1: cannot convert from 'Trulic.Runtime.TrulicBytes' to 'System.Array'")]
    public void AMutatingImplBody_DoesNotCompile(string body, string expectedError)
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Bytes
            """);
        Write("M.impl.cs", $$"""
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial TrulicBytes Run__Impl(TrulicBytes data)
                {
                    {{body}}
                }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var failure = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC0001");
        Assert.EndsWith(expectedError, failure.Message, StringComparison.Ordinal);

        // Same shape as the clean cells: every error must be one this cell
        // named, or the purity count below is read off a run that stopped for
        // an unrelated reason.
        Assert.All(
            run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error),
            d => Assert.Equal("TRULIC0001", d.Code));
        Assert.Equal(0, CountPurity(run));
    }

    /// <summary>
    /// A read-only view is read-only against the TYPE SYSTEM.
    /// <c>MemoryMarshal</c> reaches the array behind <c>AsSpan()</c> and
    /// <c>Memory</c>, so the immutability claim rests on the gate refusing it —
    /// which it does under the whole <c>System.Runtime.InteropServices</c>
    /// namespace. Without this the claim in ADR-0033 has no red counterpart.
    /// </summary>
    [Fact]
    public void AnImplReachingThroughAReadOnlyView_FiresTrulic3011()
    {
        var run = RunWithImpl(
            "Integer",
            "if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray("
            + "new System.ReadOnlyMemory<byte>(data), out var segment)) "
            + "{ segment.Array![0] = 0; } return data.Length;");

        var diag = Assert.Single(
            run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains(
            "System.Runtime.InteropServices", diag.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // Error path — each impurity category fires TRULIC3011
    // =========================================================================

    [Theory]
    [InlineData("filesystem", "return System.IO.File.ReadAllBytes(\"/etc/passwd\");", "System.IO.File")]
    [InlineData("console", "System.Console.WriteLine(\"x\"); return data;", "System.Console")]
    [InlineData("clock", "return System.BitConverter.GetBytes(System.DateTime.UtcNow.Ticks);", "System.DateTime.UtcNow")]
    [InlineData("guid", "return System.Guid.NewGuid().ToByteArray();", "System.Guid.NewGuid")]
    [InlineData("random", "return System.BitConverter.GetBytes(new System.Random().Next());", "System.Random")]
    [InlineData("environment", "return System.Text.Encoding.UTF8.GetBytes(System.Environment.MachineName);", "System.Environment")]
    [InlineData("crypto-rng", "var b = new byte[4]; System.Security.Cryptography.RandomNumberGenerator.Fill(b); return b;", "RandomNumberGenerator")]
    // The host reads zone rules from the operating system and names zones
    // differently on each platform, so two machines disagree while both rules
    // stay pure. Trulic ships its own release (#795, ADR-0029).
    [InlineData("host-zone-data", "return System.Text.Encoding.UTF8.GetBytes(System.TimeZoneInfo.Local.Id);", "System.TimeZoneInfo")]
    [InlineData("host-zone-lookup", "return System.Text.Encoding.UTF8.GetBytes(System.TimeZoneInfo.FindSystemTimeZoneById(\"UTC\").Id);", "System.TimeZoneInfo")]
    // Six routes turn a value into another value using the machine's zone, and
    // none of them names a zone in the source text. Each was ALLOWED while only
    // the named API was banned (#795, ADR-0029).
    [InlineData("zone-to-local-time", "return System.BitConverter.GetBytes(new System.DateTime(2026, 1, 1).ToLocalTime().Ticks);", "ToLocalTime")]
    [InlineData("zone-to-universal-time", "return System.BitConverter.GetBytes(new System.DateTime(2026, 1, 1).ToUniversalTime().Ticks);", "ToUniversalTime")]
    [InlineData("zone-offset-to-local-time", "return System.BitConverter.GetBytes(System.DateTimeOffset.UnixEpoch.ToLocalTime().Ticks);", "ToLocalTime")]
    [InlineData("zone-local-date-time", "return System.BitConverter.GetBytes(System.DateTimeOffset.UnixEpoch.LocalDateTime.Ticks);", "LocalDateTime")]
    [InlineData("zone-local-kind", "return System.BitConverter.GetBytes((int)System.DateTimeKind.Local);", "Local")]
    [InlineData("zone-implicit-promotion", "System.DateTimeOffset o = new System.DateTime(2026, 1, 1); return System.BitConverter.GetBytes(o.Ticks);", "DateTimeOffset")]
    // The same promotion written out. The denylist cannot express it: matching
    // drops the signature, so banning the constructor by name would take the
    // legal two-argument form with it.
    [InlineData("zone-explicit-promotion", "return System.BitConverter.GetBytes(new System.DateTimeOffset(new System.DateTime(2026, 1, 1)).Ticks);", "DateTimeOffset")]
    [InlineData("zone-target-typed-promotion", "System.DateTimeOffset o = new(new System.DateTime(2026, 1, 1)); return System.BitConverter.GetBytes(o.Ticks);", "DateTimeOffset")]
    public void ImpureApi_FiresTrulic3011_NamingTheApi(string _, string body, string expectedSymbolFragment)
    {
        var run = RunWithImpl("Bytes", body);

        var diag = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains(expectedSymbolFragment, diag.Message);
        // The message names the impl file so a multi-impl library can locate it.
        Assert.Contains("[M.impl.cs]", diag.Message);
        Assert.True(diag.Location.Line > 0);
        Assert.True(run.HasFailures || run.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void UnusedBannedUsing_DoesNotFire()
    {
        // An import of a banned namespace that is never *called* is not impurity
        // (the call site, not the `using`, is what the gate flags).
        var run = RunWithImpl(
            "Bytes",
            "return System.Security.Cryptography.SHA256.HashData(data);",
            usings: "using System.Net.Http;");

        // A purity count of zero is only worth reading over the program the
        // cell means to test. Two ways it is not: a run that never reached the
        // gate (an unresolved import, `StdlibExternModule_PassesPurityGate`),
        // and a run that reached it over a program that never compiled — the
        // gate reads a semantic model of a compilation WITH errors, so it
        // still answers, about a shape the extern boundary had already
        // rejected. Both read exactly like a pass, so the cell states which
        // errors it expects before it reads the count.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(0, CountPurity(run));
    }

    [Fact]
    public void AliasQualifiedBannedCall_FiresTrulic3011()
    {
        // `using F = System.IO.File;` then `F.ReadAllBytes(...)` must still be
        // caught — the alias renames only the token, not the resolved symbol.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Bytes
            """);
        Write("M.impl.cs", """
            using F = System.IO.File;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial TrulicBytes Run__Impl(TrulicBytes data) => TrulicBytes.From(F.ReadAllBytes("x"));
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.True(CountPurity(run) >= 1);
    }

    [Fact]
    public void RngBypassViaAesCreate_FiresTrulic3011()
    {
        // Aes.Create().Key obtains RNG-generated bytes without naming
        // RandomNumberGenerator; the base-class ban on SymmetricAlgorithm
        // (matched up the inheritance chain) closes the loophole.
        var run = RunWithImpl("Bytes", "return System.Security.Cryptography.Aes.Create().Key;");
        Assert.True(CountPurity(run) >= 1);
    }

    [Theory]
    [InlineData("return System.BitConverter.GetBytes(System.AppContext.BaseDirectory.Length);", "System.AppContext")]
    [InlineData("return System.BitConverter.GetBytes(System.AppDomain.CurrentDomain.Id);", "System.AppDomain")]
    [InlineData("return System.BitConverter.GetBytes(System.Runtime.CompilerServices.Unsafe.SizeOf<byte>());", "System.Runtime.CompilerServices.Unsafe")]
    public void AmbientStateAndTypeSafetyBypass_FireTrulic3011(string body, string expectedSymbolFragment)
    {
        var run = RunWithImpl("Bytes", body);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains(expectedSymbolFragment));
    }

    [Fact]
    public void CurrentCultureStringComparison_FiresTrulic3011()
    {
        var run = RunWithImpl("Integer",
            "return string.Compare(\"a\", \"b\", System.StringComparison.CurrentCulture);");
        Assert.True(CountPurity(run) >= 1);
    }

    [Fact]
    public void TaskUsage_IsCaught_ViaThreadingBan()
    {
        // System.Threading.Tasks is under System.Threading, so Task and its
        // Result/Wait members are already caught by the namespace ban.
        var run = RunWithImpl("Bytes",
            "return System.Threading.Tasks.Task.FromResult(data).Result;");
        Assert.True(CountPurity(run) >= 1);
    }

    [Fact]
    public void StaticAutoPropertyWithSetter_FiresTrulic3011()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static int Counter { get; set; }
                private static partial int Run__Impl(TrulicBytes data) { Counter = data.Length; return Counter; }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains("mutable static property"));
    }

    [Fact]
    public void StaticGetOnlyProperties_AreAllowed()
    {
        // Get-only static properties (expression-bodied and accessor-list forms)
        // are constants by another name — they must NOT trip the mutable-static
        // rule, exercising the non-set accessor paths.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static int Expr => 7;
                private static int GetOnly { get; } = 9;
                private static partial long Run__Impl(TrulicBytes data) => Expr + GetOnly + data.Length;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // A purity count of zero is only worth reading over the program the
        // cell means to test. Two ways it is not: a run that never reached the
        // gate (an unresolved import, `StdlibExternModule_PassesPurityGate`),
        // and a run that reached it over a program that never compiled — the
        // gate reads a semantic model of a compilation WITH errors, so it
        // still answers, about a shape the extern boundary had already
        // rejected. Both read exactly like a pass, so the cell states which
        // errors it expects before it reads the count.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(0, CountPurity(run));
    }

    [Fact]
    public void StaticEventWithAccessors_FiresTrulic3011()
    {
        // An accessor-bodied static event (EventDeclarationSyntax, distinct from
        // the field-like EventFieldDeclarationSyntax) is still mutable static state.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            using System;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static event EventHandler Evt { add { } remove { } }
                private static partial int Run__Impl(TrulicBytes data) { Evt += (_, _) => { }; return data.Length; }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains("static event"));
    }

    [Fact]
    public void StaticEvent_FiresTrulic3011()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            using System;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static event EventHandler? Changed;
                private static partial int Run__Impl(TrulicBytes data) { Changed?.Invoke(null, EventArgs.Empty); return data.Length; }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains("static event"));
    }

    [Fact]
    public void UnsafeMethodModifier_FiresTrulic3011()
    {
        // `unsafe` as a method modifier (not a block) — caught at the token level.
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static unsafe partial int Run__Impl(TrulicBytes data) { return data.Length; }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains("unsafe"));
    }

    [Fact]
    public void MutableStaticField_FiresTrulic3011()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static int _counter;
                private static partial int Run__Impl(TrulicBytes data) { _counter++; return _counter; }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Equal(1, CountPurity(run));
        Assert.Contains("mutable static field", run.Diagnostics.Single(d => d.Code == DiagnosticCodes.ImpureExternImplementation).Message);
    }

    [Fact]
    public void UnsafeBlock_FiresTrulic3011()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Integer
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial int Run__Impl(TrulicBytes data)
                {
                    unsafe { fixed (byte* p = data) { return *p; } }
                }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.True(CountPurity(run) >= 1);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ImpureExternImplementation && d.Message.Contains("unsafe"));
    }

    [Fact]
    public void MultipleViolations_AreAllReported()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "M.impl.cs"

            public extern Run(data: Bytes): Bytes
            """);
        Write("M.impl.cs", """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial TrulicBytes Run__Impl(TrulicBytes data)
                {
                    System.Console.WriteLine("a");
                    var n = System.DateTime.Now;
                    return System.IO.File.ReadAllBytes("x");
                }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        // Three distinct impure APIs on three distinct lines.
        Assert.Equal(3, CountPurity(run));
    }

    // =========================================================================
    // Missing impl file — TRULIC3012
    // =========================================================================

    // =========================================================================
    // The real stdlib impls must pass the gate end-to-end
    // =========================================================================

    [Theory]
    [InlineData("Security.trulic", "Security.impl.cs")]
    [InlineData("Encoding.trulic", "Encoding.impl.cs")]
    public void StdlibExternModule_PassesPurityGate(string trulicName, string implName)
    {
        var stdlibDir = FindStdlibDir();
        CopyWithImports(stdlibDir, trulicName);
        File.Copy(Path.Combine(stdlibDir, implName), Path.Combine(_tempDir, implName));

        var run = VerifyRunner.Run(_tempDir);

        // ANY analysis error, not only the two named below. A missing import
        // stops the run before the purity gate, so a purity count of zero over
        // a program that never reached the gate reads exactly like a pass —
        // which is what an unresolved `Standard.Digests` did here.
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(0, CountPurity(run));
        Assert.DoesNotContain(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ExternImplFileNotFound || d.Code == "TRULIC0001");
    }

    /// <summary>
    /// The module and every stdlib module it imports, transitively. Reading the
    /// import list rather than naming the dependency keeps the fixture honest
    /// when a stdlib module gains one.
    /// </summary>
    private void CopyWithImports(string stdlibDir, string trulicName)
    {
        var pending = new Queue<string>([trulicName]);
        var copied = new HashSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (!copied.Add(name)) continue;
            var source = Path.Combine(stdlibDir, name);
            if (!File.Exists(source)) continue;
            File.Copy(source, Path.Combine(_tempDir, name), overwrite: true);
            foreach (var import in TrulicParser.Parse(File.ReadAllText(source)).Imports)
            {
                var last = import.ModulePath!.Split('.')[^1];
                pending.Enqueue(last + ".trulic");
            }
        }
    }

    private static string FindStdlibDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "stdlib");
            if (File.Exists(Path.Combine(candidate, "Security.trulic")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository 'stdlib' directory.");
    }

    [Fact]
    public void MissingImplFile_FiresTrulic3012()
    {
        Write("M.trulic", """
            extern module Test.Ext impl "Nope.impl.cs"

            public extern Run(data: Bytes): Bytes
            """);

        var run = VerifyRunner.Run(_tempDir);
        var diag = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternImplFileNotFound);
        Assert.Contains("Nope.impl.cs", diag.Message);
        Assert.Contains("Test.Ext", diag.Message);
    }

    [Fact]
    public void ParentTraversalImplPath_IsRejected()
    {
        // A `../` escape would bind a file outside the library source tree.
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(outside, "namespace X; public static class Y { }");
        try
        {
            Write("M.trulic", """
                extern module Test.Ext impl "../evil.impl.cs"

                public extern Run(data: Bytes): Bytes
                """);

            var run = VerifyRunner.Run(_tempDir);
            var diag = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ExternImplFileNotFound);
            Assert.Contains("outside the declaring", diag.Message);
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void AbsoluteImplPath_IsRejected()
    {
        // Path.Combine returns an absolute second arg verbatim, bypassing baseDir;
        // an absolute impl path must be rejected so verification stays portable.
        var abs = Path.Combine(Path.GetTempPath(), "abs-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(abs, "namespace X; public static class Y { }");
        try
        {
            Write("M.trulic", $"""
                extern module Test.Ext impl "{abs.Replace("\\", "/")}"

                public extern Run(data: Bytes): Bytes
                """);

            var run = VerifyRunner.Run(_tempDir);
            Assert.Contains(run.Diagnostics, d =>
                d.Code == DiagnosticCodes.ExternImplFileNotFound && d.Message.Contains("absolute paths are not allowed"));
        }
        finally { File.Delete(abs); }
    }

    [Fact]
    public void AbsoluteImplPath_EvenUnderSourceDir_IsRejected()
    {
        // An absolute path that *does* point inside the source tree still binds
        // to a machine-local checkout location; it must be rejected too.
        File.WriteAllText(Path.Combine(_tempDir, "Inside.impl.cs"),
            "using Trulic.Runtime; namespace Test.Ext; public static partial class ExtFunctions { private static partial TrulicBytes Run__Impl(TrulicBytes data) => data; }");
        var absInside = Path.Combine(_tempDir, "Inside.impl.cs").Replace("\\", "/");

        Write("M.trulic", $"""
            extern module Test.Ext impl "{absInside}"

            public extern Run(data: Bytes): Bytes
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.Contains(run.Diagnostics, d =>
            d.Code == DiagnosticCodes.ExternImplFileNotFound && d.Message.Contains("absolute paths are not allowed"));
    }

    [Fact]
    public void SymlinkedImplEscapingSourceTree_IsRejected()
    {
        // A symlink under the module dir whose target is outside the tree must
        // be rejected — the lexical IsUnder check passes, but the resolved final
        // target escapes, and File.ReadAllText would otherwise follow the link.
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(outside,
            "using Trulic.Runtime; namespace Test.Ext; public static partial class ExtFunctions { private static partial TrulicBytes Run__Impl(TrulicBytes data) => data; }");
        var link = Path.Combine(_tempDir, "Linked.impl.cs");
        try
        {
            File.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return; // symlink creation unavailable (e.g. unprivileged Windows) — skip.
        }

        try
        {
            Write("M.trulic", """
                extern module Test.Ext impl "Linked.impl.cs"

                public extern Run(data: Bytes): Bytes
                """);

            var run = VerifyRunner.Run(_tempDir);
            Assert.Contains(run.Diagnostics, d =>
                d.Code == DiagnosticCodes.ExternImplFileNotFound && d.Message.Contains("symbolic link"));
        }
        finally { File.Delete(outside); }
    }

    /// <summary>
    /// The denylist reader refuses an entry that carries a signature.
    /// <para>
    /// An entry is stored VERBATIM, and the lookup key is the doc id with its
    /// signature removed. So such an entry can never match. It reads as a rule
    /// and is not one. This drives the real reader over a synthetic entry. A
    /// gate on a string in the file certifies only the string.
    /// </para>
    /// </summary>
    [Fact]
    public void ADenylistEntryCarryingASignature_IsRefusedAtLoad()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            Purity.PurityGate.ReadBannedSymbols(
                new StringReader("M:System.DateTimeOffset.#ctor(System.DateTime)")));

        Assert.Contains("#ctor(System.DateTime)", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The signature-free spellings still load, so the guard above bites on the
    /// signature rather than on the entry shape.
    /// </summary>
    [Fact]
    public void ASignatureFreeEntry_Loads()
    {
        var loaded = Purity.PurityGate.ReadBannedSymbols(new StringReader(
            "# a note\nT:System.TimeZoneInfo\nM:System.DateTimeOffset.#ctor ; banned\n"));

        Assert.Equal(
            new[] { "M:System.DateTimeOffset.#ctor", "T:System.TimeZoneInfo" },
            loaded.OrderBy(e => e, StringComparer.Ordinal).ToArray());
    }

    /// <summary>The SHIPPED denylist loads, so the guard is not a rule the
    /// committed file already breaks.</summary>
    [Fact]
    public void TheShippedDenylist_Loads()
    {
        var run = RunWithImpl("Integer", "return 1;");

        Assert.DoesNotContain(
            run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
    }
}
