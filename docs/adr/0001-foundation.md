# ADR 0001 — Fundação do Pulsar

- **Data:** 2026-10-26
- **Estado:** aceito

## Contexto

O fluxo atual é KiCad → FlatCAM → coppercli. São duas ferramentas, exportação manual,
dupla-face artesanal e nenhuma validação do G-code antes da máquina. A parte difícil de
controlar a máquina com segurança já existe e está testada no `coppercli.Core`.

## Decisão

1. **Projeto novo** em `C:\Users\italo\source\repos\pulsar`, não um fork.
2. **`coppercli.Core` vendorizado** em `src/coppercli.Core`, commit `609e8ee`, sem edições.
   O app TUI/web do upstream não faz parte do Pulsar.
3. **WPF** (`net10.0-windows`) com HelixToolkit para 3D, WPF-UI para tema e
   CommunityToolkit.Mvvm para MVVM.
4. **Pulsar.Core** (`net8.0`) concentra o CAM: geometria (Clipper2), Gerber, Excellon,
   planejadores, escritor/validador de G-code.
5. **Pulsar.Cli** (`net10.0`) executa o CAM headless, para testes e automação.
6. **Escopo v1 single-sided.** Dupla-face, máscara e copper clearing fora.

## Consequências

- Ganhamos anos de decisões de segurança do core (probe, tool change, door, alarm, retomada)
  sem reescrevê-las.
- O Pulsar não fica preso ao TUI nem ao servidor web do upstream.
- Sincronização com o upstream é manual e explícita (`scripts/sync-upstream.ps1`).
- O app depende de WPF: Windows apenas. O CLI continua portátil.
