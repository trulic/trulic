using System.Collections.Generic;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Per-assertion live state the LSP publishes to the VSCode extension
/// via the <c>trulic/liveDecorations</c> custom notification (ADR-0004).
/// The four states map onto the four-state model ADR-0002 locked.
/// </summary>
public enum LiveDecorationState
{
    /// <summary>Entry has not been queued or run since the last edit.</summary>
    Unknown,

    /// <summary>Entry queued or executing; the scheduler has not yet returned a result.</summary>
    Running,

    /// <summary>Runner executed and the assertion held.</summary>
    Verified,

    /// <summary>Runner executed and the assertion did not hold.</summary>
    Failed,

    /// <summary>Runner timeout, runtime defect, or undischargeable proof.</summary>
    Unverified,

    /// <summary>Encoder or runner deliberately declined.</summary>
    Refused,
}

/// <summary>
/// One row in a <c>trulic/liveDecorations</c> notification: where the
/// decoration sits in a document, what state it's in, and (for failure
/// hover/tooltip) the short message. The VSCode extension translates one
/// of these into a <c>TextEditor.setDecorations</c> call.
/// </summary>
/// <param name="EntryName">Stable identifier matching <see cref="VerificationResult.EntryName"/>.</param>
/// <param name="SourceFile">Path to the originating <c>.trulic</c> file; lets the coordinator route a decoration to its document without a separate lookup.</param>
/// <param name="TargetFunction">Module-qualified FQN of the owning function / transition / projection; lets the client match obligations to a target exactly instead of prefix-matching the entry name.</param>
/// <param name="Line">1-based source line of the entry's anchor.</param>
/// <param name="Column">1-based source column of the entry's anchor.</param>
/// <param name="State">The four-state outcome + Running + Unknown.</param>
/// <param name="ShortMessage">Optional one-line failure message for hover.</param>
/// <param name="Expected">Expected value on a failed row; lets the client open the side-by-side diff editor.</param>
/// <param name="Actual">Actual value on a failed row; the right pane of the diff editor.</param>
/// <param name="Trace">
/// Rendered value-level execution trace lines (#344) for a failed row — the
/// parameter / let binding values (and branch path) captured on the re-run.
/// Null when no trace was captured. The client expands these under the
/// failing decoration's hover.
/// </param>
public sealed record LiveDecoration(
    string EntryName,
    string SourceFile,
    string TargetFunction,
    int Line,
    int Column,
    LiveDecorationState State,
    string? ShortMessage = null,
    string? Expected = null,
    string? Actual = null,
    IReadOnlyList<string>? Trace = null)
{
    /// <summary>
    /// Project a <see cref="VerificationResult"/> into a live decoration
    /// row. The 1-based location fields are taken as published; the state
    /// mapping is byte-for-byte the same as <see cref="VerificationState"/>
    /// extended with the Running/Unknown pre-result states.
    /// </summary>
    public static LiveDecoration FromResult(VerificationResult result)
    {
        var state = result.State switch
        {
            VerificationState.Verified => LiveDecorationState.Verified,
            VerificationState.Failed => LiveDecorationState.Failed,
            VerificationState.Unverified => LiveDecorationState.Unverified,
            VerificationState.Refused => LiveDecorationState.Refused,
            _ => LiveDecorationState.Unknown,
        };
        var trace = result.Trace is { IsEmpty: false } t
            ? ExecutionTraceRenderer.Render(t)
            : null;
        return new LiveDecoration(
            EntryName: result.EntryName,
            SourceFile: result.SourceFile,
            TargetFunction: result.TargetFunction,
            Line: result.Line,
            Column: result.Column,
            State: state,
            ShortMessage: result.Message,
            Expected: result.Expected,
            Actual: result.Actual,
            Trace: trace);
    }

    /// <summary>
    /// Construct a Running placeholder for an entry the scheduler queued
    /// or dispatched but has not yet produced a result for. Lets the
    /// VSCode extension render the spinner glyph in the gap between
    /// "edit lands" and "result lands".
    /// </summary>
    public static LiveDecoration Running(EntryDescriptor descriptor) =>
        new(descriptor.Name, descriptor.SourceFile, descriptor.TargetFunction,
            descriptor.Line, descriptor.Column, LiveDecorationState.Running);
}
