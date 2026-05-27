using System;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Threading;
using Trulic.Runtime.Verification;

namespace Trulic.Verification.Internal;

/// <summary>
/// The runtime's implementation of <see cref="IVerificationRunContext"/>.
/// Captures Pass/Fail/Unverified/Refused calls and RecordBranch
/// invocations during a single Run delegate execution, then surfaces the
/// outcome as a <see cref="VerificationResult"/>. Single-use; the
/// executor creates one per entry.
/// </summary>
internal sealed class CapturingRunContext : IVerificationRunContext
{
    private readonly XxHash64 _traceHash = new();
    private VerificationState? _state;
    private string? _message;
    private string? _actual;
    private string? _expected;
    private bool _branchRecorded;

    public CapturingRunContext(
        DateTimeOffset now,
        Guid causeId,
        ulong seed,
        CancellationToken cancellationToken)
    {
        Now = now;
        CauseId = causeId;
        Seed = seed;
        CancellationToken = cancellationToken;
    }

    public DateTimeOffset Now { get; }
    public Guid CauseId { get; }
    public ulong Seed { get; }
    public CancellationToken CancellationToken { get; }

    public void Pass() => SetOutcome(VerificationState.Verified, null, null, null);

    public void Fail(string actual, string expected, string? message = null) =>
        SetOutcome(VerificationState.Failed, message, actual, expected);

    public void Unverified(string reason) =>
        SetOutcome(VerificationState.Unverified, reason, null, null);

    public void Refused(string reason) =>
        SetOutcome(VerificationState.Refused, reason, null, null);

    public void RecordBranch(int branchId, int outcomeId)
    {
        // Feed the (branchId, outcomeId) tuple into the running xxHash64.
        // Two 32-bit ints packed into a single 8-byte buffer keeps the
        // hash stable across runs and platforms regardless of endianness
        // handling inside xxHash itself (System.IO.Hashing is canonical).
        Span<byte> buffer = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[..4], branchId);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer[4..], outcomeId);
        _traceHash.Append(buffer);
        _branchRecorded = true;
    }

    /// <summary>
    /// Once-only outcome set. If a Run delegate reports multiple
    /// outcomes (which generated code should never do), the first one
    /// wins; subsequent calls are no-ops.
    /// </summary>
    private void SetOutcome(
        VerificationState state, string? message, string? actual, string? expected)
    {
        if (_state.HasValue) return;
        _state = state;
        _message = message;
        _actual = actual;
        _expected = expected;
    }

    public VerificationResult ToResult(VerifyEntry entry, string? exceptionMessage)
    {
        // No outcome reported + no exception → treat as Unverified.
        // Exception bubbled out of the Run delegate → Unverified with the
        // exception message; this catch is the executor's last-line-of-defense
        // when generated code didn't wrap with its own try/catch.
        var state = _state ?? VerificationState.Unverified;
        var message = _message;
        if (exceptionMessage is not null)
        {
            state = VerificationState.Unverified;
            message = exceptionMessage;
        }
        else if (!_state.HasValue)
        {
            message = "Run delegate did not report an outcome.";
        }

        IReadOnlyList<ulong>? hashes = _branchRecorded
            ? new[] { _traceHash.GetCurrentHashAsUInt64() }
            : null;

        return new VerificationResult(
            EntryName: entry.Name,
            SourceFile: entry.SourceFile,
            Line: entry.Line,
            Column: entry.Column,
            State: state,
            Message: message,
            Actual: _actual,
            Expected: _expected,
            TraceHashes: hashes,
            TargetFunction: entry.TargetFunction);
    }
}
