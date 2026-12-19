# Vazante

[English](README.en.md) | [Privacidade](PRIVACY.md) | [Mudanças](CHANGELOG.md) | [Licença](LICENSE)

Utilitário Windows (WPF, .NET 8) para ver e liberar espaço em disco, em pt-BR, inglês, espanhol, francês e alemão.

![Visão geral do Vazante](docs/screenshots/visao-geral.png)

## O que faz

- Visão geral: mapa de blocos contíguo da unidade por categoria (com linhas d'água no espaço livre), barra de capacidade e dock inferior com o que dá para liberar.
- **Novo Branding 4.0 (*Array de Discos*) + Configurações e 5 Temas oficiais** (*Obsidiana Cobalto*, *Claro Técnico*, *Oceano Esmeralda*, *Papel Editorial*, *Ardósia Grafite*, todos em contraste WCAG AA), nova logo geométrica de 3 HDs empilhados (`vazante.ico` 16–256 px + `splash.png`), idioma, tamanho padrão de ícones, arquivos ocultos, confirmação de lixeira e atualizações sob demanda (`Ctrl+,`).
- Armazenamento e **Seletor de Pastas estilo Windows Explorer:** navegação com Voltar, Avançar, Subir, **Acesso rápido** (Área de Trabalho, Downloads, Documentos, Imagens, Vídeos), **Este Computador** com ícones de HD e espaço livre, caminho clicável/editável com **Copiar caminho**, **Nova pasta**, arquivos soltos dentro de cada pasta e **menu de contexto com botão direito** (Mover, Renomear `F2`, Apagar na Lixeira `Delete`, Abrir `/select` e Detalhes), seletor **Ícones: Lista / Médio / Grande**, coluna ordenável **Importância** e modal **Posso apagar?**.
- **Limpeza Inteligente + Versões e antigos:** auto-descoberta de lixo seguro em 5 categorias (**Navegadores e sites** incluindo Service Worker CacheStorage, **Apps e softwares** Electron/Adobe/Spotify/Teams/Office/JetBrains, **Jogos e GPU**, **Sistema e logs** e **Ferramentas Dev**), com **Inspetor de arquivos**, mais a aba **Versões e antigos** para localizar **projetos duplicados e backups criados por IA** (por nome ou identidade interna `package.json`/`.sln`/`.csproj`/`Cargo.toml`), **instaladores antigos duplicados**, **builds inativos** (`node_modules`, `bin`, `obj`, `target`, `.next`, `.venv`) e **arquivos pesados desatualizados**, com modal **Comparar** (mostrando a versão recente mantida intacta) e envio seguro para a quarentena reversível.
- Organizar: move arquivos soltos para subpastas por tipo no idioma atual (reaproveitando pastas existentes), com desfazer.
- Programas: exibe o ícone real de cada aplicativo com seletor **Ícones: Lista / Médio / Grande**, barra de caminho com **Copiar caminho** e **Abrir pasta**, menu de contexto, modal **Detalhes**, filtros, desinstalador oficial e varredura profunda de sobras com detecção de pacotes protegidos do Windows/Edge, processos em uso e **elevação UAC sob demanda** para `Program Files` e `HKLM`.
- Lixeira: restaura ou apaga somente os itens listados.
- **Recuperação forense completa (HD, SSD e Cartão SD / USB):** tela moderna com **cards de unidades** (destaque para cartões SD/USB com ícone, barra de capacidade, `exFAT`/`FAT32`/`FAT`/`NTFS`/`RAW` e seleção de modo antes de varrer), progresso determinado com **Parar e ver achados**, motor somente leitura para **NTFS** (`$ATTRIBUTE_LIST` + detecção TRIM), **exFAT** e **FAT32** (incluindo pastas apagadas e entradas de câmeras Sony/Canon `0x05+0xC0/0xC1`), **unidades `RAW` / formatadas** (`$MFT` Remnants + *File Carving* 512 B acelerado em janela RAM com offset real de `heapOffsetBytes`/`dataStartBytes`, JPEG com data EXIF, MP4/MOV/XAVC/CR3 até 8 GB, RAW de câmeras, PSD/PSB, OGG, WMV e OLE2 DOC/XLS/PPT/MSG/MSI) e **Cópias de Sombra (VSS)**, com **Varredura completa unificada**, **validação estrutural de integridade**, **galeria de miniaturas em memória**, prévia universal (imagem, texto e Hex Dump) e recuperação preservando pastas ou agrupada por tipo.
- **Desempenho e Atividade estilo Windows:** grade limpa com ícones reais, seletor **Ícones: Lista / Médio / Grande**, **menu de contexto com botão direito**, multi-seleção em processos (`Tipo`, `PID`, `CPU`, `Memória`), modo **Ao vivo**, modal de **Detalhes** com veredito de segurança, ações para **Encerrar / Encerrar árvore / Prioridade / Liberar RAM / Abrir pasta** e central de **Atividade** com ícones vetoriais por área, inspeção de lotes, exportação CSV e limpeza do histórico.
- **Configurações no topo (`Ctrl+,`):** fora do trilho lateral, ao lado do alternador de tema e idioma. Tabelas ordenáveis pelos cabeçalhos, filtros instantâneos, versão sempre visível na barra lateral e botão **Atualizar** sob demanda (GitHub Releases com conferência SHA-256).

### Telas

| Outros por tipo | Limpeza | Recuperação |
|---|---|---|
| ![Outros por tipo](docs/screenshots/outros-por-tipo.png) | ![Limpeza](docs/screenshots/limpeza.png) | ![Recuperação](docs/screenshots/recuperacao.png) |

## Limites

- A quarentena fica na mesma unidade: o espaço só é liberado ao excluir o lote.
- Recuperação exige administrador, lê NTFS, exFAT, FAT32, volumes RAW/formatados e Cópias de Sombra (VSS) somente em modo leitura e grava somente em outra unidade. Em formatação rápida (cartões SD, pen drives, HDs/SSDs sem TRIM) a recuperação é alta; em formatação completa ou SSD onde o TRIM zerou os blocos fisicamente, nenhum software recupera (o Vazante avisa quando >= 98% dos setores estão zerados).
- A janela elevada só faz Recuperação.
- Cada operação pode ser cancelada entre itens; o que já foi feito permanece feito.

## Compilar

Requer Windows e o SDK do .NET 8. Na raiz do repositório:

```
dotnet build Vazante.sln -warnaserror
```

## Testar

```
tests\Vazante.Tests\bin\Debug\net8.0-windows\Vazante.Tests.exe
tests\Vazante.UiTests\bin\Debug\net8.0-windows\Vazante.UiTests.exe
```

Os testes usam pastas temporárias e dados falsos. O teste de interface abre janelas, mede o layout e grava capturas em `artifacts\telas`.

Para abrir o app sem tocar em nada real, defina `VAZANTE_SANDBOX` com uma pasta: caches, quarentena, diários, lixeira e organização ficam dentro dela, e desinstalar e elevar ficam desligados.

## Instalar

Requer o .NET 8 Desktop Runtime.

```
dotnet publish src\Vazante.App -c Release -o artifacts\publish
artifacts\publish\Vazante.exe --install
```

Abre a janela de instalação; para instalar sem janela, acrescente `--silent` (vale também para `--uninstall`). A instalação é por usuário, sem administrador, em `%LOCALAPPDATA%\Programs\Vazante`, com atalho no menu Iniciar. Instalar por cima de uma versão mais nova é recusado, e com o app aberto nada é alterado (código 3). Para remover, feche o app e a Recuperação e use "Aplicativos instalados" do Windows (ou `Vazante.exe --uninstall`). A quarentena nunca é apagada; os dados do app só saem se você marcar a opção na janela de desinstalar (ver [PRIVACY.md](PRIVACY.md)).

## Risco aceito: elevação a partir de pasta do usuário

Como a instalação é por usuário, a pasta do programa pode ser alterada sem administrador. Um software malicioso já em execução na sua conta poderia trocar uma DLL e ganhar privilégio quando você aprovar o aviso do Windows para a Recuperação. Antes de elevar, o Vazante avisa quando está numa pasta assim. Quem não aceitar esse risco deve copiar o programa para uma pasta que só administradores alteram e abrir de lá.

## Contato

contato@paulocodex.com. Todos os direitos reservados.
