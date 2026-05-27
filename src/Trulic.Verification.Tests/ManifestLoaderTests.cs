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
        using Trulic.Runtime.Verification;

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
            using Trulic.Runtime.Verification;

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
    private static Assembly CompileFixture(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = TrustedAssemblyReferences()
            .Append(MetadataReference.CreateFromFile(
                typeof(Trulic.Runtime.Verification.VerifyEntry).Assembly.Location))
            .ToArray();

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

    private static IEnumerable<MetadataReference> TrustedAssemblyReferences()
    {
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        if (string.IsNullOrEmpty(trusted))
            return System.Array.Empty<MetadataReference>();

        return trusted!
            .Split(Path.PathSeparator)
            .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
    }
}
