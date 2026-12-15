# ADR 0005 — Mapa de altura com a própria fresa

Data: 2026-12-14 · Status: aceito (amplia a decisão de probing do AGENTS.md, com o aval do usuário)

## Contexto
Até aqui, o mapa era sempre feito com o apalpador lateral (com offset, sem fresa) e o Z de cada
ferramenta vinha da bolacha. O usuário pediu para também mapear só com a fresa tocando o cobre, sem
o apalpador lateral. É o fluxo do Candle, do bCNC e do autoleveler do UGS: uma garra na fresa,
outra no cobre, a grade é apalpada e o mapa fica relativo a um ponto onde o Z é zerado (no bCNC,
aplicar o mapa sem esse zero gera um aviso). Na troca de fresa, esses programas pedem um novo toque
de Z, não um novo mapa.

## Decisão
- `MapProbe { SideProbe, Tool }`. O operador escolhe na tela Placa & mapa. O padrão é **a
  fresa**, porque o apalpador lateral ainda não está montado na TTC450. A última escolha do operador
  fica salva (`ProbeSettings.DefaultMapProbe`). As duas formas usam a mesma entrada de probe.
- Com a fresa, `ProbeSettings.For(Tool)`: offset X/Y/Z = 0, avanços próprios (`ToolFastFeed` 60 e
  `ToolSlowFeed` 10 mm/min, tetos de 100 e 25 mm/min, em Configurações; devagar por causa da inércia: o eixo passa do ponto de contato em v²/2a antes de parar) e no máximo 1 mm de busca abaixo da altura
  segura nos pontos da grade. Assim, um ponto fora da placa (1,6 mm de laminado) não leva a ponta à mesa.
- O mapa continua em MPos e relativo à referência. O toque na referência é o zero da fresa:
  `ToolZeroRoutine.ZeroFromToolMapAsync` grava `G10 L20 P1` sem mover a máquina, e o passo "zerar com a
  bolacha" deixa de ser necessário enquanto a mesma fresa ficar na pinça. O `.pmap` guarda o tipo
  (`"Probe": "tool"`).
- **Trocar a fresa depois do mapa não invalida o mapa.** O dz é relativo, então basta um novo zero de
  Z no ponto de referência: "Zerar no cobre" (`ZeroOnCopperAsync`, sem bolacha, com os avanços da
  fresa) ou a bolacha. O M6 do job continua exigindo esse zero novo antes de retomar.
- "Localizar a placa" continua só com o apalpador lateral. A fresa não tem mola, e a busca de borda
  desce fora da placa. Como o apalpador lateral ainda não está montado na máquina, a localização é
  **opcional e está em desenvolvimento**: fica desligada por padrão, e o caminho normal é zerar X/Y à
  mão em Origem.
- Avisos em pt-BR antes de cada toque: spindle desligado, garra na fresa ou na pinça, cobre ligado
  ao probe, descida lenta (fresa V é frágil), grade dentro da placa e retirar a garra antes de fresar.
- Segurança sem mudança: homing, zero X/Y/Z, mapa válido, limites e sanitização antes de qualquer job.

## Consequências
Dá para mapear sem o apalpador lateral. O custo é a ponta da fresa tocar o cobre 2 × (N + 2) vezes:
o avanço baixo limita o avanço por inércia (≈ 0,01 mm a 60 mm/min no simulador). Cobre oxidado ou
sujo pode falhar o contato; nesse caso o ponto aparece como "sem contato" e a rotina para sem descer
além de 1 mm. Um mapa da fresa carregado de arquivo não zera o Z sozinho: é preciso zerar no cobre
ou com a bolacha na referência.
