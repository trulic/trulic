using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime;

namespace Trulic.Compiler.Syntax;

public static class Lexer
{
    /// <summary>
    /// The offset each line of <paramref name="source"/> starts at, under the
    /// lexer's line model: <c>\r\n</c>, a lone <c>\r</c> and <c>\n</c> each
    /// end a line, as they do for every <see cref="Ast.SourceLocation"/> a
    /// token carries. A reader that maps a location back to text takes it
    /// from here rather than splitting the text itself.
    /// </summary>
    public static IReadOnlyList<int> LineStarts(string source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\r')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n')
                    i++;
                starts.Add(i + 1);
            }
            else if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts;
    }

    public static LexResult Tokenize(string source)
    {
        var tokens = new List<Token>();
        var diagnostics = new List<Diagnostic>();
        var trivia = new List<TriviaToken>();
        int pos = 0;
        int line = 1;
        int col = 1;
        // Position of the most recently skipped unknown character. A contiguous
        // run of unknown characters reports a single diagnostic, not one per
        // character (matches the parser's cascade-suppression behaviour).
        int lastUnknownCharPos = int.MinValue;
        // Newlines seen since the last non-whitespace content; the second one
        // in a run marks a blank line. Reset below for anything that isn't
        // whitespace or a newline — including comments, which break a run.
        int consecutiveNewlines = 0;

        while (pos < source.Length)
        {
            char c = source[pos];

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
                RecordNewline(tokens, trivia, ref consecutiveNewlines, line, col);
                line++;
                col = 1;
                continue;
            }

            // Newline
            if (c == '\n')
            {
                RecordNewline(tokens, trivia, ref consecutiveNewlines, line, col);
                pos++;
                line++;
                col = 1;
                continue;
            }

            // Anything past this point is content (a token or a comment), so
            // it ends any run of blank-line newlines.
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

                    var sb = new StringBuilder();
                    while (pos < source.Length && source[pos] != '\n' && source[pos] != '\r')
                    {
                        sb.Append(source[pos]);
                        pos++;
                        col++;
                    }

                    tokens.Add(new Token(TokenKind.DocComment, sb.ToString(), line, startCol, line, col));
                    continue;
                }

                // Line comment // — dropped from the token stream, kept as
                // side-channel trivia for the formatter.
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

                // Block comment /* */ — dropped from the token stream, kept
                // as side-channel trivia for the formatter.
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
                tokens.Add(new Token(TokenKind.Slash, "/", line, col, line, col + 1));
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
                var sb = new StringBuilder();
                while (pos < source.Length && source[pos] != '"' && source[pos] != '\n' && source[pos] != '\r')
                {
                    // A `\` immediately before a line terminator is not an escape:
                    // the newline ends the (unterminated) string. Leaving it to the
                    // outer loop keeps `line` in sync — consuming it here as part of
                    // a `\<newline>` escape desynced every later line number (#483).
                    if (source[pos] == '\\' && pos + 1 < source.Length
                        && source[pos + 1] != '\n' && source[pos + 1] != '\r')
                    {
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
                                    // Recover: keep the escape letter, drop the
                                    // backslash, and continue lexing the string.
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
                                // Recover: keep the intended character, drop the
                                // backslash (the string is already in error).
                                sb.Append(esc);
                                pos += 2;
                                col += 2;
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(source[pos]);
                        pos++;
                        col++;
                    }
                }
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
                // The literal VALUE is NFC-normalized (#375) so `value == "café"`
                // behaves identically whether the editor saved the source as NFC
                // or NFD — the span still covers the raw source characters, and
                // ill-formed UTF-16 (a lone surrogate escape) passes through
                // unchanged rather than failing the lex.
                tokens.Add(new Token(TokenKind.StringLiteral, TrulicString.Nfc(sb.ToString()), line, startCol, line, col));
                continue;
            }

            // Numbers (integer, decimal, hex). Underscores may separate digits
            // (`1_000`, `0xDEAD_BEEF`, `3.141_592`); they are stripped from the
            // stored value so every downstream consumer (range analysis, codegen,
            // SMT) sees a clean numeric string, while the token span still covers
            // the separators.
            if (char.IsDigit(c))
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
                        // `0x` with no hex digits (or followed by a non-hex char):
                        // a malformed literal. Report it and suppress the token —
                        // emitting a digit-less `HexLiteral` would violate the
                        // token's contract and fail confusingly in later phases
                        // (constant folding / codegen emit the raw `0x` text).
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
                        tokens.Add(new Token(TokenKind.HexLiteral, "0x" + hexDigits.Replace("_", ""), line, startCol, line, col));
                    }
                    continue;
                }

                // Integer part
                int intStart = pos;
                while (pos < source.Length && (char.IsDigit(source[pos]) || source[pos] == '_'))
                {
                    pos++;
                    col++;
                }
                string intDigits = source.Substring(intStart, pos - intStart);

                if (pos < source.Length && source[pos] == '.' && StartsFractionDigits(source, pos + 1))
                {
                    pos++;
                    col++;
                    int fracStart = pos;
                    while (pos < source.Length && (char.IsDigit(source[pos]) || source[pos] == '_'))
                    {
                        pos++;
                        col++;
                    }
                    string fracDigits = source.Substring(fracStart, pos - fracStart);
                    if (!ValidDigitGroup(intDigits) || !ValidDigitGroup(fracDigits))
                        diagnostics.Add(SeparatorDiagnostic(line, startCol));
                    tokens.Add(new Token(TokenKind.DecimalLiteral,
                        intDigits.Replace("_", "") + "." + fracDigits.Replace("_", ""),
                        line, startCol, line, col));
                }
                else
                {
                    if (!ValidDigitGroup(intDigits))
                        diagnostics.Add(SeparatorDiagnostic(line, startCol));
                    tokens.Add(new Token(TokenKind.IntegerLiteral, intDigits.Replace("_", ""), line, startCol, line, col));
                }
                continue;
            }

            // Leading-dot decimal (`.5` → `0.5`), but only in value position. A
            // `.` right after something that ends a primary expression (an
            // identifier, closer, or literal) is member/path access — e.g. the
            // deep-path segment `X.5` in a `with` block — and must stay a `Dot`
            // so the parser reports the real "field name after `.`" error.
            if (c == '.' && StartsFractionDigits(source, pos + 1)
                && !PrevTokenEndsPrimary(tokens))
            {
                int startCol = col;
                pos++;
                col++;
                int fracStart = pos;
                while (pos < source.Length && (char.IsDigit(source[pos]) || source[pos] == '_'))
                {
                    pos++;
                    col++;
                }
                string fracDigits = source.Substring(fracStart, pos - fracStart);
                if (!ValidDigitGroup(fracDigits))
                    diagnostics.Add(SeparatorDiagnostic(line, startCol));
                tokens.Add(new Token(TokenKind.DecimalLiteral, "0." + fracDigits.Replace("_", ""), line, startCol, line, col));
                continue;
            }

            // Identifiers and keywords. A `_` starts an identifier when followed
            // by a letter, digit, or another underscore; the double-underscore
            // case is scanned as one word here (and diagnosed below) rather than
            // splitting into a stray wildcard plus an identifier (#483).
            if (char.IsLetter(c)
                || c == '_' && pos + 1 < source.Length
                    && (char.IsLetterOrDigit(source[pos + 1]) || source[pos + 1] == '_'))
            {
                int startCol = col;
                int startPos = pos;
                while (pos < source.Length && TrulicIdentifier.IsContinue(source[pos]))
                {
                    pos++;
                    col++;
                }
                // The identifier VALUE is NFC-normalized (#579), mirroring string
                // literals (#375): a name declared in NFC and referenced in NFD
                // (editors differ) is one symbol, not two visually identical
                // ones. Combining marks are accepted in continue position above
                // so the NFD spelling scans as one word; the span still covers
                // the raw source characters, which is why every consumer sizes
                // an identifier edit from EndColumn - Column, never Value.Length.
                string word = TrulicIdentifier.Canonicalize(source.Substring(startPos, pos - startPos));

                // `__`-prefixed names are reserved; report and recover as an
                // identifier so downstream parsing continues (#483).
                // The row blank is the one `__` word that lexes as a name:
                // analysis reports it (TrulicIdentifier.RowBlank).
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
                    tokens.Add(new Token(TokenKind.Identifier, word, line, startCol, line, col));
                    continue;
                }

                if (Token.Keywords.TryGetValue(word, out var keyword))
                {
                    tokens.Add(new Token(keyword, word, line, startCol, line, col));

                    // Rationale body is opaque to the rest of the grammar —
                    // capture its raw text so whitespace and punctuation
                    // spacing round-trip exactly (#172). Falls through to the
                    // normal lexer loop if the block is malformed (e.g. no
                    // `{` follows); the downstream parser will surface the
                    // proper diagnostic.
                    if (keyword == TokenKind.Rationale)
                        TryLexRationaleBody(source, ref pos, ref line, ref col, tokens);
                }
                else if (char.IsUpper(word[0]))
                {
                    tokens.Add(new Token(TokenKind.TypeIdentifier, word, line, startCol, line, col));
                }
                else
                {
                    tokens.Add(new Token(TokenKind.Identifier, word, line, startCol, line, col));
                }
                continue;
            }

            // Underscore alone
            if (c == '_')
            {
                tokens.Add(new Token(TokenKind.Underscore, "_", line, col, line, col + 1));
                pos++;
                col++;
                continue;
            }

            // Two-character operators
            if (pos + 1 < source.Length)
            {
                string two = source.Substring(pos, 2);
                TokenKind? twoKind = two switch
                {
                    "=>" => TokenKind.Arrow,
                    "==" => TokenKind.EqualEqual,
                    "!=" => TokenKind.NotEqual,
                    "<=" => TokenKind.LessEqual,
                    ">=" => TokenKind.GreaterEqual,
                    "&&" => TokenKind.AndAnd,
                    "||" => TokenKind.OrOr,
                    _ => null,
                };
                if (twoKind.HasValue)
                {
                    tokens.Add(new Token(twoKind.Value, two, line, col, line, col + 2));
                    pos += 2;
                    col += 2;
                    continue;
                }
            }

            // Single-character tokens
            TokenKind? singleKind = c switch
            {
                '{' => TokenKind.LBrace,
                '}' => TokenKind.RBrace,
                '(' => TokenKind.LParen,
                ')' => TokenKind.RParen,
                '[' => TokenKind.LBracket,
                ']' => TokenKind.RBracket,
                ',' => TokenKind.Comma,
                ':' => TokenKind.Colon,
                '.' => TokenKind.Dot,
                '@' => TokenKind.At,
                ';' => TokenKind.Semicolon,
                '+' => TokenKind.Plus,
                '-' => TokenKind.Minus,
                '*' => TokenKind.Star,
                '<' => TokenKind.LessThan,
                '>' => TokenKind.GreaterThan,
                '!' => TokenKind.Bang,
                '=' => TokenKind.Equals,
                '|' => TokenKind.Pipe,
                _ => null,
            };

            if (singleKind.HasValue)
            {
                tokens.Add(new Token(singleKind.Value, c.ToString(), line, col, line, col + 1));
                pos++;
                col++;
                continue;
            }

            // Unknown character: report it (so pasted invisibles / stray symbols
            // surface at the cause) and skip to recover. A contiguous run of
            // unknown characters collapses to one diagnostic. A non-BMP character
            // is a UTF-16 surrogate pair: consume both code units and decode the
            // full code point so the diagnostic reports the real character.
            int charLength =
                char.IsHighSurrogate(c) && pos + 1 < source.Length
                && char.IsLowSurrogate(source[pos + 1])
                    ? 2 : 1;
            if (lastUnknownCharPos != pos - 1)
            {
                var charStr = source.Substring(pos, charLength);
                int codePoint = charLength == 2 ? char.ConvertToUtf32(c, source[pos + 1]) : c;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnexpectedCharacter,
                    $"Unexpected character '{charStr}' (U+{codePoint:X4})",
                    DiagnosticSeverity.Error,
                    new SourceLocation(line, col)));
            }
            lastUnknownCharPos = pos + charLength - 1;
            pos += charLength;
            col += charLength;
        }

        tokens.Add(new Token(TokenKind.Eof, "", line, col, line, col));
        return new LexResult(tokens, diagnostics, trivia);
    }

    /// <summary>
    /// Records one source newline. The first newline of a run becomes a single
    /// collapsed <see cref="TokenKind.Newline"/> token; later newlines in the
    /// same run collapse into it. The second newline of a run additionally
    /// emits one <see cref="TriviaKind.BlankLine"/> trivia entry — recorded
    /// once, so a run of three or more newlines still yields a single entry.
    /// </summary>
    private static void RecordNewline(
        List<Token> tokens,
        List<TriviaToken> trivia,
        ref int consecutiveNewlines,
        int line,
        int col)
    {
        // Collapse multiple consecutive newlines into one token. The end sits one
        // column past the line-break marker; newline tokens aren't used for AST
        // spans, so a zero-width-style end is sufficient.
        if (tokens.Count == 0 || tokens[tokens.Count - 1].Kind != TokenKind.Newline)
            tokens.Add(new Token(TokenKind.Newline, "\n", line, col, line, col + 1));

        consecutiveNewlines++;
        if (consecutiveNewlines == 2)
        {
            trivia.Add(new TriviaToken(
                TriviaKind.BlankLine, string.Empty, line, col, tokens.Count));
        }
    }

    private static bool IsHexDigit(char c) =>
        char.IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    /// <summary>
    /// True when the run of <c>[0-9_]</c> characters starting at
    /// <paramref name="start"/> contains at least one digit — i.e. the text
    /// after a <c>.</c> is a fraction, including a malformed one whose separator
    /// sits next to the point (<c>3._5</c>). Such a fraction enters the decimal
    /// path so <see cref="ValidDigitGroup"/> reports it, rather than silently
    /// lexing as member access on an integer (#512). A run with no digit (e.g.
    /// <c>3._foo</c>, <c>3.abc</c>) is genuine member/path access and stays a
    /// <see cref="TokenKind.Dot"/>.
    /// </summary>
    private static bool StartsFractionDigits(string source, int start)
    {
        for (int i = start; i < source.Length && (char.IsDigit(source[i]) || source[i] == '_'); i++)
        {
            if (char.IsDigit(source[i]))
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when a scanned run of digits uses digit separators legally: no
    /// leading, trailing, or doubled underscore. The run must be non-empty.
    /// </summary>
    private static bool ValidDigitGroup(string digits)
    {
        if (digits.Length == 0 || digits[0] == '_' || digits[digits.Length - 1] == '_')
            return false;
        for (int i = 1; i < digits.Length; i++)
            if (digits[i] == '_' && digits[i - 1] == '_')
                return false;
        return true;
    }

    /// <summary>
    /// True when the most recent non-newline token can end a primary expression
    /// (an identifier, a closing bracket/brace/paren, or a literal) — meaning a
    /// following <c>.</c> is member/path access, not the start of a leading-dot
    /// decimal.
    /// </summary>
    private static bool PrevTokenEndsPrimary(List<Token> tokens)
    {
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            if (tokens[i].Kind == TokenKind.Newline)
                continue;
            return tokens[i].Kind is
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

    /// <summary>True when <paramref name="count"/> characters starting at
    /// <paramref name="start"/> are all hex digits (caller guarantees the span
    /// is in bounds).</summary>
    private static bool AllHexDigits(string source, int start, int count)
    {
        for (int i = 0; i < count; i++)
            if (!IsHexDigit(source[start + i]))
                return false;
        return true;
    }

    /// <summary>Parses <paramref name="count"/> hex digits starting at
    /// <paramref name="start"/> into an integer (caller guarantees they are
    /// valid hex digits).</summary>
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

    /// <summary>
    /// After the lexer emits a <see cref="TokenKind.Rationale"/> keyword, peek
    /// forward for the opening <c>{</c> and capture the raw source text up to
    /// the matching <c>}</c> as a single <see cref="TokenKind.RationaleText"/>
    /// token. This bypasses normal tokenization for the body so whitespace,
    /// punctuation spacing, hyphens, and other characters that would
    /// otherwise be re-tokenized round-trip verbatim.
    /// <para>
    /// No-ops silently if the structure doesn't match (no following <c>{</c>
    /// or unbalanced <c>}</c>) — the downstream parser's <c>LBrace</c>
    /// requirement will surface the proper diagnostic when the next pass
    /// runs.
    /// </para>
    /// </summary>
    private static void TryLexRationaleBody(
        string source, ref int pos, ref int line, ref int col, List<Token> tokens)
    {
        // Save state so we can bail on an unexpected shape.
        int savedPos = pos;
        int savedLine = line;
        int savedCol = col;

        // 1. Skip trivia (whitespace plus line/block comments) between
        //    `rationale` and `{`. The main lexer skips `//` and `/* */`
        //    like whitespace, so keep the rationale pre-scan consistent:
        //    `rationale /* note */ { ... }` must still work.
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
                // Line comment: run to the next CR/LF (which the outer
                // loop will then consume).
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
                    // Unterminated block comment — restore and let the main
                    // lexer surface its own diagnostic.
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

        // 2. Expect `{`. If we don't see one, restore state and let the normal
        //    tokenizer run.
        if (pos >= source.Length || source[pos] != '{')
        {
            pos = savedPos;
            line = savedLine;
            col = savedCol;
            return;
        }

        int lbraceLine = line;
        int lbraceCol = col;
        pos++;
        col++;

        // 3. Capture raw body up to the matching `}`. Supports nested braces
        //    so a rationale can quote a `{...}` snippet if it wants. Braces
        //    inside a quoted string do not count toward nesting, so prose like
        //    `note about "{" characters` stays balanced (#512).
        int bodyStart = pos;
        int bodyLine = line;
        int bodyCol = col;
        int depth = 1;

        while (pos < source.Length && depth > 0)
        {
            char c = source[pos];
            if (c == '"')
            {
                // Skip a quoted string wholesale: its `{`/`}` are text, not
                // structure. `\"` stays inside the string; a line terminator
                // ends it (matching the main string lexer's single-line rule).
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

        // 4. Emit LBrace, RationaleText (with raw body), RBrace. The body runs
        //    from its start to the closing `}` (here at line/col), so its end is
        //    that position — and it is the one token that may legitimately span
        //    multiple lines (EndLine > Line).
        tokens.Add(new Token(TokenKind.LBrace, "{", lbraceLine, lbraceCol, lbraceLine, lbraceCol + 1));
        var body = source.Substring(bodyStart, pos - bodyStart);
        tokens.Add(new Token(TokenKind.RationaleText, body, bodyLine, bodyCol, line, col));
        tokens.Add(new Token(TokenKind.RBrace, "}", line, col, line, col + 1));
        pos++; // consume `}`
        col++;
    }

    /// <summary>
    /// Advances past a CR, LF, or CRLF sequence at <paramref name="pos"/>
    /// and updates <paramref name="line"/> / <paramref name="col"/> to
    /// match. Assumes the caller has already confirmed the current
    /// character is <c>'\r'</c> or <c>'\n'</c>. Centralizes the CR/LF/CRLF
    /// handling so the two raw-scan loops in
    /// <see cref="TryLexRationaleBody"/> stay in sync.
    /// </summary>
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
