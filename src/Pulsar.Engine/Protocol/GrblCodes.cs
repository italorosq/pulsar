namespace Pulsar.Engine.Protocol;

/// <summary>Os códigos <c>error:N</c> e <c>ALARM:N</c> da GRBL 1.1, explicados em português.</summary>
public static class GrblCodes
{
    private static readonly Dictionary<int, string> Errors = new()
    {
        [1] = "G-code sem letra de comando: toda palavra precisa começar com uma letra.",
        [2] = "Número mal formado ou ausente.",
        [3] = "Comando '$' inválido ou não suportado.",
        [4] = "Valor negativo onde só se aceita positivo.",
        [5] = "O homing não está habilitado nas configurações ($22).",
        [6] = "Pulso de passo menor que 3 µs ($0).",
        [7] = "Falha ao ler a EEPROM; os valores padrão foram restaurados.",
        [8] = "Comando '$' só é aceito com a máquina parada (Idle).",
        [9] = "G-code bloqueado: a máquina está em alarme ou em jog.",
        [10] = "Limites por software exigem o homing habilitado.",
        [11] = "Linha longa demais: excede o máximo de caracteres por linha.",
        [12] = "Taxa de passos acima do que a placa suporta.",
        [13] = "Porta de segurança aberta.",
        [14] = "Linha de inicialização ou de informação longa demais para a EEPROM.",
        [15] = "O jog ultrapassa o curso da máquina (limites por software).",
        [16] = "Comando de jog inválido: falta '=' ou há um G-code proibido.",
        [17] = "O modo laser exige a saída PWM.",
        [20] = "Comando G-code não suportado ou inválido.",
        [21] = "Dois comandos do mesmo grupo modal na mesma linha.",
        [22] = "Avanço (F) não definido.",
        [23] = "O comando exige um valor inteiro.",
        [24] = "Mais de um comando na linha usa palavras de eixo.",
        [25] = "Palavra G-code repetida na linha.",
        [26] = "Faltam palavras de eixo para o comando.",
        [27] = "Número de linha (N) inválido.",
        [28] = "Falta um valor obrigatório no comando.",
        [29] = "Os sistemas de coordenadas G59.1 a G59.3 não são suportados.",
        [30] = "G53 só é permitido com G0 ou G1.",
        [31] = "Palavras de eixo sobrando na linha, sem comando que as use.",
        [32] = "Arco G2/G3 sem eixo do plano selecionado.",
        [33] = "Alvo do movimento inválido.",
        [34] = "Geometria do arco inválida (raio).",
        [35] = "Arco G2/G3 sem deslocamento (I/J/K) no plano.",
        [36] = "Palavras G-code sobrando, não usadas por nenhum comando.",
        [37] = "Compensação dinâmica de ferramenta (G43.1) fora do eixo configurado.",
        [38] = "Número de ferramenta acima do máximo suportado.",
    };

    private static readonly Dictionary<int, string> Alarms = new()
    {
        [1] = "Chave de limite acionada: a posição se perdeu. Faça homing.",
        [2] = "Movimento além do curso (limite por software). Faça homing.",
        [3] = "Reset durante o movimento: a posição pode ter se perdido. Faça homing.",
        [4] = "O apalpador já estava acionado antes de o probe começar.",
        [5] = "O probe não tocou dentro da distância programada.",
        [6] = "Homing interrompido por um reset.",
        [7] = "Homing interrompido: porta de segurança aberta.",
        [8] = "O homing não conseguiu recuar da chave de limite; aumente o recuo ($27).",
        [9] = "O homing não encontrou a chave de limite.",
        [10] = "Falha de homing ou alarme da controladora.",
    };

    /// <summary>"error:22 — Avanço (F) não definido."</summary>
    public static string DescribeError(int code) =>
        Errors.TryGetValue(code, out var text) ? $"error:{code} — {text}" : $"error:{code} — erro desconhecido da GRBL.";

    /// <summary>"ALARM:1 — Chave de limite acionada…"</summary>
    public static string DescribeAlarm(int code) =>
        Alarms.TryGetValue(code, out var text) ? $"ALARM:{code} — {text}" : $"ALARM:{code} — alarme desconhecido da GRBL.";

    /// <summary>Lê <c>error:N</c>.</summary>
    public static bool TryParseError(string line, out int code) => TryParseCode(line, "error:", out code);

    /// <summary>Lê <c>ALARM:N</c>.</summary>
    public static bool TryParseAlarm(string line, out int code) => TryParseCode(line, "ALARM:", out code);

    /// <summary>A linha de boas-vindas, enviada na partida e depois de cada reset: <c>Grbl 1.1h ['$' for help]</c>.</summary>
    public static bool IsBanner(string line) =>
        line.StartsWith("Grbl ", StringComparison.Ordinal) && line.Contains("for help", StringComparison.Ordinal);

    /// <summary>A mensagem de travamento: a GRBL exige homing ou desbloqueio antes de aceitar G-code.</summary>
    public static bool IsLockMessage(string line) =>
        line.StartsWith("[MSG:", StringComparison.Ordinal) && line.Contains("to unlock", StringComparison.Ordinal);

    private static bool TryParseCode(string line, string prefix, out int code)
    {
        code = 0;
        return line.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(line.AsSpan(prefix.Length), out code);
    }
}
