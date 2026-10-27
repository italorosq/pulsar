# Pulsar â€” Handoff

Atualize este arquivo ao fim de cada fase e antes de qualquer tarefa longa.
Se o contexto da conversa acabar, a prÃ³xima sessÃ£o comeÃ§a lendo este arquivo e o `AGENTS.md`.

## Fase atual

**Fase 2 â€” CAM e G-code** (nÃ£o iniciada)

## DecisÃµes travadas

- App **Pulsar**, WPF, `net10.0-windows`; `coppercli.Core` vendorizado (`net8.0`, commit `609e8ee`).
- Projeto novo em `C:\Users\italo\source\repos\pulsar` (fora do OneDrive).
- v1 **single-sided**; dupla-face, mÃ¡scara e copper clearing ficam para depois.
- CAM com Clipper2; parsers Gerber/Excellon prÃ³prios, alvo KiCad 10.
- UI em pt-BR.
- MÃ¡quina alvo: TTC450 Pro (450Ã—450Ã—80, CH340, 115200, `$6=1`, `$32=0`, homing ativo).

## Feito (Fases 0 e 1)

### Fase 0 â€” FundaÃ§Ã£o
- [x] SDK .NET 10.0.403 instalado (`global.json` fixa a versÃ£o).
- [x] Estrutura do repositÃ³rio, `AGENTS.md`, `README.md`, ADR 0001, `docs/UPSTREAM.md`.
- [x] `coppercli.Core` vendorizado em `src/coppercli.Core` (73 arquivos, sem `bin/obj`, LICENSE).
- [x] SuÃ­te do upstream portada para `tests/coppercli.Tests`: **593 testes verdes**.
- [x] SoluÃ§Ã£o com `Pulsar.Core` (net8.0), `Pulsar.App` (WPF net10.0-windows),
      `Pulsar.Cli` (net10.0), `coppercli.Core` e os dois projetos de teste.
- [x] Pacotes: Clipper2 2.0.0, HelixToolkit.Wpf 3.1.2, WPF-UI 4.3.0, CommunityToolkit.Mvvm 8.3.2.
- [x] Perfil da mÃ¡quina em `docs/machine/ttc450-pro.json`; cupom em `tests/fixtures/ttc450-test-coupon.nc`.

### Fase 1 â€” IngestÃ£o
- [x] Kernel geomÃ©trico em `Pulsar.Core/Geometry` (nm inteiros sobre Clipper2):
      `PolygonSet` com union/subtract/intersect/offset/clip/rotate, cÃ­rculo, elipse, retÃ¢ngulo,
      obround, polÃ­gono regular e strokes com ponta redonda/reta.
- [x] Parser Gerber (`GerberParser`, `ApertureMacro`, `GerberGeometryBuilder`):
      FS/MO/AD/AM/LP/SR/TF, aperturas C/R/O/P, macros 1/4/5/20/21/22, arcos G02/G03 (G74/G75),
      regiÃµes G36/G37, step-repeat, polaridade dark/clear.
- [x] Parser Excellon (`ExcellonParser`): header M48, FMAT/METRIC/INCH, ferramentas, hits,
      slots G85, leitura decimal e formato fixo 3.3/2.4, detecÃ§Ã£o de plated/non-plated.
- [x] Classificador de camadas por atributo X2 e por nome de arquivo.
- [x] `BoardImport`: importa pasta, classifica, calcula o tamanho da placa pela **linha de centro**
      do Edge.Cuts (nÃ£o pela espessura do traÃ§o) e reporta diagnÃ³sticos.
- [x] `KiCadCli`: localiza o `kicad-cli` e exporta Gerber (F.Cu, B.Cu, Edge.Cuts) + drill.
- [x] `.pulsar`: ZIP com `project.json` (schema 1) e `sources/`; `PulsarProject.Save/Open`.
- [x] CLI: `pulsar import <pasta|.kicad_pcb> [--out projeto.pulsar]`.
- [x] Testes: 26 novos em `tests/Pulsar.Core.Tests`, incluindo os arquivos reais de KiCad 10.
      **Total da soluÃ§Ã£o: 619 testes verdes.**

## PrÃ³ximo passo (Fase 2 â€” CAM)

1. `Pulsar.Core/Cam/Tool.cs` e `ToolLibrary`: V-bit com largura efetiva por Ã¢ngulo Ã— profundidade.
2. `IsolationPlanner`: offset do cobre, mÃºltiplas passadas, ordenaÃ§Ã£o, lead-in.
3. `DrillPlanner`: agrupar por ferramenta, ordenar, peck, slots.
4. `ContourPlanner`: offset do Edge.Cuts, multi-profundidade, tabs.
5. `GCodeWriter` (cultura invariante, um `.nc` por operaÃ§Ã£o + manifest).
6. `GCodeValidator`: bounds vs mÃ¡quina, Z, safe rapid, spindle, `$32`, homing/zero/probe.
7. Golden files em `tests/fixtures/golden/` e testes de determinismo por hash.

## PendÃªncias conhecidas

- Falta uma placa `.kicad_pcb` real nos fixtures: a de `Downloads\teste trilhas` Ã© um arquivo vazio
  (sÃ³ o cabeÃ§alho), entÃ£o o caminho `KiCadCli.Export` ainda nÃ£o tem teste de ponta a ponta.
- `PolygonSet` usa tolerÃ¢ncia de arco de 1 Âµm; revisar se o CAM de isolamento precisar de mais precisÃ£o.
- O `Pulsar.App` ainda Ã© o template WPF; a UI comeÃ§a na Fase 3.

## Comandos Ãºteis

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
dotnet run --project src/Pulsar.Cli -- import "tests\fixtures\teste-trilhas" --out teste.pulsar
```

## Bloqueios

- Nenhum. GitHub/`gh` nÃ£o Ã© necessÃ¡rio (trabalho local).
- A CNC nÃ£o estava conectada na Ãºltima verificaÃ§Ã£o; testes de mÃ¡quina usam `FakeGrbl`.

## Origem dos arquivos

- coppercli local: `C:\Users\italo\OneDrive\Ãrea de Trabalho\coppercli` (commit `609e8ee`).
- OpenCNCPilot local (referÃªncia): `C:\Users\italo\OneDrive\Ãrea de Trabalho\OpenCNCPilot`.
- Guias TTC450: `C:\Users\italo\Desktop\ttc450-pro\`.
- KiCad 10.0.6: `C:\Program Files\KiCad\10.0\bin\kicad-cli.exe`.
- FlatCAM (sÃ³ referÃªncia): `C:\Program Files\FlatCAM`.


---

## Pivô: Pulsar como sender (após feedback do usuário)

O CAM foi **removido da interface**. O Pulsar agora é sender, consumindo os `.nc` do FlatCAM
(um arquivo por operação).

- [x] Tela **Abrir G-code**: `GCodeFile.Load`, ficha (tamanho, comandos, tempo, fases, avisos) e prévia 2D.
- [x] Tela **Probe / Height map** estilo Candle: colunas/linhas, margem, altura segura,
      profundidade, feed, Sondar/Parar, progresso, mapa colorido com valores, aplicar ao G-code,
      salvar/carregar `.pgrid`.
- [x] Execução do arquivo (original ou nivelado) pela aba Máquina.
- [x] CAM/Import/Prévia 3D removidos do app (o `Pulsar.Core` e o CLI continuam no repositório).

### Pendências

- Validar o probe na TTC450 (movimento + contato) — código usa `Machine` direto, sem teste de hardware.
- Melhorias de probe planejadas: continuidade antes do grid, mapa chapado, 2 estágios, touch plate.
- Retomada de probe interrompido e exportação de G-code nivelado.
