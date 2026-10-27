# Pulsar — Handoff

Atualize este arquivo ao fim de cada fase e antes de qualquer tarefa longa.
Se o contexto da conversa acabar, a próxima sessão começa lendo este arquivo e o `AGENTS.md`.

## Fase atual

**Fase 2 — CAM e G-code** (não iniciada)

## Decisões travadas

- App **Pulsar**, WPF, `net10.0-windows`; `coppercli.Core` vendorizado (`net8.0`, commit `609e8ee`).
- Projeto novo em `C:\Users\italo\source\repos\pulsar` (fora do OneDrive).
- v1 **single-sided**; dupla-face, máscara e copper clearing ficam para depois.
- CAM com Clipper2; parsers Gerber/Excellon próprios, alvo KiCad 10.
- UI em pt-BR.
- Máquina alvo: TTC450 Pro (450×450×80, CH340, 115200, `$6=1`, `$32=0`, homing ativo).

## Feito (Fases 0 e 1)

### Fase 0 — Fundação
- [x] SDK .NET 10.0.403 instalado (`global.json` fixa a versão).
- [x] Estrutura do repositório, `AGENTS.md`, `README.md`, ADR 0001, `docs/UPSTREAM.md`.
- [x] `coppercli.Core` vendorizado em `src/coppercli.Core` (73 arquivos, sem `bin/obj`, LICENSE).
- [x] Suíte do upstream portada para `tests/coppercli.Tests`: **593 testes verdes**.
- [x] Solução com `Pulsar.Core` (net8.0), `Pulsar.App` (WPF net10.0-windows),
      `Pulsar.Cli` (net10.0), `coppercli.Core` e os dois projetos de teste.
- [x] Pacotes: Clipper2 2.0.0, HelixToolkit.Wpf 3.1.2, WPF-UI 4.3.0, CommunityToolkit.Mvvm 8.3.2.
- [x] Perfil da máquina em `docs/machine/ttc450-pro.json`; cupom em `tests/fixtures/ttc450-test-coupon.nc`.

### Fase 1 — Ingestão
- [x] Kernel geométrico em `Pulsar.Core/Geometry` (nm inteiros sobre Clipper2):
      `PolygonSet` com union/subtract/intersect/offset/clip/rotate, círculo, elipse, retângulo,
      obround, polígono regular e strokes com ponta redonda/reta.
- [x] Parser Gerber (`GerberParser`, `ApertureMacro`, `GerberGeometryBuilder`):
      FS/MO/AD/AM/LP/SR/TF, aperturas C/R/O/P, macros 1/4/5/20/21/22, arcos G02/G03 (G74/G75),
      regiões G36/G37, step-repeat, polaridade dark/clear.
- [x] Parser Excellon (`ExcellonParser`): header M48, FMAT/METRIC/INCH, ferramentas, hits,
      slots G85, leitura decimal e formato fixo 3.3/2.4, detecção de plated/non-plated.
- [x] Classificador de camadas por atributo X2 e por nome de arquivo.
- [x] `BoardImport`: importa pasta, classifica, calcula o tamanho da placa pela **linha de centro**
      do Edge.Cuts (não pela espessura do traço) e reporta diagnósticos.
- [x] `KiCadCli`: localiza o `kicad-cli` e exporta Gerber (F.Cu, B.Cu, Edge.Cuts) + drill.
- [x] `.pulsar`: ZIP com `project.json` (schema 1) e `sources/`; `PulsarProject.Save/Open`.
- [x] CLI: `pulsar import <pasta|.kicad_pcb> [--out projeto.pulsar]`.
- [x] Testes: 26 novos em `tests/Pulsar.Core.Tests`, incluindo os arquivos reais de KiCad 10.
      **Total da solução: 619 testes verdes.**

## Próximo passo (Fase 2 — CAM)

1. `Pulsar.Core/Cam/Tool.cs` e `ToolLibrary`: V-bit com largura efetiva por ângulo × profundidade.
2. `IsolationPlanner`: offset do cobre, múltiplas passadas, ordenação, lead-in.
3. `DrillPlanner`: agrupar por ferramenta, ordenar, peck, slots.
4. `ContourPlanner`: offset do Edge.Cuts, multi-profundidade, tabs.
5. `GCodeWriter` (cultura invariante, um `.nc` por operação + manifest).
6. `GCodeValidator`: bounds vs máquina, Z, safe rapid, spindle, `$32`, homing/zero/probe.
7. Golden files em `tests/fixtures/golden/` e testes de determinismo por hash.

## Pendências conhecidas

- Falta uma placa `.kicad_pcb` real nos fixtures: a de `Downloads\teste trilhas` é um arquivo vazio
  (só o cabeçalho), então o caminho `KiCadCli.Export` ainda não tem teste de ponta a ponta.
- `PolygonSet` usa tolerância de arco de 1 µm; revisar se o CAM de isolamento precisar de mais precisão.
- O `Pulsar.App` ainda é o template WPF; a UI começa na Fase 3.

## Comandos úteis

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
dotnet run --project src/Pulsar.Cli -- import "tests\fixtures\teste-trilhas" --out teste.pulsar
```

## Bloqueios

- Nenhum. GitHub/`gh` não é necessário (trabalho local).
- A CNC não estava conectada na última verificação; testes de máquina usam `FakeGrbl`.

## Origem dos arquivos

- coppercli local: `C:\Users\italo\OneDrive\Área de Trabalho\coppercli` (commit `609e8ee`).
- OpenCNCPilot local (referência): `C:\Users\italo\OneDrive\Área de Trabalho\OpenCNCPilot`.
- Guias TTC450: `C:\Users\italo\Desktop\ttc450-pro\`.
- KiCad 10.0.6: `C:\Program Files\KiCad\10.0\bin\kicad-cli.exe`.
- FlatCAM (só referência): `C:\Program Files\FlatCAM`.
