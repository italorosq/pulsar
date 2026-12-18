using Pulsar.Engine.Protocol;

namespace Pulsar.Engine;

/// <summary>Por que o envio do arquivo para numa linha.</summary>
public enum PauseKind
{
    None,

    /// <summary>M0: parada de programa.</summary>
    ProgramStop,

    /// <summary>M1: parada opcional (o Pulsar sempre para).</summary>
    OptionalStop,

    /// <summary>M2 ou M30: fim de programa antes do fim do arquivo.</summary>
    ProgramEnd,

    /// <summary>M6: troca de ferramenta.</summary>
    ToolChange,
}

/// <summary>Uma linha pronta para o fio: sem comentários, com a pausa reconhecida, ou recusada com o motivo.</summary>
internal readonly record struct PreparedLine(string Text, PauseKind Pause, string? Problem)
{
    public bool IsEmpty => Text.Length == 0 && Pause == PauseKind.None;
}

/// <summary>Como o motor prepara e classifica as linhas de um job antes de mandá-las à GRBL.</summary>
public static class JobLines
{
    /// <summary>O buffer de linha da GRBL 1.1 tem 80 posições; sem espaços, a linha precisa caber com folga.</summary>
    public const int DefaultMaxLineChars = 78;

    /// <summary>
    /// A pausa que a linha pede, ou <see cref="PauseKind.None"/>. A linha da pausa não vai para a GRBL:
    /// o motor para de enviar, espera a máquina parar e avisa.
    /// </summary>
    public static PauseKind ClassifyPause(string raw)
    {
        string code = GCodeLexer.StripComments(raw, out _);
        if (code.Length == 0) return PauseKind.None;

        var words = new List<GWord>();
        if (!GCodeLexer.TryTokenize(code, words, out _)) return PauseKind.None;
        return PauseOf(words);
    }

    internal static PreparedLine Prepare(string raw, int maxChars, int maxBytes)
    {
        if (raw is null) return new PreparedLine("", PauseKind.None, "linha nula");

        string code = GCodeLexer.StripComments(raw, out string? commentProblem);
        if (commentProblem is not null) return new PreparedLine(code, PauseKind.None, commentProblem);
        if (code.Length == 0 || code == "%") return new PreparedLine("", PauseKind.None, null);

        foreach (char c in code)
        {
            if (c < ' ' || c > '~' && c != '\t')
            {
                return new PreparedLine(code, PauseKind.None, "caractere de controle ou fora do ASCII");
            }

            if (Realtime.IsRealtimeChar(c))
            {
                return new PreparedLine(code, PauseKind.None,
                    $"o caractere '{c}' é um comando de tempo real da GRBL e dispararia no meio do envio");
            }
        }

        if (code[0] == '$')
        {
            return new PreparedLine(code, PauseKind.None, "comandos '$' não podem fazer parte de um job");
        }

        var words = new List<GWord>();
        if (!GCodeLexer.TryTokenize(code, words, out string? problem))
        {
            return new PreparedLine(code, PauseKind.None, problem);
        }

        var pause = PauseOf(words);
        if (pause != PauseKind.None)
        {
            // A linha da pausa não é enviada. Qualquer outra palavra nela (um G0 Z de subida, um F) seria
            // perdida em silêncio, então a linha precisa conter só a pausa, o número da linha e o T.
            var extra = words.FirstOrDefault(w => w.Letter is not ('N' or 'T') && !IsPauseWord(w));
            if (extra != default)
            {
                return new PreparedLine(code, pause,
                    $"a pausa {words.First(IsPauseWord)} divide a linha com {extra}; deixe a pausa sozinha na linha");
            }

            if (words.Count(IsPauseWord) > 1)
            {
                return new PreparedLine(code, pause, "mais de uma pausa (M0/M1/M2/M6/M30) na mesma linha");
            }

            return new PreparedLine(code, pause, null);
        }

        int chars = code.Count(c => c is not (' ' or '\t'));
        if (chars > maxChars)
        {
            return new PreparedLine(code, PauseKind.None, $"a linha tem {chars} caracteres; o máximo é {maxChars}");
        }

        if (code.Length + 1 > maxBytes)
        {
            return new PreparedLine(code, PauseKind.None, "a linha não cabe no buffer de recepção da GRBL");
        }

        return new PreparedLine(code, PauseKind.None, null);
    }

    private static bool IsPauseWord(GWord w) =>
        w.Letter == 'M' && w.IntValue is 0 or 1 or 2 or 30 or 6;

    private static PauseKind PauseOf(List<GWord> words)
    {
        foreach (var w in words)
        {
            if (w.Letter != 'M') continue;
            switch (w.IntValue)
            {
                case 6: return PauseKind.ToolChange;
                case 0: return PauseKind.ProgramStop;
                case 1: return PauseKind.OptionalStop;
                case 2:
                case 30: return PauseKind.ProgramEnd;
            }
        }

        return PauseKind.None;
    }
}
