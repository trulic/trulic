namespace Trulic.HostTesting;

/// <summary>The cases that ran, their steps, and what the host exposed. Write its text to the output of the test, because a
/// check that passes can still have parts that the host did not expose.</summary>
public sealed class HostReport
{
    private readonly string _text;

    internal HostReport(string text) => _text = text;

    /// <summary>The report.</summary>
    public override string ToString() => _text;
}
