using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{
    private bool StartsDecisions(int index) =>
        TokenAt(index).Kind == TokenKind.LBracket && TokenAt(NextNonNewlineIndex(index + 1)).Kind == TokenKind.Hash;

    private bool StartsDecisionDefinition(int index)
    {
        if (!StartsDecisions(index))
            return false;
        var id = NextNonNewlineIndex(index + 1) + 1;
        var end = NextNonNewlineIndex(id + 1);
        return TokenAt(end).Kind == TokenKind.RBracket && TokenAt(end + 1).Kind == TokenKind.Colon;
    }

    private void ParseDecisions(bool beforeBrace = false, bool arm = false)
    {
        var index = beforeBrace || arm ? NextNonNewlineIndex(_pos) : _pos;
        if (!StartsDecisions(index) || StartsDecisionDefinition(index))
            return;

        SkipNewlines();
        using (Node(SyntaxKind.DecisionGroup))
        {
            Advance();
            SkipNewlines();
            do
            {
                ParseDecisionMarker(inline: true);
                SkipNewlines();
                if (!Match(TokenKind.Comma))
                    break;
                SkipNewlines();
            } while (Kind != TokenKind.RBracket);
            Expect(TokenKind.RBracket, "to close the decision group");
        }
        if (beforeBrace)
            SkipNewlines();
    }

    private void ParseDecisionMarker(bool inline = false, bool definition = false)
    {
        using var marker = Node(SyntaxKind.DecisionMarker);
        var hash = Expect(TokenKind.Hash, "before each decision");
        if (inline && Kind == TokenKind.StringLiteral)
        {
            var question = Advance();
            if (question.Line != hash.Line || question.Value.IndexOfAny(['\n', '\r']) >= 0 || string.IsNullOrWhiteSpace(question.Value))
                throw Error("Write a nonempty inline question on one line.", question);
        }
        else if (Kind == TokenKind.IntegerLiteral)
        {
            var number = Advance();
            if (number.Value[0] == '0' || number.End - number.Start != number.Value.Length)
                throw Error("Use a positive decision number without leading zeros or separators.", number);
        }
        else
        {
            while (!definition && IsAnyName(Kind) && Peek().Kind == TokenKind.Dot)
            {
                Advance();
                Advance();
            }
            Expect(TokenKind.TypeIdentifier, "to name the decision");
        }
    }

    private void ParseDecisionDefinition()
    {
        using var definition = Node(SyntaxKind.DecisionDefinition);
        Advance();
        SkipNewlines();
        ParseDecisionMarker(definition: true);
        SkipNewlines();
        Expect(TokenKind.RBracket, "after the decision name");
        Expect(TokenKind.Colon, "before the question");
        ParseDecisionText();
        if (PeekNonNewline().Kind != TokenKind.LBrace)
            return;

        SkipNewlines();
        Advance();
        SkipNewlines();
        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            using var field = Node(SyntaxKind.DecisionField);
            if (Kind != TokenKind.Identifier || Current.Value is not ("context" or "decision" or "team" or "date"
                or "because" or "method" or "alternative" or "consequence" or "reference"))
                throw Error("Expected a decision field.", Current);
            var key = Advance();
            if (key.Value == "reference" && Match(TokenKind.LBracket))
            {
                ParseDecisionMarker();
                Expect(TokenKind.RBracket, "after the decision reference");
            }
            else
            {
                ParseDecisionText();
                if (key.Value == "alternative")
                {
                    SkipNewlines();
                    ExpectContextual("because", TokenKind.Because, "to explain the rejected alternative");
                    ParseDecisionText();
                }
            }
            SkipNewlines();
        }
        ExpectTerminator(TokenKind.RBrace, "to close the decision");
    }

    private void ParseDecisionText()
    {
        var text = Expect(TokenKind.StringLiteral, "for the decision text");
        if (string.IsNullOrWhiteSpace(text.Value))
            throw Error("Write nonempty decision text.", text);
    }
}
