---
name: validar-desenvolvimento
description: "Investigar, implementar e verificar mudanças em software, apps e sites. Usar para bugs, funcionalidades novas, integrações, refatorações e regressões que precisam de confirmação no fluxo real."
---

# Validar desenvolvimento

## Entender a tarefa e o estado inicial

- Leia as instruções do projeto e descubra os comandos existentes para executar e verificar o código. Identifique alterações locais do usuário e preserve-as.
- Defina o resultado observável esperado. Em bug, tente reproduzir em ambiente autorizado com dados de teste e capture o sintoma. Se não reproduzir, registre o que tentou, compare com os relatos e trate o diagnóstico como hipótese até obter evidência.
- Siga o fluxo a partir da entrada real até a resposta ou gravação. Para um botão de salvar, examine evento, validação, chamada, persistência e leitura posterior conforme a arquitetura. Use logs ou respostas disponíveis para localizar a causa.

## Implementar com foco no comportamento

- Corrija a causa quando identificada. Reutilize os componentes, contratos e serviços do projeto. Preserve o comportamento de outros consumidores e os dados existentes.
- Cubra caminhos de erro, permissões, dados antigos e falhas parciais quando a alteração os afetar. Use fixtures, conta de teste ou serviços simulados quando a operação real puder afetar dados, publicar, cobrar ou enviar mensagens.
- Acrescente teste de regressão apenas quando exigido ou quando ele cobrir uma falha concreta que os testes atuais deixam passar.

## Executar verificações e fechar o ciclo

- Rode os checks existentes relevantes. Prefira um teste focado primeiro. Execute checks mais amplos quando a mudança atravessar módulos, estado compartilhado ou áreas de maior impacto.
- Para interface, use o preview, navegador ou simulador e execute o fluxo alterado. Para API, use testes de integração ou chamadas em ambiente de teste. Para persistência, confirme gravar, recarregar e ler. Para mudanças visuais amplas, use também redesign-com-referencias quando disponível.
- Se uma verificação falhar por causa da alteração, corrija e repita. Se a causa for externa ou anterior, identifique o bloqueio, tente uma alternativa viável e informe o que ela cobre. Quando o ambiente permitir somente revisão estática, declare esse limite.
- Na entrega, registre a causa confirmada ou hipótese, os arquivos ou fluxos afetados, o que foi executado e o resultado observado. Indique separadamente o que ficou pendente. Diferencie compilação, testes automatizados e verificação do comportamento em execução.
