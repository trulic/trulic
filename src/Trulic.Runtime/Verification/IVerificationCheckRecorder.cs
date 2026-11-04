namespace Trulic.Runtime.Verification;

/// <summary>Optional capture of an independently invoked declaration check.</summary>
public interface IVerificationCheckRecorder
{
    /// <summary>Begins the zero-based clause of the named checked-type owner.</summary>
    int EnterCheckCall(string owner, int clause);
}
