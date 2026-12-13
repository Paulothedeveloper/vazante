<!-- fluxo-vivo:inicio -->
## Fluxo Vivo (regra do Paulo, obrigatória)
Projeto: **ALVA**.
Fonte da verdade dos fluxogramas: https://fluxo.paulocodex.com e o MCP `fluxo-vivo`. Não existe trabalho sem fluxograma real.

1. ANTES de criar ou mudar qualquer feature (tela, rota, função, comando, rotina, tabela), abra o fluxo dela (MCP `fluxo-vivo` ou https://fluxo.paulocodex.com; no disco: `02 - VAULT - FLUXOGRAMA/06 - Mapas/`).
2. Projeto sem cofre começa com `python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" init . --nome "<Projeto>" --repo .` (os mapas ficam DENTRO do repositório).
3. Feature nova sem fluxo: `python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" feature "<nome>"` cria o fluxo já com os itens do código; complete os PREENCHER lendo o código.
4. NA MESMA SESSÃO da mudança: atualize o fluxo da feature (Entrada, Passos, Saída, Exceções, Furos, com `arquivo:linha`), rode `python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" validar` (tem de dar 0) e `python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" cobertura` (100% ou falta justificada em `fluxo.json > justificadas`).
5. Não entregue com falta sem justificativa. Furo achado vai para `FUROS.md`; nunca esconda.
6. Faça commit e push para o GitHub: o servidor recalcula pelo webhook. Sem push, a central não vê a mudança.
<!-- fluxo-vivo:fim -->
