# ADR 0006 — Motor próprio da GRBL (`Pulsar.Engine`)

## Status

Aceito (2026-12-15). Substitui o núcleo de comunicação anterior, que foi removido.

## Contexto

O núcleo que conectava o Pulsar à GRBL era derivado de código de terceiros sob licença MIT, o que
obrigava a manter aviso e licença próprios dentro de um projeto "todos os direitos reservados". Além
disso, as proteções da fresa (hold numa recusa, retomada travada, teto de override, jog bloqueado no
envio) viviam como remendos no `MachineService`, em volta de um núcleo que não as conhecia.

## Decisão

Um motor escrito do zero em `src/Pulsar.Engine` (`net8.0`), a partir da documentação pública da
GRBL 1.1 (comandos, tempo real, status `<…>`, `error:N`, `ALARM:N`, `$$`, `$#`, `$J=`, buffer RX de
128 bytes e contagem de caracteres). Nenhum código de outro projeto foi copiado, traduzido ou adaptado.

- **Enlace:** serial com leitura síncrona e `ReadTimeout` curto numa thread própria (o driver CH340
  3.9.2024.9 aborta leituras assíncronas) e TCP (o `Pulsar.Sim`).
- **Máquina de estados:** `EngineState` = Desconectado › Alarme › Erro › Hold › Pausa › Enviando ›
  Parado, derivado com essa prioridade a cada mudança. O job tem fases explícitas (`JobPhase`):
  Running → Draining → Paused/Completed; Faulted e Stopped encerram.
- **Snapshots:** `MachineSnapshot` imutável, trocado por inteiro; a UI só lê o mais recente. Os
  eventos saem numa thread própria, então um assinante lento não atrasa a leitura.
- **Envio:** contagem de caracteres no buffer RX; as linhas são preparadas antes da primeira ir ao
  fio (comentários fora, caracteres de tempo real e `$` recusados, tamanho conferido). M0/M1/M2/M6
  não são enviados: o motor para de enviar, espera a GRBL confirmar tudo e informar Idle, e só então
  anuncia a pausa. Uma pausa sem nada executável depois é o fim do programa.
- **Segurança nativa:** um `error:N` ou `ALARM` durante o job manda feed hold na hora, marca
  "parou cortando" e trava cycle start e continuar até o Stop. Jog e comandos manuais são recusados
  enquanto o job transmite (permitidos na pausa M0/M6). O override de avanço tem teto (120%) e volta a
  100% no início de cada job; um override acima do teto informado pela GRBL é desfeito. O Stop é
  feed hold → espera Hold:0 (até 500 ms) → soft reset, e o Disconnect com a máquina andando faz o
  mesmo antes de fechar a porta. `$H` é o único caminho que marca a máquina como referenciada; todo
  alarme ou trava de partida desmarca.
- **G-code:** `GCodeProgram` lê com as regras da GRBL (modais, G20/G21, G90/G91, arcos XY por I/J ou
  R, G4, G10, G28/G30, G53, G92) e recusa com o motivo, por linha, o que a GRBL recusaria. A lista
  normalizada (mm, absoluta, movimento explícito) é o que vai à máquina. `JobTimeline` dá progresso e
  tempo restante; `ProbeGrid` é a grade de trabalho (`.pgrid`).

A migração foi feita em fases (motor, G-code, consumidores, remoção) sem uma chave para alternar os
dois núcleos: a remoção veio logo depois da migração, na mesma rodada, e a chave só duplicaria
caminhos que nenhum teste exercitaria.

## Consequências

- O Pulsar não tem mais código de terceiros; saíram a licença MIT e o aviso.
- O `MachineService` ficou com as regras do Pulsar (limites, zeros persistidos, pedido de
  ferramenta); a segurança do envio é testada no motor, contra o `Pulsar.Sim`.
- O parser rigoroso recusa arquivos que antes passavam com palavras descartadas; o sanitizador
  continua consertando o que tem uma leitura segura antes do parse.
- Falta validar na TTC450 real (checklist em `docs/HANDOFF.md`).
