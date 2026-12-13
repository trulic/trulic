using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>Each fragment of the corpus, printed from its Ast by the retiring Ast fragment builder and by
/// <see cref="AstFragmentText"/> laid out from the lossless tree, gives the same text.</summary>
public class FragmentFormatParityTests
{
    [Fact]
    public void Every_fragment_of_the_corpus_prints_the_same_from_the_tree()
    {
        var failures = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        void Compare(string what, string name, string old, string text, string fresh)
        {
            counts[what] = counts.GetValueOrDefault(what) + 1;
            if (!string.Equals(old, fresh, StringComparison.Ordinal) && failures.Count < 60)
                failures.Add($"{name} {what}:\n--- old\n{old}\n--- new\n{fresh}\n--- text\n{text}");
        }

        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                continue;
            // A row as CallerRows quotes it: a function's in the function form, a type alias's and a
            // `transitions` block's in the other.
            var rowForms = new Dictionary<AstNode, bool>(ReferenceEqualityComparer.Instance);
            foreach (var declaration in module.Declarations)
            {
                var (blocks, function) = declaration switch
                {
                    FunctionDecl f => (f.VerifyBlocks, true),
                    TypeAliasDecl a => (a.VerifyBlocks, false),
                    _ => (FormatterCorpus.Walk(declaration).OfType<TransitionsBlock>().SelectMany(t => t.VerifyBlocks).ToList(), false),
                };
                foreach (var row in blocks.SelectMany(b => b.Assertions))
                    rowForms[row] = function;
            }
            foreach (var node in FormatterCorpus.Walk(module))
            {
                switch (node)
                {
                    case MatchArm arm:
                        Compare("pattern", name, Formatter.FormatPattern(arm.Pattern), AstFragmentText.Pattern(arm.Pattern),
                            Formatter.FormatPattern(AstFragmentText.Pattern(arm.Pattern)));
                        Compare("arm body", name, Formatter.FormatArmBody(arm.Body), AstFragmentText.ArmBody(arm.Body),
                            Formatter.FormatArmBody(AstFragmentText.ArmBody(arm.Body)));
                        Compare("arm", name, Formatter.FormatMatchArm(arm), AstFragmentText.MatchArm(arm),
                            Formatter.FormatMatchArm(AstFragmentText.MatchArm(arm)));
                        break;
                    case TableRow row:
                        foreach (var pattern in row.Patterns)
                            Compare("pattern", name, Formatter.FormatPattern(pattern), AstFragmentText.Pattern(pattern),
                                Formatter.FormatPattern(AstFragmentText.Pattern(pattern)));
                        Compare("table row", name, Formatter.FormatTableRow(row), AstFragmentText.TableRow(row),
                            Formatter.FormatTableRow(AstFragmentText.TableRow(row)));
                        break;
                    case Block { TrailingExpr: ConstructExpr { Type.Name: "_Init" } }: // the block a projection's `init` lowers to
                        break;
                    case Block block:
                        Compare("block", name, Formatter.FormatBlock(block), AstFragmentText.Block(block),
                            Formatter.FormatBlock(AstFragmentText.Block(block)));
                        break;
                    case VerifyAssertion assertion when rowForms.TryGetValue(assertion, out var function):
                        Compare("verify row", name, Formatter.FormatVerifyRow(assertion, function), AstFragmentText.VerifyRow(assertion, function),
                            Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(assertion, function), function));
                        break;
                    case VerifyAssertion:
                    case FieldAssignment or IndexedFieldAssignment or BindingPattern or TypeCasePattern or ListExpr { TrailingComma: true }:
                        break;
                    default:
                        var old = Formatter.FormatExpression(node);
                        if (old.StartsWith("/* unsupported", StringComparison.Ordinal))
                            break;
                        Compare("expression", name, old, AstFragmentText.Expression(node),
                            Formatter.FormatExpression(AstFragmentText.Expression(node)));
                        break;
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n\n", failures));
        // block=503, expression=13463, verify row=1805, pattern=1162, arm body=640, arm=640, table row=182 when written.
        Assert.All(new[] { "expression", "pattern", "block", "arm body", "arm", "table row", "verify row" },
            what => Assert.True(counts.GetValueOrDefault(what) >= 150, $"only {counts.GetValueOrDefault(what)} {what} fragments"));
    }
}
