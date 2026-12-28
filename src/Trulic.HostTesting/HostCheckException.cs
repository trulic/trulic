namespace Trulic.HostTesting;

/// <summary>The host differs from the rule, or a case gave no verdict. The message is the report, and the inner exception
/// is the first one that the host or the rule threw.</summary>
public sealed class HostCheckException : Exception
{
    internal HostCheckException(string report, Exception? innerException)
        : base(report, innerException)
    {
    }
}
