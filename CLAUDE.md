<!-- cerebro:inicio -->
## Cérebro Global (regra raiz do Paulo, obrigatória para TODA IA em TODO trabalho de desenvolvimento)
Hub https://cerebro.paulocodex.com (MCP `cerebro`, CLI `cerebro`); substitui e inclui a regra do Fluxo Vivo:
`python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" init|feature|validar|cobertura` (sem cofre: `init`).
1. INÍCIO: `inicio_de_tarefa` (MCP) ou `cerebro inicio -d "<pedido>"`; leia lições, erros parecidos, ferramentas e o
   fluxo do projeto ANTES de mexer. Mudança que grava dado ou envolve 2+ atores: antes, processo (`.canvas`,
   `fluxo feature`, `fluxo processo`) e teste de cenário.
2. NA HORA: registre erro (sintoma, causa, correção, prova, regra), acerto e decisão (`registrar_erro|acerto|decisao` ou
   `cerebro erro|acerto|decisao`); antes de tentar de novo, `cerebro licoes <busca>`.
3. QUEM CRIA, LIMPA: registre todo temporário (worktree, clone, servidor ou processo de fundo, emulador, build de prova,
   scratch) com `cerebro temporario <tipo> <alvo>` e limpe ao terminar. Nunca apague direto: `cerebro limpeza --aplicar`
   (quarentena restaurável do guardião); após rodada intensiva ou release, `cerebro limpeza`.
4. FIM: atualize os fluxos, rode o portão (`fluxo validar`, `fluxo cobertura`, `fluxo processo validar`,
   `fluxo impacto --desde <base>`) e `fim_de_tarefa` ou `cerebro fim --resumo --testes`: sem APROVADO não está pronto.
5. COMMIT com trailer `Cerebro: <id>` (o hook global põe) e push; o CI `cerebro-portao` reprova sem trailer ou com
   portão vermelho. Sem rede o CLI enfileira e reenvia; pular só com `CEREBRO_PULAR=1` autorizado pelo Paulo.
6. CONTINUIDADE: em projeto existente manda a base aprovada pelo Paulo (design, fluxos, dados e contratos fora do escopo
   ficam); trocar de IA ou ferramenta não muda direção nem amplia escopo. TRABALHO ALHEIO: nunca reset, checkout de
   arquivo, stash, rebase com autostash ou regeneração para "limpar a base"; preserve o que outros deixaram (staged,
   unstaged, não rastreado) e corrija só o que você quebrou. RETOMADA: ao assumir trabalho de outra IA ou sessão, leia a
   nota de continuidade do cofre e o diff local antes de mexer; ao sair, deixe a passagem (branch/commit, mudanças,
   testes, pendências, próximo passo). SKILLS COM EVIDÊNCIA: antes de editar, diga em uma linha a skill e para quê; na
   entrega, liste as usadas com evidência (comando e resultado, print); ler ou instalar não conta. MARCA: logo, ícone de
   marca e arte só após proposta escrita aprovada pelo Paulo; siga com o resto enquanto espera.
<!-- cerebro:fim -->
