# AGENTS.md — Instruções únicas do projeto Vazante

Este `AGENTS.md` reúne as regras específicas do **Vazante** e as regras permanentes de continuidade, pesquisa visual, verificação de mudanças e passagem de trabalho entre agentes (Claude, Antigravity, Codex, Hermes Desktop).

## Projeto e regras específicas do Vazante
- **Stack:** WPF `.NET 8` (`net8.0-windows`). Motor em `src/Vazante.Core`, interface em `src/Vazante.App`, testes em `tests/Vazante.Tests` e `tests/Vazante.UiTests`. Design em `DESIGN.md`, produto em `PRODUCT.md`.
- **Segurança de testes:** Nunca testar em dado real: use `VAZANTE_SANDBOX` ou os projetos de teste. Nunca elevar (`--recuperacao` / UAC) em teste.
- **Proteções do motor:** Não afrouxar nenhuma proteção do motor (diário antes de mover, quarentena, identidade de arquivo, instância elevada executa apenas Recuperação).
- **Textos e idiomas:** Todo texto visível nos 5 idiomas (`src/Vazante.App/Strings.cs`: `pt-BR`, `en`, `es`, `fr`, `de`), sem travessão (`—`/`–`) e sem emoji. Plural: `{0|singular|plural}`.
- **Interface e tokens:** Fonte mínima `16` (nunca menor que `15`); cores, ícones vetoriais e estilos somente via `src/Vazante.App/Theme.xaml`. Contraste mínimo `4,5:1`. Alvos interativos `>= 32px` (padrão `40px`), todos alcançáveis por teclado e com `AutomationProperties.Name`.
- **Versão:** Definida somente em `src/Vazante.App/Vazante.App.csproj`.
- **Fechamento de demanda:**
  1. `dotnet build Vazante.sln -warnaserror` (0 avisos, 0 erros).
  2. `dotnet run --project tests/Vazante.Tests/Vazante.Tests.csproj --no-build` e `dotnet run --project tests/Vazante.UiTests/Vazante.UiTests.csproj --no-build` com 0 falhas; olhar os prints em `artifacts/telas/`.
  3. Atualizar `DESIGN.md` (se mudou UI), `README.md`, `CHANGELOG.md` e o vault do projeto.
  4. Commit local. Push, publicação e instalação só com OK explícito do dono.

---

## 1. Confirmar a base antes de editar
- Leia a tarefa atual, este `AGENTS.md`, os registros de aprovação, o histórico recente e o diff local (`git status`, branch, alterações staged/unstaged e arquivos não rastreados relevantes).
- Localize os arquivos, componentes, rotas, contratos e testes ligados à tarefa. Preserve a implementação e as correções já aceitas, independentemente de qual ferramenta ou agente as fez.
- Dê precedência à aprovação explícita do usuário e à versão indicada. Em projeto consolidado, continuar sobre o trabalho aprovado é o padrão.
- Preserve o trabalho local de outras pessoas e agentes. Evite resets, rollbacks ou regenerações destrutivas para obter base limpa; corrija apenas o trecho necessário em caso de regressão.

## 2. Retomar pelo Obsidian (vault do projeto)
- **Caminho do vault deste projeto:** `..\02 - VAULT RELATOS (erros, acertos, o que foi feito)` (relativo à raiz do repositório). Fluxogramas de processo: `..\01 - VAULT FLUXOGRAMAS DE PROCESSO`.
- **Dossiê e fila permanente (leitura e atualização obrigatórias em toda sessão):** `..\02 - VAULT RELATOS (erros, acertos, o que foi feito)\FILA-E-DOSSIE-VAZANTE.md`. Antes de iniciar trabalho, consulte a fila; ao concluir ou encontrar bloqueio/problema, atualize status, evidências e registro de problemas.
- Leia também `Estado.md` e as 3 notas mais recentes em `00 - Memórias do Claude/`. Compare branch, commit e versão registrados com o repositório atual.
- Ao concluir trabalho relevante, crie uma nota nova em `00 - Memórias do Claude/AAAA-MM-DD - <título> - <8 hex>.md` e atualize `FILA-E-DOSSIE-VAZANTE.md` e `Estado.md` registrando branch/revisão, o que foi aprovado, o que mudou, evidências de validação, pendências e próximo passo.

## Regra obrigatória de uso de skills e agentes
Em toda tarefa de produto ou desenvolvimento no Vazante, sem esperar que o dono repita o nome das ferramentas:
1. **Antes de editar**, identifique o gatilho abaixo e leia/aplique a skill pertinente disponível no ambiente.
2. Declare em uma linha a escolha e o que ela fará.
3. Se uma skill externa do catálogo estiver indisponível ou não se aplicar à stack WPF `.NET 8`, informe o motivo e aplique o procedimento equivalente deste `AGENTS.md`.
4. Antes de concluir, registre na entrega a seção **Skills e agentes usados** com nome, ação executada e evidência real (comando, resultado, captura ou achado).

| Gatilho | Uso esperado no Vazante |
|---|---|
| Bug, falha em teste ou regressão | `validar-desenvolvimento` e `debugging-strategies` (ou Superpowers `systematic-debugging` / `verification-before-completion` se instalado). |
| Retomada de outra sessão/agente | Ler `FILA-E-DOSSIE-VAZANTE.md`, `Estado.md` e `git status`/`git diff`; concluir com verificação real. |
| Mudança em componente compartilhado ou motor | `code-review-excellence` / `fiscal-auditor-global` para revisar diff e regressões próximas. |
| Redesign autorizado ou nova superfície visual | `redesign-com-referencias` + `anti-design-ia` (e crítica visual nas capturas reais). |
| Tarefa pontual com design aprovado | Seguir `DESIGN.md` e `Theme.xaml` e validar com `Vazante.Tests` + `Vazante.UiTests`. |

## 3. Escolher o processo conforme a tarefa

| Situação | Procedimento |
|---|---|
| Projeto em andamento ou consolidado, com design aprovado | Implemente dentro dos padrões de `DESIGN.md` e `Theme.xaml`. Reutilize componentes, tokens, navegação e convenções existentes. |
| Ajuste visual pontual solicitado | Limite a alteração ao componente ou tela indicada e confira superfícies compartilhadas. |
| Projeto novo ou redesign expressamente solicitado | Pesquise referências aplicáveis e abra demos/licenças reais. Em redesign parcial, mantenha os padrões aprovados fora do escopo. |
| Pedido ambíguo sobre direção visual | Continue no padrão atual quando atender à tarefa; peça decisão somente se depender de mudar o que foi aprovado. |

Em projetos com design firmado, preserve logo, iconografia, tipografia, paleta, layout, textos, responsividade, dados, persistência, permissões e fluxos aprovados fora do escopo.

## 4. Pesquisar e desenhar quando o escopo pedir
- Estude telas reais que resolvem o mesmo fluxo; em pesquisa ampla, abra duas referências úteis e, quando houver base/template compatível com WPF .NET 8, abra a demo e verifique a licença antes de reutilizar código ou ícones.
- Registre URL aberta, tela inspecionada, decisão observada e aplicação proposta. Adapte padrões mantendo a identidade própria do Vazante.
- Para criar ou alterar logo, ícones de marca ou artes (`Theme.xaml`, `vazante.ico`, `splash.png`), apresente a composição por escrito e aguarde aprovação explícita antes de gerar ou editar os ativos.

## 5. Implementar e proteger o que já funciona
- Defina o resultado observável esperado. Em bug, reproduza em ambiente autorizado (`VAZANTE_SANDBOX`/testes), rastreie a causa da entrada à saída e diferencie causa confirmada de hipótese.
- Faça a menor mudança que resolva integralmente a tarefa. Cubra caminhos de erro, permissões, dados antigos e falhas parciais.
- Execute build, testes automatizados (motor + UI) e inspeção visual antes/depois no mesmo estado e tamanho de tela. Verifique fluxos vizinhos quando alterar componentes compartilhados.
- Revise o diff final, corrija regressões introduzidas e repita as verificações afetadas. Na entrega, diferencie build, testes automatizados e verificação do app em execução, indicando o que ficou pendente.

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
