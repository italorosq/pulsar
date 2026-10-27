using System.Text.RegularExpressions;
using Pulsar.Core.GCode;

namespace Pulsar.Core.Jobs;

/// <summary>
/// Uma parada de troca de ferramenta dentro de um programa: onde ela está e qual fresa pede.
/// </summary>
/// <param name="LineIndex">Índice da linha do M6 no arquivo, base zero.</param>
/// <param name="ToolNumber">Ferramenta pedida; 0 quando o arquivo nunca nomeia uma.</param>
/// <param name="Line">A linha original, sem comentários removidos, para log e para reenvio.</param>
public sealed record ToolStop(int LineIndex, int ToolNumber, string Line);

/// <summary>
/// Onde um programa pede troca de ferramenta. O core vendorizado não envia a linha do M6 e vira
/// <c>OperatingMode.Manual</c>, deixando o job parado: sem este mapa o app não sabe que parou nem
/// o que pedir ao operador. A classificação é reimplementada aqui (e não importada de
/// <c>coppercli.Core.GCode.GCodeParser</c>) para o núcleo do Pulsar não depender do parser vendido.
/// </summary>
public static class ToolChangeMap
{
    // "M6" e "M06", inclusive colado num T ("M6T1"). O lookahead evita M60/M61 e o lookbehind evita
    // ler um M6 que na verdade faz parte de outra palavra.
    //
    // Sem espaço entre M e 6: o core classifica a linha com \bM0*6\b, então "M 6" não é pausa para
    // ele — a linha iria para a GRBL e voltaria como error:20. Aqui a regra é a mesma do core.
    private static readonly Regex M6Pattern = new(
        @"(?<![A-Za-z])M0*6(?![\dA-Za-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Um T seguido de dígitos. Sem \b antes do T porque "M6T1" é uma forma real: o T vem colado
    // no 6, que é caractere de palavra. O lookbehind só recusa letra, para "START1" não virar T1.
    private static readonly Regex ToolPattern = new(
        @"(?<![A-Za-z])T(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Reescreve "M6T1" para "M6 T1" e "M 6" para "M6", preservando a contagem de linhas.
    /// O core reconhece a troca com <c>\bM0*6\b</c>: sem a normalização essas duas formas iriam para a
    /// GRBL e voltariam como <c>error:20</c>, e nenhuma delas abriria o banner de troca.
    /// </summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var result = new string[lines.Count];

        for (int i = 0; i < lines.Count; i++)
        {
            string line = Regex.Replace(lines[i], @"\bM0*6(?=T\d)", m => m.Value + " ",
                RegexOptions.IgnoreCase);

            result[i] = Regex.Replace(line, @"\bM\s+0*6\b", "M6", RegexOptions.IgnoreCase);
        }

        return result;
    }

    /// <summary>
    /// Todas as paradas do programa, na ordem em que aparecem. Um <c>T</c> na própria linha do M6
    /// vale para ela; senão vale o último <c>T</c> visto antes, mesmo muitas linhas antes. Sem
    /// nenhum T no arquivo a ferramenta é 0 (desconhecida) — melhor pedir confirmação do que
    /// inventar um número.
    /// </summary>
    /// <remarks>
    /// Um M6 imediatamente seguido de outro M6 com a mesma ferramenta (padrão do FlatCAM:
    /// <c>T1 / M6 / M6</c>) conta como uma parada só, na linha do primeiro; pedir a mesma fresa
    /// duas vezes só travaria o operador num diálogo repetido. Qualquer outra repetição conta.
    /// </remarks>
    public static IReadOnlyList<ToolStop> Scan(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var stops = new List<ToolStop>();
        int currentTool = 0;

        // Última linha que pediu troca, mesmo quando ela foi deduplicada: sem isso, três M6
        // seguidos escapariam da regra (o 3º não é adjacente ao 1º que sobreviveu na lista).
        int lastM6Line = -1;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? string.Empty;
            string code = GCodeText.MaskComments(line);

            // O T da linha vale para o M6 dela e para os seguintes: é assim que o core resolve
            // tanto "T1 / M6" quanto "M6 T1".
            if (ToolInMasked(code) is { } tool)
            {
                currentTool = tool;
            }

            if (!IsM6(code))
            {
                continue;
            }

            bool duplicate = stops.Count > 0
                && lastM6Line == i - 1
                && stops[^1].ToolNumber == currentTool;

            // Mesmo deduplicado, o M6 conta como o anterior: é o que mantém a regra em cadeia.
            lastM6Line = i;

            if (duplicate)
            {
                continue;
            }

            stops.Add(new ToolStop(i, currentTool, line));
        }

        return stops;
    }

    /// <summary>Se a linha pede troca de ferramenta, ignorando o que estiver entre comentários.</summary>
    public static bool IsToolChangeLine(string line) =>
        !string.IsNullOrEmpty(line) && IsM6(GCodeText.MaskComments(line));

    /// <summary>
    /// A parada em que o stream acabou de parar, ou null se a linha não for M6.
    /// </summary>
    /// <param name="lines">O programa que está sendo enviado.</param>
    /// <param name="filePosition">
    /// O <c>FilePosition</c> do core no momento da pausa. O core incrementa o contador antes de
    /// virar Manual, então a linha que não foi enviada é <c>filePosition - 1</c>.
    /// </param>
    /// <remarks>
    /// Devolve a parada mesmo quando <see cref="Scan"/> deduplicou aquela linha (o segundo de dois
    /// M6 adjacentes): se o stream parou nela, responder null congelaria o job, que é justamente o
    /// defeito que este mapa existe para consertar.
    /// </remarks>
    public static ToolStop? PausedAt(IReadOnlyList<string> lines, int filePosition)
    {
        if (lines is null)
        {
            return null;
        }

        int index = filePosition - 1;

        if (index < 0 || index >= lines.Count)
        {
            return null;
        }

        string line = lines[index] ?? string.Empty;

        if (!IsToolChangeLine(line))
        {
            return null;
        }

        return new ToolStop(index, ToolBefore(lines, index), line);
    }

    private static bool IsM6(string maskedCode) => M6Pattern.IsMatch(maskedCode);

    /// <summary>A última ferramenta nomeada na própria linha (já sem comentários), se houver.</summary>
    private static int? ToolInMasked(string maskedCode)
    {
        int? tool = null;

        // O último T da linha vence, como no parser do core. Um número grande demais para caber
        // num int não é ferramenta: é ignorado em vez de derrubar o stream.
        foreach (Match match in ToolPattern.Matches(maskedCode))
        {
            if (int.TryParse(match.Groups[1].Value, out int number))
            {
                tool = number;
            }
        }

        return tool;
    }

    /// <summary>A ferramenta da linha ou, se ela não nomeia nenhuma, a última T antes dela.</summary>
    private static int ToolBefore(IReadOnlyList<string> lines, int index)
    {
        for (int i = index; i >= 0; i--)
        {
            if (ToolInMasked(GCodeText.MaskComments(lines[i] ?? string.Empty)) is { } tool)
            {
                return tool;
            }
        }

        return 0;
    }
}
