using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

/// <summary>The <see cref="DocSystem.Code"/> of a build (ADR-0111). A digest covers the tokens as written, so another release
/// of Trulic gives the same one. A Logic Hash does not promise that.</summary>
internal sealed class DeclarationCode
{
    private const string Block = "transitions";

    private readonly Dictionary<(string Name, string Kind), DocCode> _entries = [];
    private readonly HashSet<string> _names;

    public DeclarationCode(IReadOnlyList<BoundModule> modules, DocRedaction redaction)
    {
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
                Add(module, declaration, redaction);
        _names = [.. _entries.Keys.Select(key => key.Name)];
        All = [.. _entries.Values.Select(entry => entry with { Uses = Known(entry.Uses, entry.Name), Signature = Known(entry.Signature, entry.Name) })
            .OrderBy(entry => entry.Name, StringComparer.Ordinal).ThenBy(entry => entry.Kind, StringComparer.Ordinal)];
    }

    public IReadOnlyList<DocCode> All { get; }

    /// <summary>The declarations that <paramref name="nodes"/> name.</summary>
    public IReadOnlyList<string> Uses(BoundModule module, IEnumerable<BoundNode> nodes) => Known(LogicHasher.NamedReferences(nodes, module.Analysis));

    public IReadOnlyList<string> Uses(BoundType? type) => Known(LogicHasher.NamedReferences(type));

    // `Order.Replay` runs the whole block, and has no entry of its own.
    private List<string> Known(IEnumerable<string> names, string? self = null) =>
        [.. names.Select(name => _names.Contains(name) || name.LastIndexOf('.') is not (> 0 and var end) ? name : $"{name[..end]}.{Block}")
            .Where(name => name != self && _names.Contains(name)).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)];

    private void Add(BoundModule module, BoundDecl declaration, DocRedaction redaction)
    {
        var name = $"{module.Name}.{declaration.Name}";
        switch (declaration)
        {
            case BoundUnknownDecl or BoundTagDecl:
                return;
            case BoundFunctionDecl function:
                Entry("function", [function.Syntax], [.. function.Checks, .. Present(function.Body)],
                    [.. function.Parameters.Select(parameter => parameter.Type), function.ReturnType, .. function.Rejects],
                    redaction.Implementations.Contains(name) || redaction.Protects(function) || redaction.HiddenValues(module, function) is not null);
                return;
            case BoundConstDecl constant:
                Entry("const", [constant.Syntax], [constant.Value], [constant.Type], redaction.HidesDefinition(module, constant));
                return;
            case BoundTypeAliasDecl alias:
                Entry("alias", [alias.Syntax], [alias.Base, .. alias.Checks]);
                return;
            case BoundErrorDecl error:
                Entry("error", [error.Syntax], [.. error.Variants]);
                return;
            case BoundEnumDecl:
                Entry("enum", [declaration.Syntax], []);
                return;
            case BoundTraitDecl trait:
                Entry("trait", [trait.Syntax], [.. trait.Fields]);
                return;
            case BoundUnionDecl union:
                Entry("union", [union.Syntax], [.. union.Variants, .. union.TypeCases]);
                if (union.Transitions is { } moves) Transitions(moves, null);
                return;
            case BoundRecordDecl record:
                Entry(record is BoundEntityDecl ? "entity" : "shape", [record.Syntax], [.. record.Traits, .. record.Fields, .. record.Checks]);
                foreach (var example in record.Examples)
                    Named(example.Name, "example", [example.Syntax], [.. example.Fields], []);
                if (record.Transitions is { } transitions)
                    Transitions(transitions, transitions.Decorating && record.Fields.FirstOrDefault(field => field.Name == transitions.TargetField)?.Type.Type is { } governed
                        && module.Analysis.DeclarationOf(governed) is { Declaration.Name: { } decorated } union ? $"{union.Module.Name}.{decorated}" : null);
                return;
            default:
                Entry("projection", [declaration.Syntax], [declaration]);
                return;
        }

        void Entry(string kind, IEnumerable<SyntaxNode> syntax, IReadOnlyList<BoundNode> uses, IReadOnlyList<BoundNode>? signature = null, bool isProtected = false) =>
            Put(name, kind, syntax, uses, signature ?? [], [], isProtected);

        void Named(string member, string kind, IEnumerable<SyntaxNode> syntax, IReadOnlyList<BoundNode> uses, IReadOnlyList<BoundNode> signature, params string[] more) =>
            Put($"{name}.{member}", kind, syntax, uses, signature, more, false);

        void Put(string entry, string kind, IEnumerable<SyntaxNode> syntax, IReadOnlyList<BoundNode> uses, IReadOnlyList<BoundNode> signature, IEnumerable<string> more, bool isProtected)
        {
            var hidden = isProtected || uses.Any(node => redaction.ProtectsCode(module, node));
            // An overload shares its name.
            var known = _entries.TryGetValue((entry, kind), out var other) ? other : null;
            var digest = hidden || known is { Digest: null } ? null : Digest.OfParts([known?.Digest ?? "", .. syntax.Select(Text)]);
            _entries[(entry, kind)] = new DocCode(entry, kind, digest, [.. known?.Uses ?? [], .. LogicHasher.NamedReferences(uses, module.Analysis), .. more])
            {
                Signature = [.. known?.Signature ?? [], .. LogicHasher.NamedReferences(signature, module.Analysis), .. entry == name ? Array.Empty<string>() : [name]],
            };
        }

        // The rest of the block, such as its `init` and its facts, counts for each transition.
        void Transitions(BoundTransitions block, string? decorated)
        {
            var written = block.Syntax.ChildNodes(SyntaxKind.Transition).ToLookup(node => (SyntaxView.Of(node) as TransitionSyntax)?.Name ?? "", StringComparer.Ordinal);
            Named(Block, Block, [block.Syntax], [.. block.InitRecord ?? [], .. block.Handles], [], decorated is null ? [] : [$"{decorated}.{Block}"]);
            foreach (var transition in block.Entries.Select(entry => entry.Name).Concat(block.Lent.Select(lent => lent.Name)).Distinct(StringComparer.Ordinal))
            {
                var entries = block.Entries.Where(entry => entry.Name == transition).ToList();
                var lent = block.Lent.Where(entry => entry.Name == transition).ToList();
                Named(transition, "transition", written[transition],
                    [.. entries.SelectMany(entry => entry.Arrows.Concat(Present(entry.Clauses)).Concat<BoundNode>(Present(entry.OtherwiseRejects))), .. lent.SelectMany(entry => Present(entry.Clauses))],
                    [.. entries.SelectMany(entry => entry.Parameters).Concat(lent.SelectMany(entry => entry.BoundParameters)).Select(parameter => parameter.Type)],
                    decorated is null ? [$"{name}.{Block}"] : [$"{name}.{Block}", $"{decorated}.{transition}"]);
            }
        }
    }

    private static IEnumerable<T> Present<T>(T? node) where T : BoundNode => node is null ? [] : [node];

    /// <summary>The tokens of <paramref name="declaration"/> without layout, documentation, labels, tags, examples and claims.</summary>
    private static string Text(SyntaxNode declaration)
    {
        var text = new StringBuilder();
        Write(declaration);
        return text.ToString();

        void Write(SyntaxNode node)
        {
            text.Append('(');
            foreach (var child in node.ChildrenArray)
            {
                if (child is SyntaxNode part)
                {
                    if (part.Kind is not (SyntaxKind.DocComment or SyntaxKind.Rationale or SyntaxKind.BecauseClause or SyntaxKind.FulfillsClause
                        or SyntaxKind.TagApplication or SyntaxKind.TaggedClause or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock
                        or SyntaxKind.ExampleBlock or SyntaxKind.NeverBlock or SyntaxKind.NeverClaim or SyntaxKind.TransitionsBlock)
                        && (part.Kind != SyntaxKind.Transition || node.Kind != SyntaxKind.TransitionsBlock))
                        Write(part);
                }
                // A list can end each item with a comma or with a line break.
                else if (child is SyntaxToken token && token.Kind is not (TokenKind.Newline or TokenKind.Eof or TokenKind.DocComment
                    or TokenKind.Public or TokenKind.Private or TokenKind.Comma or TokenKind.Semicolon)
                    && (token.Kind != TokenKind.StringLiteral || node.Kind != SyntaxKind.CheckClause))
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
