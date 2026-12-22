using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

public static class ManifestEmitter
{
    internal readonly record struct LogicHashSlot(int Offset, int Length, string TargetKey);

    internal sealed record EmittedManifest(string HintName, string SourceText, LogicHashSlot[] HashSlots);

    public static IEnumerable<(string HintName, string SourceText)> Emit(ParsedModule module) =>
        Emit(module, Array.Empty<ParsedModule>(), sourceFile: string.Empty);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null) =>
        Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared: null);

    internal static IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared) =>
        new ManifestEmitSession().Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared);

    internal static EmittedManifest[] EmitWithHashSlots(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared)
    {
        var emitted = new ManifestEmitSession().EmitWithHashSlots(
            module, importedModules, sourceFile, config, precomputedTargetHashes, prepared);
        return emitted is null ? Array.Empty<EmittedManifest>() : new[] { emitted };
    }

    internal static EmittedManifest PatchHashes(
        EmittedManifest manifest,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var slots = manifest.HashSlots;
        if (slots.Length == 0)
            return manifest;

        var source = manifest.SourceText;
        var sb = new StringBuilder(source.Length + slots.Length * 4);
        var newSlots = new LogicHashSlot[slots.Length];
        var cursor = 0;
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            sb.Append(source, cursor, slot.Offset - cursor);
            var newOffset = sb.Length;
            var hash = targetHashes.TryGetValue(slot.TargetKey, out var h) ? h : 0UL;
            var hashText = hash.ToString(CultureInfo.InvariantCulture);
            sb.Append(hashText);
            newSlots[i] = new LogicHashSlot(newOffset, hashText.Length, slot.TargetKey);
            cursor = slot.Offset + slot.Length;
        }
        sb.Append(source, cursor, source.Length - cursor);
        return new EmittedManifest(manifest.HintName, sb.ToString(), newSlots);
    }
}
