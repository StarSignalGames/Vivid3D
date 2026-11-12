using System.Globalization;
using System.Text;

namespace ResonanceLang.Syntax;

/// <summary>
/// Tokenizes ResonanceLang (.rl) source per ResDesign/Syntax.txt.
/// Every token carries a full start/end <see cref="SourceSpan"/> (line + column + index).
/// Unary minus is a separate <see cref="TokenKind.Minus"/> token — the parser builds <c>5 + -2</c>.
/// </summary>
public sealed class Lexer
{
    static readonly Dictionary<string, TokenKind> Keywords = new(StringComparer.Ordinal)
    {
        ["module"] = TokenKind.Module,
        ["import"] = TokenKind.Import,
        ["as"] = TokenKind.As,
        ["class"] = TokenKind.Class,
        ["struct"] = TokenKind.Struct,
        ["enum"] = TokenKind.Enum,
        ["func"] = TokenKind.Func,
        ["end"] = TokenKind.End,
        ["mut"] = TokenKind.Mut,
        ["virtual"] = TokenKind.Virtual,
        ["override"] = TokenKind.Override,
        ["if"] = TokenKind.If,
        ["else"] = TokenKind.Else,
        ["elif"] = TokenKind.Elif,
        ["foreach"] = TokenKind.Foreach,
        ["while"] = TokenKind.While,
        ["static"] = TokenKind.Static,
        ["match"] = TokenKind.Match,
        ["when"] = TokenKind.When,
        ["in"] = TokenKind.In,
        ["return"] = TokenKind.Return,
        ["throw"] = TokenKind.Throw,
        ["try"] = TokenKind.Try,
        ["catch"] = TokenKind.Catch,
        ["finally"] = TokenKind.Finally,
        ["await"] = TokenKind.Await,
        ["get"] = TokenKind.Get,
        ["set"] = TokenKind.Set,
        ["property"] = TokenKind.Property,
        ["new"] = TokenKind.New,
        ["self"] = TokenKind.Self,
        ["this"] = TokenKind.This,
        ["base"] = TokenKind.Base,
        ["and"] = TokenKind.And,
        ["or"] = TokenKind.Or,
        ["not"] = TokenKind.Not,
        ["is"] = TokenKind.Is,
        ["of"] = TokenKind.Of,
        ["operator"] = TokenKind.Operator,
        ["ui"] = TokenKind.Ui,
        ["gstruct"] = TokenKind.GStruct,
        ["GStruct"] = TokenKind.GStruct,
        ["gclass"] = TokenKind.GClass,
        ["GClass"] = TokenKind.GClass,
        ["gprocess"] = TokenKind.GProcess,
        ["GProcess"] = TokenKind.GProcess,
        ["read"] = TokenKind.Read,
        ["Read"] = TokenKind.Read,
        ["write"] = TokenKind.Write,
        ["Write"] = TokenKind.Write,
        ["true"] = TokenKind.True,
        ["false"] = TokenKind.False,
        ["null"] = TokenKind.Null,
    };

    readonly string _source;
    readonly List<Diagnostic> _diagnostics = new();
    int _index;
    int _line = 1;
    int _column = 1;

    public Lexer(string source)
    {
        _source = source ?? string.Empty;
    }

    public string Source => _source;
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public List<Token> Tokenize()
    {
        var tokens = new List<Token>();
        while (true)
        {
            SkipTrivia();
            if (IsAtEnd())
            {
                var eof = Location();
                tokens.Add(new Token(TokenKind.EndOfFile, string.Empty, new SourceSpan(eof, eof)));
                break;
            }

            tokens.Add(NextToken());
        }

        return tokens;
    }

    Token NextToken()
    {
        var start = Location();
        char c = Advance();

        switch (c)
        {
            case '(': return Finish(TokenKind.LParen, "(", start);
            case ')': return Finish(TokenKind.RParen, ")", start);
            case '[': return Finish(TokenKind.LBracket, "[", start);
            case ']': return Finish(TokenKind.RBracket, "]", start);
            case ',': return Finish(TokenKind.Comma, ",", start);
            case ':': return Finish(TokenKind.Colon, ":", start);
            case ';': return Finish(TokenKind.Semicolon, ";", start);
            case '%': return Finish(TokenKind.Percent, "%", start);
            case '+':
                if (Match('=')) return Finish(TokenKind.PlusEqual, "+=", start);
                return Finish(TokenKind.Plus, "+", start);
            case '-':
                // Always a Minus token (or MinusEqual). Signed literals like -2 are parsed as unary.
                if (Match('=')) return Finish(TokenKind.MinusEqual, "-=", start);
                return Finish(TokenKind.Minus, "-", start);
            case '*':
                if (Match('=')) return Finish(TokenKind.Starequal, "*=", start);
                return Finish(TokenKind.Star, "*", start);
            case '/':
                if (Match('=')) return Finish(TokenKind.Slashequal, "/=", start);
                return Finish(TokenKind.Slash, "/", start);
            case '=':
                if (Match('=')) return Finish(TokenKind.EqualEqual, "==", start);
                return Finish(TokenKind.Equal, "=", start);
            case '!':
                if (Match('=')) return Finish(TokenKind.BangEqual, "!=", start);
                // Soft alias for `not` (C#-style unary bang).
                return Finish(TokenKind.Not, "!", start);
            case '<':
                if (Match('=')) return Finish(TokenKind.LessEqual, "<=", start);
                return Finish(TokenKind.Less, "<", start);
            case '>':
                if (Match('=')) return Finish(TokenKind.GreaterEqual, ">=", start);
                return Finish(TokenKind.Greater, ">", start);
            case '.':
                // ".5" style floats
                if (!IsAtEnd() && char.IsDigit(Peek()))
                    return LexNumberAfterDot(start);
                return Finish(TokenKind.Dot, ".", start);
            case '"':
                return LexString(start);
        }

        if (char.IsDigit(c))
            return LexNumber(c, start);

        if (IsIdentStart(c))
            return LexIdentOrKeyword(c, start);

        // Skip unknown byte/char but still emit an error token with a real span.
        Error(SpanFrom(start), $"Unexpected character U+{(int)c:X4} '{EscapeChar(c)}'");
        return Finish(TokenKind.Error, c.ToString(), start);
    }

    Token LexIdentOrKeyword(char first, SourceLocation start)
    {
        while (!IsAtEnd() && IsIdentPart(Peek()))
            Advance();

        string lexeme = Slice(start);
        if (Keywords.TryGetValue(lexeme, out var kind))
            return Finish(kind, lexeme, start);
        return Finish(TokenKind.Identifier, lexeme, start);
    }

    Token LexNumber(char first, SourceLocation start)
    {
        while (!IsAtEnd() && char.IsDigit(Peek()))
            Advance();

        if (!IsAtEnd() && Peek() == '.' && HasDigitAfterDot())
        {
            Advance(); // .
            while (!IsAtEnd() && char.IsDigit(Peek()))
                Advance();
        }

        LexExponent(start);
        return FinishNumber(start);
    }

    Token LexNumberAfterDot(SourceLocation start)
    {
        // start points at '.'; digits already verified by caller after Advance of '.'
        while (!IsAtEnd() && char.IsDigit(Peek()))
            Advance();
        LexExponent(start);
        return FinishNumber(start);
    }

    void LexExponent(SourceLocation start)
    {
        if (IsAtEnd() || (Peek() != 'e' && Peek() != 'E'))
            return;

        Advance();
        if (!IsAtEnd() && (Peek() == '+' || Peek() == '-'))
            Advance();

        if (IsAtEnd() || !char.IsDigit(Peek()))
        {
            Error(SpanFrom(start), "Malformed exponent in number literal");
            return;
        }

        while (!IsAtEnd() && char.IsDigit(Peek()))
            Advance();
    }

    Token FinishNumber(SourceLocation start)
    {
        string lexeme = Slice(start);
        if (!double.TryParse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            Error(SpanFrom(start), $"Invalid number literal '{lexeme}'");
        return Finish(TokenKind.Number, lexeme, start);
    }

    Token LexString(SourceLocation start)
    {
        var value = new StringBuilder();
        while (!IsAtEnd())
        {
            char c = Peek();
            if (c == '"')
            {
                Advance();
                string lexeme = Slice(start);
                return new Token(TokenKind.String, value.ToString(), SpanFrom(start), lexeme);
            }

            if (c == '\r' || c == '\n')
            {
                Error(SpanFrom(start), "Unterminated string literal");
                return new Token(TokenKind.String, value.ToString(), SpanFrom(start), Slice(start));
            }

            Advance();
            if (c == '\\')
            {
                if (IsAtEnd())
                {
                    Error(SpanFrom(start), "Unterminated escape in string");
                    break;
                }

                var escStart = Location();
                char e = Advance();
                switch (e)
                {
                    case '\\': value.Append('\\'); break;
                    case '"': value.Append('"'); break;
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case '0': value.Append('\0'); break;
                    default:
                        Error(new SourceSpan(escStart, Location()), $"Unknown string escape '\\{e}'");
                        value.Append(e);
                        break;
                }
            }
            else
            {
                value.Append(c);
            }
        }

        Error(SpanFrom(start), "Unterminated string literal");
        return new Token(TokenKind.String, value.ToString(), SpanFrom(start), Slice(start));
    }

    void SkipTrivia()
    {
        while (!IsAtEnd())
        {
            char c = Peek();
            if (c == '#')
            {
                if (PeekNext() == '#')
                    SkipBlockComment();
                else
                    SkipLineComment();
                continue;
            }

            // Treat all Unicode whitespace as trivia (space, tab, CR, LF, NBSP, …).
            if (char.IsWhiteSpace(c))
            {
                Advance();
                continue;
            }

            break;
        }
    }

    void SkipLineComment()
    {
        while (!IsAtEnd() && Peek() != '\n' && Peek() != '\r')
            Advance();
    }

    void SkipBlockComment()
    {
        var start = Location();
        Advance(); // #
        Advance(); // #
        while (!IsAtEnd())
        {
            if (Peek() == '#' && PeekNext() == '#')
            {
                Advance();
                Advance();
                return;
            }

            Advance();
        }

        Error(SpanFrom(start), "Unterminated block comment");
    }

    Token Finish(TokenKind kind, string text, SourceLocation start) =>
        new(kind, text, SpanFrom(start));

    SourceSpan SpanFrom(SourceLocation start) => new(start, Location());

    string Slice(SourceLocation start)
    {
        int end = _index;
        int s = Math.Clamp(start.Index, 0, _source.Length);
        end = Math.Clamp(end, s, _source.Length);
        return _source[s..end];
    }

    SourceLocation Location() => new(_line, _column, _index);

    bool IsAtEnd() => _index >= _source.Length;

    char Peek() => _source[_index];

    char PeekNext() => _index + 1 < _source.Length ? _source[_index + 1] : '\0';

    bool HasDigitAfterDot() =>
        _index + 1 < _source.Length && char.IsDigit(_source[_index + 1]);

    char Advance()
    {
        char c = _source[_index++];
        if (c == '\r')
        {
            // CRLF → one newline; lone CR → one newline
            if (!IsAtEnd() && Peek() == '\n')
                _index++;
            _line++;
            _column = 1;
            return '\n';
        }

        if (c == '\n')
        {
            _line++;
            _column = 1;
            return c;
        }

        _column++;
        return c;
    }

    bool Match(char expected)
    {
        if (IsAtEnd() || Peek() != expected)
            return false;
        Advance();
        return true;
    }

    void Error(SourceSpan span, string message) =>
        _diagnostics.Add(Diagnostic.Error(message, span, "RL0001"));

    static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
    static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    static string EscapeChar(char c) => c switch
    {
        '\0' => "\\0",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        _ when char.IsControl(c) => $"\\u{(int)c:X4}",
        _ => c.ToString()
    };
}
