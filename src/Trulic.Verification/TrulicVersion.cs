using System;
using System.Reflection;

namespace Trulic.Verification;

/// <summary>
/// The Trulic toolchain version that forms one axis of the proof-cache key
/// <c>{logicHash, trulicVersion}</c> (ADR-0002). Read from the assembly's
/// informational version, which <c>Directory.Build.props</c> stamps from the
/// single <c>&lt;Version&gt;</c> source of truth (overridden from the git tag
/// at release). Every release — even a patch that does not touch the encoder —
/// changes this and so clears the cache; the simplicity of a single version
/// axis is bought at the cost of one re-discharge per release (ADR-0002).
/// </summary>
public static class TrulicVersion
{
    /// <summary>The current toolchain version string (e.g. <c>"0.2.0"</c>).</summary>
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        var info = typeof(TrulicVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrEmpty(info))
            return "0.0.0";

        // Strip any source-revision build metadata ("0.2.0+abc123") so the
        // key is stable across local rebuilds of the same version.
        var plus = info!.IndexOf('+');
        return plus >= 0 ? info.Substring(0, plus) : info;
    }
}
