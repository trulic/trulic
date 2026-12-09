using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>Optional capture of an independently invoked declaration check.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationCheckRecorder
{
    /// <summary>Begins the zero-based clause of the named checked-type owner.</summary>
    int EnterCheckCall(string owner, int clause);
}
