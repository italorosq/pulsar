# Pulsar — Handoff

Atualize este arquivo ao fim de cada fase e antes de qualquer tarefa longa.
Se o contexto da conversa acabar, a próxima sessão começa lendo este arquivo e o `AGENTS.md`.

## Fase atual

**Redesign do sender** — sistema de design e shell prontos; viewport 3D básico.
Próxima etapa: trilhas do G-code no viewport, fila multi-arquivo e alinhamento.

## Decisões travadas

- App **Pulsar**, WPF, `net10.0-windows`; `coppercli.Core` vendorizado (`net8.0`, commit `609e8ee`).
- Projeto novo em `C:\Users\italo\source\repos\pulsar` (fora do OneDrive).
- v1 **single-sided**; dupla-face, máscara e copper clearing ficam para depois.
- UI em pt-BR. Máquina alvo: TTC450 Pro (450×450×80, CH340, 115200, homing ativo).
- **O Pulsar é sender**, não CAM (ver ADR 0002). O CAM antigo vive em `legacy/Pulsar.Cam`, fora de `Pulsar.sln`.
- Referências de comportamento: coppercli (base, MIT), Candle (fluxo, GPLv3 só binário), OpenCNCPilot (viewport, conceito). Nenhum código GPL foi copiado.

## Feito

### Fases 0 e 1 — fundação e ingestão (histórico)

- SDK .NET 10.0.403 (`global.json`), solução com Core/App/Cli, suíte do upstream (593 testes).
- Parsers Gerber/Excellon, geometria sobre Clipper2, `BoardImport`, `KiCadCli`, `.pulsar`, CLI de import.
- Perfil da máquina em `docs/machine/ttc450-pro.json`.

### Pivô para sender

- Tela de G-code: `GCodeFile.Load`, ficha (tamanho, comandos, tempo, fases, avisos).
- Probe/height map estilo Candle: grade, margem, altura segura, profundidade, feed, mapa colorido,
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
- ADR 0002 corrigido: a cópia local do OpenCNCPilot é MIT (não GPLv3).
- Modo de desenvolvimento `--screenshot <png> [--page <etapa>] [--size 1280x800]` renderiza a janela
  em PNG (usado na auditoria de layout).

## Testes

- `Pulsar.Core.Tests`: 53 verdes. `coppercli.Tests`: 593 verdes. `legacy/Pulsar.Cam.Tests`: 9 verdes.

## Próximos passos

1. **Mapa de altura no viewport**: malha colorida com legenda, exagero e pontos de probe.
2. **Fila multi-arquivo**: importar vários `.nc`, detectar ferramenta (T/M6 e comentários), distância
   e tempo por item, remover/reordenar; troca de ferramenta guiada.
3. **Alinhamento por 2 fiduciais** (rotação + offset) e **retomada a partir da linha N** com modais.
4. **Z fino ao vivo** (±0,01 mm) aplicado no envio, **macros/comandos do usuário**, perfis de
   ferramenta e restaurar sessão.
5. **Auditoria de layout**: 1280×800, 1920×1080 e 4K; DPI 100/125/150/200%; texto cortado,
   sobreposição, alvos < 32px, ordem de tab, `AutomationProperties.Name`, contraste e textos +30%.
6. Migrar o `MachineService` para os controladores do coppercli (probe/fresa/troca) — hoje ele usa
   `Machine` direto e reimplementa parte do probe.
7. Gerber opcional para desenhar o cobre e o contorno real da placa no viewport (hoje é o envelope
   do G-code, não a silhueta da PCB).

## Pendências e riscos

- Probe e homing ainda não validados na TTC450 real.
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
src\Pulsar.App\bin\Debug\net10.0-windows\Pulsar.App.exe --screenshot out.png --page mill --size 1320x820
```

## Bloqueios

- Nenhum. GitHub/`gh` não é necessário (trabalho local).
- A CNC não estava conectada na última verificação; testes de máquina usam `FakeGrbl`.

## Origem dos arquivos

- coppercli local: `C:\Users\italo\OneDrive\Área de Trabalho\coppercli` (commit `609e8ee`).
- OpenCNCPilot local (referência): `C:\Users\italo\OneDrive\Área de Trabalho\OpenCNCPilot`.
- Candle (referência de comportamento): `C:\Users\italo\Downloads\Candle_1.1.7`.
- Identidade visual: `C:\Users\italo\Downloads\visual`.
- Guias TTC450: `C:\Users\italo\Desktop\ttc450-pro\`.
- KiCad 10.0.6: `C:\Program Files\KiCad\10.0\bin\kicad-cli.exe`.
- FlatCAM (só referência): `C:\Program Files\FlatCAM`.
