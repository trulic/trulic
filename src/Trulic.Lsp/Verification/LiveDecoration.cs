using Badge = Trulic.Verification.VerificationPolicy.ClaimBadge.Variants;
using Results = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;
using System.Collections.Generic;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>The state of a live decoration. It travels by name, such as <c>"Failed"</c>, so a client does not depend
/// on the order of the members.</summary>
[Newtonsoft.Json.JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
public enum LiveDecorationState
{
    Unknown,

    Running,

    Verified,

    Sampled,

    Failed,

    Unverified,

    Refused,
}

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
    public static LiveDecoration FromResult(VerificationResult result)
    {
        var badge = Enum.IsDefined(result.State)
            ? Results.ForallDocBadge(result.State.ToPolicy(), result.SampledCases is not null)
            : null;
        var state = badge switch
        {
            Badge.Sampled => LiveDecorationState.Sampled,
            Badge.Proven or Badge.Verified => LiveDecorationState.Verified,
            Badge.Failed => LiveDecorationState.Failed,
            Badge.Unverified => LiveDecorationState.Unverified,
            Badge.Refused => LiveDecorationState.Refused,
            _ => LiveDecorationState.Unknown,
        };
        var shortMessage = state == LiveDecorationState.Sampled && string.IsNullOrEmpty(result.Message)
            ? $"sampled {result.SampledCases} cases (not proven)"
            : result.Message;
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
            ShortMessage: shortMessage,
            Expected: result.Expected,
            Actual: result.Actual,
            Trace: trace);
    }

    public static LiveDecoration Running(EntryDescriptor descriptor) =>
        new(descriptor.Name, descriptor.SourceFile, descriptor.TargetFunction,
            descriptor.Line, descriptor.Column, LiveDecorationState.Running);
}
