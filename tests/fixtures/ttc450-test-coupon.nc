(TTC450 PRO - CUPOM DE TESTE / CALIBRACAO)
(GRBL 1.1 - G21 mm G90 absoluto G17 plano XY)
(ORIGEM: canto inferior esquerdo do blank, Z0 = bit tocando o cobre)
(------------------------------------------------)
(PARTE A: quadrado 100mm - spindle OFF)
(Objetivo: medir deslocamento real -> corrigir $100/$101)
(Procedimento: bit RASPANDO levemente o cobre, spindle desligado)
G21
G90
G17
G0 Z5
G0 X0 Y0
G1 Z0 F100
G1 X100 F400
G1 Y100 F400
G1 X0 F400
G1 Y0 F400
G0 Z5
M0 (PARTE A CONCLUIDA - meca os 4 lados com paquimetro)
(------------------------------------------------)
(PARTE B: largura de traco vs profundidade - V-bit 0.1mm 30 graus)
(S10000 = PWM max de fabrica ($30=10000). Ajuste ao RPM real medido)
M3 S10000
G4 P2
G0 X10 Y20 Z5
G1 Z-0.05 F60
G1 X35 F300
G0 Z2
G0 Y30
G1 Z-0.10 F60
G1 X35 F300
G0 Z2
G0 Y40
G1 Z-0.15 F60
G1 X35 F300
G0 Z5
M5
M0 (PARTE B CONCLUIDA - largura esperada: ~0.13 / 0.15 / 0.18mm)
(------------------------------------------------)
(PARTE C: 2 furos de alinhamento p/ flip - eixo de espelho Y em X=120)
(Requer broca/endmill 3.0mm. Furos Ø3.1 = pinos do fixture 06)
(Ajuste Z-4 a espessura real: placa 1.6 + 2mm no sacrificial)
M0 (TROQUE PARA BROCA/ENDMILL 3.0mm)
M3 S10000
G4 P2
G0 X110 Y50 Z5
G1 Z-1 F60
G0 Z1
G1 Z-2 F60
G0 Z1
G1 Z-3 F60
G0 Z1
G1 Z-4 F60
G0 Z5
G0 X130 Y50
G1 Z-1 F60
G0 Z1
G1 Z-2 F60
G0 Z1
G1 Z-3 F60
G0 Z1
G1 Z-4 F60
G0 Z5
G0 X0 Y0
M5
(FIM - teste o flip: gire a placa 180 no eixo vertical em X=120)
(e encoste nos pinos - ver 06_fixture_flip.md)
