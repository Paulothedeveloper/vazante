---
trigger: always_on
description: "Exigir pesquisa visual verificável em redesigns solicitados, continuidade do design aprovado no dia a dia e revisão do software em execução nas tarefas de interface."
---

# Pesquisa visual, continuidade e revisão de interfaces

Siga o `AGENTS.md` da raiz do repositório. Em projeto consolidado com design aprovado (como o Vazante), preserve o sistema visual existente (`DESIGN.md` e `Theme.xaml`) nas tarefas rotineiras e ajustes pontuais, verificando a tela afetada.

Quando o usuário solicitar expressamente redesign ou nova superfície visual relevante, use a skill `redesign-com-referencias`: abra o produto atual e consulte referências visuais aplicáveis, registrando URLs abertas, decisões observadas e aplicação proposta (relatando eventuais bloqueios).

Durante a implementação, valide o resultado no app em execução (em ambiente autorizado/sandbox) e nos testes visuais automatizados, corrigindo problemas encontrados antes de concluir.

Para criar ou alterar logo e ícones de marca, apresente prévia escrita e aguarde aprovação explícita antes de gerar ou editar os ativos. Continue, nesse intervalo, com pesquisa, inventário e diagnóstico que independam da aprovação.
