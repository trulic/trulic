using System;

namespace Trulic.Runtime.Verification;

/// <summary>
/// One entry in the per-module <c>__TrulicVerificationManifest</c>
/// emitted by the source generator. Each entry corresponds to a single
/// <c>verify</c> assertion in the source <c>.trulic</c> file. The
/// unified verification runtime (ADR-0002) walks the manifest's
/// <c>VerifyEntries</c> array and invokes each <c>Run</c> delegate.
/// <para>
/// Living in <c>Trulic.Runtime</c> (netstandard2.0) so the emitted
/// manifest in adopter assemblies can reference it without a
/// transitive dependency on the runtime executor or Z3.
/// </para>
/// </summary>
/// <param name="Name">
/// Stable test-style identifier for the entry — typically
/// <c>{Function}_{SanitisedBlockName}[_Case{i}]</c>. Used for
/// diagnostic stable IDs and TRX/JUnit export.
/// </param>
/// <param name="SourceFile">Path to the <c>.trulic</c> source file.</param>
/// <param name="Line">Source line of the verify assertion.</param>
/// <param name="Column">Source column of the verify assertion.</param>
/// <param name="Block">The verify block's title (the string after the <c>verify</c> keyword).</param>
/// <param name="LogicHash">
/// Per-entry hash for <c>{logicHash, trulicVersion}</c> cache keys
/// (ADR-0002). The source generator emits the real per-entry logic
/// hash when the module context is available; <c>0UL</c> is only the
/// fallback for an entry whose target could not be resolved.
/// </param>
/// <param name="Run">
/// Invokes the verification: calls the function under test, evaluates
/// the expectation, and reports the outcome through the
/// <see cref="IVerificationRunContext"/>.
/// </param>
/// <param name="TargetFunction">
/// Fully-qualified name of the function (or transition / projection)
/// the verify exercises. Used by the runtime distinct-trace aggregator
/// (#42) to group sibling verify rows under the same obligation:
/// after execution the runtime checks that the count of distinct
/// <c>TraceHashes</c> across all entries with the same
/// <c>TargetFunction</c> meets the analyzer's required-distinct-traces
/// floor. Empty when not applicable (host-injected entries).
/// </param>
public sealed record VerifyEntry(
    string Name,
    string SourceFile,
    int Line,
    int Column,
    string Block,
    ulong LogicHash,
    Action<IVerificationRunContext> Run,
    string TargetFunction = "");
