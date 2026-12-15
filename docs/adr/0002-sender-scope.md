# ADR 0002 — Pulsar como sender

## Status

Aceito.

## Contexto

O CAM não é feito no Pulsar: o G-code vem de um CAM externo em arquivos separados (isolamento,
furação, contorno). O app precisa importar, mostrar em 3D, preparar (origem, autolevel,
alinhamento) e executar na GRBL, com segurança.

## Decisão

Construir um sender próprio em WPF/.NET 10, com implementação própria de interface,
visualização e fluxo operacional.

| Componente | Papel | O que o Pulsar usa |
|---|---|---|
| Núcleo de comunicação | `Pulsar.Grbl` | `Machine`, `SerialProxy`, `MachineWait`, controladores de probe/fresa/troca, `ProbeGrid`, `JobTimeline` e códigos de alarme/erro |
| Pulsar.App | Aplicação WPF | Jog/override, presets de passo, touch probe, posição segura, height map por grade e restauração de sessão |
| Pulsar viewport | Visualização própria | Camadas distintas de corte/rápido/arco, mapa de altura, posição de trabalho, runtime e painéis operacionais |

As correções do núcleo de comunicação entram direto em `src/Pulsar.Grbl`, com testes em
`tests/Pulsar.Grbl.Tests`.

## Consequências

- A UI nunca fala com a serial: `MachineService` e os controladores concentram
  o envio.
- Segurança é pré-condição de execução, não aviso: `Pulsar.Core/Safety/JobPreflight` bloqueia
  job sem homing, zero, mapa de altura, limites, unidades e modo absoluto.
- Sequências de probe, posição segura e demais parâmetros operacionais são reimplementados com
  código próprio. A implementação atual do viewport também é própria, usando HelixToolkit.
- A identidade visual é própria (ver `Assets/Brand`), sem bibliotecas de ícones genéricas.

## Alternativas descartadas

- **Usar outro app inteiro**: a UI e o CAM antigo não atendem ao escopo de sender de PCB com
  fila, autolevel e viewport.
