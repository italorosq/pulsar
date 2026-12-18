# Pulsar — Handoff

Atualize este arquivo ao fim de cada fase e antes de qualquer tarefa longa.
Se o contexto da conversa acabar, a próxima sessão começa lendo este arquivo e o `AGENTS.md`.

## Visual Cometa / cyberpunk (2026-12-18, no `main`; mesclado com o `Pulsar.Engine` em 2026-12-18)

Só interface; nada de máquina, CAM ou núcleo da GRBL. O desenho aprovado é a página "Final" do mockup.

- Temas Sódio (padrão), Neon, Cometa e Claro em `Themes/ThemePalette.cs`; os pincéis são ligados à
  paleta, o botão no topo troca na hora e grava em `%APPDATA%\Pulsar\theme.txt`
  (`PULSAR_THEME` força um tema nas capturas). Desenho por código ouve `ThemePalette.Changed`.
- Marca "estrela de pulso" (`Pulsar.Mark.xaml`, `scripts/make-icon.py`); fontes Chakra Petch,
  Share Tech Mono e Pulsar Display (instâncias da Orbitron), todas OFL.
- Controles novos: `ChamferBorder`, `NightScene` (tela inicial), `PulsarDial` (Executar).
  Perfis em ondas sob a matriz do mapa; linha de pulso em batimentos.
- Viewport: placa de cobre com o sulco por onde a fresa passa (`ViewportView.Copper.cs`), estrela de
  pulso como fresa. Largura do sulco é aproximada (0,45 mm; 1,6 mm abaixo de 0,5 mm de fundo).
- Painéis com cantos cortados (`ChamferBorder.ClipChild` na prévia), títulos em Pulsar Display,
  `KindWave` na fila, `StageBackdrop` (névoa e chão) atrás da prévia, estado em cor e palavra no rodapé.
- Rebaseado sobre o `main` de 2026-12-15 (ADR 0005): a linha de pulso ficou com os
  batimentos, que só animam com job rodando; o marcador da fresa mantém o cache do `main` e usa a estrela.
- Falta: conferir na tela os caminhos com máquina ligada (o mostrador só foi visto a 0 %, na troca
  de ferramenta) e decidir se os painéis laterais também ganham cantos cortados.

## Fase atual

**Motor próprio `Pulsar.Engine` (2026-12-15, ADR 0006).** O núcleo de controle da GRBL foi reescrito
do zero a partir do protocolo público da GRBL 1.1, e o núcleo antigo (derivado de código MIT) saiu,
com a licença e o aviso. Commits: b38c612 (motor e máquina de estados), f5d3242 (parser, timeline e
grade), 4cc73d7 (migração de Core, App, Sim e testes) e o da remoção.
- `GrblEngine`: enlace serial síncrono/TCP, `EngineState`, contagem de caracteres no buffer de 128
  bytes, pausas M0/M1/M2/M6 anunciadas só com a máquina parada, hold nativo numa recusa ou alarme com a
  retomada travada até o Stop, jog e comandos manuais recusados no envio, teto de override (120%),
  Stop = hold → Hold:0 → reset, `MachineSnapshot` imutável.
- `GCodeProgram` recusa com o motivo o que a GRBL recusaria; o `FileViewModel` recusa o arquivo com o
  primeiro problema. Comentários com parênteses aninhados são aceitos (saem antes do envio).
- O `MachineService` guarda só as regras do Pulsar; `OnNonFatal`, `BenignCoreMessages` e o controle
  de pausa pela posição do arquivo saíram (o motor faz isso). `ToolChangeMap.PausedAt` recebe a linha
  da pausa (`JobPause.LineIndex`).
- `Pulsar.Sim`: buffer RX contado (`RxOverflows`, `RxPeakBytes`), `Ov:` e override de avanço,
  `ResetAfterAlarm` (ligado no "Simular CNC" e nos testes do motor e do App), `RealtimeLog`.
- Testes: Engine 81, Core 331, Sim 36, App 20, Cam 29. Saíram os 593 do núcleo antigo e os 44 do Core
  que auditavam o parser antigo (o parser novo tem os seus).
- Não houve chave para alternar os dois núcleos: a remoção veio na mesma rodada da migração (ADR 0006).
- Não validado na máquina. Riscos: o banner do ESP32 ao abrir a porta (os comandos esperam o banner ou
  o primeiro status), o buffer RX real da TTC450 (128 é o valor conservador) e se a GRBL dela manda o
  banner depois de um alarme de limite (o motor trata os dois casos).

### Checklist de validação na TTC450 (motor novo)

Faça na ordem, com a fresa fora da pinça até o passo 6. Pare em qualquer passo que divergir.
1. **Conexão:** Conectar na COM7; a barra mostra "Alarme" (partida travada) ou "Parado"; "Probe" muda
   ao apertar a D2F; `$$` no console lista $110–$112; desconectar e reconectar 3× sem "porta em uso";
   fechar o app com a máquina conectada libera a COM7.
2. **Homing:** `$H` pelo botão termina em "Parado" com MPos no canto de home; um alarme de limite
   (tocar a chave durante um jog lento) desmarca o homing e exige `$H` de novo.
3. **Jog e override:** jog nos três eixos com passos 0,1/1/10; override +10% duas vezes chega a 120% e a
   terceira é recusada; começar um job volta o override a 100%.
4. **Zero:** zerar X/Y/Z no cobre; `$#` mostra o G54; reconectar e fazer homing restaura os zeros
   (cartão ZERO SALVO).
5. **Probe:** um G38.3 de 2 mm sem contato não alarma; com contato a garra ou a bolacha para e o Z bate
   com a medida manual; Parar no meio de um probe faz hold e reset sem ALARM.
6. **Mapa:** mapa 3×3 com a fresa na garra a 60/10 mm/min; a ponta não marca o cobre; "Aplicar" muda só
   os cortes.
7. **Job e Esc:** isolamento curto numa sobra; no meio, Esc → a máquina segura NA HORA e o diálogo abre;
   "Não" retoma; Esc de novo → "Sim" para (hold, depois reset, sem ALARM) e o próximo job exige homing
   ("parou cortando").
8. **Erro forçado:** um arquivo com uma linha que a GRBL recusa no meio (passe-a pelo console antes para
   conferir o `error:N`, ou use o "Simular CNC"): ao chegar nela a máquina fica em hold, a tela mostra
   "Erro" com a linha e o motivo, e Retomar/Espaço não fazem nada até o Stop.
9. **Troca de ferramenta:** arquivo com `T2`/`M6` no meio: a pausa só aparece com a máquina parada e o
   M6 nunca vai para a GRBL; jog até a troca, trocar, "Zerar no cobre", "Trocar e continuar" sobe, volta
   ao XY e segue cortando na profundidade certa.
10. **Fluidez:** um job longo (mais de 2000 linhas) sem a tela travar; progresso e tempo restante andam.

**Pulsar independente (2026-12-15).** Saíram o script de sincronização e as menções a outros projetos;
`LICENSE`: todos os direitos reservados. O núcleo antigo, que ainda trazia código MIT, foi substituído
pelo `Pulsar.Engine` no mesmo dia (acima).

**Desempenho e proteção da fresa (2026-12-14).** `UiCoalescer` em 4005d23; o resto num commit
próprio, separado do commit do mapa com a fresa (abaixo):
- Preflight (`JobPreflight.MotionScan`): bloqueia G0 que termina abaixo da superfície, corte sem F
  (erro 22 no meio do job) e G93. Pede confirmação para mergulho acima de `MaxPlungeFeedMmMin`
  (150) e corte acima de `MaxCutFeedMmMin` (600), em `MachineLimits`.
- Stream: `MachineService.OnNonFatal` faz feed hold, arma o gate de homing e ergue
  `StreamRejected` numa recusa ou alarme da GRBL durante o job (`_jobActive` vale até o buffer
  esvaziar), e trava a retomada (`ResumeLocked`). As mensagens benignas estão em
  `BenignCoreMessages`. O override de avanço tem teto de 120% e volta a 100% no início do job. O jog
  é recusado durante o stream.
- O Esc faz feed hold antes de perguntar e funciona com o foco numa caixa de texto. A preflight é
  refeita logo antes do stream (`StillSafeToStart`). "Executar da linha" pede as confirmações e
  checa o texto transmitido. `RunFromLinePlanner` restaura o F e desce devagar quando a linha de
  entrada continua um corte (nunca no reposicionamento após M6/M0). O M0 reposiciona antes de
  retomar. "Ir para referência" sobe antes de andar.
- Desempenho: viewport troca a coleção de pontos uma vez por tick, o marcador só redesenha quando
  muda e há um rebuild por carga. `PulseLine` desenha só os vértices a 20 fps. Log coalescido.
- Pendente (auditoria): limitar a correção do mapa (ponto ruim → mergulho fundo); o mapa relativo
  sobrevive a um zero Z longe da referência; subir Z antes da primeira linha do job; tirar da thread
  de UI o `SetFile` e o "Aplicar mapa" (travam alguns segundos em arquivos grandes) e coalescer o
  `OnMapUpdated` durante a sondagem; avanço de mergulho diagonal é julgado pelo teto de corte.
- Testar na TTC450: Esc durante o corte (hold imediato) e "Não" retoma; um erro forçado no meio do
  job (linha inválida) deixa a máquina em hold; fluidez da tela durante um job longo.

**Mapa com a própria fresa (2026-12-14, ADR 0005).** Em Placa & mapa, "APALPADOR DO MAPA" escolhe
entre o apalpador lateral e a fresa. Com a fresa, `ProbeSettings.For(MapProbe.Tool)` usa offset 0,
`ToolFastFeed`/`ToolSlowFeed` (60/10 mm/min, tetos 100/25, em Configurações) e no máximo 1 mm de busca abaixo da
altura segura. No fim do mapa, `MachineViewModel.ZeroFromToolMapAsync` grava o Z0 pelo toque da
referência e a bolacha deixa de ser necessária. Trocar a fresa não invalida o mapa: "Zerar no cobre"
(Placa & mapa, Origem e o aviso de M6) ou a bolacha. Localizar a placa virou opcional e experimental
(`ProbeViewModel.BoardLocatorEnabled`, desligado por padrão: o apalpador lateral ainda não está
montado na TTC450); a subetapa 2 é "Origem X/Y", com zero manual em Origem. Com a localização ligada,
ela continua só com o apalpador lateral. O `.pmap` guarda `"Probe": "tool"`. O simulador tem `CopperClipped` (contato só sobre a
placa), `MaxToolPressMm` e registra como crash a fresa que desce abaixo da superfície sem contato.
Testes: `Pulsar.Sim.Tests.ToolMapSimTests` (6) e `Pulsar.App.Tests.ToolMapFlowTests` (2, ponta a
ponta: mapa → zero → G-code corrigido cai no cobre a −0,05 mm). Nada foi commitado nesta fase.

- A fresa é o apalpador padrão do mapa; a última escolha fica salva em `ProbeSettings.DefaultMapProbe` (settings.json).
- Testar na TTC450: mapa com a fresa V numa placa real (garra na pinça), conferir que a ponta não
  marca o cobre a 60/10 mm/min; trocar a fresa e "Zerar no cobre" na referência.

### Fase anterior

**Três caminhos + mapa sem máquina + guia (2026-12-12, ADR 0004).** Tela inicial (PCB, só enviar,
só gerar); `OfflineLeveling` e tela "Mapa (opcional)"; `.pmap` guarda o zero X/Y; job sem mapa vira
confirmação só no caminho de envio; comando manual em Máquina e Executar; refresh do topo corrigido
(não disparava com a máquina conectada). Guia: `docs/guia/Pulsar-guia.pdf`, gerado de
`guia-pulsar.html` pelo Edge headless; capturas com `--mode`, `--sim` e `--level-map`.

- Teste instável: `SimulatedGrblTests.Reset_While_Moving_Raises_Alarm_3` falhou uma vez com a suíte
  inteira em paralelo e passou 3/3 sozinho e na rodada seguinte.
- Testar na TTC450: respostas do `$$` no console; corrigir um arquivo com um mapa real e executar;
  job sem mapa pelo caminho de envio (conferir a confirmação).

### Histórico da fase anterior

**Apalpador lateral + bolacha + mapa relativo + CAM próprio + nova identidade** (branch
`feat/apalpador`, a partir de `feat/double-sided-boards`; plano aprovado em 2026-12-12).
Decisões: CAM próprio volta (`legacy/Pulsar.Cam` → `src/Pulsar.Cam`, ADR 0003);
spindle manual (M3/M4/M5/S saem do stream, só lembretes); identidade = folha de
`Downloads\visual` com acento cobre sobre grafite; dupla face entra no escopo.

- **Etapa 1 concluída (núcleo de probe + simulação):** `Pulsar.Core/Probing` (ProbeSettings,
  PrbReport, IProbeMachine, GrblProbePort com SafeStop = feed hold → espera Hold:0 → reset,
  ProbeRoutine G38.3 rápido/lento em MPos com checagem de Pn:P, Repeatability, OffsetCalibration,
  ProbeGuard), `Safety/MachineEnvelope` (MPos). `src/Pulsar.Sim` = GRBL 1.1 simulado por TCP
  (placa rotacionada/inclinada/curva, apalpador com offset, bolacha, pino travável, falhas).
  "Simular CNC" conecta a `Machine` real nele; os ramos `_simulation` e o spindle saíram do
  `MachineService`. Configurações: apalpador/bolacha/curso MPos + repetibilidade + calibração.
  Testes: Core 262+1, App 12, Sim 18, Grbl 593.
- **Etapa 2 concluída (mapa + correção):** `Pulsar.Core/Leveling` (HeightMap em MPos com
  dz = z − z(ref), zigue-zague, referência medida antes e depois para deriva, .pmap JSON,
  export .txt X Y dz; Bilinear com clamp e aviso; HeightMapRoutine com pausa/cancelamento e
  retomada dos pontos que faltaram), `GCode/ArcLinearizer` (G2/G3 com I/J ou R, hélice),
  `SegmentSubdivider` (só por comprimento XY), `LevelingTransform.ApplyField` + `LevelingPipeline`
  (pontos fora da grade contados). Tela Probe: referência, Mapear/Pausar/Parar, aplicar,
  salvar/carregar .pmap/.pgrid, exportar .txt. Viewport: "Mostrar G-code corrigido" (antes/depois).
  Zerar só o Z não descarta mais um mapa relativo; zerar X/Y ou homing pedem reaplicar.
  Testes: Core 290+1, App 12, Sim 21 (mapa recupera a superfície do simulador com erro < 0,01 mm).
- **Etapa 3 concluída (zero com bolacha):** `Probing/ToolZeroRoutine` (G38.3 rápido/lento na
  bolacha, `G10 L20 P1 Z<espessura + subida>` escrito já na altura de partida, ida à referência e à
  posição de troca subindo ao topo do Z primeiro). App: Origem → "Ir para a referência / Ir para
  troca / Zerar com a bolacha" com checklist (garra conectada, spindle desligado) e lembrete de
  retirar a bolacha; banner do M6 com os mesmos botões; antes de "Trocar e continuar" a máquina
  sobe e volta ao XY do job (`RepositionForResumeAsync` com o `RunFromLinePlanner`); depois de um
  job concluído o próximo pede zero novo ou confirmação de "mesma fresa". Posição de troca em
  Configurações (gravar a posição atual). Teste ponta a ponta no simulador: mapa → bolacha na
  referência → `Z0 + dz(P)` cai no cobre em qualquer P (erro < 0,012 mm).
- **Etapa 4 concluída (localização da placa):** `Probing/BoardLocator` (anda para fora em passos
  grossos, refina por bissecção até o passo fino; borda = sem contato ou queda > EdgeDrop; 1ª passada
  pelo ponto inicial, 2ª com dois pontos por borda a ±30 % → ângulo pela média circular; `Fit` dá
  canto, largura, altura e ângulo em MPos) e `GCode/PlacementTransform` (arcos → retas, rotação e
  translação; zero X/Y no canto + margem por `G10 L2 P1`). Tela Probe: seção PLACA (Localizar,
  Posicionar, margem, "Mapear a placa inteira"); o G-code posicionado é gravado em
  `%TEMP%\Pulsar\*-na-placa.nc` e recarregado. Viewport desenha o contorno da placa e a cruz da
  referência. `RoutineRefusedException` encerra sem reset quando nada se moveu.
  Testes: Core 302+1 (placa a 0°/3°/−5° com cantos < 0,25 mm), Sim 26 (placa a 2,5° pelo protocolo).
- **Etapa 5 concluída (camadas + CAM):** ADR 0003; `legacy/` saiu — `src/Pulsar.Cam` (biblioteca) e
  `tests/Pulsar.Cam.Tests` estão na solução, o comando `pulsar cam` foi para a CLI. `LayerClassifier`
  reconhece KiCad, EasyEDA e Altium (inclusive NC drill `.TXT` por conteúdo), sugere a função
  (`LayerRole`) e `BoardImport.FromZip/FromPaths` importa .zip (sem zip-slip). CAM: `ToolCatalog`
  (`%APPDATA%\Pulsar\tools.json`), `CamProfile` ("Isolamento fino 30°", "Furação", "Recorte 1 mm"...),
  `IsolationCheck` (largura da V = ponta + 2·prof·tan(ângulo/2) contra o menor espaçamento entre
  trilhas por crescimento de ilhas), `DrillGrouping` (broca mais próxima, um M6 por grupo),
  `DoubleSided` (espelho + furos de alinhamento), `CamPlan` (um .nc por etapa em
  `Documentos\Pulsar\<placa>\`, sem M3/M5, comentário com a rotação). Tela nova "CAM" (etapa 2 do
  stepper) com importar arquivos/pasta/.zip (arrastar e soltar), função por camada, prévia 2D colorida,
  perfis, aviso de largura e "Abrir" de cada arquivo gerado. Gancho `--cam <pasta>` para captura.
  Testes: Core 338+1, Cam 29.
- **Etapa 6 concluída (refresar mais fundo):** `GCode/DeepenTransform` (só o Z dos G1/G2/G3 com Z ≤ 0
  desce; rápidos e travels ficam) aplicado ao programa ORIGINAL e depois renivelado com o mapa atual
  (`ProbeViewModel.Relevel`), então zero e mapa continuam valendo; `DeepenSession` guarda o histórico
  (0,05 → 0,07 → 0,09 mm). Fresar → "REFRESAR MAIS FUNDO": atalhos −0,02/−0,04, passo livre, ponta e
  ângulo da V, prévia da profundidade acumulada e da largura nova, confirmação e o mesmo preflight do
  job. Região: a re-fresagem por área existente com profundidade extra. Testes: Core 342+1.
- **Etapa 7 concluída (identidade, shell e telas; todas aprovadas em 2026-12-12):**
  `Themes/Tokens.xaml` reescrito (grafite quase preto, acento cobre #C8783E, verde só OK, âmbar pausa,
  vermelho só alarme, mapa de altura aço → osso → cobre, cantos 2/0; o antigo gradiente virou cobre
  sólido; cores literais das telas trocadas por tokens). Shell: barra fixa Importar → Camadas → CAM →
  Placa & mapa → Fresar (concluída em cobre, atual sublinhada, motivo de bloqueio no tooltip) com
  "Avançar: <próxima>" no rodapé do painel; Origem, Arquivo, Duas faces, Máquina (chip de estado) e
  Configurações no cabeçalho; painéis laterais redimensionáveis (GridSplitter); DRO com WPos grande e
  MPos embaixo, sempre os dois; jog também em Placa & mapa; atalho P = zerar com a bolacha.
  A tela de CAM foi partida em três seções (Importar, Camadas, CAM). Capturas em
  `artifacts/shots/etapa7/s7-*.png`.
- **Shell aprovado (2026-12-12).** Tela Placa & mapa refeita: cinco subetapas (Homing → Localizar →
  Referência → Mapear sem fresa → Fresa + bolacha) com estado feito/atual/pendente calculado em
  `ProbeViewModel.RefreshSubSteps`, a dica da subetapa atual em destaque, lembretes em âmbar antes de
  cada ação e a bolacha/aplicar no fim (o `ProbeViewModel.Machine` expõe os comandos da máquina).
  Captura `artifacts/shots/etapa7/s7-plate-v2.png` — aprovada.
- **Placa & mapa aprovada.** Tela Fresar refeita por estado (`MachineViewModel.JobStateKind`: empty,
  blocked, ready, running, hold, tool, pause, done): faixa de estado com a cor do estado e uma dica,
  UMA ação principal (Executar; Pausar/Retomar + Parar; ou o aviso de troca/pausa), progresso e
  bloqueios do preflight, depois prévia, overrides, refresar mais fundo, re-fresar área e executar
  daqui. Gancho `--file` não força mais a página (`--page` vence; padrão "plate"). Capturas
  `s7-mill-empty/ready/tool.png` — aprovada.
- **Fresar aprovada.** Importar/Camadas/CAM refeitas: área de soltar com ação principal e o
  resultado da importação (nome, tamanho, avisos) só quando há placa; camadas com faixa de cor da
  função, tipo não reconhecido em âmbar e prévia maior; CAM com métricas grandes "largura do corte"
  × "menor espaçamento", fórmula visível, aviso em vermelho quando o corte come cobre, perfis em
  largura inteira e a saída como SEQUÊNCIA numerada com "Abrir". Capturas
  `s7-import-empty.png`, `s7-import-v2.png`, `s7-layers-v2.png`, `s7-cam-v2.png` — aprovada.
- **Importar/Camadas/CAM aprovadas.** Telas de ferramenta refeitas: Máquina (Conectar/Simular só
  desconectado, Desconectar só conectado, "Atualizar" portas, probe "sem leitura"), Origem (sem o DRO
  repetido; aviso quando desconectada), Arquivo (sem menção a CAM externo), Duas faces (face em
  português, virar só na inferior, colunas dos fiduciais rotuladas) e Configurações (um só bloco
  Apalpador e bolacha com o teto de busca; Salvar fixo no rodapé, erro em âmbar). Capturas
  `tools-{connect,origin,files,board,settings}.png` — aprovada. Estados conectados
  dessas telas não foram capturados.
- **Plano das sete etapas completo.** Falta só a validação na máquina real (listas abaixo, na ordem
  etapa 1 → 7). Nada foi enviado (não há remoto).
- **Testar na TTC450 (etapa 7):** nada novo de movimento; conectar, conferir que os botões trocam
  (Conectar → Desconectar), que "Probe" muda ao apertar a D2F, e salvar as configurações.
- **Testar na TTC450 (etapa 6):** depois de um isolamento raso, "Refresar mais fundo" −0,02 e conferir
  que a fresa repete o caminho sem refazer zero/mapa e que só os cortes descem.
- **Testar na TTC450 (etapa 5):** importar o .zip de uma placa real do KiCad/EasyEDA, gerar a sequência
  e fresar o isolamento numa sobra; conferir a largura real do corte com lupa contra a calculada; ver
  se as trocas de broca seguem os grupos mostrados.
- **Testar na TTC450 (etapa 4):** placa retangular solta na mesa, apalpador 2–4 mm acima perto do
  centro → Localizar; medir a placa com paquímetro e comparar largura/altura (±0,3 mm; a ponta do
  apalpador tem raio, que encurta a medida); girar a placa uns 3° e conferir o ângulo; Posicionar e
  conferir na prévia e no jog que o canto do desenho fica a 3 mm das bordas.
- **Testar na TTC450 (etapa 3):** medir a bolacha com paquímetro e salvar; zerar com a bolacha
  duas vezes seguidas no mesmo ponto (diferença < 0,01 mm); gravar a posição de troca e testar
  "Ir para troca" com a máquina vazia; um arquivo com M6: trocar, zerar, continuar e conferir que
  a fresa sobe e volta ao ponto antes de cortar.
- **Testar na TTC450 (etapa 2):** mapear uma placa empenada (5×5) e conferir o desnível; deriva da
  referência < 0,02 mm; aplicar e fresar um isolamento raso — a profundidade deve ficar uniforme.
  Por enquanto zere o Z da fresa no ponto de referência com a sonda Z antiga (a bolacha guiada vem
  na etapa 3).
- **Testar na TTC450 (etapa 1):** dump de `$$`; MPos logo após `$H` (dentro do curso MPos
  configurado? padrão [−450,0]×[−450,0]×[−80,0]); `Pn:P` ao apertar a D2F e ao encostar a garra
  na bolacha; repetibilidade de 10 toques < 0,02 mm; `G38.3` sem contato não alarma; Parar
  durante um movimento faz hold e reset sem ALARM; com a fresa presa, a ponta dela fica abaixo
  da ponta do apalpador (senão o apalpador encosta antes na bolacha).

## Fase anterior

**Auditoria multi-agente + otimização + modernização visual** (plano travado em 2026-12-06;
direção visual: aprofundar o retrowave existente).

- **Fase 0 concluída:** baseline verde pós-formatação do PC (build sem erros; sln 593 + 213
  aprovados com 1 ignorado documentado; legacy 9 verdes) e capturas "antes" em
  `artifacts/shots/before/` (20 capturas, ganchos `--screenshot/--pgrid/--toolstop/--progpause`).
  Os `.pgrid` de validação foram regenerados em `artifacts/maps/` (XML do `ProbeGrid.Save`,
  13×10 sobre 80×60 mm; os `.nc` de gancho sobreviveram).
- **Fase 1 concluída:** sete relatórios em `artifacts/audit/` — Core (`05`), VMs (`06`),
  segurança (`07`), click-path (`08`), desempenho (`09`), arquitetura (`10`), design visual
  (`11`) — e o registro consolidado `12-register.md` (triagem P0–P3 + ordem de execução).
  **Quatro P0 de segurança de máquina:** S1 (`G53` passa), S2/C6 (`G10`/`G43.1`/`G38.x`
  passam verbatim), T6 (gate "parou cortando ⇒ homing" nunca armado), C1 (re-mill valida a
  área, não o movimento emitido).
- **Fase 2 — COMPLETA (17 commits de código):** `90ac9d3` S1+S2 (G53/G10/G43.1/G38.x
  bloqueados) · `a61ba38` T6 + nasce o `Pulsar.App.Tests` · `a84fb5d` C1 · `7b3bd46` T2+T5 ·
  `a59e120` V13 · `6dc0427` V1+T3/V12+S12 **+ achado: compensação dupla do re-mill** ·
  `22aad45` V14+S8+C7+C8 · `f5adb88` visual-safety (Color.State*, emergência OnAccent, um
  primário por momento, BtnStop) · `ff9c9a0` resto do visual-safety (TextLow AA, foco em
  Chip/CheckBox/Slider, alvos ≥32 px, tipografia tokenizada) · `77c89d4` spindle nunca gira
  sem stream (T15/V11, V3/T4/S7, S11, V9) · `295cba2` banners coerentes + SetFile sintético
  não é pausa (V4 provado com teste vermelho; V5, V6/T9, T1, T10, V2) · `54f41f2` V10
  retração pós-emergência · `e2de572` perf O4–O12 (coalesce 200 ms, MapKey sem Progress,
  debounce de resize, caches PulseLine/gradiente, simulador 100 ms, MachineView morta
  deletada junto com a Position per-tick) · `83dda63` **SP3**: render GPU volta por padrão —
  auto-teste de triângulo no início (pixel central), toggle Auto/GPU/Software nas
  Configurações persistido no settings.json, `PULSAR_GPU=1/0` continua forçando. Nesta
  máquina o Auto escolheu GPU e a captura do mill saiu com mais conteúdo que o baseline
  software (185 vs 171 KB) · `1112631` **SP1**: trilhas de progresso incrementais — o
  pendente é desenhado uma vez e o tick de 180 ms só move a cabeça (busca binária por
  `SourceLine` + append do delta; scrub volta e reconstrói); `InvalidatePathLayers` unifica
  as duas caches · `31615b4` **SP2**: carga assíncrona — `ParseFile` é puro e roda no pool,
  `LoadPathAsync` aplica tudo na UI; `LoadPath` sincrono fica para captura/testes.
- **Fase 2 fechada — verificação final executada:** build sem erros; 229+1 Core, 12 App,
  593 do núcleo antigo, 9 legacy; capturas "depois" completas (20, espelhando o "antes") em
  `artifacts/shots/after/`. Pendências no núcleo antigo (resolvidas pelo motor novo): S3 error:N
  silencioso, S4 linha ≥126, O7 cache de MinHeight/MaxHeight.
- **Próximo — Fase 3 (visual por telas, refinamento; não é defeito):** MillView por estado
  (pronto → executando → evento), barra de status com severidade (o canal `_status` precisa
  de um enum), jog unificado (cluster do Origin × barra do shell). Depois: validação física
  na TTC450 (probe/homing ainda não validados em hardware).

## Decisões travadas

- App **Pulsar**, WPF, `net10.0-windows`; núcleo de comunicação embarcado (`net8.0`).
- Projeto novo em `C:\Users\italo\source\repos\pulsar` (fora do OneDrive).
- v1 **single-sided**; dupla-face, máscara e copper clearing ficam para depois.
- UI em pt-BR. Máquina alvo: TTC450 Pro (450×450×80, CH340, 115200, homing ativo).
- **O Pulsar é sender**, não CAM (ver ADR 0002). O CAM antigo vive em `legacy/Pulsar.Cam`, fora de `Pulsar.sln`.
- Interface, fluxo e visualização são implementados no próprio Pulsar. Nenhum código externo de
  interface foi copiado.

## Feito

### Fases 0 e 1 — fundação e ingestão (histórico)

- SDK .NET 10.0.403 (`global.json`), solução com Core/App/Cli, suíte do núcleo de comunicação (593 testes, removida com ele).
- Parsers Gerber/Excellon, geometria sobre Clipper2, `BoardImport`, `KiCadCli`, `.pulsar`, CLI de import.
- Perfil da máquina em `docs/machine/ttc450-pro.json`.

### Pivô para sender

- Tela de G-code: `GCodeFile.Load`, ficha (tamanho, comandos, tempo, fases, avisos).
- Probe/height map: grade, margem, altura segura, profundidade, feed, mapa colorido,
  aplicar ao G-code, salvar/carregar `.pgrid`.
- Execução do arquivo (original ou nivelado).

### Segurança (commit `2028e76`)
- `Pulsar.Core/Safety/JobPreflight` + `MachineLimits`, com 27 testes.
- Bloqueia job sem: conexão, máquina parada, homing, zero X/Y/Z, mapa de altura completo e aplicado,
  área da máquina, curso Z, profundidade dentro do limite e modo absoluto (G91 é bloqueado).
- Polegadas (G20), G92 e avisos DANGER do parser exigem confirmação explícita.
- Homing passa por `MachineWait.HomeAsync` (único caminho que marca `IsHomed`).
- Zero usa `G10 L20` com resposta confirmada; é invalidado no stop.
- Probe Z zera no contato (G10 L20) antes de subir; grade do probe valida todos os pontos antes do primeiro movimento.

### Isolamento do CAM (commit `f552309`)

- `Pulsar.Core/Cam`, `Jobs/CamJob`, `GCodeWriter`, `GCodeValidator` e o comando `cam` foram para
  `legacy/Pulsar.Cam`; testes em `legacy/Pulsar.Cam.Tests` (9 verdes). `Gerber`, `Excellon`,
  `Geometry`, `Import` e `Jobs/PulsarProject` ficam no core.

### Design system e shell

- Identidade em `src/Pulsar.App/Assets/Brand` (`Pulsar.Icons.xaml`, `pulsar.ico`, logo SVG).
- Fontes OFL embutidas: Instrument Sans (interface) e Martian Mono (números/G-code), com as licenças
  em `Assets/Fonts/*-OFL.txt`.
- `Themes/Tokens.xaml`: paleta da máscara de solda + ouro, cores de processo, tipografia, grade de 4px.
- `Themes/Controls.xaml`: botões (primário/secundário/perigo/emergência), inputs, combo escuro,
  rótulos, cards sem raio, progresso.
- `Controls/PulsarIcon`: desenha as camadas `.Primary`/`.Accent` da folha de ícones.
- `Controls/PulseLine`: linha de 1px sob o cabeçalho — cinza desconectado, ouro ocioso, onda em
  execução (frequência segue o avanço), laranja em hold, vermelha em alarme; o progresso do job
  preenche a mesma linha.
- Shell: cabeçalho (marca, stepper Conectar→Arquivos→Origem→Probe→Fresar, Configurações, parada de
  emergência), painel esquerdo da etapa, viewport central sempre visível, fila à direita, DRO fixa
  (X/Y/Z, F, S, linha) e painel de jog que aparece em Fresar.
- Telas: `ConnectView`, `FileView`, `OriginView`, `ProbeView`, `MillView`, `SettingsView`.
- Atalhos: WASD/setas = jog, 1–9 = passo, espaço = pausar/retomar, Esc = parar com confirmação.
- `ViewportView` (HelixToolkit): **Topo ortográfico por padrão**, com Iso/Frente/Encaixar; envelope
  do G-code com margem, grade adaptativa, eixos, camadas ligáveis (placa, grade, cortes, G0) e
  exagero Z ×1/×10/×100. Corte, deslocamento e G0 são camadas distintas; passadas recebem tons por
  profundidade; furos viram marcadores; execução mostra concluído/pendente/atual e a ferramenta ao
  vivo. Atualizações de progresso têm throttle de 180 ms.
- `MotionSegment` preserva Z, tipo (G0/G1/arco), corte, linha de origem e fase; a prévia usa o mesmo
  stream normalizado enviado à GRBL, então `SourceLine` casa com `FilePosition`.
- DRO alterna **WPos/MPos**; ETA vem do `JobTimeline` (com override de avanço) e há slider de
  simulação offline em Fresar.
- Painel do arquivo/fila mostra limites, ferramenta declarada (T), comprimento de corte, G0,
  profundidade máxima, passadas distintas, fases e contagem de avisos.
- Correção: movimentos sem posição inicial conhecida (sentinelas do parser) ficam fora da prévia;
  antes esticavam a cena até 1e308 e travavam a UI.
- ADR 0002 revisado para registrar somente as decisões próprias do Pulsar.
- Modo de desenvolvimento `--screenshot <png> [--page <etapa>] [--size 1280x800]` renderiza a janela
  em PNG (usado na auditoria de layout).

### Bancada: tema, shell, probe e re-mill (outubro 2026)

- Paleta nova: neutros do app do Hermes (`#0D1117` / `#010409` / `#161B22`) com acento retrowave
  (magenta `#FF3D9A`, ciano `#2DE2E6`, violeta `#9B8CFF`). `Themes/Tokens.xaml` e `Controls.xaml`
  reescritos: escala micro/label/corpo/seção/métrica, grade de 4 px, cards de raio 10, chips de
  seleção, slider, checkbox e scrollbar próprios, botões com estados de foco e desabilitado.
- Shell refeito: cabeçalho de 46 px com etapas numeradas e pill de estado da máquina, painéis de
  340/320, barra de status com métricas agrupadas, vazio da fila com ação para Abrir.
- Viewport: superfície do mapa de altura colorida por Z, legenda com faixa de gradiente e modo
  **Mapa 2D** (matriz colorida com valores) ao lado das vistas 3D.
- Probe (P0 do relatório `artifacts/audit/02-runtime-sender.md`):
  - retração para a altura segura num `finally` único — falha, timeout e cancelamento não deixam
    mais a fresa enterrada;
  - Z do mapa vem da posição de contato do evento `ProbeFinished`, não do status polling;
  - `MachineService.Stop` dispara `StopRequested` e faz feed hold + soft reset: a parada de
    emergência encerra o laço de probe em vez de deixá-lo retomar 20 s depois;
  - `ProbeCommand.CanExecute` bloqueia probe concorrente e `ProbeStart()` passou para antes do
    primeiro `G0`;
  - `ProbeGrid.Context` é gravado ao sondar e `ApplyMap` recusa mapa de outro arquivo ou de outro
    zero (`GetApplicability`);
  - grade reaproveitada com `RequeueUnmeasuredPoints`: "sonde de novo" mede só o que faltou, e
    Colunas/Linhas mostram o tamanho real da grade;
  - espessura da placa de toque entra no `G10 L20 Z`.
- Re-mill: `Pulsar.Core/Jobs/RemillPlanner` gera um programa só com os cortes dentro de uma área
  (com margem, profundidade extra e deslocamento do mapa), encadeando segmentos contíguos — sem
  repetir mergulho/retração a cada 0,5 mm. 8 testes em `tests/Pulsar.Core.Tests/RemillPlannerTests.cs`.
- `MachineViewModel`: mapa invalidado ao zerar/homer/parar, conexão checa o retorno real, job
  concluído sai do estado "executando", e a seção RE-FRESAGEM em Fresar chama o planejador e o
  mesmo preflight do job completo.
- `Pulsar.App --pgrid <arquivo.pgrid>` carrega um mapa salvo para auditoria de layout sem máquina.
  `--view top|iso|front` escolhe a câmera na captura (em Topo o relevo do mapa não aparece; use
  `--view iso` para conferir a superfície).
- Pré-processador de segurança: `FileViewModel.LoadPath` roda `GCodeSanitizer.Apply` nas linhas
  **cruas** antes do parse (depois do parse a geometria perdida por `X.5` não volta). Bloqueios
  (`G91`, `G18/G19`, `G5/G5.1/G64`, `M98/M99`) recusam o arquivo com o motivo na tela; correções
  (zeros à esquerda, `G4` sem `P`, `T` em comentário, parêntese aberto) são contadas na ficha.
  `MachineViewModel` sanitiza de novo o stream normalizado e bloqueia o job se sobrar bloqueio.
- Nivelamento: `ProbeViewModel.ApplyMap` usa `LevelingTransform.Apply` (mapa **só no corte**,
  travel intacto, `G0` nunca abaixo de zero) em vez de `GCodeFile.ApplyProbeGrid`, que somava o mapa
  a qualquer `G1`. Arquivo com arco/`G20`/`G91` é recusado com mensagem, não com exceção.
  Validação no arquivo real: 2445 linhas, 0 correções, 0 bloqueios, travel `G0 X0 Y0 Z15`
  preservado e corte `Z-0.05` → `Z-0.527` conforme o mapa; 0 `G0` com Z negativo.
- Testes do pipeline: 150 em `Pulsar.Core.Tests` (149 verdes + 1 ignorado documentado), incluindo
  27 de sanitizador e 18 de nivelamento.
- **Spindle e troca de ferramenta.** `MachineService.SpindleAsync` manda `M3 S<rpm>`/`M5` e confere o
  retorno da GRBL; a UI (Fresar → SPINDLE) tem RPM, Ligar/Desligar e "ligar ao executar". O job liga
  o spindle antes de começar, desliga no fim e no Parar. **M6:** o core não envia a linha e deixa
  `Mode = Manual`; `MachineService.OnFilePositionChanged` detecta a pausa em
  `File[FilePosition - 1]` e levanta `ToolChangePaused`, a UI mostra o banner, desliga o spindle e
  só libera "Trocar e continuar" depois de um **novo zero de Z** (`RequireZeroAfterToolChange`) —
  retomar usa `FileStart()`, porque `CycleStart` sozinho não retoma o stream.
  Stops vêm de `Pulsar.Core/Jobs/ToolChangeMap.cs` (20 testes). Ganchos de auditoria:
  `--toolstop <linha>` mostra o banner sem máquina; `artifacts/maps/duas-ferramentas.nc` tem T1/T2.
- **Cena acompanha a placa.** `ViewportView.CalculateBounds` não força mais a origem (0,0) na cena:
  a grade, a placa e o "Encaixar" ficam do tamanho do arquivo. A origem só entra se
  estiver a menos de 15% do tamanho da placa dela. Antes, uma placa em X 100..200 virava um selo no
  canto de uma cena de 200 mm.
- **Aba Probe reorganizada.** Resumo da grade antes de sondar (`5 × 5 = 25 pontos · passo 8,3 × 10,5 mm`),
  parâmetros em três colunas, sondagem separada da grade, mapa como área central e as ações
  (Aplicar/Salvar/Carregar) em uma linha com `IsEnabled` correto: Aplicar/Salvar exigem mapa completo,
  Carregar não. Todos os binds originais foram preservados.
- **Revisão do pacote spindle/M6 (agente revisor) e correções.** Cinco defeitos reais fechados:
  (1) `MarkZeroed()` agora notifica `CanConfirmToolChange` — antes o botão ficava travado mesmo após
  o probe que o próprio banner mandava fazer; (2) `ZeroZ`/`ZeroAll` também contam como zero novo
  (zerar na fresa é o método clássico); (3) `MachineService.RunLines`/`Stop`/`Disconnect` resetam o
  gate de pausa — sem isso a **segunda execução** do arquivo engolia o M6; (4) o M5 na pausa/fim/Stop
  é **incondicional** (`ForceSpindleOff`), porque o arquivo pode ter ligado o spindle com o próprio
  M3; (5) `Stop` limpa `ToolChangePending`, então não existe mais o caminho "retomar sem zero".
  Ainda: pausa só dispara com a máquina **Idle** (o buffer da GRBL continua andando depois do M6);
  M6 duplicado de CAM externo retoma sozinho em vez de pedir duas trocas; `RunRemill` reescaneia os stops
  da lista que envia; `ResumeFile` recusa quando o M6 é a última linha; `Run` bloqueia com troca
  pendente e reseta `_jobCompleted` (o segundo job não disparava o M5 de fim).
  `M6T1`/`M 6` são normalizados por `ToolChangeMap.Normalize` (o core usa `\bM0*6\b` e mandaria a linha
  crua para a GRBL como error:20); `ToolChangeMapAlignmentTests` trava a concordância com o core.
  Pendente conhecido: `M0/M1` também pausam o stream e não têm banner de retomada próprio.
- Retomada por linha: `Pulsar.Core/Jobs/RunFromLinePlanner` valida a linha de entrada, restaura os
  modais, sobe para Z seguro e reposiciona no último XY absoluto antes da linha; linhas negativas,
  além do fim e arquivos vazios são recusados. Testes em `RunFromLinePlannerTests`.
- Fluxo de probe: a tela mostra a sequência Conectar → G-code → Homing → Origem → Sondar →
  Aplicar → Fresar, desabilita Sondar enquanto qualquer pré-condição faltar e diferencia medir um
  mapa de aplicar o nivelamento.
- Grade do probe: o resumo agora usa a quantidade real de nós criada pelo `ProbeGrid`; o botão
  **Ajustar área ao G-code** remove a margem e enquadra a grade nos limites de corte do `.nc`.
  Com a configuração padrão de 5 × 5 isso produz os 25 pontos esperados. “Profundidade máx. do
  probe” é apenas o limite de descida do G38.2 até o contato, não a profundidade de corte.
- Desempenho do viewport: trilhas sem job em execução ficam em cache e não são recriadas a cada
  atualização de posição; o cache é invalidado quando arquivo, mapa, exagero Z ou modo de mapa
  muda. Arcos da prévia usam cordas de 1 mm (o stream enviado à máquina não muda), reduzindo a
  quantidade de geometrias em arquivos densos sem alterar o G-code.
- Visualização do mapa no job: o viewport ganhou a camada **Probe**, que desenha a malha da grade
  e uma cruz em cada ponto sobre o `.nc`, inclusive durante a sondagem. Quando o nivelamento é
  aplicado, aparece o banner **MAPA APLICADO AO JOB · NIVELAMENTO ATIVO**; a superfície 3D continua
  usando os valores medidos e o G-code permanece separado da visualização.
- Vista de topo: cortes com maior contraste, G0 mais fino e discreto, eixos X/Y
  coloridos e origem marcada por cruz; a ficha do arquivo também mostra a profundidade máxima.
- Simulador CNC no app: **Conectar → Simular CNC (teste)** abre uma máquina virtual sem porta COM.
  Ela suporta homing, zero, jog, probe Z, grade de probe e execução temporizada do G-code, atualiza
  DRO/progresso e gera uma superfície com variação de Z para testar o nivelamento. Nenhuma linha é
  enviada à máquina real.
- Corrigido o re-probe: uma grade já completa não é mais reutilizada com a fila vazia; ao sondar
  novamente, uma nova grade é criada. Grades parciais continuam retomando apenas os pontos faltantes.
  Exceções inesperadas durante o probe agora aparecem como erro visível, sem encerrar silenciosamente
  o aplicativo.
- Branch `feat/double-sided-boards`: adiciona preparação Top/Bottom, confirmação obrigatória da
  virada, cálculo de alinhamento por dois fiduciais, transformação XY, bounds transformados e
  preflight específico por face. O fluxo está documentado em `docs/DOUBLE-SIDED.md`; arcos com
  `I/J` precisam ser linearizados antes da transformação.
- **Pausa de programa, retomada por linha e reconexão.** O mesmo classificador do core
  (`GCodeParser.ClassifyPauseLine`) agora cobre M0/M1/M2/M30: o banner ciano "Pausa no programa"
  oferece Continuar/Abortar sem exigir zero novo. `RunFromLinePlanner` (10 testes) monta o prólogo
  `G90 G21 G94` + `G0 Z<seguro>` + `G0 X Y` da linha anterior; `RunFromAsync` manda o prólogo com
  `SendAsync` (esperando o ok) antes de `SetFile(startAt)`, senão as linhas ficariam na fila e nunca
  sairiam. Queda de USB: 5 tentativas de reconexão a cada 3 s, e a volta **não** retoma o job — no
  CH340 abrir a porta reinicia a placa, então zero/mapa são descartados e a UI pede homing.
  Gancho de captura: `--progpause`; campo "Linha inicial" + "Executar daqui" na aba Fresar.
- **Porta serial presa / reconexão (correção).** O exe antigo reabria COM7 antes do `Disconnect`
  anterior fechar (`Connected=false` vem antes de `SendStop`/`Close` em `Machine.Disconnect`), o que
  gerava `Cannot access COMx - serial port is in use`; pior, uma reconexão que terminava depois de
  `_machine = null` deixava a conexão órfã segurando a porta. Agora `MachineService` serializa
  Connect/Disconnect/reconexão num gate, espera 1,2 s o teardown (200 ms + 500 ms) antes da primeira
  tentativa, e revalida `_machine`/`_userDisconnect` **depois** do open — se o operador desconectou
  nesse meio-tempo, a conexão recém-aberta é fechada. `App.OnExit` e `MainWindow.OnClosing` chamam
  `AppServices.Machine.Dispose()`; o worker serial é thread foreground, então antes fechar a janela
  deixava o processo vivo (sem janela) segurando COM7. Instância única por mutex (exceto
  `--screenshot`, para a auditoria de layout).
- **CH340 × `System.IO.Ports` (causa raiz dos `Fatal Error`).** O driver CH340 3.9.2024.9 responde
  leituras assíncronas pendentes com 0 bytes e o `SerialStream` traduz isso em
  `IOException: The I/O operation has been aborted...`; a sessão abria e caía logo depois (o
  loop de reconexão só mascarava o sintoma). O núcleo de comunicação passou a abrir a serial com
  `ReadTimeout` finito (100 ms) e lê por um `LineReader` **síncrono** numa thread própria, que
  entrega linhas completas ao work loop por `Channel`. Validado na TTC450 real: 114 status reports
  em 12 s sem queda, `Idle` na UI, sem `Fatal`/`Porta reaberta`; fechar o app com a máquina
  conectada encerra o processo com código 0 e libera COM7. Referência: dotnet/runtime#113296
  (driver 3.9.2024.9). O `Pulsar.Engine` mantém a leitura síncrona (`Transport/Links.cs`). Alternativa de
  bancada: driver CH340 3.7.2022.1.
- Renderização: o viewport 3D abre **preto** em alguns drivers (caminho por hardware do HelixToolkit
  falha sem erro). `App.OnStartup` força `RenderMode.SoftwareOnly`; `PULSAR_GPU=1` devolve a
  aceleração. A superfície do mapa é `EmissiveMaterial` com gradiente vetorial (ciano→violeta→magenta)
  mapeado nas coordenadas de textura — `ImageBrush` não renderiza como material 3D aqui.
- Mapas artificiais para validar o desenho sem máquina: `artifacts/maps/{tray,tilt,dome,noise,extreme}.pgrid`
  (gerador em `%TEMP%/gcodeprobe`, formas bandeja/rampa/calota/ruído/fora-de-faixa) e capturas em
  `artifacts/shots/maps/` (3D e 2D). `PULSAR_MAP=1` abre no modo Mapa 2D; `PULSAR_DEBUG_MAP=1|2`
  registra decisões de cena e pinta a malha de vermelho para isolar geometria de paleta.
- **Zero de trabalho persistido e relativo ao homing.** `ZeroAsync` recusa zerar antes do homing e,
  depois do `G10 L20`, grava em `%APPDATA%\Pulsar\work-zero.json` o G54 em coordenadas de máquina
  (`WorkZero` no `Pulsar.Core`). O app relê o `$#` no homing: se o G54 atual casa com o zero salvo,
  os eixos voltam a contar como zerados; se não casa, não marca. A aba Origem ganhou o cartão
  **ZERO SALVO (MPos)** com **Restaurar zero** (`G10 L2 P1`) e **Esquecer**. O zero de Z do probe
  também atualiza o arquivo. `G38.2` virou `G38.3` nos dois caminhos de probe (`ProbeAtAsync` e
  `ProbeZAsync`): sem contato a GRBL não entra em `ALARM:5`, não derruba `IsHomed` e o app não
  obriga homing.
- **Busca do probe separada da profundidade de corte.** `MachineLimits.ProbeMaxDepthMm` (padrão
  **10 mm**) é editável em Configurações → PROBE e vale para o probe Z e para a grade; a profundidade
  de corte (`MaxDepthMm`, 3 mm) continua no `JobPreflight`. A regra é `> 3 mm`, até o máximo
  configurado e até o curso Z. `ProbeDepth` (Origem) e `MaxDepth` (Probe) começam nesse valor.
  `docs/machine/ttc450-pro.json` foi atualizado para 10 mm.
- **Falha do mapa volta ao XY do operador.** `ProbeViewModel` captura o XY de trabalho no início da
  grade; em ponto sem contato, exceção ou cancelamento por erro, `MachineService.ReturnToWorkXYAsync`
  sobe em Z seguro e volta ao XY capturado (`Pulsar.Core/Jobs/ProbeRecovery`). O plano não contém
  `$H`, `G28`, `G30` nem `G53`; a parada de emergência continua sem retorno automático.

### Auditoria multi-agente + otimização (dezembro 2026)

- Plano travado com três revisores paralelos (arquitetura, desempenho, design visual) e quatro
  no ciclo de execução (Core, VMs, segurança, click-path); relatórios completos em
  `artifacts/audit/05..11` e o registro consolidado `12-register.md` (triagem P0–P3 + ordem de
  execução). `artifacts/` fica fora do git — regenerável.
- Baseline pós-formatação do PC validado (build + 806 testes); capturas "antes" (20) em
  `artifacts/shots/before/`; `.pgrid` de validação regenerados em `artifacts/maps/`.
- P0s de segurança fechados: `G53`/`G10`/`G43.1`/`G38.x` bloqueados no stream do job
  (sanitizador + preflight); gate "parou cortando ⇒ homing" armado no Stop; re-mill valida o
  movimento emitido, não só a área. P1s fechados: simulador não vaza para a conexão real,
  spindle funciona no sim, app sobrevive a exceção de comando (DRO/emergência vivas).
- `tests/Pulsar.App.Tests` entra no `Pulsar.sln` (hoje contra o `Pulsar.Sim`).

## Testes

- `Pulsar.Core.Tests`: 229 verdes + 1 ignorado. `Pulsar.App.Tests` (novo): 12 verdes — gates
  de Stop (T6 + M5 best-effort), simulador (T2/T5), ciclo de vida do arquivo (T3/S12/V2),
  pausa fantasma do SetFile (V4, provada vermelha sem o fix) e a carga assíncrona (SP2);
  um GRBL falso de loopback (hoje o `Pulsar.Sim`), conectado por `MachineService.Connect`
  no loopback TCP (esperar `Status == Idle` após conectar, senão o banner assíncrono abandona
  o `$H`). Testes do núcleo de comunicação: 593 verdes. `legacy/Pulsar.Cam.Tests`: 9 verdes.

## Próximos passos

1. **Mapa de altura no viewport**: malha colorida com legenda, exagero e pontos de probe.
2. **Fila multi-arquivo**: importar vários `.nc`, detectar ferramenta (T/M6 e comentários), distância
   e tempo por item, remover/reordenar; troca de ferramenta guiada.
3. **Alinhamento por 2 fiduciais** (rotação + offset) e **retomada a partir da linha N** com modais.
4. **Z fino ao vivo** (±0,01 mm) aplicado no envio, **macros/comandos do usuário**, perfis de
   ferramenta e restaurar sessão.
5. **Auditoria de layout**: 1280×800, 1920×1080 e 4K; DPI 100/125/150/200%; texto cortado,
   sobreposição, alvos < 32px, ordem de tab, `AutomationProperties.Name`, contraste e textos +30%.
6. (Feito com o `Pulsar.Engine`, ADR 0006.) Antes: migrar o `MachineService` para os controladores do núcleo —
   hoje ele usa `Machine` direto e reimplementa parte do probe.
7. Gerber opcional para desenhar o cobre e o contorno real da placa no viewport (hoje é o envelope
   do G-code, não a silhueta da PCB).

## Pendências e riscos

- Probe e homing ainda não validados na TTC450 real.
- Liberação de COM7 no fechamento validada com a máquina conectada (processo sai com código 0).
  Se a leitura serial voltar a abortar, conferir o driver CH340: o app contorna o 3.9.2024.9, e a
  alternativa conhecida é o 3.7.2022.1.
- Se a leitura serial abortar mesmo sem outro programa ou segunda instância, investigar o enlace físico
  (cabo/porta USB, economia de energia do hub) — o CH340 caiu pelo menos uma vez durante o
  diagnóstico.
- `ProbeView` desenha o mapa 2D num painel estreito; o mapa 3D no viewport é o destino.
- Assets de identidade incompletos na origem (`Downloads/visual`): faltam SVGs individuais dos
  ícones, PNGs do ícone 16–512 e as variantes claras do logo. O que existe está embutido.
- Documento de altura usa grade fixa de 5×5 por padrão; avaliar padrão por tamanho de placa.

## Comandos úteis

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
dotnet test legacy\Pulsar.Cam.Tests
dotnet run --project src/Pulsar.Cli -- import "tests\fixtures\teste-trilhas" --out teste.pulsar
# Capturas (--screenshot): lancar com Start-Process -Wait. O '& exe' direto do host herda
# handles do processo host e o app morre sem capturar (visto em 2026-12-06); Start-Process
# e confiavel e devolve o exit code:
$p = Start-Process -FilePath src\Pulsar.App\bin\Debug\net10.0-windows\Pulsar.App.exe -ArgumentList '--page','mill','--screenshot','out.png','--size','1320x820' -PassThru -Wait; $p.ExitCode
```

## Bloqueios

- Nenhum. GitHub/`gh` não é necessário (trabalho local).
- TTC450 conectada em COM7; conexão e ciclo abrir/fechar validados. Testes de máquina sem hardware
  usam o `Pulsar.Sim`.

## Origem dos arquivos

- Identidade visual: `C:\Users\italo\Downloads\visual`.
- Guias TTC450: `C:\Users\italo\Desktop\ttc450-pro\`.
- KiCad 10.0.6: `C:\Program Files\KiCad\10.0\bin\kicad-cli.exe`.
