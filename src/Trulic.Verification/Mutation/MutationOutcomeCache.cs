using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

internal sealed class MutationOutcomeCache
{
    private const char Version = '1';

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private readonly string _directory;
    private readonly string _environment;
    private volatile bool _dirExists;

    private MutationOutcomeCache(string directory, string environment)
    {
        _directory = directory;
        _environment = environment;
        _dirExists = Directory.Exists(directory);
    }

    public string CacheDirectory => _directory;

    public static MutationOutcomeCache ForRoot(string rootDir) =>
        ForRoot(rootDir, GlobalizationIdentity());

    internal static MutationOutcomeCache ForRoot(string rootDir, string globalization)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(globalization);
        var environment = new StringBuilder()
            .Append(Version).Append('\0')
            .Append(TrulicVersion.ProofCacheKey).Append('\0')
            .Append(typeof(Compilation).Assembly.ManifestModule.ModuleVersionId.ToString("N")).Append('\0')
            .Append(RuntimeInformation.FrameworkDescription).Append('\0')
            .Append(globalization).Append('\0');
        return new MutationOutcomeCache(Path.Combine(rootDir, ".trulic", "mutation-cache"), environment.ToString());
    }

    internal static string GlobalizationIdentity()
    {
        static string Probe(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is CultureNotFoundException or PlatformNotSupportedException)
            {
                return "!" + e.GetType().Name;
            }
        }

        return string.Join(
            '\0',
            Probe(() => CultureInfo.GetCultureInfo("tr-TR").TextInfo.ToLower("I")),
            Probe(() => CultureInfo.GetCultureInfo("lt-LT").TextInfo.ToLower("I\u0300")),
            Probe(() => CultureInfo.GetCultureInfo("en").CompareInfo.Version is { } v ? $"{v.FullVersion}/{v.SortId}" : ""),
            Probe(() => CultureInfo.InvariantCulture.CompareInfo.Version is { } v ? $"{v.FullVersion}/{v.SortId}" : ""));
    }

    public string? Key(
        IReadOnlyList<ModuleDecl> substituted,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        var (hashes, specified) = LogicHasher.ComputeTargetAndSpecifiedHashes(substituted);
        return FormatKey(hashes, specified, targetFqn, selected);
    }

    public string? Key(
        LogicHasher.BaselineHashState baseline,
        int moduleIndex,
        ModuleDecl replacement,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected,
        PreRewriteResolutions? preResolutions = null,
        FunctionDecl? precomputedRewrittenFn = null,
        ModuleAnalysis? precomputedAnalysis = null)
    {
        var selectedList = selected as IReadOnlyCollection<(string TargetFunction, string EntryName)> ?? selected.ToList();
        var subjects = selectedList.Select(s => s.TargetFunction).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (baseline.TryComputeSubsetForSubstituted(
                moduleIndex, replacement, targetFqn, subjects, out var targetHash, out var subjectHashes,
                preResolutions, precomputedRewrittenFn, precomputedAnalysis))
            return FormatKeyFromValues(targetFqn, targetHash, subjects, subjectHashes, selectedList);

        var (hashes, specified) = baseline.ComputeForSubstituted(moduleIndex, replacement);
        return FormatKey(hashes, specified, targetFqn, selectedList);
    }

    private string FormatKeyFromValues(
        string targetFqn,
        ulong targetHash,
        string[] subjects,
        ulong[] subjectHashes,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        var key = new StringBuilder(_environment);
        key.Append(targetFqn).Append('=').Append(targetHash).Append('\0');
        for (var i = 0; i < subjects.Length; i++)
            key.Append(subjects[i]).Append('=').Append(subjectHashes[i]).Append('\0');
        foreach (var (subject, entry) in selected
                     .OrderBy(s => s.TargetFunction, StringComparer.Ordinal)
                     .ThenBy(s => s.EntryName, StringComparer.Ordinal))
        {
            key.Append(subject).Append('|').Append(entry).Append('\0');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())));
    }

    private string? FormatKey(
        IReadOnlyDictionary<string, ulong> hashes,
        IReadOnlyDictionary<string, ulong> specified,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        if (!hashes.TryGetValue(targetFqn, out var target)) return null;
        var key = new StringBuilder(_environment);
        key.Append(targetFqn).Append('=').Append(target).Append('\0');
        foreach (var subject in selected.Select(s => s.TargetFunction).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!specified.TryGetValue(subject, out var subjectHash)) return null;
            key.Append(subject).Append('=').Append(subjectHash).Append('\0');
        }
        foreach (var (subject, entry) in selected
                     .OrderBy(s => s.TargetFunction, StringComparer.Ordinal)
                     .ThenBy(s => s.EntryName, StringComparer.Ordinal))
        {
            key.Append(subject).Append('|').Append(entry).Append('\0');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())));
    }

    public ExecutionStage.RunFragment? TryGet(string key, IReadOnlySet<(string TargetFunction, string EntryName)> selected)
    {
        if (!_dirExists)
        {
            if (!Directory.Exists(_directory)) return null;
            _dirExists = true;
        }
        var path = Path.Combine(_directory, key + ".json");
        Stored? stored;
        try
        {
            if (!File.Exists(path)) return null;
            stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path), ReadOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
        if (stored is not { Executed: true, Rows: not null }
            || stored.Rows.Any(r => r is null || !Enum.IsDefined(r.State))
            || !CoversExactly(stored.Rows.Select(r => (r.TargetFunction, r.EntryName)).ToList(), selected))
            return null;
        var rows = stored.Rows.Select(r => new VerificationResult(
            r.EntryName, "", 0, 0, r.State,
            Message: r.NoOutcome ? CapturingRunContext.NoOutcomeMessage : null,
            TargetFunction: r.TargetFunction)).ToList();
        return new ExecutionStage.RunFragment(
            [], rows, new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(),
            stored.Executed);
    }

    public void Put(
        string key,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected,
        ExecutionStage.RunFragment fragment)
    {
        var bytes = SerializeForPut(selected, fragment);
        if (bytes is not null)
            WriteBytes(key, bytes);
    }

    internal static byte[]? SerializeForPut(
        IReadOnlySet<(string TargetFunction, string EntryName)> selected,
        ExecutionStage.RunFragment fragment)
    {
        if (!fragment.Executed
            || fragment.Results.Any(result => result.Reason == VerificationFailureReason.OperationalResourceFailure)
            || fragment.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            || !CoversExactly(fragment.Results, selected))
            return null;

        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("Executed", fragment.Executed);
            writer.WriteStartArray("Rows");
            foreach (var r in fragment.Results)
            {
                writer.WriteStartObject();
                writer.WriteString("EntryName", r.EntryName);
                writer.WriteString("TargetFunction", r.TargetFunction);
                writer.WriteNumber("State", (int)r.State);
                writer.WriteBoolean("NoOutcome", string.Equals(r.Message, CapturingRunContext.NoOutcomeMessage, StringComparison.Ordinal));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal void WriteBytes(string key, byte[] bytes)
    {
        var path = Path.Combine(_directory, key + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!_dirExists)
            {
                Directory.CreateDirectory(_directory);
                _dirExists = true;
            }
            try
            {
                File.WriteAllBytes(temp, bytes);
            }
            catch (DirectoryNotFoundException)
            {
                Directory.CreateDirectory(_directory);
                _dirExists = true;
                File.WriteAllBytes(temp, bytes);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot write costs the next run its speed, not this run its result.
        }
    }

    private static bool CoversExactly(
        IReadOnlyList<VerificationResult> results,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected)
    {
        if (results.Count != selected.Count) return false;
        var seen = new HashSet<(string, string)>(results.Count);
        for (var i = 0; i < results.Count; i++)
        {
            var pair = (results[i].TargetFunction ?? "", results[i].EntryName);
            if (!selected.Contains(pair) || !seen.Add(pair)) return false;
        }
        return true;
    }

    private static bool CoversExactly(
        List<(string TargetFunction, string EntryName)> rows,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected) =>
        rows.Count == selected.Count && selected.SetEquals(rows);

    private sealed record Row(string EntryName, string TargetFunction, VerificationState State, bool NoOutcome);

    private sealed record Stored(bool Executed, List<Row> Rows);
}
