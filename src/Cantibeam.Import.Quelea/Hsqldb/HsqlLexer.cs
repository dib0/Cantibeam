using System.Globalization;
using System.Text;

namespace Cantibeam.Import.Quelea.Hsqldb;

/// <summary>
/// Minimal tokenizer for the statement forms HSQLDB writes to .script and .log files.
/// String literals use '' for a quote and \uXXXX for non-ASCII and control characters.
/// </summary>
internal ref struct HsqlLexer(string text)
{
    private readonly string _text = text;
    private int _pos;

    public readonly int Position => _pos;

    public readonly bool AtEnd => _pos >= _text.Length;

    public void SkipWhitespace()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
        {
            _pos++;
        }
    }

    public bool TryConsume(char c)
    {
        SkipWhitespace();
        if (_pos < _text.Length && _text[_pos] == c)
        {
            _pos++;
            return true;
        }

        return false;
    }

    public void Expect(char c)
    {
        if (!TryConsume(c))
        {
            throw new FormatException($"Expected '{c}' at position {_pos}.");
        }
    }

    /// <summary>Reads keyword if present (case-insensitive, whole word).</summary>
    public bool TryKeyword(string keyword)
    {
        SkipWhitespace();
        if (_pos + keyword.Length <= _text.Length
            && string.Compare(_text, _pos, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0
            && (_pos + keyword.Length == _text.Length || !IsIdentChar(_text[_pos + keyword.Length])))
        {
            _pos += keyword.Length;
            return true;
        }

        return false;
    }

    /// <summary>Reads a possibly schema-qualified identifier. Unquoted names fold to upper case.</summary>
    public string ReadIdentifier()
    {
        var sb = new StringBuilder();
        while (true)
        {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == '"')
            {
                _pos++;
                var end = _text.IndexOf('"', _pos);
                if (end < 0)
                {
                    throw new FormatException("Unterminated quoted identifier.");
                }

                sb.Append(_text, _pos, end - _pos);
                _pos = end + 1;
            }
            else
            {
                var start = _pos;
                while (_pos < _text.Length && IsIdentChar(_text[_pos]))
                {
                    _pos++;
                }

                if (start == _pos)
                {
                    throw new FormatException($"Expected identifier at position {_pos}.");
                }

                sb.Append(_text.AsSpan(start, _pos - start).ToString().ToUpperInvariant());
            }

            if (_pos < _text.Length && _text[_pos] == '.')
            {
                _pos++;
                sb.Append('.');
                continue;
            }

            return sb.ToString();
        }
    }

    public HsqlValue ReadValue()
    {
        SkipWhitespace();
        if (_pos >= _text.Length)
        {
            throw new FormatException("Unexpected end of statement.");
        }

        var c = _text[_pos];
        if (c == '\'')
        {
            return new HsqlValue(ReadString());
        }

        if ((c is 'X' or 'x') && _pos + 1 < _text.Length && _text[_pos + 1] == '\'')
        {
            _pos++;
            return new HsqlValue(Convert.FromHexString(ReadString()));
        }

        if (c == '-' || c == '+' || c == '.' || char.IsAsciiDigit(c))
        {
            return new HsqlValue(ReadNumber());
        }

        if (TryKeyword("NULL"))
        {
            return HsqlValue.Null;
        }

        if (TryKeyword("TRUE"))
        {
            return new HsqlValue(true);
        }

        if (TryKeyword("FALSE"))
        {
            return new HsqlValue(false);
        }

        // Typed literals such as DATE'2020-01-01' or TIMESTAMP'...': keep the text.
        var word = ReadIdentifier();
        SkipWhitespace();
        if (_pos < _text.Length && _text[_pos] == '\'')
        {
            return new HsqlValue(ReadString());
        }

        throw new FormatException($"Unsupported literal '{word}'.");
    }

    private string ReadString()
    {
        _pos++; // opening quote
        var sb = new StringBuilder();
        while (_pos < _text.Length)
        {
            var c = _text[_pos++];
            if (c == '\'')
            {
                if (_pos < _text.Length && _text[_pos] == '\'')
                {
                    sb.Append('\'');
                    _pos++;
                    continue;
                }

                return sb.ToString();
            }

            if (c == '\\' && _pos + 4 < _text.Length && _text[_pos] == 'u'
                && ushort.TryParse(_text.AsSpan(_pos + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                _pos += 5;
                continue;
            }

            sb.Append(c);
        }

        throw new FormatException("Unterminated string literal.");
    }

    private object ReadNumber()
    {
        var start = _pos;
        while (_pos < _text.Length && (char.IsAsciiDigit(_text[_pos]) || _text[_pos] is '-' or '+' or '.' or 'E' or 'e'))
        {
            _pos++;
        }

        var span = _text.AsSpan(start, _pos - start);
        if (long.TryParse(span, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
        {
            return l;
        }

        if (double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            return d;
        }

        throw new FormatException($"Invalid number '{span}'.");
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
