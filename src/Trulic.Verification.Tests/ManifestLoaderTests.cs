using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="ManifestLoader"/> — the Roslyn host loader that
/// compiles emitted Trulic domain code (or accepts a pre-built assembly)
/// and discovers <c>__TrulicVerificationManifest</c> classes within it.
/// </summary>
public class ManifestLoaderTests
{
    private const string ManifestFixture = """
        using System;
        using System.Collections.Generic;
        using Trulic.Runtime.Internal.Verification;

        namespace Fixture.Verification;

        internal static class __TrulicVerificationManifest
        {
            public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = new VerifyEntry[]
            {
                new VerifyEntry(
                    Name: "Sample_Entry_1",
                    SourceFile: "fixture.trulic",
                    Line: 10,
                    Column: 5,
                    Block: "Sample block",
                    LogicHash: 0UL,
                    Run: ctx => ctx.Pass()),
                new VerifyEntry(
                    Name: "Sample_Entry_2",
                    SourceFile: "fixture.trulic",
                    Line: 20,
                    Column: 5,
                    Block: "Failing block",
                    LogicHash: 0UL,
                    Run: ctx => ctx.Fail("got", "wanted", "Failing block")),
            };
        }
        """;

    [Fact]
    public void DiscoverEntries_From_Loaded_Assembly_Returns_All_VerifyEntries()
    {
        var assembly = CompileFixture(ManifestFixture);
        var entries = ManifestLoader.DiscoverEntries(assembly);

        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Name == "Sample_Entry_1");
        Assert.Contains(entries, e => e.Name == "Sample_Entry_2");
    }

    [Fact]
    public void DiscoverEntries_Returns_Empty_When_No_Manifest_Class_Exists()
    {
        var emptyFixture = """
            namespace NoManifest;
            internal static class Other
            {
                public static int Value => 42;
            }
            """;
        var assembly = CompileFixture(emptyFixture);
        var entries = ManifestLoader.DiscoverEntries(assembly);

        Assert.Empty(entries);
    }

    [Fact]
    public void DiscoverEntries_Aggregates_Across_Multiple_Manifest_Types()
    {
        var multiModuleFixture = """
            using System.Collections.Generic;
            using Trulic.Runtime.Internal.Verification;

            namespace ModuleA.Verification
            {
                internal static class __TrulicVerificationManifest
                {
                    public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = new VerifyEntry[]
                    {
                        new VerifyEntry("A1", "a.trulic", 1, 1, "blk", 0UL, ctx => ctx.Pass()),
                    };
                }
            }

            namespace ModuleB.Verification
            {
                internal static class __TrulicVerificationManifest
                {
                    public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = new VerifyEntry[]
                    {
                        new VerifyEntry("B1", "b.trulic", 1, 1, "blk", 0UL, ctx => ctx.Pass()),
                        new VerifyEntry("B2", "b.trulic", 2, 1, "blk", 0UL, ctx => ctx.Pass()),
                    };
                }
            }
            """;

        var assembly = CompileFixture(multiModuleFixture);
        var entries = ManifestLoader.DiscoverEntries(assembly);

        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, e => e.Name == "A1");
        Assert.Contains(entries, e => e.Name == "B1");
        Assert.Contains(entries, e => e.Name == "B2");
    }

    /// <summary>
    /// A manifest compiled against a namesake <c>VerifyEntry</c> from another
    /// assembly — exactly what a domain assembly bound to a different
    /// <c>Trulic.Runtime</c> produces. The fixture declares the type itself
    /// and is compiled without a reference to the real runtime.
    /// </summary>
    private const string ForeignRuntimeFixture = """
        using System;
        using System.Collections.Generic;

        namespace Trulic.Runtime.Internal.Verification
        {
            public sealed record VerifyEntry(string Name, int Line);
        }

        namespace Fixture.Verification
        {
            using Trulic.Runtime.Internal.Verification;

            internal static class __TrulicVerificationManifest
            {
                public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = new VerifyEntry[]
                {
                    new VerifyEntry("Foreign_Entry_1", 10),
                };
            }
        }
        """;

    [Fact]
    public void Discover_Reports_A_Problem_When_VerifyEntries_Binds_Another_Runtime()
    {
        var assembly = CompileFixture(ForeignRuntimeFixture, referenceTrulicRuntime: false);

        var discovery = ManifestLoader.Discover(assembly);

        Assert.Empty(discovery.Entries);
        var problem = Assert.Single(discovery.Problems);
        Assert.Contains("__TrulicVerificationManifest", problem.ManifestType, StringComparison.Ordinal);

        // Both runtime identities must be named: the reader has to see which
        // two assemblies disagree, not just that something failed.
        var ours = typeof(Trulic.Runtime.Internal.Verification.VerifyEntry).Assembly.GetName();
        var theirs = assembly.GetName();
        Assert.Contains(ours.Name!, problem.Message, StringComparison.Ordinal);
        Assert.Contains(theirs.Name!, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discover_Reports_No_Problem_For_A_Readable_Manifest()
    {
        var discovery = ManifestLoader.Discover(CompileFixture(ManifestFixture));

        Assert.Equal(2, discovery.Entries.Count);
        Assert.Empty(discovery.Problems);
    }

    [Fact]
    public void Discover_Tolerates_A_Manifest_Without_ClaimDescriptors()
    {
        // An assembly built by a generator older than ADR-0024 has no
        // ClaimDescriptors field; its verify rows must still arrive.
        var discovery = ManifestLoader.Discover(CompileFixture(ManifestFixture));

        Assert.Equal(2, discovery.Entries.Count);
        Assert.Empty(discovery.Descriptors);
        Assert.Empty(discovery.Problems);
    }

    [Fact]
    public void Discover_Reads_ClaimDescriptors_When_The_Manifest_Carries_Them()
    {
        var fixture = """
            using System.Collections.Generic;
            using Trulic.Runtime.Internal.Verification;

            namespace Descriptors.Verification;

            internal static class __TrulicVerificationManifest
            {
                public static readonly IReadOnlyList<VerifyEntry> VerifyEntries = new VerifyEntry[]
                {
                    new VerifyEntry("V1", "d.trulic", 1, 1, "blk", 0UL, ctx => ctx.Pass()),
                };

                public static readonly IReadOnlyList<ClaimDescriptor> ClaimDescriptors = new ClaimDescriptor[]
                {
                    new ClaimDescriptor("forall_F_p", "d.trulic", 7, 3, "holds", ClaimKind.Forall, "D.F"),
                    new ClaimDescriptor("forall_F_c", "d.trulic", 9, 3, "samples", ClaimKind.Forall, "D.F"),
                };
            }
            """;

        var discovery = ManifestLoader.Discover(CompileFixture(fixture));

        Assert.Empty(discovery.Problems);
        Assert.Equal(new[] { "V1" }, discovery.Entries.Select(e => e.Name));
        Assert.Equal(
            new[] { "forall_F_p", "forall_F_c" },
            discovery.Descriptors.Select(d => d.Name));
        Assert.Equal(
            new[] { Trulic.Runtime.Internal.Verification.ClaimKind.Forall, Trulic.Runtime.Internal.Verification.ClaimKind.Forall },
            discovery.Descriptors.Select(d => d.Kind));
    }

    [Fact]
    public void Discovered_Entries_Execute_Through_VerificationExecutor()
    {
        var assembly = CompileFixture(ManifestFixture);
        var entries = ManifestLoader.DiscoverEntries(assembly);

        var results = VerificationExecutor.Run(entries, CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.Equal(VerificationState.Verified, results[0].State);
        Assert.Equal(VerificationState.Failed, results[1].State);
        Assert.Equal("got", results[1].Actual);
        Assert.Equal("wanted", results[1].Expected);
    }

    /// <summary>
    /// Compiles a snippet against the runtime references and returns
    /// the in-memory <see cref="Assembly"/>. Used by these tests as a
    /// lightweight stand-in for the source generator's output. We pick
    /// up the full trusted-platform-assemblies set so types defined in
    /// netstandard.dll (the surface <c>Trulic.Runtime</c> targets) are
    /// resolvable from the fixture.
    /// </summary>
    private static readonly Lazy<MetadataReference[]> CachedTrustedReferences = new(() =>
    {
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        if (string.IsNullOrEmpty(trusted))
            return [];

        return trusted!
            .Split(Path.PathSeparator)
            .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<MetadataReference> CachedRuntimeReference = new(() =>
        MetadataReference.CreateFromFile(typeof(Trulic.Runtime.Internal.Verification.VerifyEntry).Assembly.Location),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static Assembly CompileFixture(string source, bool referenceTrulicRuntime = true)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        IEnumerable<MetadataReference> references = CachedTrustedReferences.Value;
        if (referenceTrulicRuntime)
            references = references.Append(CachedRuntimeReference.Value);

        var compilation = CSharpCompilation.Create(
            assemblyName: "FixtureAssembly_" + Guid.NewGuid().ToString("N"),
            syntaxTrees: new[] { syntaxTree },
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms);
        if (!emitResult.Success)
        {
            var errors = string.Join(Environment.NewLine,
                emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Fixture compilation failed:\n{errors}");
        }

        ms.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(ms.ToArray());
    }

}
