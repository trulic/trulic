using System;
using System.Collections.Generic;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The stored side of the Logic-Hash mutation ratchet (ADR-0019): a
/// committed baseline file mapping each declaration's module-qualified name
/// to its transitive Logic Hash at the time its indistinguishable variants
/// were accepted as existing debt. A later run gates only the
/// indistinguishable variants of declarations whose hash CHANGED against
/// the store (or that the store has never seen) — edited logic must arrive
/// with a verification surface that pins it, while pre-existing debt stays
/// visible without failing every build.
/// </summary>
internal static class MutationRatchet
{
    public const string SchemaVersion = "0.1";

    /// <summary>A declaration Logic Hash as the baseline spells it: 16 lowercase hex digits.</summary>
    public static string FormatLogicHash(ulong hash) =>
        hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Serializable shape of the baseline file: schema version plus
    /// declaration FQN → 16-hex-digit Logic Hash.</summary>
    internal sealed record BaselineFile(
        string SchemaVersion,
        IReadOnlyDictionary<string, string> Declarations);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // The indent break is pinned. Left at its default the writer takes
        // Environment.NewLine, so the same modules produce different bytes on
        // Windows and on Linux, and a regeneration on the other platform
        // rewrites every line of a file nothing changed.
        NewLine = "\n",
    };

    /// <summary>The baseline file content for the current modules: every
    /// declaration the Logic Hasher covers, ordinally sorted so the file is
    /// deterministic and diff-friendly.
    /// <para>
    /// The text ends with a final newline, which <c>.editorconfig</c> asks of
    /// every committed file. The writer appends it rather than a person adding
    /// it to the file, because a committed baseline must reproduce byte for
    /// byte from <c>trulic compile --update-baseline</c>. Every break is
    /// a bare line feed, the indent breaks above included, so a run on Windows
    /// and a run on Linux write the same bytes.
    /// </para></summary>
    public static string WriteBaseline(IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in LogicHasher.ComputeTargetHashes(modules))
            sorted[pair.Key] = FormatLogicHash(pair.Value);
        return JsonSerializer.Serialize(
            new BaselineFile(SchemaVersion, sorted), JsonOptions) + "\n";
    }

    /// <summary>Parse a stored baseline file. Returns null — a decline, the
    /// caller must reject the run rather than gate against garbage — when the
    /// text is not valid JSON, has no declarations map, declares a schema
    /// version this reader does not understand, or stores any value that is
    /// not exactly a 16-lowercase-hex-digit Logic Hash. Without the value
    /// check a malformed hash would flow into <see cref="IsNew"/>'s string
    /// compare and misreport as a CHANGED declaration — a gate failure —
    /// instead of the malformed-baseline rejection the contract promises.</summary>
    public static IReadOnlyDictionary<string, string>? ReadBaseline(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            var file = JsonSerializer.Deserialize<BaselineFile>(json);
            if (file?.Declarations is null) return null;
            if (!string.Equals(file.SchemaVersion, SchemaVersion, StringComparison.Ordinal)) return null;
            foreach (var stored in file.Declarations.Values)
            {
                if (!IsLogicHash(stored)) return null;
            }
            return file.Declarations;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Exactly 16 lowercase hex digits — the shape
    /// <see cref="FormatLogicHash"/> writes.</summary>
    private static bool IsLogicHash(string value)
    {
        if (value is null || value.Length != 16) return false;
        foreach (var c in value)
        {
            if (c is (< '0' or > '9') and (< 'a' or > 'f')) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="targetFqn"/> counts as NEW under the ratchet:
    /// the stored baseline has never seen the declaration, or its stored
    /// Logic Hash differs from the current one. A declaration the current
    /// hasher does not cover is new — the ratchet must fail loudly rather
    /// than silently tolerate what it cannot key.
    /// </summary>
    public static bool IsNew(
        string targetFqn,
        IReadOnlyDictionary<string, ulong> currentHashes,
        IReadOnlyDictionary<string, string> storedHashes)
    {
        ArgumentNullException.ThrowIfNull(targetFqn);
        ArgumentNullException.ThrowIfNull(currentHashes);
        ArgumentNullException.ThrowIfNull(storedHashes);
        if (!currentHashes.TryGetValue(targetFqn, out var current)) return true;
        return !storedHashes.TryGetValue(targetFqn, out var stored)
            || !string.Equals(stored, FormatLogicHash(current), StringComparison.Ordinal);
    }
}
