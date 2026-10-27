# ADR 0002 — Pulsar como sender: o melhor de Candle, coppercli e OpenCNCPilot

## Status

Aceito.

## Contexto

O CAM não é feito no Pulsar: o G-code vem do FlatCAM em arquivos separados (isolamento,
furação, contorno). O app precisa importar, mostrar em 3D, preparar (origem, autolevel,
alinhamento) e executar na GRBL, com segurança. Candle, coppercli e OpenCNCPilot resolvem
partes desse problema com ênfases diferentes.

## Decisão

Construir um sender próprio em WPF/.NET 10, combinando o que cada referência faz melhor,
sem copiar código incompatível de licença.

| Referência | Licença | O que o Pulsar usa |
|---|---|---|
| coppercli.Core | MIT (vendorizado) | Base de protocolo: `Machine`, `SerialProxy`, `MachineWait`, controladores de probe/fresa/troca, `ProbeGrid` bilinear, `JobTimeline`, códigos de alarme/erro |
| Candle | GPLv3 (só binário) | Referência de fluxo e parâmetros: painéis de jog/override, presets de passo, touch probe em dois estágios, posição segura, height map por grade, comandos do usuário, restaurar sessão |
| OpenCNCPilot | MIT (cópia local) | Referência de viewport 3D, camadas distintas de corte/rápido/arco, mapa de altura, posição MPos/WPos, runtime, buffer GRBL e painéis operacionais |

O `coppercli.Core` é o único código de terceiros embutido, e continua intocado: correções
vêm por `scripts/sync-upstream.ps1`.

## Consequências

- A UI nunca fala com a serial: `MachineService` e os controladores do coppercli concentram
  o envio.
- Segurança é pré-condição de execução, não aviso: `Pulsar.Core/Safety/JobPreflight` bloqueia
  job sem homing, zero, mapa de altura, limites, unidades e modo absoluto.
- Nada do Candle é copiado; parâmetros observados no `settings.ini` (por exemplo, sequência
  `G38.2` em dois estágios e `G53 G0 Z0`) são reimplementados com código próprio.
- A cópia local do OpenCNCPilot é MIT; seu código pode ser consultado e adaptado com o aviso de
  copyright/licença preservado. A implementação atual do viewport é própria, usando HelixToolkit.
- A identidade visual é própria (ver `Assets/Brand`), sem bibliotecas de ícones genéricas.

## Alternativas descartadas

- **Forkar o Candle**: Qt/C++, GPLv3, sem o modelo de projeto nem a identidade do Pulsar.
- **Usar o coppercli como app inteiro**: a UI e o CAM antigo não atendem ao escopo de sender
  de PCB com fila, autolevel e viewport.
