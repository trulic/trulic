using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Golden-file snapshot of the full <see cref="ManifestEmitter"/> output. The
/// existing <see cref="ManifestEmitterTests"/> assert individual substrings of
/// the emitted manifest; mutation run #32 found <c>ManifestEmitter.cs</c> with
/// 283 surviving mutants — the single largest weak spot in the run — because no
/// test pinned the whole emitted text. This golden does: every entry name,
/// string literal, namespace, and statement in the manifest is compared
/// byte-for-byte, so a mutation to any of them fails here.
/// <para>
/// The fixture is the shared <c>language-tour.trulic</c> (functions with verify
/// blocks, an entity with transitions, and a projection — every manifest entry
/// kind). Output is deterministic: the public <see cref="ManifestEmitter.Emit(Trulic.Compiler.Ast.ModuleDecl)"/>
/// overload uses an empty source path and zero logic hashes (hash computation
/// is pinned separately by the LogicHasher tests).
/// </para>
/// <para>Refresh after an intentional manifest change with <c>UPDATE_GOLDENS=1</c>.</para>
/// </summary>
public class ManifestEmitterGoldenTests
{
    private static readonly string SyntaxSnapshotsDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Syntax", "Snapshots");

    private static readonly string CodegenSnapshotsDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots");

    private static readonly string GoldenPath =
        Path.Combine(CodegenSnapshotsDir, "manifest-language-tour.txt");

    [Fact]
    public void Manifest_MatchesGolden()
    {
        // Normalize to LF so emitted verify-entry line/column positions don't
        // depend on the checkout's line endings.
        var source = File.ReadAllText(Path.Combine(SyntaxSnapshotsDir, "language-tour.trulic"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);

        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.Single(outputs); // one manifest file per module — pin the count too

        var rendered = $"// HintName: {outputs[0].HintName}\n{outputs[0].SourceText}";
        GoldenFile.AssertMatches(GoldenPath, rendered,
            "Manifest emitter output drift — a verify entry, literal, namespace, " +
            "or statement in the emitted manifest changed.");
    }

    /// <summary>
    /// Pins the whole manifest emitted for the DomainOutcome kitchen-sink
    /// (#501): the equality/pattern Run bodies of emit-capable functions must
    /// unwrap <c>DomainOutcome&lt;T&gt;.Result</c> (and <c>Result.Value</c> when
    /// they also reject), and the per-emitted-field mismatch must render the
    /// expected value with the field path as the message. A regression to any
    /// of these unwrap/render statements fails here, not just at runtime.
    /// </summary>
    [Fact]
    public void EmitsManifest_MatchesGolden()
    {
        var source = File.ReadAllText(Path.Combine(CodegenSnapshotsDir, "emits-outcomes.trulic"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);

        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.Single(outputs);

        var rendered = $"// HintName: {outputs[0].HintName}\n{outputs[0].SourceText}";
        GoldenFile.AssertMatches(
            Path.Combine(CodegenSnapshotsDir, "manifest-emits-outcomes.txt"), rendered,
            "DomainOutcome-aware manifest output drift — a verify Run body's " +
            "DomainOutcome/Result unwrap or emits-field mismatch rendering changed.");
    }

    /// <summary>
    /// Pins the whole manifest emitted for a <c>contextual</c> function, which
    /// is where a capability INPUT is lowered. The sibling
    /// <c>CodegenSnapshotTests</c> golden covers the same fixture's declaration
    /// side — the parameter's type, its camel-cased name, and the
    /// <c>ToUniversalTime</c> normalization — and stops there, because
    /// <c>CSharpEmitter</c> does not emit the manifest. So the argument a verify
    /// row's <c>moment:</c> becomes was pinned by nothing, and a divergence
    /// between the type analysis binds that input into and the type codegen
    /// coerced it to lived in the emitted C# of two shipped examples until a
    /// review found it (#839).
    /// <para>
    /// Two facts only this golden carries: the argument is the coercion for the
    /// capability's DECLARED Trulic type (<c>Instant</c>, whose C# mapping is
    /// the parameter's own <c>DateTimeOffset</c>), and the emitted argument NAME
    /// is the declared capability camel-cased rather than the row's label —
    /// the row spelling <c>MOMENT:</c> must still reach the parameter
    /// <c>moment</c>.
    /// </para>
    /// </summary>
    [Fact]
    public void CapabilityManifest_MatchesGolden()
    {
        var source = File.ReadAllText(Path.Combine(CodegenSnapshotsDir, "capabilities.trulic"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);

        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.Single(outputs);

        var rendered = $"// HintName: {outputs[0].HintName}\n{outputs[0].SourceText}";
        GoldenFile.AssertMatches(
            Path.Combine(CodegenSnapshotsDir, "manifest-capabilities.txt"), rendered,
            "Capability manifest output drift — the type a capability input is " +
            "coerced through, or the argument name it is passed under, changed.");
    }
}
