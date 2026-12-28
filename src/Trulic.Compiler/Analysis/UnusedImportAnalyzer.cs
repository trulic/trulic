using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>Reports an import, or a name of an import list, that the module cannot depend on: the module writes none of
/// the names it brings, no case of a type it brings, and no spelling of the import. A module that writes such a name for
/// something else keeps the import without a report.</summary>
internal static class UnusedImportAnalyzer
{
    internal static IEnumerable<Diagnostic> Analyze(ParsedModule module, IReadOnlyDictionary<string, ParsedModule> modules)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { Imports.Count: > 0 } syntax || HasSyntaxError(syntax))
            yield break;
        var written = WrittenNames(syntax);
        foreach (var import in syntax.Imports)
        {
            // An import that names no other module, or a module that does not parse, has a report of its own.
            if (import.ModulePath is not { } path || !modules.TryGetValue(path, out var target) || ReferenceEquals(target, module)
                || VariantDomains.TryModuleSyntax(target) is not { } declaring || HasSyntaxError(declaring))
                continue;
            bool Offered(string name) => declaring.Declarations.Any(declaration => declaration.Name == name && declaration.Visibility.IsImportable());
            bool Uses(string name) => written.Contains(name)
                || declaring.Declarations.Any(declaration => declaration.Name == name && CasesOf(declaration).Any(written.Contains));

            // A written name that no other import brings may be one that the list of this import lacks.
            bool Lacks(string name) => !import.TypeList.Contains(name) && Uses(name)
                && syntax.Declarations.All(declaration => declaration.Name != name)
                && !syntax.Imports.Any(other => !other.Equals(import) && Brings(other, name, modules));
            if (!import.TypeList.Any(Uses))
            {
                var qualified = ImportBindings.QualifiersOf(import)
                    .Any(qualifier => written.Contains(qualifier.Substring(qualifier.LastIndexOf('.') + 1)));
                if (!qualified && import.TypeList.All(Offered)
                    && !declaring.Declarations.Select(declaration => declaration.Name).OfType<string>().Any(import.TypeList.Count == 0 ? Uses : Lacks))
                    yield return Unused(import.Node, $"`{path}`", "imported", $"Remove the import of `{path}`",
                        SyntaxEdits.Remove(import.Node));
                continue;
            }
            var listed = import.Node.ChildNode(SyntaxKind.ImportList)?.ChildTokens(TokenKind.TypeIdentifier).ToList() ?? [];
            var lastUsed = listed.FindLastIndex(token => Uses(token.Value));
            for (var i = 0; i < listed.Count; i++)
                if (!Uses(listed[i].Value) && Offered(listed[i].Value))
                    yield return Unused(listed[i], $"`{listed[i].Value}`", $"imported from `{path}`",
                        $"Remove `{listed[i].Value}` from the import of `{path}`",
                        i < lastUsed
                            ? Cut(listed[i], listed[i].Span.Start, listed[i + 1].Span.Start)
                            : Cut(listed[i - 1], listed[i - 1].Span.End, listed[i].Span.End));
        }
    }

    private static bool Brings(ImportSyntax import, string name, IReadOnlyDictionary<string, ParsedModule> modules) =>
        import.TypeList.Count > 0 ? import.TypeList.Contains(name)
            : import.ModulePath is { } path && modules.TryGetValue(path, out var target)
                && VariantDomains.TryModuleSyntax(target)?.Declarations.Any(declaration => declaration.Name == name) == true;

    private static Diagnostic Unused(SyntaxElement at, string subject, string how, string title, TextChange? removal) =>
        new(DiagnosticCodes.UnusedImport, $"{subject} is {how}, but nothing in this module uses it", DiagnosticSeverity.Warning, at.Location)
        {
            Length = at.Span.Length,
            Fix = removal is { } change
                ? new SourceFix(title, [new SourceChange(at.Tree.GetLocation(change.Span.Start), at.Tree.GetLocation(change.Span.End), change.NewText)])
                : null,
        };

    /// <summary>Removes the text from <paramref name="start"/> to <paramref name="end"/>, a name of an import list and
    /// the comma beside it. Null when a comment is in that text.</summary>
    private static TextChange? Cut(SyntaxToken from, int start, int end)
    {
        for (SyntaxToken? token = from; token is not null && token.Position < end; token = token.NextToken())
            if (token.LeadingTrivia.Concat(token.TrailingTrivia)
                .Any(trivia => trivia.IsComment && trivia.Position >= start && trivia.Position < end))
                return null;
        return new TextChange(new SourceSpan(start, end - start), "");
    }

    private static IEnumerable<string> CasesOf(DeclarationSyntax declaration)
    {
        var entry = new SymbolEntry(declaration.Name ?? "", declaration, "");
        return entry.CaseNames.Concat(entry.UnionCaseNames ?? []).Concat(entry.OwnRejections?.Select(rejection => rejection.Variant) ?? [])
            // An extern can give any error type this case.
            .Concat(declaration is ErrorDeclarationSyntax ? ["Unexpected"] : []);
    }

    /// <summary>Each name the module writes outside its header and its imports, also in a code span of a doc comment or a
    /// rationale, which the generated documentation links.</summary>
    private static HashSet<string> WrittenNames(ModuleSyntax module)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(module.Node.Green);
        return names;

        void Collect(GreenElement element)
        {
            switch (element)
            {
                case GreenNode { Kind: SyntaxKind.Import or SyntaxKind.ModuleHeader }:
                    break;
                case GreenNode node:
                    foreach (var child in node.Children)
                        Collect(child);
                    break;
                case GreenToken { Kind: TokenKind.DocComment or TokenKind.RationaleText } text:
                    var spans = text.Value.Split('`');
                    for (var i = 1; i < spans.Length; i += 2)
                        names.UnionWith(WordsOf(TrulicIdentifier.Canonicalize(spans[i])));
                    break;
                case GreenToken { Kind: TokenKind.TypeIdentifier or TokenKind.Identifier } name:
                    names.Add(name.Value);
                    break;
            }
        }
    }

    private static IEnumerable<string> WordsOf(string text)
    {
        for (int start = 0, end; start < text.Length; start = end + 1)
        {
            for (end = start; end < text.Length && TrulicIdentifier.IsContinue(text[end]); end++) { }
            if (end > start)
                yield return text.Substring(start, end - start);
        }
    }

    private static bool HasSyntaxError(ModuleSyntax module) =>
        module.Node.Tree.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}
