# Pulsar

CAM e sender para placas de circuito em GRBL: dos Gerbers à placa fresada, ou só uma das metades
(enviar um G-code pronto, ou gerar o G-code sem máquina).

- **Máquina alvo:** TwoTrees TTC450 Pro (GRBL 32-bit / ESP32, CH340, 115200). Spindle manual.
- **Interface:** WPF (Windows), em português.
- **Guia de uso:** [docs/guia/Pulsar-guia.pdf](docs/guia/Pulsar-guia.pdf).
- **Estado e pendências:** `docs/HANDOFF.md`. Ainda não validado na máquina real.

## Build

Para iniciar o app sem procurar o `.exe` dentro de `bin`:

```powershell
.\scripts\start-app.ps1
.\scripts\start-app.ps1 -File .\meu-job.nc -Page probe
.\scripts\start-app.ps1 -Pgrid .\meu-mapa.pgrid -Page probe
```

Para testar sem a CNC, use **Simular CNC (teste)** na tela Máquina. O funcionamento está no guia.

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
```

Requer .NET SDK 10 (pinado em `global.json`). Executável distribuível:

```powershell
dotnet publish src/Pulsar.App/Pulsar.App.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -o artifacts/publish/win-x64
```

## Documentação

- `AGENTS.md` — invariantes e regras para agentes.
- `docs/HANDOFF.md` — estado atual e próximo passo.
- `LICENSE` — todos os direitos reservados; `THIRD_PARTY_NOTICES.md` — avisos de terceiros.
- `docs/machine/ttc450-pro.json` — perfil da máquina.
- `scripts/start-app.ps1` — inicialização do app com arquivo, mapa e etapa opcionais.
