using System.Collections.Generic;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Payload of one <c>trulic/liveDecorations</c> notification — the
/// minimal protocol extension ADR-0004 introduces. Lists every live
/// decoration the LSP knows about for one source file, after the most
/// recent edit cycle. The VSCode extension subscribes to this method
/// and translates each entry into a <c>TextEditor.setDecorations</c>
/// call on the matching document.
/// </summary>
/// <param name="Uri">
/// File URI of the document whose decorations changed. The client
/// looks up its open editor by URI; out-of-window files yield no
/// rendering work but the payload still carries them so consumers can
/// stash them for when the file opens.
/// </param>
/// <param name="Decorations">
/// One row per assertion (verify / proof / conjecture / module-VC) the
/// scheduler has produced state for. Order is stable per discharge
/// pass: results are appended in the order the scheduler resolved
/// them, never reordered by the publisher.
/// </param>
public sealed record LiveDecorationsParams(
    string Uri,
    IReadOnlyList<LiveDecoration> Decorations);

/// <summary>
/// Method name for the <c>trulic/liveDecorations</c> server → client
/// notification. Constant so server, client, and tests share one
/// source of truth.
/// </summary>
public static class LiveDecorationsMethod
{
    public const string Name = "trulic/liveDecorations";
}

/// <summary>
/// Abstraction the scheduler holds for sending live-decoration
/// notifications. The LSP server provides a real implementation;
/// tests substitute a recording fake.
/// </summary>
public interface ILiveDecorationPublisher
{
    /// <summary>
    /// Publish the latest live decorations for one source file. The
    /// caller batches decorations from a single discharge pass into one
    /// notification so the client's <c>setDecorations</c> calls cluster.
    /// </summary>
    void Publish(LiveDecorationsParams payload);
}
