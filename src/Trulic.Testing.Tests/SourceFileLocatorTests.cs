using System;
using System.IO;
using Trulic.Testing.Internal;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// <c>SourceFileLocator.Resolve</c> runs for every row, from
/// <c>VerificationNodes.Locate</c>, and its input is arbitrary text out of
/// another machine's manifest. An exception there takes discovery down for the
/// whole session, so the method must be total: it either finds a path that
/// exists, or hands back what the manifest recorded.
/// <para>
/// An invalid path must not reach the filesystem probe. The injected probe
/// distinguishes that boundary without contacting the host a UNC path names;
/// the real-file cases protect filename fallback across platform separators.
/// </para>
/// </summary>
public class SourceFileLocatorTests
{
    [Theory]
    [InlineData(@"\\server\share\bad:directory\Module.trulic")]
    [InlineData(@"C:\bad:directory\Module.trulic")]
    [InlineData(@"\\?\C:\bad:directory\Module.trulic")]
    [InlineData(@"\\?\UNC\server\share\bad:directory\Module.trulic")]
    public void InvalidDirectoryColon_DoesNotReachTheProbe(string source)
    {
        if (!OperatingSystem.IsWindows()) return;
        var probes = new System.Collections.Generic.List<string>();
        Assert.Equal(source, SourceFileLocator.Resolve(source, string.Empty, path =>
        {
            probes.Add(path);
            return true;
        }));
        Assert.Empty(probes);
    }

    [Theory]
    [InlineData(@"C:\build\Module.trulic")]
    [InlineData(@"C:Module.trulic")]
    [InlineData(@"\\?\C:\build\Module.trulic")]
    [InlineData(@"\\?\UNC\server\share\Module.trulic")]
    [InlineData(@"\\.\C:\build\Module.trulic")]
    [InlineData(@"C:\build\Module.trulic:stream")]
    [InlineData(@"\\?\C:\build\Module.trulic:stream:$DATA")]
    public void ValidWindowsPath_PreservesRecordedPathPriority(string source)
    {
        if (!OperatingSystem.IsWindows()) return;
        var probes = new System.Collections.Generic.List<string>();
        Assert.Equal(source, SourceFileLocator.Resolve(source, @"C:\fallback", path =>
        {
            probes.Add(path);
            return true;
        }));
        Assert.Equal(new[] { source }, probes);
    }

    public static TheoryData<string, bool, bool> ProbePaths
    {
        get
        {
            var data = new TheoryData<string, bool, bool>();
            foreach (var prefix in new[] { "relative/", "C:\\local\\", "\\\\server\\share\\" })
                foreach (var part in new[] { "ok", "\0", "<", ">", "\"", "|", "\u0001", "\u001f", "?", "*" })
                    foreach (var present in new[] { false, true })
                        data.Add(prefix + part + ".trulic", part == "\0" || OperatingSystem.IsWindows() && part != "ok", present);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ProbePaths))]
    public void InvalidPathCharacters_DoNotReachTheFilesystemProbe(string source, bool invalid, bool present)
    {
        var probes = new System.Collections.Generic.List<string>();
        var resolved = SourceFileLocator.Resolve(source, string.Empty, path =>
        {
            probes.Add(path);
            return present;
        });
        Assert.Equal(source, resolved);
        Assert.Equal(invalid ? [] : new[] { source }, probes);
    }

    /// <summary>
    /// Recorded directory prefixes that no longer resolve on this machine, each
    /// carrying characters the old validation refused.
    /// <para>
    /// A RELATIVE prefix is the one that reaches <c>Path.Combine</c>: a rooted
    /// candidate is skipped before the probe, so a rooted NUL never exercises
    /// it. Both forms are here for that reason.
    /// </para>
    /// </summary>
    public static TheoryData<string> HostileDirectories => new()
    {
        "C:\\build<>\"|?*\\",
        "\\\\server\\share<>|\\",
        "build<>\"|?*/",
        "/build\0dir/",
        "build\0dir/",
        "a:b:c/",
        "build\u0001\u001f/",
    };

    /// <summary>
    /// The hostile characters sit in the directory the recorded path names,
    /// which no longer exists. The file name is clean and does exist beside the
    /// assembly, so a total <c>Resolve</c> still finds it — this is the
    /// assertion that would fail if a hostile character stopped the probe
    /// early, and it keeps the pins below from passing on a method that only
    /// ever returned its argument.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Row_Recorded_Under_A_Hostile_Directory_Resolves_By_File_Name(string directory)
    {
        var fileName = "Located-" + Guid.NewGuid().ToString("N") + ".trulic";
        var beside = Path.Combine(AppContext.BaseDirectory, fileName);
        File.WriteAllText(beside, "module Located\n");
        try
        {
            var resolved = SourceFileLocator.Resolve(
                directory + fileName, AppContext.BaseDirectory);

            Assert.Equal(beside, resolved);
        }
        finally
        {
            File.Delete(beside);
        }
    }

    /// <summary>
    /// Nothing on this machine matches, so the recorded path comes back as it
    /// stands. A probed path that does not exist would be an invention.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Hostile_Path_That_Resolves_Nowhere_Comes_Back_Unchanged(string directory)
    {
        var recorded = directory + "Missing-" + Guid.NewGuid().ToString("N") + ".trulic";

        Assert.Equal(recorded, SourceFileLocator.Resolve(recorded, AppContext.BaseDirectory));
    }

    /// <summary>
    /// The empty base directory is the case with no probe to make at all.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Hostile_Path_With_No_Base_Directory_Comes_Back_Unchanged(string directory)
    {
        var recorded = directory + "Missing.trulic";

        Assert.Equal(recorded, SourceFileLocator.Resolve(recorded, string.Empty));
    }
}
