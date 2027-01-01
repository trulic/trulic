namespace Trulic.HostTesting;

/// <summary>The host differs from the rule, or a case gave no verdict. The message is the report, and the inner exception
/// is the first one that the host or the rule threw.</summary>
public sealed class HostCheckException : Exception
{
    internal HostCheckException(HostReport report, Exception? innerException)
        : base(report.ToString(), innerException) => Report = report;

    /// <summary>The same report that a successful check returns, with each failed case and step.</summary>
    public HostReport Report { get; }
}
