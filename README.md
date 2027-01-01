# Vazante

[English](README.en.md) | [Privacidade](PRIVACY.md) | [Mudanças](CHANGELOG.md) | [Licença](LICENSE) | [Página do produto](https://paulocodex.com/vazante)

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
- **Recuperação forense de alta precisão (HD, SSD externo, Cartão SD / USB e `PhysicalDrive`):** baseada em técnicas reais do **PhotoRec / TestDisk** e **The Sleuth Kit**, com **seletor pré-varredura de formatos** (`Geral`, `Fotos + Vídeos`, `Fotos e RAW`, `Vídeos`, `Documentos`, `JPG`, `RAW`, `MP4/MOV/MTS`), **cards modernos de unidades** (incluindo discos físicos sem partição `\\.\PhysicalDriveN` e aviso honesto para celulares/câmeras MTP), **pulo de clusters inteiros alocados no bitmap** (`exFAT`/`FAT32`/`NTFS`), **double-buffering de 16 MB**, **extração de data real EXIF em RAW e átomo `mvhd` em vídeos MP4/MOV/XAVC**, **telemetria contínua ao vivo** (`%` 2 casas, `KB/MB/GB`, `MB/s`, setor atual, decorrido e ETA), **streaming dos arquivos lidos** com **chips dinâmicos**, **filtros instantâneos por Período de datas (`De / Até` + incluir sem data), Extensão real e Tamanho mínimo** e **painel inspetor lateral** com prévia em memória — validado com benchmark SHA-256 **100% Precision / 100% Recall / 0% FP / 100% bit a bit**.
- **Desempenho e Atividade estilo Windows:** grade limpa com ícones reais, seletor **Ícones: Lista / Médio / Grande**, **menu de contexto com botão direito**, multi-seleção em processos (`Tipo`, `PID`, `CPU`, `Memória`), modo **Ao vivo**, modal de **Detalhes** com veredito de segurança, ações para **Encerrar / Encerrar árvore / Prioridade / Liberar RAM / Abrir pasta** e central de **Atividade** com ícones vetoriais por área, inspeção de lotes, exportação CSV e limpeza do histórico.
- **Configurações no topo (`Ctrl+,`):** fora do trilho lateral, ao lado do alternador de tema e idioma. Tabelas ordenáveis pelos cabeçalhos, filtros instantâneos, versão sempre visível na barra lateral e botão **Atualizar** sob demanda (GitHub Releases com conferência SHA-256).

### Telas

| Outros por tipo | Limpeza | Recuperação |
|---|---|---|
| ![Outros por tipo](docs/screenshots/outros-por-tipo.png) | ![Limpeza](docs/screenshots/limpeza.png) | ![Recuperação](docs/screenshots/recuperacao.png) |

## Limites

- A quarentena vai para outro disco interno NTFS quando há um com espaço (folga de 10%, mínimo 5 GB), e o espaço volta na hora. Sem outro disco ela fica na mesma unidade: o espaço só é liberado ao excluir o lote.
- A limpeza de cache não leva pastas com repositório git (`.git`) nem em uso; elas aparecem em **Pulados**.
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
