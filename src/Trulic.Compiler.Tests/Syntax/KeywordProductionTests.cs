using Trulic.Compiler;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Pins the #917 rule: every keyword reserved in <see cref="Token.Keywords"/>
/// has a live parser production. A keyword added to the lexer without a
/// production fails here, and a witness that merely places a word in an
/// identifier slot fails the identifier-substitution check.
/// </summary>
public class KeywordProductionTests
{
    private static readonly HashSet<TokenKind> BuiltInGenericTypeKeywords =
    [
        TokenKind.Option,
        TokenKind.Result,
        TokenKind.List,
        TokenKind.Map,
    ];

    private static readonly Dictionary<TokenKind, string> Witnesses = new()
    {
        [TokenKind.Module] = "module M",
        [TokenKind.Import] = "module M\nimport Other",
        [TokenKind.As] = "module M\nimport Other as O",
        [TokenKind.Type] = "module M\ntype T: Integer",
        [TokenKind.Shape] = "module M\nshape S { X: Integer }",
        [TokenKind.Entity] = "module M\nentity E(Id) { Id: Uuid }",
        [TokenKind.Union] = "module M\nunion U {\n  A\n  B\n}",
        [TokenKind.Enum] = "module M\nenum E {\n  A\n  B\n}",
        [TokenKind.Trait] = "module M\ntrait T { X: Integer }",
        [TokenKind.Error] = "module M\nerror E {\n  Bad\n}",
        [TokenKind.Pure] = "module M\npure F(): Integer { return 1 }",
        [TokenKind.Contextual] = "module M\ncontextual F(): Integer using [Moment] { return 1 }",
        [TokenKind.Extern] = "extern module M\npublic extern F(): Integer",
        [TokenKind.Verify] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" { () == 1 }\n}",
        [TokenKind.Example] = "module M\nshape S {\n  X: Integer\n  example One { X: 1 }\n}",
        [TokenKind.Tag] = "module M\ntag Secret",
        [TokenKind.Projection] = "module M\nprojection P handles E {\n  init { X: 1 }\n}",
        [TokenKind.Const] = "module M\nconst Limit: Integer = 20",
        [TokenKind.Transitions] = "module M\nunion U {\n  A\n  B\n  transitions {\n    Go: A => B\n  }\n}",
        [TokenKind.Check] = "module M\ntype T: Integer\n  check value > 0 rejects Bad",
        [TokenKind.Rejects] = "module M\ntype T: Integer\n  check value > 0 rejects Bad",
        [TokenKind.Return] = "module M\npure F(): Integer { return 1 }",
        [TokenKind.Reject] = "module M\npure F(): Integer rejects E { reject E.Bad }",
        [TokenKind.Emit] = "module M\npure F(): Integer { emit Ev.Done; return 1 }",
        [TokenKind.Emits] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" { () == 1 emits [Ev.Done] }\n}",
        [TokenKind.Fold] = "module M\nunion T { End, More(Next: T) }\npure F(t: T): Integer { return fold t { End => 0, More(n) => n + 1 } }",
        [TokenKind.Match] = "module M\npure F(x: Integer): Integer { return match x { 1 => 2, _ => 0 } }",
        [TokenKind.If] = "module M\npure F(b: Boolean): Integer { if (b) { return 1 } return 0 }",
        [TokenKind.Else] = "module M\npure F(b: Boolean): Integer { if (b) { return 1 } else { return 0 } }",
        [TokenKind.Let] = "module M\npure F(): Integer { let x = 1; return x }",
        [TokenKind.Table] = "module M\npure F(x: Integer): Integer { return table (x) {\n  (1) => 2\n  (_) => 0\n} }",
        [TokenKind.With] = "module M\npure F(s: S): S { return s with { X: 1 } }",
        [TokenKind.Using] = "module M\ncontextual F(): Integer using [Moment] { return 1 }",
        [TokenKind.Because] = "module M\ntype T: Integer\n  check value > 0 rejects Bad because \"positive\"",
        [TokenKind.Rationale] = "module M\nrationale { Explain. }",
        [TokenKind.When] = "module M\npure F(x: Integer): Integer { return match x { n when n > 0 => n, _ => 0 } }",
        [TokenKind.Init] = "module M\nunion U {\n  A\n  B\n  transitions {\n    init A\n    Go: A => B\n  }\n}",
        [TokenKind.Private] = "module M\nprivate pure F(): Integer { return 1 }",
        [TokenKind.True] = "module M\npure F(): Boolean { return true }",
        [TokenKind.False] = "module M\npure F(): Boolean { return false }",
        [TokenKind.Handles] = "module M\nprojection P handles E {\n  init { X: 1 }\n}",
        [TokenKind.On] = "module M\nshape S {\n  St: U\n  transitions on St {\n    Go: A => B\n  }\n}",
        [TokenKind.Blocks] = "module M\ntag Away\ntag T propagates blocks [Away]",
        [TokenKind.Propagates] = "module M\ntag T propagates",
        [TokenKind.Redacts] = "module M\ntag T propagates redacts",
        [TokenKind.Is] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" { () is 1 }\n}",
        [TokenKind.Not] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" { () is not 2 }\n}",
        [TokenKind.Tagged] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" { () is 1 tagged [@T] }\n}",
        [TokenKind.Fulfills] = "module M\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" fulfills(\"REQ-1\") { () == 1 }\n}",
        [TokenKind.Rounded] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded HalfUp to 2 }",
        [TokenKind.To] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded HalfUp to 2 }",
        [TokenKind.By] = "module M\npure F(a: Decimal): Decimal { return a rounded HalfUp by 0.05 }",
        [TokenKind.Forall] = "module M\npure F(x: Integer): Integer\n{\n  return x\n\n  verify \"v\" forall (x) { (x) == x }\n}",
        [TokenKind.Implement] = "module M\nshape S {\n  X: Integer\n  implement T {\n    X = X\n  }\n}",
        [TokenKind.Never] = "module M\nunion U {\n  A\n  B\n  transitions {\n    Go: A => B\n    never B => A\n  }\n}",
        [TokenKind.Where] = "module M\npure F(x: Integer): Integer\n{\n  return x\n\n  verify \"v\" forall (x) where x > 0 { (x) == x }\n}",
        [TokenKind.ImplKeyword] = "extern module M impl \"Host.cs\"",
        [TokenKind.Public] = "extern module M\npublic extern F(): Integer",
        [TokenKind.It] = "module M\npure F(x: Integer): Integer\n{\n  return x\n\n  verify \"v\" { (1) == it(2) - 1 }\n}",
        [TokenKind.Given] = "module M\nunion Door { Open, Shut\n transitions { Close: Open => Shut\n verify \"v\" { Close(Open) == Shut given [] expect [] } } }",
        [TokenKind.Expect] = "module M\nunion Door { Open, Shut\n transitions { Close: Open => Shut\n verify \"v\" { Close(Open) == Shut given [] expect [] } } }",
        [TokenKind.Then] = "module M\nunion Door { Open, Shut\n transitions { Close: Open => Shut\n verify \"v\" { Close(Open) == Shut then Close rejects NotAllowed } } }",
        [TokenKind.And] = "module M\nunion Door { Open, Shut\n transitions { Close: Open => Shut\n verify \"v\" { Close(Open) == Shut and IsOpen() == false } } }",
        [TokenKind.Assert] = "module M\npure F(x: Integer): Integer\n{\n  return x\n\n  verify \"v\" forall (x) { assert it(x) == x }\n}",
        [TokenKind.Some] = "module M\npure F(): Option<Integer> { return Some(1) }",
        [TokenKind.None] = "module M\npure F(): Option<Integer> { return None }",
        [TokenKind.Option] = "module M\nshape S { F: Option<Integer> }",
        [TokenKind.Result] = "module M\nshape S { F: Result<Integer, E> }",
        [TokenKind.List] = "module M\nshape S { F: List<Integer> }",
        [TokenKind.Map] = "module M\nshape S { F: Map<String, Integer> }",
        [TokenKind.Ceiling] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded Ceiling to 2 }",
        [TokenKind.Floor] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded Floor to 2 }",
        [TokenKind.HalfUp] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded HalfUp to 2 }",
        [TokenKind.HalfDown] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded HalfDown to 2 }",
        [TokenKind.HalfEven] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded HalfEven to 2 }",
        [TokenKind.Truncate] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded Truncate to 2 }",
        [TokenKind.Away] = "module M\npure F(a: Decimal): Decimal { return a / 2 rounded Away to 2 }",
    };

    [Fact]
    public void EveryKeywordInTokenKeywords_HasAParserProduction()
    {
        var missing = Token.Keywords
            .Concat(Token.ContextualKeywords)
            .Where(pair => !Witnesses.ContainsKey(pair.Value))
            .Select(pair => $"{pair.Key} ({pair.Value})")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "Keywords in Token.Keywords/ContextualKeywords with no parser-production witness: " + string.Join(", ", missing));

        var stale = Witnesses.Keys
            .Where(kind => !Token.Keywords.ContainsValue(kind) && !Token.ContextualKeywords.ContainsValue(kind))
            .Select(kind => kind.ToString())
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "Stale witnesses no longer in Token.Keywords/ContextualKeywords: " + string.Join(", ", stale));

        var failures = new List<string>();
        foreach (var (lexeme, kind) in Token.Keywords.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            VerifyWitness(lexeme, kind, contextual: false, failures);
        }

        foreach (var (lexeme, kind) in Token.ContextualKeywords.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            VerifyWitness(lexeme, kind, contextual: true, failures);
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    private static void VerifyWitness(string lexeme, TokenKind kind, bool contextual, List<string> failures)
    {
        var source = Witnesses[kind];

        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
        {
            failures.Add($"`{lexeme}` ({kind}) failed to lex: {string.Join("; ", lex.Diagnostics.Select(d => d.Message))}");
            return;
        }
        var expectedLexKind = contextual && kind != TokenKind.Rationale
            ? (char.IsUpper(lexeme[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier)
            : kind;
        var lexToken = lex.Tokens.FirstOrDefault(t => t.Kind == expectedLexKind && t.Value == lexeme);
        if (lexToken is null)
        {
            failures.Add($"`{lexeme}` ({kind}) witness did not lex to {expectedLexKind}");
            return;
        }

        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (diagnostics.Count > 0 || module is null)
        {
            failures.Add($"`{lexeme}` ({kind}) failed to parse: {string.Join("; ", diagnostics.Select(d => d.Message))}");
            return;
        }

        // Confirm the CST records the contextual keyword's semantic TokenKind in its grammatical slot.
        if (contextual && !module.Syntax.Node.DescendantTokens().Any(t => t.Kind == kind && t.Value == lexeme))
        {
            failures.Add($"Contextual keyword `{lexeme}` ({kind}) was not classified as {kind} in the CST.");
            return;
        }

        // Prove the parser actually consumes `kind` as a keyword, not merely as an identifier.
        var placeholder = char.IsUpper(lexeme[0]) ? "NotAKeyword" : "notAKeyword";
        if (BuiltInGenericTypeKeywords.Contains(kind))
        {
            // Built-in generic type names are accepted by IsTypeNameStart in type positions
            // and refused as user declaration names, unlike ordinary TypeIdentifiers.
            var (_, declDiagnostics) = TrulicParser.TryParse($"module M\nshape {lexeme} {{ X: Integer }}");
            if (declDiagnostics.Count == 0)
                failures.Add($"Built-in type keyword `{lexeme}` ({kind}) was accepted as a shape declaration name.");
            return;
        }

        var replacedSource = ReplaceToken(source, lexToken, placeholder);
        var (replacedModule, replacedDiagnostics) = TrulicParser.TryParse(replacedSource);

        var rejectedByParser = replacedDiagnostics.Count > 0 || replacedModule is null;
        var changedAstShape = !rejectedByParser
            && !NodeKinds(module).SequenceEqual(NodeKinds(replacedModule!));

        if (!rejectedByParser && !changedAstShape)
        {
            failures.Add(
                $"Replacing `{lexeme}` ({kind}) with `{placeholder}` still parsed to the same AST node kinds; " +
                "the witness does not prove a keyword production.");
        }
    }

    [Fact]
    public void EveryContextualKeyword_ParsesAsIdentifierInNonKeywordPosition()
    {
        var failures = new List<string>();
        foreach (var (lexeme, kind) in Token.ContextualKeywords.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var source = char.IsUpper(lexeme[0])
                ? $"module M\nshape Lease {{\n  {lexeme}: Integer\n}}\nenum Side {{\n  Home\n  {lexeme}\n}}"
                : $"module M\npure Transfer({lexeme}: Integer): Integer {{\n  let v = {lexeme}\n  return v\n}}";
            var (_, diagnostics) = TrulicParser.TryParse(source);
            if (diagnostics.Count > 0)
            {
                failures.Add($"`{lexeme}` ({kind}) failed as an ordinary identifier: {string.Join("; ", diagnostics.Select(d => d.Message))}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    private static string ReplaceToken(string source, Token token, string replacement)
    {
        var lines = source.Split('\n');
        var lineIndex = token.Line - 1;
        var colIndex = token.Column - 1;
        var line = lines[lineIndex];
        lines[lineIndex] = line[..colIndex] + replacement + line[(colIndex + token.Value.Length)..];
        return string.Join('\n', lines);
    }

    private static List<Type> NodeKinds(ParsedModule module)
    {
        var kinds = new List<Type> { module.Syntax.GetType() };
        foreach (var decl in module.Declarations)
            kinds.Add(decl.GetType());
        foreach (var root in SyntaxWalk.WrittenRoots(module.Syntax))
            Collect(root, kinds);
        return kinds;

        static void Collect(SyntaxView node, List<Type> acc)
        {
            acc.Add(node.GetType());
            foreach (var child in SyntaxWalk.Children(node))
                Collect(child, acc);
        }
    }
}
