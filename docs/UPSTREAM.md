# Upstream — coppercli

`src/coppercli.Core` is a vendored copy of the `coppercli.Core` project from
[thomergil/coppercli](https://github.com/thomergil/coppercli).

| Campo | Valor |
|---|---|
| Origem local | `C:\Users\italo\OneDrive\Área de Trabalho\coppercli` |
| Commit | `609e8ee` |
| Data da cópia | 2026-10-26 |
| Licença | MIT (ver `src/coppercli.Core/LICENSE`) |
| Target | `net8.0` (referenciado pelo app `net10.0-windows`) |

## Regras

- **Não editar** os arquivos vendorizados. Correções vêm do upstream.
- Se uma alteração local for inevitável, registre em `docs/adr/` e isole em um arquivo
  marcado com `// PULSAR PATCH`.
- O script `scripts/sync-upstream.ps1` recopia o Core de um clone atualizado e mostra o diff.

## O que foi copiado

Apenas `coppercli.Core/` (código, recursos CSV e licença). O app TUI, o web server e os
menus do upstream **não** fazem parte do Pulsar.
