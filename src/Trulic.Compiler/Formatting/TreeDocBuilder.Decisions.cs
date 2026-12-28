using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Formatting;

internal sealed partial class TreeDocBuilder
{
    // A public excerpt can quote a rule whose decision belongs to a protected target elsewhere.
    private bool _includeDecisions;

    private Doc WithDecisions(SyntaxNode owner, Doc content)
    {
        if (!_includeDecisions || owner.ChildNode(SyntaxKind.DecisionGroup) is not { } group)
            return content;
        var markers = new DecisionGroupSyntax(group).Markers.Select(MarkerText);
        var text = T("[" + string.Join(", ", markers) + "]");
        return ReferenceEquals(content, Doc.Nil) ? Doc.Concat(text, T(" ")) : Doc.Concat(content, T(" "), text);
    }

    private static string MarkerText(DecisionMarkerSyntax marker) =>
        "#" + (marker.Question is { } question ? Quote(question)
            : marker.Qualifier is { } module ? module + "." + marker.Name : marker.Name);

    private Doc BuildDecision(SyntaxNode node)
    {
        var definition = new DecisionDefinitionSyntax(node);
        var header = T("[" + MarkerText(definition.Marker!) + "]: " + Quote(definition.Question!));
        var tags = TagLines(node.ChildNodes(SyntaxKind.TagApplication));
        if (node.ChildToken(TokenKind.LBrace) is null)
            return WithDocAndTags(node, header, tags);
        var fields = definition.Details.Select(field => Member(field.Node, () =>
        {
            var value = field.Reference is { } reference ? "[" + MarkerText(reference) + "]" : Quote(field.Text!);
            var reason = field.Reason is { } text ? " because " + Quote(text) : "";
            return T(field.Key + " " + value + reason);
        })).ToList();
        return WithDocAndTags(node, BracedMembers(header, SelfLine(node), fields, Closing(node)), tags);
    }

    private static IEnumerable<SyntaxNode> WithoutDecisions(SyntaxNode owner) =>
        owner.ChildNodes().Where(n => n.Kind != SyntaxKind.DecisionGroup);
}
