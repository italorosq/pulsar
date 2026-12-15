# ADR 0003 — CAM próprio por perfis, apalpador e spindle manual

## Status

Aceito em 2026-12-12. Substitui o ADR 0002 na parte "o CAM não é feito no Pulsar".

## Contexto

O fluxo por um CAM externo exigia abrir outro programa, escolher parâmetros a cada placa e exportar
três arquivos. A máquina ganhou um apalpador lateral (mapa e localização da placa, sem fresa) e uma
bolacha (zero de cada ferramenta). O spindle de 800 W é ligado à mão.

## Decisão

- **CAM próprio de volta à solução**: `src/Pulsar.Cam` (isolamento, furação, contorno em C# sobre
  Clipper2), escondido atrás de perfis de tarefa ("Isolamento fino 30°", "Furação", "Recorte 1 mm")
  e de uma biblioteca de ferramentas. Sem ferramentas externas, sem Python em runtime (a regra do AGENTS.md vale).
- **Camadas reconhecidas na importação** (KiCad, EasyEDA, Altium; arquivos soltos ou .zip), com a
  função sugerida para o operador confirmar.
- **Dupla face entra no escopo**: espelhamento da camada de baixo e furos de alinhamento.
- **Spindle manual**: M3/M4/M5 e palavras S saem do stream; o Pulsar só lembra e pede confirmação.
- **Probe em coordenadas de máquina**: mapa relativo a um ponto de referência e zero de cada
  ferramenta com a bolacha nesse ponto.

## Consequências

- O G-code gerado sai em arquivos separados por etapa (isolamento, furação, recorte), na ordem da
  sequência, com um M6 por grupo de broca.
- O sender continua aceitando G-code externo, pelo mesmo sanitizador e preflight.
