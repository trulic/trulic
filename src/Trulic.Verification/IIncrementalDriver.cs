using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// The warm-state verification session surface the LSP scheduler drives
/// (ADR-0004). Extracted as an interface so the scheduling layer can be tested
/// against a controllable fake — one whose <see cref="ExecuteEntries"/> blocks
/// on a gate — to assert the concurrency contract (cancel-on-edit, no edit-lane
/// stall behind a discharge, drain-on-dispose) deterministically, without
/// running real SMT.
///
/// <para>Implementations are <em>not</em> thread-safe: every call must be
/// serialised by the caller. <see cref="VerificationScheduler"/> owns that
/// serialisation through its driver lock.</para>
/// </summary>
public interface IIncrementalDriver : System.IDisposable
{
    /// <summary>Replace (or add) the parsed module at <paramref name="filePath"/>.</summary>
    void ApplyEdit(string filePath, Trulic.Compiler.Ast.ModuleDecl newModule);

    /// <summary>Drop the module at <paramref name="filePath"/>; no-op if unknown.</summary>
    void RemoveModule(string filePath);

    /// <summary>Current per-entry metadata across every module held.</summary>
    IReadOnlyList<EntryDescriptor> ListEntries();

    /// <summary>Transitive Logic Hash per fully-qualified target name.</summary>
    IReadOnlyDictionary<string, ulong> CurrentTargetHashes();

    /// <summary>Execute the requested descriptor batch, returning the run's
    /// diagnostics and per-entry results.</summary>
    DriverRun ExecuteEntries(
        IEnumerable<EntryDescriptor> requested,
        System.Threading.CancellationToken cancellationToken = default);
}
