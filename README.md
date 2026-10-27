# Pulsar

Fresagem de PCB em CNC GRBL, do Gerber ao G-code, em um lugar sÃ³.

Pulsar pega a saÃ­da do KiCad (Gerber + Excellon), gera isolamento, furaÃ§Ã£o e contorno,
mostra a placa em 3D, sonda a superfÃ­cie e executa o job na mÃ¡quina â€” sem FlatCAM.

- **MÃ¡quina alvo:** TwoTrees TTC450 Pro (GRBL 32-bit / ESP32, CH340, 115200).
- **Interface:** WPF (Windows), em portuguÃªs.
- **Escopo v1:** placas de uma face. Dupla-face, mÃ¡scara e copper clearing ficam para depois.
- **Base de controle:** [`coppercli.Core`](https://github.com/thomergil/coppercli) vendorizado
  (commit `609e8ee`, MIT) â€” ver `docs/UPSTREAM.md`.

## Estado

Fases 0 e 1 concluÃ­das: soluÃ§Ã£o, nÃºcleo de mÃ¡quina vendorizado, importaÃ§Ã£o Gerber/Excellon,
classificaÃ§Ã£o de camadas e projeto `.pulsar`. 619 testes verdes. PrÃ³xima: CAM e G-code.

## Build

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
```

Requer .NET SDK 10 (pinado em `global.json`).

## DocumentaÃ§Ã£o

- `AGENTS.md` â€” invariantes e regras para agentes.
- `docs/HANDOFF.md` â€” estado atual e prÃ³ximo passo.
- `docs/UPSTREAM.md` â€” origem e sincronizaÃ§Ã£o do nÃºcleo vendorizado.
- `docs/machine/ttc450-pro.json` â€” perfil da mÃ¡quina.


