using System.Reflection;

namespace Trulic.Compiler.Config;

/// <summary>The version that a part of the toolchain states about itself.</summary>
public static class ToolchainVersion
{
    /// <summary>The package version of <paramref name="assembly"/>, without the commit.</summary>
    public static string Of(Assembly assembly)
    {
        if (assembly is null) throw new ArgumentNullException(nameof(assembly));
        var stated = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(stated))
            return "0.0.0";
        var plus = stated!.IndexOf('+');
        return plus >= 0 ? stated.Substring(0, plus) : stated;
    }

    /// <summary>The release that <paramref name="version"/> names, or null for a build between two releases: MinVer then
    /// adds the number of commits since the tag to the prerelease, as in <c>0.5.0-alpha.0.12</c>.</summary>
    public static string? ReleaseOf(string version)
    {
        if (version is null) throw new ArgumentNullException(nameof(version));
        return version.IndexOf('-') is var dash && dash >= 0 && version.Substring(dash).Split('.').Length > 2 ? null : version;
    }
}
