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
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The executed rows of a variant, stored under what decides them (ADR-0037).
/// The cache lives under <c>&lt;root&gt;/.trulic/mutation-cache/</c>
/// (gitignored). The key folds the toolchain build, the Roslyn and .NET
/// builds, the process's globalization (<see cref="GlobalizationIdentity"/>),
/// the transitive Logic Hash of the mutated declaration, the selected
/// rows, and <see cref="LogicHasher.ComputeSpecifiedHashes"/> of each row's
/// subject. The runner keys no variant whose <see cref="MutationScope"/> holds
/// extern host C#: host code can keep state across rows, so an outcome can
/// depend on what no key holds, such as the order the rows run in. It inherits every limit of the Logic Hash name
/// closure the proof cache (ADR-0002) also relies on.
/// </summary>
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

    private MutationOutcomeCache(string directory, string environment)
    {
        _directory = directory;
        _environment = environment;
    }

    /// <summary>The directory entries live in.</summary>
    public string CacheDirectory => _directory;

    /// <summary>Open the cache under <paramref name="rootDir"/> for one run.</summary>
    public static MutationOutcomeCache ForRoot(string rootDir) =>
        ForRoot(rootDir, GlobalizationIdentity());

    /// <summary>As <see cref="ForRoot(string)"/>, with the globalization
    /// identity given, so a test can stand for another process.</summary>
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

    /// <summary>
    /// What the rows see of this process's globalization: the named-culture
    /// tailorings the runtime's case mapping uses, and the ICU collation
    /// version. Invariant mode, predefined-cultures-only mode and another ICU
    /// build each give another value, because a row can pass in one and throw
    /// or compare differently in another.
    /// </summary>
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

    /// <summary>The key of one variant over its substituted module set, or null
    /// when the target or a row subject has no hash, so the variant is not cached.</summary>
    public string? Key(
        IReadOnlyList<ModuleDecl> substituted,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        var (hashes, specified) = LogicHasher.ComputeTargetAndSpecifiedHashes(substituted);
        return FormatKey(hashes, specified, targetFqn, selected);
    }

    /// <summary>As <see cref="Key(IReadOnlyList{ModuleDecl}, string, IEnumerable{ValueTuple{string, string}})"/>,
    /// reusing precomputed baseline hashes for unchanged modules.</summary>
    public string? Key(
        LogicHasher.BaselineHashState baseline,
        int moduleIndex,
        ModuleDecl replacement,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        var (hashes, specified) = baseline.ComputeForSubstituted(moduleIndex, replacement);
        return FormatKey(hashes, specified, targetFqn, selected);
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

    /// <summary>The stored fragment for <paramref name="key"/>, or null on a miss.
    /// An entry that does not read, or whose rows are not exactly
    /// <paramref name="selected"/>, is a miss.</summary>
    public ExecutionStage.RunFragment? TryGet(string key, IReadOnlySet<(string TargetFunction, string EntryName)> selected)
    {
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
            [], rows, new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(),
            stored.Executed);
    }

    /// <summary>Store <paramref name="fragment"/> under <paramref name="key"/>.
    /// A run with an error diagnostic lost its execution, possibly for a
    /// transient reason, and is not stored; nor is a run whose rows are not
    /// exactly <paramref name="selected"/>.</summary>
    public void Put(
        string key,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected,
        ExecutionStage.RunFragment fragment)
    {
        if (!fragment.Executed
            || fragment.Results.Any(result => result.Reason == VerificationFailureReason.OperationalResourceFailure)
            || fragment.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            || !CoversExactly(fragment.Results.Select(r => (r.TargetFunction ?? "", r.EntryName)).ToList(), selected))
            return;
        var stored = new Stored(
            fragment.Executed,
            fragment.Results.Select(r => new Row(
                r.EntryName, r.TargetFunction, r.State,
                string.Equals(r.Message, CapturingRunContext.NoOutcomeMessage, StringComparison.Ordinal))).ToList());
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, key + ".json");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(stored));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot write costs the next run its speed, not this run its result.
        }
    }

    /// <summary>Each selected row once, and no other row.</summary>
    private static bool CoversExactly(
        IReadOnlyCollection<(string TargetFunction, string EntryName)> rows,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected) =>
        rows.Count == selected.Count && selected.SetEquals(rows);

    private sealed record Row(string EntryName, string TargetFunction, VerificationState State, bool NoOutcome);

    private sealed record Stored(bool Executed, List<Row> Rows);
}
