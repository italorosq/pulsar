# Pulsar

Fresagem de PCB em CNC GRBL, do Gerber ao G-code, em um lugar só.

Pulsar pega a saída do KiCad (Gerber + Excellon), gera isolamento, furação e contorno,
mostra a placa em 3D, sonda a superfície e executa o job na máquina — sem FlatCAM.

- **Máquina alvo:** TwoTrees TTC450 Pro (GRBL 32-bit / ESP32, CH340, 115200).
- **Interface:** WPF (Windows), em português.
- **Escopo v1:** placas de uma face. Dupla-face, máscara e copper clearing ficam para depois.
- **Base de controle:** [`coppercli.Core`](https://github.com/thomergil/coppercli) vendorizado
  (commit `609e8ee`, MIT) — ver `docs/UPSTREAM.md`.

## Estado

Fases 0 e 1 concluídas: solução, núcleo de máquina vendorizado, importação Gerber/Excellon,
classificação de camadas e projeto `.pulsar`. 619 testes verdes. Próxima: CAM e G-code.

## Build

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
```

Requer .NET SDK 10 (pinado em `global.json`).

## Documentação

- `AGENTS.md` — invariantes e regras para agentes.
- `docs/HANDOFF.md` — estado atual e próximo passo.
- `docs/UPSTREAM.md` — origem e sincronização do núcleo vendorizado.
- `docs/machine/ttc450-pro.json` — perfil da máquina.
