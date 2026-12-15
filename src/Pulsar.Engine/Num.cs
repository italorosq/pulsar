using System.Globalization;

namespace Pulsar.Engine;

/// <summary>
/// Números do protocolo, sempre na cultura invariante: o ponto é o separador decimal, nunca a
/// vírgula do pt-BR, e nunca aparece "-0".
/// </summary>
public static class Num
{
    /// <summary>Até três casas, sem zeros à direita: 1.5 → "1.5", -0.0001 → "0".</summary>
    public static string F(double value) => Format(value, "0.###");

    /// <summary>Até quatro casas, para avanços e tempos finos.</summary>
    public static string F4(double value) => Format(value, "0.####");

    /// <summary>Lê um número do protocolo (ponto decimal, sinal opcional). Recusa NaN e infinito.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out double value)
    {
        if (double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>Lê "x,y,z". Falha se faltar um eixo ou algum não for número.</summary>
    public static bool TryParseTriple(ReadOnlySpan<char> text, out Point3 point)
    {
        point = Point3.Unknown;
        int first = text.IndexOf(',');
        if (first < 0) return false;
        int second = text[(first + 1)..].IndexOf(',');
        if (second < 0) return false;
        second += first + 1;

        var zPart = text[(second + 1)..];
        int extra = zPart.IndexOf(',');
        if (extra >= 0) zPart = zPart[..extra]; // eixos extras (A, B…) são ignorados: a TTC450 tem três.

        if (!TryParse(text[..first], out double x)) return false;
        if (!TryParse(text[(first + 1)..second], out double y)) return false;
        if (!TryParse(zPart, out double z)) return false;
        point = new Point3(x, y, z);
        return true;
    }

    private static string Format(double value, string pattern)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Número inválido para G-code.");
        string text = value.ToString(pattern, CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
}
