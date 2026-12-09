---
name: redesign-com-referencias
description: "Pesquisar interfaces reais e templates antes de criar ou redesenhar software. Usar para frontend, dashboards, aplicativos, editores, auditoria visual, redesign integral, logo e iconografia. Validar o produto em execução e corrigir problemas antes da entrega."
---

# Redesign com referências

## 1. Abrir o produto e delimitar o trabalho

- Ler as instruções do repositório, identificar stack, componentes compartilhados e comandos de execução. Preservar alterações já feitas pelo usuário.
- Em app existente, iniciar o ambiente de desenvolvimento e abrir o produto no navegador ou interface nativa. Inventariar rotas, estados, superfícies de marca e fluxos dentro do escopo. Capturar o antes para as telas representativas.
- Identificar a tarefa principal de cada família de telas e os dados necessários para executá-la. Quando houver editor, abrir um item de teste, editar, salvar e reabrir em ambiente de desenvolvimento. Registrar o que foi possível reproduzir.

## 2. Pesquisar e escolher

- Abrir duas referências reais para as tarefas principais e, para redesign amplo, pelo menos uma demo de template que faça sentido para a stack, acompanhada do repositório ou página de licença. Em mudanças menores, reduzir a pesquisa conforme o escopo e reutilizar referências já verificadas.
- Procurar por tarefa e tipo de tela. Exemplos: "media approval queue filters", "CRM record detail drawer", "timeline editor inspector". Em cada fonte, registrar link, tela ou fluxo inspecionado, decisão observada e aplicação proposta. Um resultado de busca ou URL sozinho não comprova inspeção.
- Usar Mobbin MCP quando configurado. Como alternativas, abrir Mobbin, SaaSFrame, demos públicas e referências fornecidas pelo usuário. Se houver bloqueio, tentar outra fonte e declarar a limitação. Usar screenshots autorizadas quando o preview ou as referências não puderem ser abertos diretamente.
- Escolher um template somente se combinar com a interação, a stack e a licença. Aproveitar padrões de layout de produtos proprietários para criar uma identidade própria. Adaptar código, marca ou ativos de terceiros apenas com licença ou autorização adequada.

## 3. Aplicar ao produto

- Definir hierarquia, ações primárias, densidade por tipo de tela, navegação, tipografia e tokens. Ligar cada decisão ao fluxo do produto. Usar conteúdo útil e representativo.
- Aplicar primeiro numa tela representativa e validar renderizada. Expandir pelos componentes compartilhados e pelas rotas inventariadas. Conferir regressões em telas que compartilham componentes.
- Para logo ou ícones de marca, apresentar prévia escrita com conceito, composição e alterações. Aguardar aprovação explícita antes de gerar ou alterar esses ativos. Após aprovação, verificar leitura em tamanhos pequenos e aplicação em favicon, ícone do app, login e demais superfícies existentes. Para ícones de interface, preferir a família já adotada ou padronizar uma família licenciada. Conferir rótulos acessíveis e consistência das ações.
- Preservar comportamento existente, dados e contratos do backend, salvo mudança solicitada.

## 4. Revisar, corrigir e repetir

- Abrir as telas implementadas. Conferir navegação, estados vazios, erro e carregamento onde existirem, além de tamanhos de tela suportados, contraste e teclado. Repetir os fluxos principais. Em editores, testar também reabertura e persistência da edição.
- Rodar Impeccable em modo de crítica quando disponível. Em projetos web, usar Web Design Guidelines se instalada para complementar acessibilidade e interação. Se estiverem indisponíveis, fazer a revisão diretamente nas telas renderizadas com os mesmos critérios.
- Revisar o diff, executar os checks existentes, corrigir problemas e repetir as verificações afetadas. Para dúvidas de aparência, decidir com base no preview e nas capturas.
- Relatar referências efetivamente abertas, telas implementadas, capturas comparáveis de antes e depois, fluxos testados e bloqueios. Identificar explicitamente qualquer tela não verificada. Um build bem-sucedido valida a compilação. A inspeção visual e os testes de fluxo validam o redesign.
