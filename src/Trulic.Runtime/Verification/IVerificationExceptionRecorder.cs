using System;

namespace Trulic.Runtime.Verification;

/// <summary>
/// Captures the typed exception caught by a generated verification manifest row
/// before it is converted into an unverified outcome message.
/// </summary>
public interface IVerificationExceptionRecorder
{
    void RecordException(Exception exception);
}
