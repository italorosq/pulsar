# Pulsar

Sender CNC para placas de circuito em GRBL: abre o G-code de isolamento/furação/contorno
(FlatCAM ou outro), sonda a superfície com mapa de altura, aplica o nivelamento só no corte,
re-fresca por área e executa o job — com spindle e troca de ferramenta guiadas.

- **Máquina alvo:** TwoTrees TTC450 Pro (GRBL 32-bit / ESP32, CH340, 115200).
- **Interface:** WPF (Windows), em português.
- **Escopo v1:** placas de uma face, job supervisionado. Dupla-face, máscara e copper clearing ficam para depois.
- **Base de controle:** núcleo de comunicação embarcado em `src/coppercli.Core`.

## O que já faz

- **Pré-processamento de segurança:** arquivo cru sanitizado antes do parse (`X.5` vira `X0.5`,
  deslocamento com Z≥0 vira `G0`, `G91`/`G18`/`M98` recusam o arquivo com linha e motivo).
- **Probe:** grade configurável com resumo antes de sondar, parada real no meio, Z do contato,
  `G10 L20` para o job cortar na profundidade medida; mapa salvável/carregável (`.pgrid`).
- **Nivelamento:** mapa aplicado **só ao corte** — travel nunca desce, `G0` nunca fica abaixo de zero.
- **Re-fresagem por área:** repete só os cortes dentro do retângulo escolhido, com o mesmo pré-voo.
- **Spindle e M6:** RPM/liga/desliga na tela, liga no início e desliga no fim; o M6 pausa o job com
  banner, exige zero de Z novo e retoma do ponto exato.
- **Visual:** placa e grade do tamanho do arquivo, mapa 3D colorido por altura, vista Iso/Topo/Frente,
  exagero de Z.

Estado detalhado e pendências: `docs/HANDOFF.md`.

## Build

Para iniciar o app sem procurar o `.exe` dentro de `bin`:

```powershell
.\scripts\start-app.ps1
.\scripts\start-app.ps1 -File .\meu-job.nc -Page probe
.\scripts\start-app.ps1 -Pgrid .\meu-mapa.pgrid -Page probe
```

Para testar sem a CNC conectada, abra o app, vá em **Conectar** e clique em **Simular CNC
(teste)**. Depois use o fluxo normal: **Homing → Origem (zerar X/Y/Z) → Probe → Aplicar mapa →
Fresar**. O simulador atualiza DRO, posição, grade de probe e progresso do G-code, mas nunca envia
movimentos para uma porta serial. A superfície simulada tem uma pequena variação de Z para tornar
o mapa visível no viewport.

O fluxo seguro é sempre: **Conectar → Abrir G-code → Homing → Origem (zerar X/Y/Z) →
Probe (sondar a grade) → Aplicar mapa → Fresar**. O botão de sondagem permanece bloqueado até
o arquivo estar carregado, a máquina estar parada e homed, e os três zeros de trabalho estarem
confirmados. Sondar mede a superfície; **Aplicar** é uma etapa separada que transforma o G-code
de corte. Salvar/carregar `.pgrid` apenas preserva a medição — não aplica o mapa automaticamente.
Na tela Probe, **Profundidade máx. do probe** é apenas o quanto a sonda pode descer para
encontrar a placa; ela não altera a profundidade do corte. O botão **Ajustar área ao G-code**
remove a margem e enquadra a grade de 25 pontos (5 × 5, por padrão) nos limites de corte do `.nc`.

Esse fluxo mantém a separação importante entre medir o mapa, aplicar o nivelamento e executar o
arquivo, com gates de segurança, recuperação de sessão e parâmetros explícitos de área, clearance,
profundidade e interpolação.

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
- `docs/UPSTREAM.md` — origem e sincronização do núcleo vendorizado.
- `docs/machine/ttc450-pro.json` — perfil da máquina.
- `scripts/start-app.ps1` — inicialização do app com arquivo, mapa e etapa opcionais.
