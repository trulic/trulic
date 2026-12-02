using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Trulic.Compiler.Ast;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Content-based stamps for bound host C# <c>impl</c> files. Hashing file
/// bytes instead of reading last-write-time detects edits that land within the
/// same filesystem timestamp tick.
/// </summary>
internal static class HostSourceStamps
{
    public const string MissingStamp = "<missing>";

    public static string HashBytes(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string HashFile(string fullPath)
    {
        ArgumentNullException.ThrowIfNull(fullPath);
        try
        {
            if (!File.Exists(fullPath))
                return MissingStamp;
            using var stream = File.OpenRead(fullPath);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MissingStamp;
        }
    }

    public static Dictionary<string, string> ComputeForPaths(IEnumerable<string> fullPaths)
    {
        ArgumentNullException.ThrowIfNull(fullPaths);
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in fullPaths)
        {
            var normalized = VerificationPipeline.ResolveSourcePath(path);
            if (!stamps.ContainsKey(normalized))
                stamps[normalized] = HashFile(normalized);
        }
        return stamps;
    }

    public static Dictionary<string, string> ComputeForModules(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            var module = modules[i];
            if (module.ImplPaths.Count == 0) continue;
            var baseDir = Path.GetDirectoryName(VerificationPipeline.ResolveSourcePath(modulePaths[i])) ?? ".";
            foreach (var rel in module.ImplPaths)
            {
                if (Path.IsPathRooted(rel)) continue;
                var full = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (!stamps.ContainsKey(full))
                    stamps[full] = HashFile(full);
            }
        }
        return stamps;
    }

    public static bool Matches(
        IReadOnlyDictionary<string, string> expected,
        IReadOnlyDictionary<string, string> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        if (expected.Count != actual.Count) return false;
        foreach (var (path, stamp) in expected)
        {
            if (!actual.TryGetValue(path, out var current)
                || !string.Equals(stamp, current, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public static bool MatchesOnDisk(IReadOnlyDictionary<string, string> expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        foreach (var (path, stamp) in expected)
        {
            if (!string.Equals(HashFile(path), stamp, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
