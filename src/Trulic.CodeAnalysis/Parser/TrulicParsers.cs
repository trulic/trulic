using Pidgin;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.CodeAnalysis.Syntax;
using static Pidgin.Parser;
using static Pidgin.Parser<char>;

namespace Trulic.CodeAnalysis.Parser
{
    public static class TrulicParsers
    {
        // Whitespace
        private static readonly Parser<char, Unit> WhiteSpace = 
            Token(char.IsWhiteSpace).SkipMany();

        // Comments
        private static readonly Parser<char, Unit> SingleLineComment =
            String("//").Then(Token(c => c != '\n' && c != '\r').SkipMany());

        private static readonly Parser<char, Unit> MultiLineComment =
            String("/*").Then(Any.SkipUntil(String("*/")));

        private static readonly Parser<char, Unit> Comment =
            SingleLineComment.Or(MultiLineComment);

        public static readonly Parser<char, Unit> SkipWhitespaces = 
            WhiteSpace.Then(Comment.Before(WhiteSpace).SkipMany());

        // Helper to tokenize parsers (consume trailing whitespace)
        public static Parser<char, T> Tok<T>(Parser<char, T> p) => 
            p.Before(SkipWhitespaces);

        public static Parser<char, string> Tok(string s) => 
            Tok(String(s));
            
        public static Parser<char, char> Tok(char c) => 
            Tok(Char(c));

        // Identifiers
        public static readonly Parser<char, string> Identifier =
            Tok(Map((first, rest) => first + rest,
                Token(c => char.IsLetter(c) || c == '_'),
                Token(c => char.IsLetterOrDigit(c) || c == '_').ManyString())
            );

        public static readonly Parser<char, string> DottedIdentifier =
            Identifier.SeparatedAtLeastOnce(Tok('.'))
            .Map(ids => string.Join(".", ids));

        // Keywords
        public static Parser<char, string> Keyword(string kw) =>
            Tok(String(kw).Before(Not(Token(char.IsLetterOrDigit))));

        public static readonly Parser<char, string> ModuleKeyword = Keyword("module");
        public static readonly Parser<char, string> ImportKeyword = Keyword("import");
        public static readonly Parser<char, string> TypeKeyword = Keyword("type");
        public static readonly Parser<char, string> ShapeKeyword = Keyword("shape");
        public static readonly Parser<char, string> PureKeyword = Keyword("pure");
        public static readonly Parser<char, string> ContextualKeyword = Keyword("contextual");
        public static readonly Parser<char, string> CheckKeyword = Keyword("check");
        public static readonly Parser<char, string> ElseKeyword = Keyword("else");
        public static readonly Parser<char, string> ReturnKeyword = Keyword("return");
        public static readonly Parser<char, string> UsingKeyword = Keyword("using");

        // Symbols
        public static readonly Parser<char, char> Colon = Tok(':');
        public static readonly Parser<char, char> OpenBrace = Tok('{');
        public static readonly Parser<char, char> CloseBrace = Tok('}');
        public static readonly Parser<char, char> OpenParen = Tok('(');
        public static readonly Parser<char, char> CloseParen = Tok(')');
        public static readonly Parser<char, char> OpenBracket = Tok('[');
        public static readonly Parser<char, char> CloseBracket = Tok(']');
        public static readonly Parser<char, char> Comma = Tok(',');
        
        // --- Structure Parsers ---

        // Import: import Finance.Common
        public static readonly Parser<char, ImportDecl> ImportDeclaration =
            ImportKeyword.Then(DottedIdentifier)
            .Map(name => new ImportDecl(name));

        // Type Alias: type ZipCode: String
        public static readonly Parser<char, TypeDecl> TypeDeclaration =
            TypeKeyword.Then(Identifier).Before(Colon).Then(Identifier, (name, baseType) => new AliasDecl(name, baseType))
            .Cast<TypeDecl>();

        // Parameters: (name: Type, name2: Type)
        public static readonly Parser<char, Parameter> Parameter =
            Map((name, type) => new Parameter(name, type),
                Identifier.Before(Colon),
                Identifier);

        public static readonly Parser<char, IEnumerable<Parameter>> ParameterList =
            Parameter.Separated(Comma);

        // String literal parser
        private static readonly Parser<char, char> StringChar =
            OneOf(
                // Escaped characters: \" \\ \n \r \t
                Char('\\').Then(
                    OneOf(
                        Char('\\'),
                        Char('"'),
                        Char('n').Select(_ => '\n'),
                        Char('r').Select(_ => '\r'),
                        Char('t').Select(_ => '\t')
                    )
                ),
                // Unescaped characters: anything except ", \, newline, or carriage return
                Token(c => c != '"' && c != '\\' && c != '\n' && c != '\r')
            );

        public static readonly Parser<char, string> StringLiteral =
            Char('"')
            .Then(StringChar.ManyString())
            .Before(Char('"'))
            .Before(SkipWhitespaces);

        // Expressions (Placeholder)
        public static readonly Parser<char, Expression> Expression =
            OneOf(
                StringLiteral.Map(str => (Expression)new LiteralExpression(str)),
                Identifier.Map(id => (Expression)new LiteralExpression(id))
            );

        // Statements
        public static readonly Parser<char, TrulicNode> Statement =
            ReturnKeyword.Then(Expression).Map(expr => (TrulicNode)new ReturnStatement(expr));

        // Block: { statements... }
        public static readonly Parser<char, Block> BlockParser =
            OpenBrace.Then(
                Statement.Many()
            ).Before(CloseBrace)
            .Map(stmts => new Block(stmts));

        // Function kind parser: "pure" or "contextual"
        public static readonly Parser<char, FunctionKind> FunctionKindParser =
            OneOf(
                PureKeyword.Select(_ => FunctionKind.Pure),
                ContextualKeyword.Select(_ => FunctionKind.Contextual)
            );

        // Capability list parser: using [Moment, CauseId, Seed]
        public static readonly Parser<char, IEnumerable<string>> CapabilityList =
            UsingKeyword.Then(OpenBracket).Then(Identifier.Separated(Comma)).Before(CloseBracket);

        // Optional capability list (only for contextual functions)
        public static readonly Parser<char, IEnumerable<string>> OptionalCapabilities =
            CapabilityList.Optional().Map(opt => opt.HasValue ? opt.Value : Enumerable.Empty<string>());

        // Function: pure Name(params): ReturnType { body }
        // or: contextual Name(params): ReturnType using [Moment, CauseId] { body }
        public static readonly Parser<char, FunctionDecl> FunctionDeclaration =
            FunctionKindParser.Then(
                Identifier,
                (kind, name) => (kind, name)
            ).Then(
                OpenParen.Then(ParameterList).Before(CloseParen),
                (kn, p) => (kn.kind, kn.name, p)
            ).Then(
                Colon.Then(Identifier),
                (knp, ret) => (knp.kind, knp.name, knp.p, ret)
            ).Then(
                OptionalCapabilities,
                (knpr, caps) => (knpr.kind, knpr.name, knpr.p, knpr.ret, caps)
            ).Then(
                BlockParser,
                (knprc, body) =>
                {
                    var capabilities = knprc.caps.ToList();
                    
                    // Validate: pure functions cannot have capabilities
                    if (knprc.kind == FunctionKind.Pure && capabilities.Any())
                    {
                        throw new InvalidOperationException(
                            $"Pure function '{knprc.name}' cannot declare capabilities. " +
                            "Pure functions must be fully explicit with no system dependencies. " +
                            "Use 'contextual' instead if system capabilities are needed.");
                    }
                    
                    // Validate: contextual functions must have at least one capability
                    if (knprc.kind == FunctionKind.Contextual && !capabilities.Any())
                    {
                        throw new InvalidOperationException(
                            $"Contextual function '{knprc.name}' must declare at least one capability using 'using [Capability, ...]'. " +
                            "Every contextual function must explicitly declare which system capabilities it requires.");
                    }
                    
                    return new FunctionDecl(knprc.name, knprc.kind, capabilities, knprc.p, knprc.ret, body);
                }
            );

        // Top Level
        public static readonly Parser<char, TrulicNode> TopLevelDeclaration =
            OneOf(
                ImportDeclaration.Cast<TrulicNode>(),
                TypeDeclaration.Cast<TrulicNode>(),
                FunctionDeclaration.Cast<TrulicNode>()
            );

        // Module: module Name declarations...
        public static readonly Parser<char, ModuleDecl> ModuleParser =
            SkipWhitespaces.Then(
                Map((modName, decls) => new ModuleDecl(modName, decls),
                    ModuleKeyword.Then(DottedIdentifier),
                    TopLevelDeclaration.Many()
                )
            );
    }
}
