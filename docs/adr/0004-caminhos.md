# ADR 0004 — Três caminhos e mapa opcional no envio

Data: 2026-12-12 · Status: aceito

## Contexto
O Pulsar precisa servir como CAM e como sender, juntos ou separados, como o UGS para quem já tem o
G-code.

## Decisão
- A tela inicial escolhe o caminho: **PCB**, **Só enviar** ou **Só gerar**.
- No caminho "Só enviar", job sem mapa de altura vira **confirmação explícita**, não bloqueio.
  Homing, zero de trabalho, limites e sanitização continuam obrigatórios. Nos outros caminhos o mapa
  continua exigido.
- Um mapa salvo corrige um G-code sem máquina (`OfflineLeveling`); o `.pmap` guarda o zero X/Y
  usado na medição.
- Há envio de comando manual, bloqueado durante job; comando que muda o zero invalida zero e mapa.

## Consequências
A profundidade pode variar num job sem mapa; o operador assume ao confirmar. O arquivo corrigido
fora do app só vale com o Z zerado no ponto de referência e a placa no mesmo lugar.
