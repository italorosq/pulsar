# Placas de duas faces

Esta branch adiciona a preparação segura de faces superior e inferior sem alterar a `main`.

## Fluxo

1. Abra o G-code da face.
2. Em **Duas faces**, selecione `Top` ou `Bottom`.
3. Para `Bottom`, vire a placa contra os mesmos batentes e confirme **placa virada**.
4. Informe as coordenadas esperadas dos dois fiduciais.
5. Faça jog até cada fiducial e informe as coordenadas medidas.
6. Calcule o alinhamento e confirme que o erro máximo está dentro da tolerância.
7. Sondere e aplique o mapa da face atual.
8. Execute somente depois do preflight da face.

## Segurança

- A face inferior exige confirmação explícita da virada.
- Dois fiduciais calculam translação, rotação e espelhamento.
- A tolerância inicial é 0,10 mm e pode ser reduzida para trabalhos finos.
- O preflight rejeita mapa incompleto/não aplicado e bounds transformados fora da máquina.
- Cada face tem estado e mapa independentes.

## Núcleo

- `BoardTransform`: espelhamento, rotação, translação e bounds transformados.
- `FiducialAlignment`: erro por fiducial e erro máximo.
- `BoardGCodeTransform`: transformação de movimentos XY absolutos.
- `DoubleSidedPreflight`: gates adicionais para face e alinhamento.

Arcos com centros `I/J` devem ser convertidos para segmentos lineares antes da transformação.
Isso evita alterar silenciosamente o sentido ou o centro de um arco ao espelhar a face.
