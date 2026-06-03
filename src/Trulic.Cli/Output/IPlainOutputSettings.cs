namespace Trulic.Cli.Output;

/// <summary>
/// Implemented by command settings that expose the <c>--plain</c> flag, so the
/// shared <see cref="OutputModeInterceptor"/> can force plain-text output (#325)
/// without each command wiring the detection itself.
/// </summary>
internal interface IPlainOutputSettings
{
    /// <summary>Force plain-text output even when stdout is a terminal.</summary>
    bool Plain { get; }
}
