using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Lowering;
using Trulic.Verification.DiscoveryPolicy;

namespace Trulic.Verification.Discovery;

/// <summary>The saved answers of the search. They have a file of their own, so no name in the source can mix them with
/// the answers to the claims that authors write.</summary>
internal sealed class DiscoveryCache
{
    internal sealed record Saved(string Rule, string Limit, string Answer, int Cases, string? Detail, bool OfType);

    internal sealed record Store(string Version, Dictionary<string, Saved> Answers);

    private readonly string _path;
    private readonly Dictionary<string, Saved> _answers;
    private readonly HashSet<string> _current = new(StringComparer.Ordinal);
    private bool _changed;

    private DiscoveryCache(string path)
    {
        _path = path;
        _answers = Read(path) is { } store && store.Version == TrulicVersion.ProofCacheKey ? store.Answers : new(StringComparer.Ordinal);
    }

    internal static DiscoveryCache ForRoot(string root) =>
        new(Path.Combine(root, ".trulic", "proof-cache", "discovery", "limits.json"));

    internal bool TryGet(DiscoveryCandidate candidate, ulong key, out DiscoveredProperty property)
    {
        var name = Name(key);
        _current.Add(name);
        property = null!;
        if (!_answers.TryGetValue(name, out var saved) || !Enum.TryParse(saved.Answer, out Answer answer)) return false;
        property = new(candidate, answer, saved.Cases, saved.Detail) { OfType = saved.OfType };
        return true;
    }

    internal void Put(DiscoveredProperty property, ulong key)
    {
        var candidate = property.Candidate;
        _answers[Name(key)] = new(candidate.Target, candidate.Operator + " " + candidate.Shown, property.Answer.ToString(), property.Cases, property.Detail, property.OfType);
        _changed = true;
    }

    /// <summary>Writes the answers to the questions of this build, and drops the others.</summary>
    internal void Commit()
    {
        foreach (var stale in _answers.Keys.Where(key => !_current.Contains(key)).ToList()) _changed |= _answers.Remove(stale);
        if (!_changed) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var ordered = _answers.OrderBy(answer => answer.Key, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Store(TrulicVersion.ProofCacheKey, ordered), DiscoveryJson.Default.Store));
            _changed = false;
        }
        // The next build asks again.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Name(ulong key) => key.ToString("x16", CultureInfo.InvariantCulture);

    private static Store? Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), DiscoveryJson.Default.Store) is { Answers: not null } store
                && store.Answers.Values.All(saved => saved is not null) ? store : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

/// <summary>Written at compile time, because each build reads this file and reflection costs more than the search.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DiscoveryCache.Store))]
internal sealed partial class DiscoveryJson : JsonSerializerContext;
