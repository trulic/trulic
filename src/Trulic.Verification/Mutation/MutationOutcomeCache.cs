using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Spike (#1201): the executed rows of a variant, keyed by what decides them.
/// A row's outcome on a variant depends on the variant's logic, the logic of
/// every row subject, the rows themselves, and the toolchain build. The key
/// folds the Logic Hash of the mutated declaration and of each covering row's
/// subject (both transitive over the name-reference closure, ADR-0011), the
/// declaration text that holds each row, and the toolchain identity. An edit
/// that leaves all of these alone reuses the stored rows. Off unless
/// <c>TRULIC_MUTATION_CACHE</c> names a directory.
/// </summary>
internal sealed class MutationOutcomeCache
{
    private readonly string _root;
    private int _hits;
    private int _misses;

    private MutationOutcomeCache(string root) => _root = root;

    public static MutationOutcomeCache? FromEnvironment()
    {
        var root = Environment.GetEnvironmentVariable("TRULIC_MUTATION_CACHE");
        if (string.IsNullOrWhiteSpace(root)) return null;
        Directory.CreateDirectory(root);
        return new MutationOutcomeCache(root);
    }

    public int Hits => _hits;
    public int Misses => _misses;

    public sealed record Row(string EntryName, string TargetFunction, VerificationState State, bool NoOutcome);

    private sealed record Stored(bool Executed, bool InfrastructureLoss, List<Row> Rows);

    public static string Key(
        IReadOnlyList<ModuleDecl> substituted,
        string targetFqn,
        IEnumerable<(string TargetFunction, string EntryName)> selected)
    {
        var hashes = LogicHasher.ComputeTargetHashes(substituted);
        var declarations = substituted
            .SelectMany(m => m.Declarations
                .Select(d => (Name: m.Name + "." + (d.GetType().GetProperty("Name")?.GetValue(d) as string), Node: d)))
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Node, StringComparer.Ordinal);
        var sb = new StringBuilder();
        sb.Append("v1\0").Append(TrulicVersion.ProofCacheKey).Append('\0');
        sb.Append(targetFqn).Append('=').Append(hashes.TryGetValue(targetFqn, out var t) ? t : 0UL).Append('\0');
        foreach (var (target, entry) in selected.OrderBy(s => s.TargetFunction, StringComparer.Ordinal)
                     .ThenBy(s => s.EntryName, StringComparer.Ordinal))
        {
            sb.Append(target).Append('|').Append(entry).Append('=')
                .Append(hashes.TryGetValue(target, out var h) ? h : 0UL).Append('|')
                // NodeHash covers the whole declaration, verify blocks included.
                .Append(declarations.TryGetValue(target, out var decl) ? LogicHasher.NodeHash(decl) : 0UL)
                .Append('\0');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public bool TryGet(string key, out bool executed, out bool infrastructureLoss, out IReadOnlyList<VerificationResult> rows)
    {
        var path = Path.Combine(_root, key + ".json");
        if (!File.Exists(path))
        {
            System.Threading.Interlocked.Increment(ref _misses);
            executed = false; infrastructureLoss = false; rows = Array.Empty<VerificationResult>();
            return false;
        }
        var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path))!;
        System.Threading.Interlocked.Increment(ref _hits);
        executed = stored.Executed;
        infrastructureLoss = stored.InfrastructureLoss;
        rows = stored.Rows.Select(r => new VerificationResult(
            r.EntryName, "", 0, 0, r.State,
            Message: r.NoOutcome ? CapturingRunContext.NoOutcomeMessage : null,
            TargetFunction: r.TargetFunction)).ToList();
        return true;
    }

    public void Put(string key, bool executed, bool infrastructureLoss, IReadOnlyList<VerificationResult> rows)
    {
        var stored = new Stored(executed, infrastructureLoss, rows.Select(r => new Row(
            r.EntryName, r.TargetFunction, r.State,
            string.Equals(r.Message, CapturingRunContext.NoOutcomeMessage, StringComparison.Ordinal))).ToList());
        var path = Path.Combine(_root, key + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(stored));
        File.Move(temp, path, overwrite: true);
    }
}
