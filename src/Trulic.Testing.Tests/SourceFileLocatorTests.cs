using System;
using System.Collections.Generic;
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
/// The hostile inputs below are the ones .NET Framework rejected outright.
/// UNC inputs must not reach <c>File.Exists</c>, where name resolution can
/// wait on another machine. The deterministic probe tests cover that boundary.
/// The remaining local hostile inputs re-take the net10.0 path measurement,
/// including the embedded NUL that <c>Path.GetFullPath</c> would reject.
/// </para>
/// </summary>
public class SourceFileLocatorTests
{
    // "Remote" here means UNC syntax only. Mapped drives and mount points are
    // indistinguishable from ordinary local paths at this boundary.
    public static TheoryData<string> RemoteDirectories => new()
    {
        "\\\\server\\share\\",
        "//server/share/",
        "\\\\?\\UNC\\server\\share\\",
        "//?/UNC/server/share/",
        "\\\\?\\unc\\server\\share\\",
    };

    public static TheoryData<string> LocalDevicePaths => new()
    {
        "\\\\?\\C:\\local\\Rule.trulic",
        "//?/C:/local/Rule.trulic",
        "\\\\.\\PhysicalDrive0",
        "//./PhysicalDrive0",
        "\\\\?\\Volume{00000000-0000-0000-0000-000000000000}\\Rule.trulic",
    };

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

    [Theory]
    [MemberData(nameof(RemoteDirectories))]
    public void A_Remote_Manifest_Path_Is_Not_Probed_And_Falls_Back_To_The_Local_FileName(
        string directory)
    {
        var recorded = directory + "Rule.trulic";
        var baseDirectory = Path.Combine("local", "bin");
        var fallback = Path.Combine(baseDirectory, "Rule.trulic");
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            calls.Add(path);
            Assert.NotEqual(recorded, path);
            return path == fallback;
        });

        Assert.Equal(fallback, resolved);
        Assert.Equal([fallback], calls);
    }

    [Theory]
    [MemberData(nameof(RemoteDirectories))]
    public void A_Missing_Remote_Manifest_Path_Probes_Only_The_Local_FileName(string directory)
    {
        var recorded = directory + "Missing.trulic";
        var baseDirectory = Path.Combine("local", "bin");
        var fallback = Path.Combine(baseDirectory, "Missing.trulic");
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            calls.Add(path);
            Assert.NotEqual(recorded, path);
            return false;
        });

        Assert.Equal(recorded, resolved);
        Assert.Equal([fallback], calls);
    }

    [Theory]
    [MemberData(nameof(RemoteDirectories))]
    public void A_Remote_Base_Directory_Is_Never_Probed(string baseDirectory)
    {
        const string recorded = "nested/Rule.trulic";
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            calls.Add(path);
            Assert.Equal(recorded, path);
            return false;
        });

        Assert.Equal(recorded, resolved);
        Assert.Equal([recorded], calls);
    }

    [Theory]
    [MemberData(nameof(LocalDevicePaths))]
    public void A_Local_Device_Path_Remains_A_Direct_Probe(string recorded)
    {
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, "fallback", path =>
        {
            calls.Add(path);
            return path == recorded;
        });

        Assert.Equal(recorded, resolved);
        Assert.Equal([recorded], calls);
    }

    [Fact]
    public void An_Existing_Local_Absolute_Path_Remains_The_First_Probe()
    {
        var recorded = Path.GetFullPath(Path.Combine("local", "Rule.trulic"));
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, "fallback", path =>
        {
            calls.Add(path);
            return path == recorded;
        });

        Assert.Equal(recorded, resolved);
        Assert.Equal([recorded], calls);
    }

    [Fact]
    public void A_Missing_Local_Absolute_Path_Keeps_The_Basename_Fallback()
    {
        var recorded = Path.GetFullPath(Path.Combine("missing", "Rule.trulic"));
        var baseDirectory = Path.Combine("local", "bin");
        var fallback = Path.Combine(baseDirectory, "Rule.trulic");
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            calls.Add(path);
            return path == fallback;
        });

        Assert.Equal(fallback, resolved);
        Assert.Equal([recorded, fallback], calls);
    }

    [Fact]
    public void A_Relative_Path_Keeps_Direct_Native_And_Basename_Probe_Order()
    {
        const string recorded = "nested/Rule.trulic";
        var native = recorded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var baseDirectory = Path.Combine("local", "bin");
        var nativeProbe = Path.Combine(baseDirectory, native);
        var fallback = Path.Combine(baseDirectory, "Rule.trulic");
        var calls = new List<string>();

        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            calls.Add(path);
            return false;
        });

        Assert.Equal(recorded, resolved);
        Assert.Equal([recorded, nativeProbe, fallback], calls);
    }

    /// <summary>
    /// The hostile characters sit in the directory the recorded path names.
    /// UNC directories are deliberately not queried; the local directories do
    /// not exist. The file name is clean and does exist beside the assembly, so
    /// a total <c>Resolve</c> still finds it. This keeps the pins below from
    /// passing on a method that only ever returned its argument.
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
