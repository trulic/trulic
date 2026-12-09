using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// Captures the typed exception caught by a generated verification manifest row
/// before it is converted into an unverified outcome message.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationExceptionRecorder
{
    void RecordException(Exception exception);
}
