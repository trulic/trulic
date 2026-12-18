using System;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The dogfooded <c>LspPolicy.trulic</c> module — the source of truth the
/// completion and document-symbol handlers render through — must itself
/// verify cleanly through the runtime it ships with, with every assertion
/// Verified and no error diagnostic (the same bar the <c>dogfood</c> CI job
/// sets for the verification policy).
/// An outcome no row takes is a TRULIC3005 error (#302), so the separate
/// source-coverage test this class held is retired (#1275).
/// </summary>
public class LspPolicyCorpusTests
{
    private static string[] DogfoodFiles()
    {
        var files = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "dogfood"), "*.trulic", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files;
    }

    [Fact]
    public void PolicyModule_Verifies_Every_Assertion()
    {
        var run = VerifyRunner.RunFiles(DogfoodFiles());

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"policy module produced {errors.Count} error diagnostic(s):\n  " + string.Join("\n  ", errors));

        Assert.NotEmpty(run.Results);
        var notVerified = run.Results
            .Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.EntryName} [{r.State}] {r.Message}")
            .ToList();
        Assert.True(notVerified.Count == 0,
            $"policy module produced {notVerified.Count} non-verified result(s):\n  " + string.Join("\n  ", notVerified));
    }
}

/// <summary>
/// The adapters bridging the LSP protocol enums onto the policy module are
/// pure vocabulary translation; these tests pin their full N→M mappings
/// (every input to its output plus exact counts, per the mapping rule in
/// AGENTS.md) so no value can silently mis-bucket on the way through.
/// </summary>
public class LspPolicyAdapterTests
{
    [Fact]
    public void CompletionMapper_Maps_Every_Kind()
    {
        var lsp = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Keyword;

        Assert.Equal(lsp, Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Keyword));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Class,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Type));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Function,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Function));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Field,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Field));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Variable,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Variable));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.EnumMember,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.EnumMember));
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind.Constant,
            Lsp.CompletionItemKindMapper.Map(Lsp.Handlers.CompletionItemKind.Constant));
        // Exactly the 7 engine kinds above exist; an 8th would need an
        // explicit policy mapping.
        Assert.Equal(7, Enum.GetValues<Lsp.Handlers.CompletionItemKind>().Length);
    }

    [Fact]
    public void SymbolKindFor_Maps_Every_OutlineDecl()
    {
        var lsp = new Dictionary<Lsp.LspPolicy.OutlineDecl, OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind>
        {
            [Lsp.LspPolicy.OutlineDecl.Module] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Module,
            [Lsp.LspPolicy.OutlineDecl.Shape] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Class,
            [Lsp.LspPolicy.OutlineDecl.Union] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Enum,
            [Lsp.LspPolicy.OutlineDecl.Error] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Enum,
            [Lsp.LspPolicy.OutlineDecl.Trait] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Interface,
            [Lsp.LspPolicy.OutlineDecl.Function] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Function,
            [Lsp.LspPolicy.OutlineDecl.Constant] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Constant,
            [Lsp.LspPolicy.OutlineDecl.TypeAlias] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.TypeParameter,
            [Lsp.LspPolicy.OutlineDecl.Tag] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Key,
            [Lsp.LspPolicy.OutlineDecl.Field] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Field,
            [Lsp.LspPolicy.OutlineDecl.Variant] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.EnumMember,
            [Lsp.LspPolicy.OutlineDecl.Enum] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.Enum,
            [Lsp.LspPolicy.OutlineDecl.Member] = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind.EnumMember,
        };
        foreach (var (decl, expected) in lsp)
            Assert.Equal(expected, Lsp.Handlers.DocumentSymbolExtractor.KindFor(decl));

        // Exactly the 13 outline constructs above exist in the policy union;
        // a 14th would need an explicit mapping here and in the policy.
        Assert.Equal(13, lsp.Count);
        Assert.Equal(13, typeof(Lsp.LspPolicy.OutlineDecl.Variants).GetNestedTypes().Length);
    }
}
