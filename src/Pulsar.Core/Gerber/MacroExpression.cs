using System.Globalization;

namespace Pulsar.Core.Gerber;

/// <summary>
/// Evaluates the arithmetic in an aperture macro, e.g. <c>$1+$1</c> or <c>2x$3</c>.
/// Supports +, -, x or X or * for multiplication, / and parentheses, with $n variables.
/// </summary>
internal sealed class MacroExpression
{
    private readonly string _text;
    private readonly IReadOnlyList<double> _variables;
    private int _position;

    private MacroExpression(string text, IReadOnlyList<double> variables)
    {
        _text = text;
        _variables = variables;
    }

    public static double Evaluate(string text, IReadOnlyList<double> variables)
    {
        var parser = new MacroExpression(text, variables);
        double value = parser.ParseExpression();
        parser.SkipWhitespace();

        if (!parser.AtEnd)
        {
            throw new FormatException($"Unexpected '{parser._text[parser._position]}' in macro expression '{text}'.");
        }

        return value;
    }

    private bool AtEnd => _position >= _text.Length;

    private double ParseExpression()
    {
        double value = ParseTerm();

        while (true)
        {
            SkipWhitespace();
            if (AtEnd) return value;

            char c = _text[_position];
            if (c == '+')
            {
                _position++;
                value += ParseTerm();
            }
            else if (c == '-')
            {
                _position++;
                value -= ParseTerm();
            }
            else
            {
                return value;
            }
        }
    }

    private double ParseTerm()
    {
        double value = ParseFactor();

        while (true)
        {
            SkipWhitespace();
            if (AtEnd) return value;

            char c = _text[_position];
            if (c is 'x' or 'X' or '*')
            {
                _position++;
                value *= ParseFactor();
            }
            else if (c == '/')
            {
                _position++;
                value /= ParseFactor();
            }
            else
            {
                return value;
            }
        }
    }

    private double ParseFactor()
    {
        SkipWhitespace();
        if (AtEnd) throw new FormatException($"Unexpected end of macro expression '{_text}'.");

        char c = _text[_position];

        if (c == '+')
        {
            _position++;
            return ParseFactor();
        }

        if (c == '-')
        {
            _position++;
            return -ParseFactor();
        }

        if (c == '(')
        {
            _position++;
            double inner = ParseExpression();
            SkipWhitespace();
            if (AtEnd || _text[_position] != ')')
            {
                throw new FormatException($"Missing ')' in macro expression '{_text}'.");
            }

            _position++;
            return inner;
        }

        if (c == '$')
        {
            _position++;
            int start = _position;
            while (!AtEnd && char.IsDigit(_text[_position])) _position++;

            // C8 (artifacts/audit/05-core-review.md): um índice absurdo ($99999999999999)
            // estourava o int.Parse e derrubava o import com exceção crua; ilegível ou fora
            // do escopo avalia 0.
            // C8 (artifacts/audit/05-core-review.md): um índice absurdo ($99999999999999)
            // estourava o int.Parse e derrubava o import com exceção crua; ilegível ou fora
            // do escopo avalia 0.
            if (!int.TryParse(_text[start.._position], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                return 0;
            }

            return index >= 1 && index <= _variables.Count ? _variables[index - 1] : 0;
        }

        int numberStart = _position;
        while (!AtEnd && (char.IsDigit(_text[_position]) || _text[_position] == '.')) _position++;

        if (numberStart == _position)
        {
            throw new FormatException($"Unexpected '{c}' in macro expression '{_text}'.");
        }

        return double.Parse(_text[numberStart.._position], CultureInfo.InvariantCulture);
    }

    private void SkipWhitespace()
    {
        while (!AtEnd && char.IsWhiteSpace(_text[_position])) _position++;
    }
}
