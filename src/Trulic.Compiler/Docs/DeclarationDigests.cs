using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

/// <summary>The digest of the code of each declaration and of all that it uses. Layout, documentation, named examples and
/// claims are not part of it. Another release of Trulic gives the same digest, which a Logic Hash does not promise.</summary>
internal static class DeclarationDigests
{
    /// <summary>The digests by the qualified name of the declaration. One that holds a protected value has none: with the
    /// rest of its code public, a reader could try values against the digest.</summary>
    public static Dictionary<string, string> Of(IReadOnlyList<BoundModule> modules, DocRedaction redaction)
    {
        var (_, uses) = LogicHasher.BuildReferenceGraph(modules);
        var own = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var declarations in module.Declarations.Where(each => each is not (BoundProjectionDecl or BoundUnknownDecl) && !each.Synthesized)
                .GroupBy(each => module.Name + "." + each.Name, StringComparer.Ordinal))
                own[declarations.Key] = redaction.Implementations.Contains(declarations.Key) || declarations.Any(each => redaction.ProtectsEvidence(module, each))
                    ? null : Digest.OfParts(declarations.Select(Code));

        var digests = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in own.Where(each => each.Value is not null).Select(each => each.Key))
        {
            var reached = new SortedSet<string>(StringComparer.Ordinal);
            var open = new Stack<string>([declaration]);
            while (open.Count != 0)
                if (open.Pop() is var name && reached.Add(name) && uses.TryGetValue(name, out var next))
                    foreach (var each in next)
                        open.Push(each);
            digests[declaration] = Digest.OfParts(reached.Select(name => $"{name}\n{(own.TryGetValue(name, out var code) ? code ?? "protected" : "")}"));
        }
        return digests;
    }

    private static string Code(BoundDecl declaration)
    {
        var text = new StringBuilder();
        Write(declaration.Syntax);
        return text.ToString();

        void Write(SyntaxNode node)
        {
            text.Append('(');
            foreach (var child in node.ChildrenArray)
            {
                if (child is SyntaxNode part)
                {
                    if (part.Kind is not (SyntaxKind.DocComment or SyntaxKind.Rationale or SyntaxKind.BecauseClause or SyntaxKind.FulfillsClause
                        or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock or SyntaxKind.ExampleBlock))
                        Write(part);
                }
                // A list can end each item with a comma or with a line break.
                else if (child is SyntaxToken token && token.Kind is not (TokenKind.Newline or TokenKind.Eof or TokenKind.DocComment
                    or TokenKind.Public or TokenKind.Private or TokenKind.Comma or TokenKind.Semicolon))
                {
                    var written = token.ToString();
                    if (char.IsDigit(written[0])) written = written.Replace("_", "");
                    text.Append(written.Length).Append(':').Append(written);
                }
            }
            text.Append(')');
        }
    }
}
