# Third-party notices

## coppercli (MIT)

`src/coppercli.Core` is derived from [thomergil/coppercli](https://github.com/thomergil/coppercli),
copyright Thomer Gil, based on [OpenCNCPilot](https://github.com/martin2250/OpenCNCPilot) by
Martin Pittermann. Vendored at commit `609e8ee`. See `src/coppercli.Core/LICENSE`.

## Fontes (SIL Open Font License 1.1)

- **Instrument Sans** — © Instrument, SIL OFL 1.1. `src/Pulsar.App/Assets/Fonts/InstrumentSans-OFL.txt`.
- **Martian Mono** — © Evil Martians, SIL OFL 1.1. `src/Pulsar.App/Assets/Fonts/MartianMono-OFL.txt`.

## Referências de comportamento

O Pulsar é um sender próprio. Nenhum código do Candle (GPLv3, apenas binário) foi copiado:
ele serve como referência de fluxo e de parâmetros (jog por passo, overrides, height map,
touch probe em dois estágios). O `coppercli.Core` (MIT) é a base de protocolo e controladores.
O OpenCNCPilot é referência conceitual de viewport 3D e autolevel.

## NuGet packages

| Pacote | Licença |
|---|---|
| Clipper2 | BSL-1.0 |
| HelixToolkit.Wpf | MIT |
| WPF-UI | MIT |
| CommunityToolkit.Mvvm | MIT |

Consulte os pacotes restaurados em `obj/project.assets.json` para a lista completa.
