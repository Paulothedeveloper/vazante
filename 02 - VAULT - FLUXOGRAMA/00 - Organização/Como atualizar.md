---
tipo: guia
criado: 2026-12-12
tags:
  - fluxo-vivo
---

# Como atualizar os mapas

1. `fluxo inventario` lista do código os pontos de entrada (com arquivo:linha).
2. O agente lê o código e desenha cada processo (`fluxo esqueleto "NN Nome"` cria o canvas no padrão).
3. `fluxo validar` tem de dar 0 problema. `fluxo cobertura` mostra o que o código tem e nenhum mapa desenhou.
4. Grave o hash: `git -C <repo> rev-parse --short HEAD > "06 - Mapas/.ultimo-commit-mapeado"`.
5. `fluxo html` gera o visualizador `06 - Mapas/mapa-interativo.html`.
6. Furo achado vai para [[FUROS]] (nunca corrigir código no fluxo do cérebro).

Voltar: [[Home]]
