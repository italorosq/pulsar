using System.Globalization;
using System.Text;

namespace Pulsar.Engine.Protocol;

/// <summary>Uma palavra de G-code: letra maiúscula e valor (<c>X-1.5</c> → 'X', -1.5).</summary>
public readonly record struct GWord(char Letter, double Value, string Number)
{
    /// <summary>O valor como inteiro, quando é inteiro exato (G1, M6). Nulo para G38.2, G91.1.</summary>
    public int? IntValue => Value == Math.Floor(Value) && Math.Abs(Value) < int.MaxValue ? (int)Value : null;

    /// <summary>Compara um código com uma casa decimal (38.2) sem cair em erro de ponto flutuante.</summary>
    public bool Is(char letter, double code) => Letter == letter && Math.Abs(Value - code) < 1e-6;

    public override string ToString() => Letter + Number;
}

/// <summary>
/// Leitura de linhas de G-code como a GRBL as lê: comentários fora, espaços ignorados (inclusive no
/// meio de um número), palavras letra + número. Uma linha que a GRBL não conseguiria ler é recusada
/// com o motivo, nunca aparada.
/// </summary>
public static class GCodeLexer
{
    /// <summary>
    /// Tira os comentários <c>( … )</c> e <c>; …</c> e as bordas em branco. Um parêntese aberto sem fechar
    /// é um problema: a GRBL descartaria o resto da linha.
    /// </summary>
    public static string StripComments(string raw, out string? problem)
    {
        problem = null;
        if (raw.IndexOf('(') < 0 && raw.IndexOf(';') < 0) return raw.Trim();

        // Parênteses aninhados ("(PWM ($30=10000) máximo)") são lidos como um comentário só: o motor tira
        // os comentários antes de enviar, então a GRBL nunca vê o aninhamento.
        var sb = new StringBuilder(raw.Length);
        int depth = 0;
        foreach (char c in raw)
        {
            if (depth > 0)
            {
                if (c == '(') depth++;
                else if (c == ')') depth--;
                continue;
            }

            if (c == '(') { depth = 1; continue; }
            if (c == ';') break;
            sb.Append(c);
        }

        if (depth > 0) problem = "comentário com parêntese aberto e sem fechar";
        return sb.ToString().Trim();
    }

    /// <summary>A linha sem comentários e sem espaços, como a GRBL a guarda no buffer de linha.</summary>
    public static string Compact(string code)
    {
        var sb = new StringBuilder(code.Length);
        foreach (char c in code)
        {
            if (c is ' ' or '\t') continue;
            sb.Append(char.ToUpperInvariant(c));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Lê as palavras de uma linha já sem comentários. Falha, com o motivo, em letra sem número, número
    /// sem letra ou caractere estranho.
    /// </summary>
    public static bool TryTokenize(string code, List<GWord> words, out string? problem)
    {
        words.Clear();
        problem = null;
        string compact = Compact(code);
        int i = 0;

        while (i < compact.Length)
        {
            char letter = compact[i];
            if (letter < 'A' || letter > 'Z')
            {
                problem = $"caractere inesperado '{letter}'";
                return false;
            }

            i++;
            int start = i;
            if (i < compact.Length && compact[i] is '+' or '-') i++;
            int digits = 0;
            while (i < compact.Length && char.IsAsciiDigit(compact[i])) { i++; digits++; }
            if (i < compact.Length && compact[i] == '.')
            {
                i++;
                while (i < compact.Length && char.IsAsciiDigit(compact[i])) { i++; digits++; }
            }

            if (digits == 0)
            {
                problem = $"a letra {letter} está sem número";
                return false;
            }

            string number = compact[start..i];
            if (!double.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                problem = $"número inválido em {letter}{number}";
                return false;
            }

            words.Add(new GWord(letter, value, number));
        }

        return true;
    }
}
