<!-- cerebro:inicio -->
## Cérebro Global (regra raiz do Paulo, obrigatória para TODA IA em TODO trabalho de desenvolvimento)
Hub: https://cerebro.paulocodex.com, MCP `cerebro`, CLI `cerebro`. Substitui e inclui a regra do Fluxo Vivo.
1. INÍCIO: chame `inicio_de_tarefa` (MCP `cerebro`) ou `cerebro inicio -d "<pedido>"` e leia lições, erros parecidos,
   ferramentas recomendadas e o fluxo do projeto ANTES de mexer.
2. ANTES de mudar funcionalidade que grave dado ou envolva mais de um ator: crie/atualize o processo (fluxo `.canvas`,
   `fluxo feature`, `fluxo processo`) e o teste de cenário.
3. NA HORA em que acontecem, registre erro (sintoma, causa, correção, prova, regra), acerto e decisão
   (`registrar_erro|acerto|decisao` ou `cerebro erro|acerto|decisao`). Antes de tentar de novo: `cerebro licoes <busca>`.
4. QUEM CRIA, LIMPA: registre todo temporário que criar (worktree, clone, servidor ou processo em segundo plano,
   emulador, pasta de build de prova, scratch) com `cerebro temporario <tipo> <alvo>`. Ao terminar, limpe. Nunca apague
   direto: `cerebro limpeza --aplicar` move para a quarentena do guardião (restaurável). Depois de rodada intensiva ou
   build de release: `cerebro limpeza` (relatório).
5. FIM: atualize os fluxos, rode o portão (`fluxo validar`, `fluxo cobertura`, `fluxo processo validar`,
   `fluxo impacto --desde <base>`) e chame `fim_de_tarefa` ou `cerebro fim --resumo "..." --testes "..."`.
   Sem APROVADO a tarefa não está pronta.
6. COMMIT com trailer `Cerebro: <id do registro>` (o hook global põe sozinho quando há registro) e push. O CI
   `cerebro-portao` reprova push sem trailer ou com portão vermelho.
7. Sem rede o CLI guarda na fila e reenvia: não é motivo para pular. Pular só com `CEREBRO_PULAR=1` autorizado pelo
   Paulo (fica registrado). Fluxo Vivo: `python "D:/Projetos do Claude/_FERRAMENTAS/fluxo-vivo/fluxo.py" init|feature|validar|cobertura` (sem cofre: `init`).
<!-- cerebro:fim -->
