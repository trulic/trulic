using System.Linq;
using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Syntax;

public static class Lexer
{
    public static LexResult Tokenize(string source)
    {
        var tokens = new List<Token>(Math.Max(16, source.Length >> 2));
        var diagnostics = new List<Diagnostic>();
        var trivia = new List<TriviaToken>();
        int pos = 0;
        int line = 1;
        int col = 1;
        int lastUnknownCharPos = int.MinValue;
        int consecutiveNewlines = 0;
        int braceDepth = 0;
        int parenDepth = 0;
        int bracketDepth = 0;
        bool seenModule = false;
        bool seenDeclaration = false;
        bool inImportHeader = false;
        ReportMisleadingText(source, diagnostics);

        while (pos < source.Length)
        {
            char c = source[pos];
            int tokenStart = pos;

            // Skip spaces and tabs (not newlines)
            if (c == ' ' || c == '\t')
            {
                pos++;
                col++;
                continue;
            }

            // Carriage return (handle \r\n and standalone \r)
            if (c == '\r')
            {
                if (pos + 1 < source.Length && source[pos + 1] == '\n')
                    pos++;
                pos++;
                RecordNewline(tokens, trivia, ref consecutiveNewlines, line, col, tokenStart, pos);
                if (braceDepth == 0) inImportHeader = false;
                line++;
                col = 1;
                continue;
            }

            // Newline
            if (c == '\n')
            {
                RecordNewline(tokens, trivia, ref consecutiveNewlines, line, col, tokenStart, tokenStart + 1);
                if (braceDepth == 0) inImportHeader = false;
                pos++;
                line++;
                col = 1;
                continue;
            }

            consecutiveNewlines = 0;

            // Comments and slash
            if (c == '/')
            {
                // Doc comment ///
                if (pos + 2 < source.Length && source[pos + 1] == '/' && source[pos + 2] == '/')
                {
                    int startCol = col;
                    pos += 3;
                    col += 3;

                    // Skip a single leading space after ///
                    if (pos < source.Length && source[pos] == ' ')
                    {
                        pos++;
                        col++;
                    }

                    int textStart = pos;
                    while (pos < source.Length && source[pos] != '\n' && source[pos] != '\r')
                    {
                        pos++;
                        col++;
                    }

                    var docText = pos == textStart ? string.Empty : source.Substring(textStart, pos - textStart);
                    tokens.Add(new Token(TokenKind.DocComment, docText, line, startCol, line, col) { Start = tokenStart, End = pos });
                    continue;
                }

                if (pos + 1 < source.Length && source[pos + 1] == '/')
                {
                    int startCol = col;
                    int textStart = pos + 2;
                    pos += 2;
                    col += 2;
                    while (pos < source.Length && source[pos] != '\n' && source[pos] != '\r')
                    {
                        pos++;
                        col++;
                    }
                    trivia.Add(new TriviaToken(
                        TriviaKind.LineComment,
                        source.Substring(textStart, pos - textStart),
                        line, startCol, tokens.Count));
                    continue;
                }

                if (pos + 1 < source.Length && source[pos + 1] == '*')
                {
                    int startLine = line;
                    int startCol = col;
                    pos += 2;
                    col += 2;
                    int textStart = pos;
                    int textEnd = source.Length; // unterminated: capture to EOF
                    bool closed = false;
                    while (pos < source.Length)
                    {
                        if (source[pos] == '*' && pos + 1 < source.Length && source[pos + 1] == '/')
                        {
                            textEnd = pos;
                            pos += 2;
                            col += 2;
                            closed = true;
                            break;
                        }
                        if (source[pos] == '\n')
                        {
                            line++;
                            col = 1;
                        }
                        else if (source[pos] == '\r')
                        {
                            if (pos + 1 < source.Length && source[pos + 1] == '\n')
                                pos++;
                            line++;
                            col = 1;
                        }
                        else
                        {
                            col++;
                        }
                        pos++;
                    }
                    if (!closed)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.UnterminatedBlockComment,
                            "Unterminated block comment",
                            DiagnosticSeverity.Error,
                            new SourceLocation(startLine, startCol))
                        {
                            Label = "block comment opened here is never closed",
                            Help = "close the comment with `*/`",
                        });
                    }
                    trivia.Add(new TriviaToken(
                        TriviaKind.BlockComment,
                        source.Substring(textStart, textEnd - textStart),
                        startLine, startCol, tokens.Count));
                    continue;
                }

                // Plain slash operator
                tokens.Add(new Token(TokenKind.Slash, "/", line, col, line, col + 1) { Start = tokenStart, End = tokenStart + 1 });
                pos++;
                col++;
                continue;
            }

            // String literals
            if (c == '"')
            {
                int startCol = col;
                pos++;
                col++;
                int contentStart = pos;
                bool isAscii = true;
                StringBuilder? sb = null;
                while (pos < source.Length && source[pos] != '"' && source[pos] != '\n' && source[pos] != '\r')
                {
                    char ch = source[pos];
                    if (ch == '\\' && pos + 1 < source.Length
                        && source[pos + 1] != '\n' && source[pos + 1] != '\r')
                    {
                        if (sb is null)
                        {
                            sb = new StringBuilder(pos - contentStart + 16);
                            sb.Append(source, contentStart, pos - contentStart);
                        }
                        int escCol = col; // column of the backslash, for diagnostics
                        char esc = source[pos + 1];
                        switch (esc)
                        {
                            case 'n': sb.Append('\n'); pos += 2; col += 2; break;
                            case 't': sb.Append('\t'); pos += 2; col += 2; break;
                            case 'r': sb.Append('\r'); pos += 2; col += 2; break;
                            case '0': sb.Append('\0'); pos += 2; col += 2; break;
                            case '\\': sb.Append('\\'); pos += 2; col += 2; break;
                            case '"': sb.Append('"'); pos += 2; col += 2; break;
                            case 'x': // \xNN — exactly two hex digits
                            case 'u': // \uXXXX — exactly four hex digits
                            {
                                int need = esc == 'x' ? 2 : 4;
                                // digits start after the backslash and the x/u
                                if (pos + 2 + need <= source.Length
                                    && AllHexDigits(source, pos + 2, need))
                                {
                                    int code = ParseHex(source, pos + 2, need);
                                    if (code >= 0x80) isAscii = false;
                                    sb.Append((char)code);
                                    pos += 2 + need;
                                    col += 2 + need;
                                }
                                else
                                {
                                    diagnostics.Add(new Diagnostic(
                                        DiagnosticCodes.InvalidStringEscape,
                                        $"Invalid '\\{esc}' escape: expected {need} hex digit"
                                        + (need == 1 ? "" : "s")
                                        + $" after '\\{esc}'",
                                        DiagnosticSeverity.Error,
                                        new SourceLocation(line, escCol)));
                                    sb.Append(esc);
                                    pos += 2;
                                    col += 2;
                                }
                                break;
                            }
                            default:
                                diagnostics.Add(new Diagnostic(
                                    DiagnosticCodes.InvalidStringEscape,
                                    $"Unknown string escape '\\{esc}'. Supported escapes: "
                                    + @"\n \t \r \0 \\ \"" \xNN \uXXXX",
                                    DiagnosticSeverity.Error,
                                    new SourceLocation(line, escCol)));
                                if (esc >= 0x80) isAscii = false;
                                sb.Append(esc);
                                pos += 2;
                                col += 2;
                                break;
                        }
                    }
                    else
                    {
                        if (ch >= 0x80) isAscii = false;
                        sb?.Append(ch);
                        pos++;
                        col++;
                    }
                }
                int contentEnd = pos;
                if (pos < source.Length && source[pos] == '"') // skip closing quote
                {
                    pos++;
                    col++;
                }
                else
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnterminatedString,
                        "Unterminated string literal",
                        DiagnosticSeverity.Error,
                        new SourceLocation(line, startCol))
                    {
                        Label = "string opened here is never closed",
                        Help = "close the string with `\"`; a newline ends it — "
                            + "use `\\n` for a line break",
                    });
                }
                var rawLit = sb is not null ? sb.ToString() : (contentEnd == contentStart ? string.Empty : source.Substring(contentStart, contentEnd - contentStart));
                tokens.Add(new Token(TokenKind.StringLiteral, isAscii ? rawLit : TrulicString.Nfc(rawLit), line, startCol, line, col) { Start = tokenStart, End = pos });
                continue;
            }

            if (IsAsciiDigit(c))
            {
                int startCol = col;

                // Hex literal
                if (c == '0' && pos + 1 < source.Length && (source[pos + 1] == 'x' || source[pos + 1] == 'X'))
                {
                    pos += 2;
                    col += 2;
                    int hexDigitsStart = pos;
                    while (pos < source.Length && (IsHexDigit(source[pos]) || source[pos] == '_'))
                    {
                        pos++;
                        col++;
                    }
                    string hexDigits = source.Substring(hexDigitsStart, pos - hexDigitsStart);
                    if (hexDigits.Length == 0 || !hexDigits.Any(IsHexDigit))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.InvalidLiteral,
                            "Hexadecimal literal needs at least one digit after '0x'",
                            DiagnosticSeverity.Error,
                            new SourceLocation(line, startCol)));
                    }
                    else
                    {
                        if (!ValidDigitGroup(hexDigits))
                            diagnostics.Add(SeparatorDiagnostic(line, startCol));
                        tokens.Add(new Token(TokenKind.HexLiteral, "0x" + hexDigits.Replace("_", ""), line, startCol, line, col) { Start = tokenStart, End = pos });
                    }
                    continue;
                }

                // Integer part
                int intStart = pos;
                bool intHasUnderscore = false;
                while (pos < source.Length)
                {
                    char nc = source[pos];
                    if (IsAsciiDigit(nc)) { pos++; col++; }
                    else if (nc == '_') { intHasUnderscore = true; pos++; col++; }
                    else break;
                }
                int intEnd = pos;

                if (pos < source.Length && source[pos] == '.' && StartsFractionDigits(source, pos + 1))
                {
                    pos++;
                    col++;
                    int fracStart = pos;
                    bool fracHasUnderscore = false;
                    while (pos < source.Length)
                    {
                        char nc = source[pos];
                        if (IsAsciiDigit(nc)) { pos++; col++; }
                        else if (nc == '_') { fracHasUnderscore = true; pos++; col++; }
                        else break;
                    }
                    if (!intHasUnderscore && !fracHasUnderscore)
                    {
                        tokens.Add(new Token(TokenKind.DecimalLiteral,
                            source.Substring(intStart, pos - intStart),
                            line, startCol, line, col) { Start = tokenStart, End = pos });
                    }
                    else
                    {
                        string intDigits = source.Substring(intStart, intEnd - intStart);
                        string fracDigits = source.Substring(fracStart, pos - fracStart);
                        if (!ValidDigitGroup(intDigits) || !ValidDigitGroup(fracDigits))
                            diagnostics.Add(SeparatorDiagnostic(line, startCol));
                        tokens.Add(new Token(TokenKind.DecimalLiteral,
                            (intHasUnderscore ? intDigits.Replace("_", "") : intDigits) + "." + (fracHasUnderscore ? fracDigits.Replace("_", "") : fracDigits),
                            line, startCol, line, col) { Start = tokenStart, End = pos });
                    }
                }
                else
                {
                    string intDigits = source.Substring(intStart, intEnd - intStart);
                    if (intHasUnderscore)
                    {
                        if (!ValidDigitGroup(intDigits))
                            diagnostics.Add(SeparatorDiagnostic(line, startCol));
                        intDigits = intDigits.Replace("_", "");
                    }
                    tokens.Add(new Token(TokenKind.IntegerLiteral, intDigits, line, startCol, line, col) { Start = tokenStart, End = pos });
                }
                continue;
            }

            if (c == '.' && StartsFractionDigits(source, pos + 1)
                && !PrevTokenEndsPrimary(tokens))
            {
                int startCol = col;
                pos++;
                col++;
                int fracStart = pos;
                while (pos < source.Length && (IsAsciiDigit(source[pos]) || source[pos] == '_'))
                {
                    pos++;
                    col++;
                }
                string fracDigits = source.Substring(fracStart, pos - fracStart);
                if (!ValidDigitGroup(fracDigits))
                    diagnostics.Add(SeparatorDiagnostic(line, startCol));
                tokens.Add(new Token(TokenKind.DecimalLiteral, "0." + fracDigits.Replace("_", ""), line, startCol, line, col) { Start = tokenStart, End = pos });
                continue;
            }

            if ((c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))
                || (c >= 0x80 && char.IsLetter(c))
                || c == '_' && pos + 1 < source.Length
                    && ((source[pos + 1] is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')
                        || (source[pos + 1] >= 0x80 && char.IsLetterOrDigit(source[pos + 1]))))
            {
                int startCol = col;
                int startPos = pos;
                bool isAscii = c < 0x80;
                pos++;
                col++;
                while (pos < source.Length)
                {
                    char ic = source[pos];
                    if (ic is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')
                    {
                        pos++;
                        col++;
                    }
                    else if (ic >= 0x80 && TrulicIdentifier.IsContinue(ic))
                    {
                        isAscii = false;
                        pos++;
                        col++;
                    }
                    else break;
                }
                string rawWord = source.Substring(startPos, pos - startPos);
                string word = isAscii ? rawWord : TrulicIdentifier.Canonicalize(rawWord);

                if (word.StartsWith("__", StringComparison.Ordinal)
                    && !string.Equals(word, TrulicIdentifier.RowBlank, StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DoubleUnderscoreIdentifier,
                        $"Identifier '{word}' may not start with a double underscore",
                        DiagnosticSeverity.Error,
                        new SourceLocation(line, startCol))
                    {
                        Label = "double underscore is reserved",
                        Help = "use a single leading underscore (`_name`) or rename the binding",
                    });
                    tokens.Add(new Token(TokenKind.Identifier, word, line, startCol, line, col) { Start = tokenStart, End = pos });
                    continue;
                }

                if (word.EndsWith("__Body", StringComparison.Ordinal) || word.EndsWith("__Impl", StringComparison.Ordinal))
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DoubleUnderscoreIdentifier,
                        $"Identifier '{word}' may not end with `{word[^6..]}`: the generated C# names a function's own body so",
                        DiagnosticSeverity.Error,
                        new SourceLocation(line, startCol))
                    {
                        Label = $"`{word[^6..]}` is reserved",
                        Help = "use another name",
                    });

                // C# reads `nameof(x)` as a call where any `nameof` is in scope, also one written `@nameof`.
                if (word == "nameof")
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DoubleUnderscoreIdentifier,
                        "Identifier 'nameof' is reserved: the generated C# uses it",
                        DiagnosticSeverity.Error,
                        new SourceLocation(line, startCol))
                    {
                        Label = "`nameof` is reserved",
                        Help = "use another name",
                    });

                if (Token.Keywords.TryGetValue(word, out var keyword))
                {
                    tokens.Add(new Token(keyword, word, line, startCol, line, col) { Start = tokenStart, End = pos });

                    if (keyword == TokenKind.Module)
                    {
                        seenModule = true;
                        inImportHeader = false;
                    }
                    else if (keyword == TokenKind.Import)
                    {
                        if (braceDepth == 0) inImportHeader = true;
                    }
                    else if (!seenDeclaration && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0
                        && IsDeclarationStartKeyword(keyword, seenModule))
                    {
                        seenDeclaration = true;
                        inImportHeader = false;
                    }
                }
                else if (char.IsUpper(word[0]))
                {
                    tokens.Add(new Token(TokenKind.TypeIdentifier, word, line, startCol, line, col) { Start = tokenStart, End = pos });
                }
                else
                {
                    int tokenIndex = tokens.Count;
                    tokens.Add(new Token(TokenKind.Identifier, word, line, startCol, line, col) { Start = tokenStart, End = pos });

                    bool isImportAliasTarget = inImportHeader
                        && tokenIndex >= 2
                        && tokens[tokenIndex - 1].Kind == TokenKind.Identifier
                        && tokens[tokenIndex - 1].Value == "as"
                        && tokens[tokenIndex - 2].Kind is not (TokenKind.Dot or TokenKind.Import);
                    bool inHeaderPath = tokenIndex > 0
                        && (tokens[tokenIndex - 1].Kind is TokenKind.Dot or TokenKind.Module or TokenKind.Import
                            || isImportAliasTarget);
                    if (!seenDeclaration && !inHeaderPath && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        if (word == "rationale")
                        {
                            inImportHeader = false;
                            TryLexRationaleBody(source, ref pos, ref line, ref col, tokens);
                            if (tokens.Count > tokenIndex + 1)
                                tokens[tokenIndex] = tokens[tokenIndex] with { Kind = TokenKind.Rationale };
                        }
                        else if (word is "tag" or "projection" or "const")
                        {
                            seenDeclaration = true;
                            inImportHeader = false;
                        }
                    }
                }
                continue;
            }

            // Underscore alone
            if (c == '_')
            {
                tokens.Add(new Token(TokenKind.Underscore, "_", line, col, line, col + 1) { Start = tokenStart, End = tokenStart + 1 });
                pos++;
                col++;
                continue;
            }

            // Two-character operators (zero-allocation lookahead)
            if (pos + 1 < source.Length)
            {
                char c2 = source[pos + 1];
                (TokenKind Kind, string Text)? twoMatch = (c, c2) switch
                {
                    ('=', '>') => (TokenKind.Arrow, "=>"),
                    ('=', '=') => (TokenKind.EqualEqual, "=="),
                    ('!', '=') => (TokenKind.NotEqual, "!="),
                    ('<', '=') => (TokenKind.LessEqual, "<="),
                    ('>', '=') => (TokenKind.GreaterEqual, ">="),
                    ('&', '&') => (TokenKind.AndAnd, "&&"),
                    ('|', '|') => (TokenKind.OrOr, "||"),
                    _ => null,
                };
                if (twoMatch is { } tm)
                {
                    tokens.Add(new Token(tm.Kind, tm.Text, line, col, line, col + 2) { Start = tokenStart, End = tokenStart + 2 });
                    pos += 2;
                    col += 2;
                    continue;
                }
            }

            // Single-character tokens (static string literals — zero allocation)
            (TokenKind Kind, string Text)? singleMatch = c switch
            {
                '{' => (TokenKind.LBrace, "{"),
                '}' => (TokenKind.RBrace, "}"),
                '(' => (TokenKind.LParen, "("),
                ')' => (TokenKind.RParen, ")"),
                '#' when bracketDepth > 0 => (TokenKind.Hash, "#"),
                '[' => (TokenKind.LBracket, "["),
                ']' => (TokenKind.RBracket, "]"),
                ',' => (TokenKind.Comma, ","),
                ':' => (TokenKind.Colon, ":"),
                '.' => (TokenKind.Dot, "."),
                '@' => (TokenKind.At, "@"),
                ';' => (TokenKind.Semicolon, ";"),
                '+' => (TokenKind.Plus, "+"),
                '-' => (TokenKind.Minus, "-"),
                '*' => (TokenKind.Star, "*"),
                '<' => (TokenKind.LessThan, "<"),
                '>' => (TokenKind.GreaterThan, ">"),
                '!' => (TokenKind.Bang, "!"),
                '=' => (TokenKind.Equals, "="),
                '|' => (TokenKind.Pipe, "|"),
                '?' => (TokenKind.Question, "?"),
                _ => null,
            };

            if (singleMatch is { } sm)
            {
                switch (sm.Kind)
                {
                    case TokenKind.LBrace: braceDepth++; break;
                    case TokenKind.RBrace:
                        if (braceDepth > 0) braceDepth--;
                        if (braceDepth == 0) inImportHeader = false;
                        break;
                    case TokenKind.LParen: parenDepth++; break;
                    case TokenKind.RParen: if (parenDepth > 0) parenDepth--; break;
                    case TokenKind.LBracket: bracketDepth++; break;
                    case TokenKind.RBracket: if (bracketDepth > 0) bracketDepth--; break;
                }
                tokens.Add(new Token(sm.Kind, sm.Text, line, col, line, col + 1) { Start = tokenStart, End = tokenStart + 1 });
                pos++;
                col++;
                continue;
            }

            int charLength =
                char.IsHighSurrogate(c) && pos + 1 < source.Length
                && char.IsLowSurrogate(source[pos + 1])
                    ? 2 : 1;
            if (lastUnknownCharPos != pos - 1 && Array.IndexOf(MisleadingText, c) < 0)
            {
                var charStr = char.IsControl(c) ? "" : $"'{source.Substring(pos, charLength)}' ";
                int codePoint = charLength == 2 ? char.ConvertToUtf32(c, source[pos + 1]) : c;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnexpectedCharacter,
                    $"Unexpected character {charStr}(U+{codePoint:X4})",
                    DiagnosticSeverity.Error,
                    new SourceLocation(line, col)));
            }
            lastUnknownCharPos = pos + charLength - 1;
            pos += charLength;
            col += charLength;
        }

        tokens.Add(new Token(TokenKind.Eof, "", line, col, line, col) { Start = source.Length, End = source.Length });
        return new LexResult(tokens, diagnostics, trivia);
    }

    /// <summary>What a decoder writes for bytes that are not UTF-8.</summary>
    private const char Replacement = '\ufffd';

    /// <summary>The characters that embed, override or isolate a text direction, and the one in the place of lost text.
    /// The source then does not say what a reader sees, in a comment and a string too.</summary>
    private static readonly char[] MisleadingText =
        ['\u202a', '\u202b', '\u202c', '\u202d', '\u202e', '\u2066', '\u2067', '\u2068', '\u2069', Replacement];

    private static void ReportMisleadingText(string source, List<Diagnostic> diagnostics)
    {
        int pos = 0, line = 1, col = 1;
        for (var at = source.IndexOfAny(MisleadingText); at >= 0; at = source.IndexOfAny(MisleadingText, at + 1))
        {
            while (pos < at)
            {
                if (source[pos] is '\r' or '\n')
                    AdvanceNewline(source, ref pos, ref line, ref col);
                else
                {
                    pos++;
                    col++;
                }
            }
            if (source[at] == Replacement)
            {
                // One lost word is a run of these characters.
                if (at == 0 || source[at - 1] != Replacement)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnreadableText,
                        "The text here is not UTF-8, or a program already replaced it with U+FFFD",
                        DiagnosticSeverity.Error,
                        new SourceLocation(line, col))
                    {
                        Help = "open the file in its own encoding and save it as UTF-8, or write `\\uFFFD` in a string for the character itself",
                    });
                continue;
            }
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TextDirectionCharacter,
                $"The character U+{(int)source[at]:X4} makes an editor show this text in another order than Trulic reads it",
                DiagnosticSeverity.Error,
                new SourceLocation(line, col))
            {
                Help = $"remove it, or write `\\u{(int)source[at]:X4}` in a string",
            });
        }
    }

    private static void RecordNewline(
        List<Token> tokens,
        List<TriviaToken> trivia,
        ref int consecutiveNewlines,
        int line,
        int col,
        int start,
        int end)
    {
        if (tokens.Count == 0 || tokens[tokens.Count - 1].Kind != TokenKind.Newline)
            tokens.Add(new Token(TokenKind.Newline, "\n", line, col, line, col + 1) { Start = start, End = end });

        consecutiveNewlines++;
        if (consecutiveNewlines == 2)
        {
            trivia.Add(new TriviaToken(
                TriviaKind.BlankLine, string.Empty, line, col, tokens.Count));
        }
    }

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static bool IsHexDigit(char c) =>
        IsAsciiDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool StartsFractionDigits(string source, int start)
    {
        for (int i = start; i < source.Length && (IsAsciiDigit(source[i]) || source[i] == '_'); i++)
        {
            if (IsAsciiDigit(source[i]))
                return true;
        }
        return false;
    }

    private static bool ValidDigitGroup(string digits)
    {
        if (digits.Length == 0 || digits[0] == '_' || digits[digits.Length - 1] == '_')
            return false;
        for (int i = 1; i < digits.Length; i++)
            if (digits[i] == '_' && digits[i - 1] == '_')
                return false;
        return true;
    }

    private static bool PrevTokenEndsPrimary(List<Token> tokens)
    {
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var prev = tokens[i];
            if (prev.Kind == TokenKind.Newline)
                continue;
            // Contextual clause/operator keywords open an expression or literal position
            // (`rounded HalfUp by .05`, `by.05`, `check .5 > 0`, `x is.5`, `x is not .5`).
            if (prev.Kind == TokenKind.Identifier
                && prev.Value is "by" or "check" or "when" or "where" or "is" or "not" or "from")
            {
                return false;
            }
            return prev.Kind is
                TokenKind.Identifier or TokenKind.TypeIdentifier
                or TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace
                or TokenKind.IntegerLiteral or TokenKind.DecimalLiteral
                or TokenKind.HexLiteral or TokenKind.StringLiteral;
        }
        return false;
    }

    private static Diagnostic SeparatorDiagnostic(int line, int col) => new(
        DiagnosticCodes.InvalidLiteral,
        "Digit separator '_' may not lead, trail, double up, or sit next to the decimal point",
        DiagnosticSeverity.Error,
        new SourceLocation(line, col));

    private static bool AllHexDigits(string source, int start, int count)
    {
        for (int i = 0; i < count; i++)
            if (!IsHexDigit(source[start + i]))
                return false;
        return true;
    }

    private static int ParseHex(string source, int start, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            char c = source[start + i];
            int digit = c <= '9' ? c - '0'
                : (c <= 'F' ? c - 'A' + 10 : c - 'a' + 10);
            value = (value << 4) | digit;
        }
        return value;
    }

    private static void TryLexRationaleBody(
        string source, ref int pos, ref int line, ref int col, List<Token> tokens)
    {
        // Save state so we can bail on an unexpected shape.
        int savedPos = pos;
        int savedLine = line;
        int savedCol = col;

        while (pos < source.Length)
        {
            char c = source[pos];
            if (c == ' ' || c == '\t')
            {
                pos++;
                col++;
            }
            else if (c == '\r' || c == '\n')
            {
                AdvanceNewline(source, ref pos, ref line, ref col);
            }
            else if (c == '/' && pos + 1 < source.Length && source[pos + 1] == '/')
            {
                pos += 2;
                col += 2;
                while (pos < source.Length && source[pos] != '\n' && source[pos] != '\r')
                {
                    pos++;
                    col++;
                }
            }
            else if (c == '/' && pos + 1 < source.Length && source[pos + 1] == '*')
            {
                // Block comment: run to the matching `*/`.
                pos += 2;
                col += 2;
                while (pos + 1 < source.Length && !(source[pos] == '*' && source[pos + 1] == '/'))
                {
                    if (source[pos] == '\r' || source[pos] == '\n')
                        AdvanceNewline(source, ref pos, ref line, ref col);
                    else
                    {
                        pos++;
                        col++;
                    }
                }
                if (pos + 1 < source.Length)
                {
                    pos += 2; // consume the closing `*/`
                    col += 2;
                }
                else
                {
                    pos = savedPos;
                    line = savedLine;
                    col = savedCol;
                    return;
                }
            }
            else
            {
                break;
            }
        }

        if (pos >= source.Length || source[pos] != '{')
        {
            pos = savedPos;
            line = savedLine;
            col = savedCol;
            return;
        }

        int lbraceLine = line;
        int lbraceCol = col;
        int lbracePos = pos;
        pos++;
        col++;

        int bodyStart = pos;
        int bodyLine = line;
        int bodyCol = col;
        int depth = 1;

        while (pos < source.Length && depth > 0)
        {
            char c = source[pos];
            if (c == '"')
            {
                pos++;
                col++;
                while (pos < source.Length && source[pos] != '"'
                    && source[pos] != '\n' && source[pos] != '\r')
                {
                    if (source[pos] == '\\' && pos + 1 < source.Length
                        && source[pos + 1] != '\n' && source[pos + 1] != '\r')
                    {
                        pos += 2;
                        col += 2;
                    }
                    else
                    {
                        pos++;
                        col++;
                    }
                }
                if (pos < source.Length && source[pos] == '"')
                {
                    pos++;
                    col++;
                }
            }
            else if (c == '{')
            {
                depth++;
                pos++;
                col++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0) break;
                pos++;
                col++;
            }
            else if (c == '\r' || c == '\n')
            {
                AdvanceNewline(source, ref pos, ref line, ref col);
            }
            else
            {
                pos++;
                col++;
            }
        }

        if (depth != 0)
        {
            // Unbalanced braces — restore and let downstream parser error.
            pos = savedPos;
            line = savedLine;
            col = savedCol;
            return;
        }

        tokens.Add(new Token(TokenKind.LBrace, "{", lbraceLine, lbraceCol, lbraceLine, lbraceCol + 1)
        {
            Start = lbracePos, End = lbracePos + 1,
        });
        var body = source.Substring(bodyStart, pos - bodyStart);
        tokens.Add(new Token(TokenKind.RationaleText, body, bodyLine, bodyCol, line, col) { Start = bodyStart, End = pos });
        tokens.Add(new Token(TokenKind.RBrace, "}", line, col, line, col + 1) { Start = pos, End = pos + 1 });
        pos++; // consume `}`
        col++;
    }

    private static bool IsDeclarationStartKeyword(TokenKind kind, bool seenModule) => kind is
        TokenKind.Type or TokenKind.Shape or TokenKind.Entity or TokenKind.Union
        or TokenKind.Enum or TokenKind.Trait or TokenKind.Error or TokenKind.Pure
        or TokenKind.Contextual or TokenKind.Private or TokenKind.Public
        || (kind == TokenKind.Extern && seenModule);

    private static void AdvanceNewline(string source, ref int pos, ref int line, ref int col)
    {
        if (source[pos] == '\r')
        {
            if (pos + 1 < source.Length && source[pos + 1] == '\n')
                pos++;
            pos++;
        }
        else
        {
            pos++;
        }
        line++;
        col = 1;
    }
}
