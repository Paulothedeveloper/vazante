# Changelog

## Não lançado

- **Quarentena em outro disco:** a limpeza manda os arquivos para outro disco interno NTFS com espaço (folga de 10%, mínimo 5 GB) e libera a unidade de origem. O original só sai depois de a cópia estar gravada e identificada no diário. Sem outro disco, a confirmação e o resumo dizem que o espaço só volta ao esvaziar a quarentena e mostram o tamanho dela. Nada é apagado sozinho.
- **Limpeza de cache não leva repositório nem pasta em uso:** pasta com `.git` (pasta ou arquivo de worktree), arquivo aberto ou processo dentro fica no lugar e aparece em **Pulados**. A conferência é refeita ao confirmar.
- **Detecção de disco:** NVMe interno era lido como removível (byte errado do descritor).
- **Diários grandes:** leitura linha a linha; antes o arquivo inteiro ia para a memória.
- **Testes de regressão da camada de tela (`tests/Vazante.UiTests/Program.cs`):** quarentena abre com o lote marcado e a exclusão ligada (f6fa151), confirmação de exclusão mostra o lote em parágrafo próprio e sem estourar o diálogo (dd39b75), e o aviso de programa sem desinstalador vem antes do fabricante (6561081).

## 4.9.0 (2026-12-19)

- **Seletor pré-varredura de tipos/formatos (`CarveFilter`, `RecoveryScreen.cs`):**
  - Escolha antes de varrer entre **Geral (todos)**, **Fotos + Vídeos**, **Fotos e RAW**, **Vídeos**, **Documentos**, **Somente JPG**, **Somente RAW de câmera** e **Somente MP4 / MOV / MTS** — pula assinaturas indesejadas durante a varredura, acelerando a leitura e zerando falsos positivos fora do alvo.
- **Motor Forense de alta velocidade (`FileCarver.cs`, `FatRecovery.cs`, `Ntfs.cs`, `Recovery.cs`):**
  - **Pulo de clusters inteiros alocados no bitmap (`IVolumeParser.SkipAllocatedBytes`):** em `exFAT` (com aceleração por byte `0xFF` = 8 clusters/passo), `FAT32` e `NTFS`, pula blocos inteiros já alocados **antes mesmo de ler do disco** e avança clusters completos dentro de blocos mistos.
  - **Leitura com double-buffering em blocos de 16 MB:** prefetch assíncrono do próximo bloco de `16 MB` em paralelo enquanto a CPU analisa o bloco atual (`ChunkWindowStream` sincronizado sem race conditions).
  - **Extração de data real em fotos RAW e vídeos:** EXIF estendido para **todos** os formatos de foto e Camera RAW (`JPG`, `ARW`, `CR2`, `CR3`, `NEF`, `DNG`, `TIF`, `ORF`, `RW2`, `RAF`, `HEIC`, janela de 16 KB) + leitura do átomo **`mvhd`** (ISO/IEC 14496-12, v0/v1, época QuickTime 1904) dentro do `moov` em vídeos **`MP4` / `MOV` / `XAVC` / `M4V` / `3GP`**.
  - **Benchmark forense SHA-256 ampliado (`Vazante.Tests`):** **Precision = 100,0%**, **Recall = 100,0%**, **Falsos Positivos = 0,0%**, **SHA-256 = 100,0% (8/8 idênticos)**, **46,1 MB/s**, validando ainda data `mvhd` em Sony XAVC, data EXIF em Sony ARW, `CarveFilter` e `SkipAllocatedBytes`.
- **Telemetria contínua ao vivo e filtros instantâneos nos arquivos lidos (`RecoveryScreen.cs`, `Strings.cs`):**
  - Barra de leitura ao vivo atualizada a cada `~100 ms` com **% em 2 casas decimais**, **KB / MB / GB lidos e total**, **velocidade ao vivo (`KB/s`, `MB/s`, `GB/s`)**, **setor atual / total**, **tempo decorrido** e **ETA (tempo restante estimado)**.
  - Filtros instantâneos direto na área dos arquivos lidos: **Período de datas** (`Hoje`, `Últimos 7 dias`, `Últimos 30 dias`, `Este ano`, **Personalizado De / Até** + toggle **Incluir arquivos sem data**), **Extensão real** (somente extensões efetivamente encontradas com contagem) e **Tamanho mínimo** (`Qualquer`, `>= 100 KB`, `>= 1 MB`, `>= 10 MB`, `>= 50 MB`, `>= 100 MB`).

## 4.8.0 (2026-12-19)

- **Motor Forense de Alta Precisão baseado em referências reais (`CGSecurity PhotoRec / TestDisk`, `The Sleuth Kit`, especificações Microsoft `exFAT` / `Win32 Storage`):**
  - **PhotoRec `file_tiff.c` (Camera RAW profissional):** `WalkTiffRaw` agora percorre cadeias completas de IFDs, **SubIFDs (`0x014A`)**, arrays multi-strip (`StripOffsets`/`StripByteCounts`), tiles (`0x0144`/`0x0145`), `ExifIFD` (`0x8769`) e previews JPEG em até 256 KB — recuperando **Sony `.ARW`, Canon `.CR2`, Nikon `.NEF` e Adobe `.DNG`** bit a bit.
  - **PhotoRec `file_m2ts.c` (AVCHD / BDAV `.mts` / `.m2ts`):** detecção e medição por pacotes MPEG-2 TS de **192 bytes** com sync byte `0x47` (câmeras Sony, Panasonic e Canon).
  - **PhotoRec `file_jpg.c` & `file_mov.c`:** rejeição rigorosa de falsos positivos JPEG sem `SOS`/`EOI` e suporte ampliado a boxes ISO BMFF (`gpmf` GoPro, `junk`, `cmov`, `rmra`, `Xtra`, `avif`, `mjp2`, `mp4a`, `XAVC`, `XAVS`, `MSNV`).
  - **TestDisk + The Sleuth Kit (`exFAT` Backup Boot Sector 12 + Diretórios Órfãos pós-Quick Format):** se o Setor 0 do cartão SD/SSD externo estiver corrompido, o `ExFatParser` recupera automaticamente pelo **Backup Boot Region oficial no Setor 12 (offset 6144)**; e `ScanOrphanedDirectories` varre a Cluster Heap em busca de conjuntos órfãos (`0x85+0xC0+0xC1`) sobreviventes de formatação rápida, restaurando **nomes originais e tamanhos exatos**.
  - **Discos Físicos Brutos sem Partição (`\\.\PhysicalDriveN`) + Detecção Honesta de Celulares/Câmeras MTP:** `SystemInfo.RecoveryDisks()` detecta cartões SD, pen drives e SSDs externos sem letra de unidade/tabela de partição destruída (`\\.\PhysicalDriveN`); celulares e câmeras conectados via USB MTP/PTP (`ConnectedMtpDevices`) exibem aviso técnico honesto explicando o limite do protocolo MTP e orientando uso de leitor SD USB para varredura por setor.
  - **Benchmark Forense SHA-256 integrado (`Vazante.Tests`):** **Precision = 100,0%**, **Recall = 100,0%**, **Fidelidade SHA-256 = 100,0% (8/8 idênticos)** em corpus multi-formato (JPEG EXIF+SOF0, PNG, Sony XAVC MP4, Sony ARW SubIFD, AVCHD MTS, PDF incremental, DOCX, WAV + armadilha falso-positivo) e **100% de restauração de nome original** via Setor 12 + diretório órfão `exFAT`.
- **Nova Interface de Leitura ao Vivo e Resultados (`RecoveryScreen.cs`):**
  - **Streaming ao vivo dos arquivos lidos:** durante `Varredura completa` e `Mídia formatada / RAW`, os arquivos aparecem na lista conforme são descobertos (somente arquivos efetivamente lidos), acompanhados por um card compacto no topo com progresso determinado (`%`), `GB lidos / total`, `MB/s`, `% íntegros`, `% zerados` e botão **Parar leitura**.
  - **Chips dinâmicos apenas das categorias encontradas:** exibe filtros rápidos no topo apenas para categorias que realmente tiveram arquivos lidos (sem categorias vazias).
  - **Resumo de precisão + Painel Inspetor Lateral (`Aside`):** mostra `% íntegros` no resumo e, ao selecionar um arquivo em telas `>= 1160 DIP`, abre prévia em memória, veredito de integridade, motor/pasta/data e botões diretos **Prévia** e **Recuperar este…**.

## 4.7.0 (2026-12-19)

- **Correção completa de leitura e recuperação de Cartões SD / USB (`exFAT`, `FAT32`, `FAT`, `RAW`) (`FatRecovery.cs`, `Recovery.cs`, `FileCarver.cs`, `FormatRemnants.cs`, `Native.cs`, `Ntfs.cs`):**
  - **Bug crítico de offset de cluster no carving em `exFAT`/`FAT32` corrigido (`IVolumeParser.IsByteAllocated`):** antes o carving consultava `off / ClusterSize` (como se cluster 2 começasse no byte 0), deslocando a checagem de bitmap em ~16 MB nos cartões SDXC `exFAT` e pulando setores livres com fotos/vídeos apagados. Agora respeita `heapOffsetBytes` (`exFAT`) e `dataStartBytes` (`FAT32`).
  - **Pastas apagadas e entradas de câmeras (`Sony`, `Canon`, `Android`) no `exFAT` e `FAT32`:** o parser agora entra em pastas apagadas (`0x05` / `0xE5`) recuperando fotos e vídeos internos (cujos arquivos ainda mantêm marcador `0x85`), aceita entradas deletadas de firmware de câmera (`0x05` + `0xC0`/`0xC1`), lê a data de modificação DOS real, percorre múltiplos clusters da raiz para o Allocation Bitmap (`0x81`) e trata entradas que cruzam fronteiras de cluster.
  - **Carving acelerado para cartão SD (RAM window + passagem única + parar e ver achados):** nova `ChunkWindowStream` elimina milhares de micro-leituras USB de 4 KB durante análise de marcadores JPEG/MP4; adicionados brands Sony `XAVS`/`MSNV` ao lado de `XAVC`; em `exFAT`/`FAT32` dispensa varredura inútil de `$MFT` NTFS (2x mais rápido); e clicar em **Parar e ver achados** durante uma varredura longa em cartão de 128 GB+ preserva todos os arquivos já encontrados até aquele momento.
  - **Abertura de volume mais resiliente (`Native.cs`, `AlignedStream`):** `FileShare.ReadWrite | FileShare.Delete`, fallback de tamanho via `DriveInfo.TotalSize` quando leitores USB retornam 0 no `IOCTL`, e proteção de leitura no último setor parcial de 512 B.
- **Novo visual de navegação e seleção de unidades na janela de Recuperação (`RecoveryScreen.cs`, `Shell.Chrome.cs`, `Screen.cs`, `Theme.xaml`):**
  - **Cards modernos de unidades** (Cartões SD / USB e unidades `RAW` aparecem primeiro com ícone de cartão SD `Icon.sdcard` e badge de sistema de arquivos `exFAT`/`FAT32`/`NTFS`/`RAW`, barra de capacidade, espaço livre e modo de varredura ativo).
  - **Abas de modo antes de varrer:** `Automático` (faz **Varredura completa: Tabela + Assinaturas** automaticamente em cartões SD/USB e `RAW`, e rápida em discos internos), `Completa (SD / Assinaturas)`, `Rápida (Tabela)` e `Formatada / RAW`, mais botão **Atualizar unidades** na mesma linha.
  - **Navegação consistente:** barra de título da janela elevada agora inclui tema e idioma; barra de resultados ganhou botão **Unidades** para voltar aos cards; estado vazio oferece ação direta **Varredura completa**; e a barra de progresso agora é **determinada (0%–100%)** com botão **Parar e ver achados**.

## 4.6.0 (2026-12-17)

- **Nova aba `Versões e antigos` dentro de Limpeza (`VersionAndStaleScanner.cs`, `CleanupScreen.cs`):**
  - Motor somente leitura pensado para desenvolvedores e fluxos com IA que criam backups/cópias duplicadas de projetos e acumulam versões antigas em disco:
    1. **Projetos duplicados / backups de IA (`DuplicateProject`):** detecta pastas com sufixos/prefixos de cópia, backup, data ou versão (`-backup`, `-old`, `_ARQUIVO-ANTIGO`, `-copy`, `(1)`, `-v1` vs `-v2`, `-2026-12-10`) e também pastas com nomes diferentes que compartilham o mesmo projeto interno (`package.json` `"name"`, `.sln`, `.csproj`, `Cargo.toml`) via agrupamento *Union-Find*. Sempre preserva a versão mais recente/principal intacta e indica exatamente qual versão está sendo mantida.
    2. **Instaladores e pacotes duplicados (`DuplicateInstaller`):** identifica versões antigas repetidas de `.exe`, `.msi`, `.zip`, `.7z`, `.apk`, `.iso` (ex.: `Vazante-4.2.0.zip` vs `Vazante-4.5.0.zip`, `Setup (1).exe` vs `Setup.exe`), mantendo sempre a versão mais nova.
    3. **Builds/dependências pesadas em projetos inativos (`StaleBuildArtifact`):** encontra `node_modules`, `bin`, `obj`, `target`, `.next`, `dist`, `build`, `.venv`, `.gradle` (`>= 10 MB`) dentro de projetos sem atividade recente.
    4. **Arquivos antigos desatualizados (`StaleFile`):** destaca arquivos pesados esquecidos há `7 / 30 / 60 / 90 / 180` dias (configurável na barra).
  - **Segurança máxima e fluxo visual:** nenhum item vem pré-marcado; descoberta automática de atalhos de pastas de projetos, `Repos`, `Downloads` e `Documentos`; filtros por **Idade**, **Tipo** e busca instantânea; modal **Comparar** lado a lado (mostrando o caminho antigo e o card verde da versão mais recente mantida intacta); menu de contexto (`Comparar`, `Abrir no Explorador`, `Abrir versão mantida`, `Copiar caminho`, `Mover para quarentena`, `Apagar na Lixeira`); limpeza principal via **Quarentena reversível** com remoção automática das pastas vazias.

## 4.5.0 (2026-12-17)

- **Design mais minimalista e silencioso (`Theme.xaml`):**
  - Removidas bordas fechadas em repouso dos botões secundários e pílulas (`BorderBrush="Transparent"` com superfície suave `Painel` acendendo só no hover), removida a alternância zebra pesada nas linhas das tabelas (lista plana com separadores hair-line `Opacity="0.14"`, estilo macOS Finder / Linear).
  - Divisores horizontais arrastáveis (`DivisorColuna`) ampliados para `10 DIP` de área de agarre para ajuste confortável igual ao Windows Explorer.
- **Correção do ToolTip vazando código SVG (`Theme.xaml`, `Ui.cs`):**
  - Removido o binding genérico `ToolTip="{Binding Tag, RelativeSource={RelativeSource Self}}"` em `Trilho`, `Button`, `Aba`, `Modo`, `CheckBox`, `ListBoxItem`, `ItemGrade` e `MenuItem` que vazava geometrias SVG (`M3.5,3.5...`) na barra lateral e tags técnicas em menus.
- **Rolagem suave e controlada nas listas (`Theme.xaml`, `Ui.cs`):**
  - `VirtualizingPanel.ScrollUnit` alterado de `Item` para `Pixel` + controlador de roda do mouse (`~1 linha por detent`, `-e.Delta * 0.34`) em todas as listas, eliminando saltos bruscos de 3–4 linhas por clique.
- **Remoção Forçada em Programas (`DeepUninstall.cs`, `ProgramsScreen.cs`):**
  - Nova ação **Remover à força...** (na barra, no menu de contexto e automaticamente no banner quando o desinstalador oficial não abre ou não existe): resolve a pasta raiz de instalação via `InstallLocation`, `UninstallString` ou `DisplayIcon` (aceitando nomes curtos como `GBA`/`VLC`/`OBS`), encontra sobras e a chave `Uninstall` do Registro, envia arquivos para a **Quarentena reversível** (ou remove com **elevação UAC** em `Program Files`/`HKLM`) e salva backup `.reg`.
- **Barra de Recuperação limpa e organizada (`RecoveryScreen.cs`):**
  - Substituídos os 8 botões de varredura espalhados no topo por apenas 2 menus limpos (**`Unidade: C:\`** e **`Modos de varredura`**) + novo filtro **`Pasta: Todas`** (agrupando as principais pastas com contagem de arquivos).

## 4.4.0 (2026-12-16)

- **Redimensionamento arrastável de colunas em todas as tabelas (`Theme.xaml`, `Ui.cs`):**
  - Adicionadas alças divisórias (`DivisorColuna`, cursor `SizeWE`) entre as colunas do cabeçalho em todas as listas do Vazante (**Armazenamento**, **Escolher pasta**, **Programas**, **Limpeza**, **Lixeira**, **Organizar**, **Recuperação**, **Desempenho** e **Atividade**): arraste para ajustar a largura de `Nome`, `Pasta`, `Importância`, `Alterado`, `Tamanho` etc. em tempo real, e dê **duplo clique** na divisória para restaurar as larguras padrão.
- **Janela `Escolher pasta` ampliada com tamanho real de pastas e divisória lateral (`Shell.Dialogs.cs`):**
  - Modal ampliado (`760`–`1080 × 460`–`700 DIP`), coluna `Alterado` expandida para `172 DIP` (sem cortar datas), breadcrumb enxuto sem corte na pasta atual e painel lateral redimensionável via `GridSplitter`.
  - Cálculo assíncrono em background do **tamanho real de cada subpasta** exibido diretamente na coluna **Tamanho** (sem travar a navegação, respeitando junctions e cancelando ao trocar de pasta).
- **Correção definitiva de `Organizar` (`KnownLocations.cs`):**
  - Removida a leitura legada de `ORGANIZADOR-*/config.json` e o fallback que bloqueava `Documentos`, `Imagens` e unidades `D:\`/`E:\`/`G:\` inteiras com *"área de outra tarefa de organização"*. Agora todas as pastas pessoais do usuário podem ser organizadas normalmente, preservando integralmente as proteções contra pastas críticas do Windows (`Windows`, `Program Files`, `ProgramData`, `AppData`, raiz de unidade, quarentena e links/junctions).

## 4.3.0 (2026-12-16)

- **Configurações movido para o topo da janela (`Shell.cs`, `Shell.Chrome.cs`, `Ui.cs`, `Theme.xaml`):**
  - Removido `Configurações` da barra lateral de navegação (que volta às 9 áreas principais) e posicionado o botão dedicado **Configurações** (`app.settings`, ícone de ajustes estilo macOS, atalho `Ctrl+,`) na barra de título ao lado do tema e do idioma, com destaque visual quando ativo.
- **Atividade e Desempenho no estilo Gerenciador de Arquivos/Tarefas do Windows (`ActivityScreen.cs`, `PerformanceScreen.cs`, `FileIcons.cs`):**
  - **Atividade:** todas as linhas agora exibem ícones vetoriais coloridos por área/ação, tabela limpa sem poluição de detalhes inline (detalhes completos de lote/arquivos no duplo clique ou botão direito), seletor **Ícones: Lista / Médio / Grande** e **menu de contexto com botão direito** (`Detalhes`, `Ir para a área`, `Copiar resumo`, `Exportar CSV`, `Limpar histórico`).
  - **Desempenho:** grade limpa no padrão Gerenciador de Tarefas (`Processo` com ícone real, `Tipo`, `PID`, `CPU`, `Memória`), removendo descrições prolixas inline (mantidas em **Detalhes**), seletor **Ícones: Lista / Médio / Grande**, **seleção múltipla** (`Ctrl/Shift+Clique`, `Delete`) e **menu de contexto completo** (`Detalhes`, `Abrir local do arquivo`, `Copiar caminho`, `Liberar RAM`, `Prioridade`, `Encerrar tarefa` e `Encerrar árvore`).
- **Recuperação Forense de Classe Mundial (`FileCarver.cs`, `Recovery.cs`, `RecoveryScreen.cs`):**
  - **Varredura Completa Unificada (`ScanAllAsync`)**: 1 clique combina sistema de arquivos (`NTFS`/`exFAT`/`FAT32` ou `FormatRemnants` em `RAW`) + **Cópias de Sombra (VSS)** + **File Carving** em setores livres, deduplicando pela melhor fonte.
  - **Novas assinaturas forenses & EXIF**: suporte a **Adobe Photoshop (`.psd`/`.psb`)**, **OGG/Opus (`.ogg`)**, **WMV/ASF (`.wmv`)**, diferenciação inteligente de **OLE2 Office (`.doc`/`.xls`/`.ppt`/`.msg` vs `.msi`)** e **extração automática de data/hora EXIF** em fotos JPEG esculpidas sem metadados do sistema de arquivos.
  - **Validação estrutural de integridade (`VerifyContent` / `VerifyFile`)**: verifica cabeçalhos, rodapés (`EOI`, `IEND`, `%%EOF`, `PK\x05\x06`, `moov`) e blocos zerados por TRIM em memória, marcando cada arquivo como **Verificado**, **Cabeçalho válido**, **Corrompido** ou **Zerado (TRIM)**.
  - **Galeria visual de miniaturas + Inspetor universal**: seletor **Ícones: Lista / Médio / Grande** com miniaturas reais em memória para imagens recuperáveis, filtro por **Origem** e **RAW de câmera**, resumo forense no topo, **Hex + ASCII Dump** para pré-visualizar qualquer arquivo binário/PDF/MP4/RAW, **menu de contexto forense** e opção de **recuperar agrupado por tipo** (`preserveStructure: false`).

## 4.2.0 (2026-12-16)

- **Refinamento visual completo estilo macOS (`Theme.xaml`, `Shell.cs`, `Shell.Dialogs.cs`, `OverviewScreen.cs`, `StorageScreen.cs`, `ProgramsScreen.cs`, `Screen.cs`):**
  - **Cantos arredondados nativos na janela** via Win32 DWM (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`).
  - Fim das bordas grossas/grosseiras (`BordaControle` em todos os botões): agora botões, pílulas de unidade, abas de modo, campo de busca e barra de endereço usam **cantos arredondados suaves (`10`–`12 DIP`)** com contorno discreto (`Borda`) que acende apenas no hover/foco.
  - Linhas das listas estilo **macOS Finder** (`CornerRadius="9"`, espaçamento suave e anel de seleção fino de `1 DIP`), cards grandes com `CornerRadius="14"`, menus de contexto com `CornerRadius="12"` + sombra de elevação funcional e modais com `CornerRadius="16"`.
- **Ações completas em `Outros por tipo` (`StorageScreen.cs`):**
  - Agora a aba **Outros por tipo** oferece na barra superior e no menu de contexto com botão direito: **Ver na pasta** (entra direto na pasta do maior arquivo dentro do Vazante), **Abrir pasta**, **Quarentena** e **Apagar** (Lixeira ou **Apagar como Administrador via UAC**).

## 4.1.0 (2026-12-16)

- **Seleção múltipla estilo Windows Explorer em Armazenamento (`StorageScreen.cs`, `Ui.cs`):**
  - `Pastas` e `Maiores arquivos` agora usam `SelectionMode.Extended`: clique normal, **`Ctrl + Clique`**, **`Shift + Clique`** e **`Ctrl + A`** para selecionar múltiplas pastas e arquivos ao mesmo tempo.
  - Barra de ferramentas, contador da barra de endereço (`N selecionados (X MB)`) e **menu de contexto com botão direito** se adaptam automaticamente ao lote: **Mover (N)...**, **Quarentena (N)**, **Apagar (N)** (Lixeira), **Apagar N itens como Admin (UAC)** e **Copiar caminhos**.
- **Navegação real ao clicar nos blocos da Visão geral (`OverviewScreen.cs`, `StorageScreen.cs`, `CleanupScreen.cs`):**
  - Clicar em **Sistema**, **Programas** ou **Jogos** no Treemap abre **diretamente a pasta correspondente** (`C:\Windows`, `C:\Program Files`, `SteamLibrary`/`Games`, etc.) em vez de cair sempre na raiz `C:\`.
  - Clicar em **Vídeos**, **Imagens**, **Documentos**, **Áudio** ou **Compactados** abre **Maiores arquivos** já filtrado naquela categoria (com botão para limpar o filtro).
  - Clicar em **Não lido** exibe explicação clara das pastas sem permissão de leitura; clicar nos itens do dock **Dá para liberar** (`Navegadores`, `Temporários`, `Shaders`, `Pacotes`, `Quarentena`) abre **Limpeza** já filtrado na categoria ou aba correspondente.
- **Exclusão em lote como Administrador (UAC) (`FileOps.cs`, `DeepUninstall.cs`, `Program.cs`, `Data.cs`):**
  - Novo auxiliar elevado sob demanda (`--excluir-admin` via UAC `runas`) para apagar pastas/arquivos bloqueados em `Program Files`, `Program Files (x86)`, `ProgramData`, `AppData`, `Windows\Temp` e pastas com ACL restrita: fecha processos não-críticos travando a pasta, limpa atributos `ReadOnly`/`Hidden`/`System` e ajusta ACL de Administradores (`FullControl`), mantendo bloqueio rigoroso apenas contra destruição do núcleo do Windows (`C:\Windows\System32`, `DriverStore`, `Boot`, `EFI`, `pagefile.sys`, raiz de unidade).

## 4.0.0 (2026-12-16)

- **Novo Branding e Logo "Array de Discos" (`Theme.xaml`, `AppTheme.cs`, `Icon.cs`, `vazante.ico`, `splash.png`):**
  - Nova logo vetorial geométrica representando **3 HDs empilhados** com baias de capacidade graduadas e LEDs de atividade (com variante óptica dedicada `LogoPequeno` alinhada à grade par para nitidez em `16×16`).
  - Novo ícone do aplicativo (`vazante.ico` em 7 tamanhos de `16×16` a `256×256`), nova tela de abertura (`splash.png`) e kit de marca SVG/PNG completo regenerado em `Vazante - Apresentação`.
  - Nova paleta principal **Obsidiana Cobalto** (`#0D131C` + ciano de precisão `#56D4EC`) e **Claro Técnico** (`#EFF3F8` + azul cobalto `#0B5EA8`), mantendo os 5 temas oficiais selecionáveis em **Configurações** (todos verificados `>= 4,5:1` WCAG AA).
- **Novo Navegador de Pastas estilo Windows Explorer (`Shell.Dialogs.cs`, `FileIcons.cs`, `StorageScreen.cs`):**
  - Diálogo **Escolher pasta** (usado em Armazenamento, Organizar, Mover para..., Recuperação e Exportação) completamente reconstruído no padrão Windows Explorer:
    - **Painel lateral esquerdo** com **Este Computador**, **Acesso rápido** (Área de Trabalho, Downloads, Documentos, Imagens, Vídeos) e **Unidades** clicáveis em 1 clique.
    - **Barra superior Explorer** com **Voltar** (`Alt+Left`), **Avançar** (`Alt+Right`), **Subir** (`Alt+Up`/`Backspace`), breadcrumb clicável + **barra de endereço editável** (`Ctrl+L` ou duplo clique para colar qualquer caminho) e **filtro instantâneo** de pastas.
    - **Lista principal com ícones de HD e Pasta**, formato de arquivo + espaço livre em *Este Computador*, datas de modificação nas subpastas, botão **Nova pasta** inline, botão **Entrar na pasta** e **menu de contexto com botão direito**.
  - Adicionado também menu **Acesso rápido** direto na faixa superior de **Armazenamento** para saltar em 1 clique para Área de Trabalho, Downloads, Documentos, Imagens e Vídeos.

## 3.9.0 (2026-12-16)

- **Menu de contexto estilo Windows Explorer (`FileOps.cs`, `Ui.cs`, `StorageScreen.cs`, `ProgramsScreen.cs`, `CleanupScreen.cs`, `RecycleScreen.cs`):**
  - Clique com o botão direito nas listas de **Armazenamento** seleciona a linha e abre menu de contexto completo: **Entrar na pasta**, **Abrir no Explorador** (selecionando o arquivo exato com `/select`), **Copiar caminho**, **Mover para...** (com seletor de pasta seguro), **Renomear...** (`F2`, com validação contra nomes reservados e sobrescrita), **Enviar para quarentena**, **Apagar (Lixeira)** (`Delete`, enviando para a Lixeira do Windows via `SHFileOperationW` `FOF_ALLOWUNDO`, sempre bloqueando pastas protegidas do sistema e links/junctions) e **Detalhes**.
  - Menu de contexto também disponível em **Programas**, **Limpeza** (incluindo Quarentena) e **Lixeira**.
- **Tela dedicada de Configurações e 5 Temas oficiais (`SettingsScreen.cs`, `AppTheme.cs`, `Program.cs`, `Shell.cs`):**
  - Nova aba **Configurações** (`Ctrl+,`) com **5 temas oficiais** validados em contraste WCAG AA (`>= 4,5:1`): **Atlas Escuro**, **Atlas Claro**, **Oceano Profundo**, **Papel Editorial** e **Ardósia Grafite** (persistidos em `tema.txt`).
  - Seletor de idioma, tamanho padrão dos ícones (`Lista` / `Médio` / `Grande`), opção de exibir arquivos ocultos/sistema no Armazenamento, confirmação de envio para a Lixeira (persistidos em `preferencias.json`), status de permissão, pasta de dados, restaurar dicas e verificação de atualizações.
- **Resolução de "acesso negado" em Programas com elevação UAC (`DeepUninstall.cs`, `ProgramsScreen.cs`, `Program.cs`, `Screen.cs`):**
  - Varredura de sobras agora identifica itens que exigem **Administrador** (`Program Files`, `Program Files (x86)`, `ProgramData`, `HKLM`), processos travando arquivos em uso (ex.: `msedge.exe`) e componentes protegidos pelo Windows/Appx (`AppxSignature.p7x`, Microsoft Edge, WindowsApps — desmarcados automaticamente com aviso claro).
  - Auxiliar elevado sob demanda (`--limpar-sobras` via UAC `runas`) que revalida 100% dos caminhos contra a allowlist, fecha processos não-críticos em uso quando autorizado e nunca grava na pasta do usuário; botão **Tentar como Administrador** também exibido direto no aviso de falha caso ocorra `acesso negado`.
- **Limpeza Inteligente com análise completa (`SmartCleanup.cs`, `Caches.cs`, `KnownLocations.cs`, `CleanupScreen.cs`):**
  - Auto-descoberta inteligente em 5 categorias: **Navegadores e sites** (Chrome, Edge, Brave, Vivaldi, Opera, Opera GX, Arc, Firefox/Zen — `Cache`, `Code Cache`, `GPUCache`, `DawnWebGPUCache`, `Service Worker\CacheStorage`, `Media Cache`, nunca tocando senhas, cookies ou favoritos), **Apps e softwares** (auto-descoberta Electron/CEF + Adobe Media Cache/Peak Files, Spotify, Teams, Office, Discord, VS Code, JetBrains), **Jogos e GPU** (DirectX, NVIDIA, AMD, Intel, Steam, Epic), **Sistema e logs** (`Temp`, `CrashDumps`, `WER`, `INetCache`) e **Ferramentas Dev** (`npm`, `Yarn`, `pip`, `NuGet`, `uv`, `Go`, `Gradle` marcados como `Revisar` e desmarcados por padrão).
  - Filtro por categoria, resumo por categoria e botão **Analisar arquivos** (duplo clique ou botão direito) abrindo o inspetor completo com cada arquivo individual (ícone de extensão, pasta relativa, data, tamanho, abrir no Explorador e copiar caminho) antes de limpar.

## 3.8.0 (2026-12-16)

- **Versão visível e Atualizador oficial sob demanda (`AppUpdater.cs`, `Shell.cs`, `Shell.Chrome.cs`):**
  - Rodapé discreto na barra lateral exibindo a versão instalada (`v3.8.0` em `IBM Plex Mono`, também exibida na barra de título da janela elevada de Recuperação) e o botão **Atualizar**.
  - Verificação **100% sob demanda** (nunca acessa a rede em segundo plano): ao clicar em **Atualizar**, consulta a última release oficial do Vazante no GitHub (`api.github.com`), exibe se já está atualizado ou mostra a nova versão + notas de lançamento.
  - Instalação segura com **allowlist estrita de domínios HTTPS do GitHub**, **verificação criptográfica SHA-256** contra `SHA256SUMS.txt`, proteção contra **Zip Slip** na extração e troca silenciosa preservando quarentena e preferências.

## 3.7.0 (2026-12-16)

- **Navegação estilo Windows Explorer, Cópia de Caminho, Detalhes Avançados e Tamanho de Ícones em Armazenamento e Programas (`StorageScreen.cs`, `ProgramsScreen.cs`, `StorageAdvisor.cs`, `Theme.xaml`, `Ui.cs`, `ProgramIcons.cs`):**
  - **Armazenamento estilo Explorer:** barra de navegação com **Voltar** (`←` / `Alt+Left`), **Avançar** (`→` / `Alt+Right`), **Subir** (`↑` / `Alt+Up` / `Backspace`), caminho clicável por breadcrumb **e editável** (`Ctrl+L` ou duplo clique para digitar/colar qualquer caminho e navegar com `Enter`), botão **Copiar caminho** (`Ctrl+C`) e listagem direta dos arquivos soltos dentro de cada pasta logo abaixo das subpastas.
  - **Detalhes avançados (`Posso apagar?` / `Detalhes`):** além do veredito de segurança, agora exibe tamanho exato em bytes, datas de criação/modificação, contagem direta de subpastas/arquivos, atributos do Windows, metadados internos de executáveis/DLLs (`FileVersionInfo`: descrição, produto, fabricante e versão) e botão **Copiar caminho** dentro do modal.
  - **Tamanho de ícones (`Ícones: Lista / Médio / Grande`):** alternância entre lista compacta (`22 DIP`), lista média (`34 DIP` / `56 DIP` por linha) e grade de ícones grandes estilo Explorer (`48 DIP` em cartões responsivos) tanto em **Armazenamento** quanto em **Programas (Desinstalador)**.
  - **Programas (Desinstalador) com a mesma experiência:** barra de caminho exibindo a pasta de instalação (com fallback automático pelo desinstalador/ícone), botões **Copiar caminho** e **Abrir pasta**, modal **Detalhes** (ícone `48×48`, fabricante, versão, tamanho, pasta de instalação, comando de desinstalação e chave do Registro) e seletor **Ícones: Lista / Médio / Grande** com extração em `48×48`.

## 3.6.1 (2026-12-16)

- **Ícone de pasta e selo de extensão nas listas (`FileIcons.cs`, `StorageScreen.cs`, `RecycleScreen.cs`, `OrganizeScreen.cs`, `RecoveryScreen.cs`):**
  - Pastas agora exibem ícone vetorial nítido de pasta (e ícone de arquivo solto na linha de arquivos soltos), enquanto arquivos exibem um selo vetorial monoespaçado com a extensão (`MP4`, `PDF`, `EXE`, `VHDX`, `ZIP`, `DMP`, `FILE`, etc.) seguindo a mesma paleta de categorias *Atlas de Marés* nos temas Escuro e Claro.
  - Em listas mistas (como **Lixeira**), pastas e selos de extensão compartilham a mesma largura fixa (`50 DIP`), mantendo todos os nomes perfeitamente alinhados no mesmo eixo vertical.

## 3.6.0 (2026-12-16)

- **Classificador de Importância e Guia "Posso apagar?" no Armazenamento (`StorageAdvisor.cs`, `StorageScreen.cs`):**
  - Todas as 3 abas de **Armazenamento** (`Pastas`, `Maiores arquivos` e `Outros por tipo`) agora exibem a coluna ordenável **Importância** em 4 níveis claros com contraste WCAG (nos temas Escuro e Claro e nos 5 idiomas): **Não apagar** (sistema Windows, boot, `pagefile.sys`, `hiberfil.sys`, quarentena do Vazante), **Programa** (`Program Files`, jogos, `AppData`, discos virtuais WSL/Docker `ext4.vhdx`), **Revisar** (mídia pessoal, documentos, projetos/código, nuvem OneDrive/Google Drive/Dropbox, compactados, imagens de disco) e **Seguro limpar** (caches conhecidos, temporários/logs/`.dmp`, instaladores em Downloads, artefatos de build como `node_modules`, `bin`, `obj`, `target`, `.venv`).
  - Novo botão **Filtro** (`Todos` / `Seguro limpar` / `Revisar` / `Programa` / `Não apagar`) para isolar instantaneamente o que pode ser limpo com segurança.
  - Novo botão **Posso apagar?** (e clique duplo em arquivos/tipos) abre modal explicando o que é o item, o impacto de remover e qual ação segura tomar, além de exibir a classificação no diálogo de confirmação da quarentena.
  - Proteção reforçada em `KnownLocations.IsProtectedSystemPath` bloqueando também arquivos críticos na raiz (`pagefile.sys`, `hiberfil.sys`, `swapfile.sys`, `bootmgr`, `System Volume Information`, `$Recycle.Bin`, `Recovery`, `Boot`, `EFI`, `_VAZANTE-QUARENTENA`).

## 3.5.1 (2026-12-14)

- **Lixeira mais confiável e sincronizada com o Windows (`RecycleBin.cs`, `Native.cs`, `Data.cs`):**
  - Notifica o Windows Explorer imediatamente após excluir ou restaurar itens (`SHUpdateRecycleBinIcon` + `SHChangeNotify`), atualizando o ícone da Lixeira na Área de Trabalho sem precisar reiniciar o Explorer.
  - Limpa o atributo `ReadOnly` nos arquivos de metadados `$I*` antes da exclusão/restauração, evitando sobras órfãs.
  - Consulta `KnownLocations.RecycleRoots` dinamicamente a cada leitura/operação, reconhecendo pendrives e SSDs externos conectados com o app já aberto.
- **Recuperação profunda e filtros (`RecoveryScreen.cs`, `RecycleScreen.cs`, `CleanupScreen.cs`):**
  - Corrigida a deduplicação do botão **Varredura profunda** (`DeepCarve`) para usar `ByteOffset` (antes itens esculpidos com o mesmo tamanho colidiam em `Lcn = 0` e eram descartados).
  - Corrigido o rótulo do botão `Marcar tudo` / `Desmarcar tudo` na Lixeira e na Limpeza quando a busca filtra para 0 resultados.

## 3.5.0 (2026-12-14)

- **Motor Forense de Recuperação de Mídia Formatada e `RAW` (Cartão SD, Pen Drive, SSD/HD Externo):**
  - **Fim do teto de 2 GB + Leitura sequencial em blocos de 4 MB (`FileCarver.cs`, `Native.cs`):** consulta o tamanho físico exato do volume via `IOCTL_DISK_GET_LENGTH_INFO` e varre o dispositivo inteiro em blocos sequenciais de 4 MB alinhados por **setor de 512 bytes** (encontrando arquivos mesmo quando a formatação trocou o sistema de arquivos ou o tamanho/offset do cluster).
  - **Parsers cirúrgicos de precisão forense:**
    - **JPEG com parser real de marcadores (`SOI → APPn/EXIF → SOS → EOI`):** pula o thumbnail EXIF pelo tamanho exato do cabeçalho e nunca mais corta fotos de câmera/celular no `FF D9` interno (até 64 MB).
    - **ISO BMFF 64-bit (`MP4`, `MOV`, `M4V`, `3GP`, `HEIC`, `CR3`):** caminha boxes reais (`ftyp`, `mdat`, `moov`, `wide`, `free`, `meta`, `largesize` 64-bit) recuperando vídeos de até **8 GB** (antes cortados em 16 MB) e validando `mdat + moov`.
    - **Formatos profissionais de câmera e mídia:** Canon `CR2`/`CR3`, Nikon `NEF`, Sony `ARW`, Adobe `DNG`, Olympus `ORF`, Panasonic `RW2`, Fuji `RAF`, `HEIC`/`HEIF`, `TIFF`, `PNG` (walker real de chunks até `IEND`), `PDF` (até o último `%%EOF` em atualizações incrementais), `ZIP`/`DOCX`/`XLSX`/`PPTX`/`ODT`/`APK` (EOCD com comentário), `7Z`, `RAR4`/`RAR5`, `MKV`/`WebM`, `AVI`, `WAV`, `FLAC`, `MP3`, `SQLite`, `MSI` e `PE EXE`.
  - **Reconstrução pós-Formatação Rápida (`FormatRemnants.cs`) + Suporte a unidades `RAW` (`RawVolumeParser`, `SystemInfo.RecoveryDisks`):** varre registros `FILE` da `$MFT` antiga sobreviventes fora da nova tabela para devolver **nomes, pastas e datas originais** mesmo com o setor de boot zerado; permite abrir unidades `RAW` / corrompidas e exibe progresso em `GB de GB` + **alerta automático imediato quando >= 98% dos setores estão zerados (TRIM ou formatação completa)**.

## 3.4.0 (2026-12-09)

- **Armazenamento acionável (`StorageScreen.cs`):** a aba **Maiores arquivos** agora permite **Abrir pasta** e enviar arquivos grandes diretamente para a **Quarentena reversível** (`Quarentena…` com confirmação segura, bloqueando pastas críticas do sistema como Windows, Program Files, ProgramData e AppData); a aba **Pastas** também ganhou **Abrir pasta** para a subpasta selecionada.
- **Cobertura ampliada de caches seguros (`KnownLocations.cs`, `OverviewScreen.cs`):** adicionados caches seguros de **Firefox** (`cache2`), **Brave**, **Opera / Opera GX**, **Vivaldi**, **Discord**, **VS Code**, **AMD Shader Cache** e **Yarn**, todos agrupados automaticamente no dock *"Dá para liberar"* e movidos para a quarentena reversível.
- **CI oficial no GitHub (`.github/workflows/ci.yml`):** adicionada esteira automática em `windows-latest` executando `dotnet build -warnaserror`, a bateria completa do `Vazante.Tests` e auditoria de publicação Release sem `.pdb`, somada ao `gitleaks.yml`.
- **Limpeza de versões antigas no GitHub:** releases e tags obsoletas removidas, mantendo o histórico de commits intacto e apenas a versão atual (`v3.4.0`) publicada na aba Releases.

## 3.3.0 (2026-12-09)

- **Desempenho acionável e diagnóstico detalhado de processos (`ProcessControl.cs`, `PerformanceScreen.cs`):**
  - Cada processo exibe seu **ícone real** (`shell32.dll` + monograma fallback) e **descrição + fabricante** (via `QueryFullProcessImageNameW` + cache de `FileVersionInfo`), deixando claro o que é cada processo em execução.
  - Abas de filtro (`Todos` / `Aplicativos` / `Pesados >= 100 MB` / `Sistema`), busca por nome/descrição/fabricante/janela/PID, resumo de processos pesados e memória livre, e botão **Ao vivo** (atualização automática a cada 3 s, pausável).
  - Ações reais ao selecionar um processo: **Detalhes** (ou clique duplo: o que é, janela ativa, caminho do executável, PID/RAM/Threads/CPU/Prioridade, hora de início e veredito de segurança), **Encerrar…** (tenta fechamento gracioso antes de forçar), **Encerrar árvore…**, **Prioridade** (`Baixa`, `Abaixo do normal`, `Normal`, `Acima do normal`, bloqueando `RealTime`), **Liberar RAM** (`EmptyWorkingSet`) e **Abrir pasta** no Explorer.
  - Proteção contra BSOD e auto-encerramento: processos críticos do Windows (`System`, `lsass`, `csrss`, `dwm`, `svchost`, PID <= 4, etc.) e o próprio Vazante ficam bloqueados contra encerramento ou alteração de prioridade.
- **Atividade como Central de Auditoria (`ActivityScreen.cs`, `Activity.cs`):**
  - Barra dinâmica de impacto (`ações`, `itens`, `tamanho movimentado`), nova aba **Desempenho** registrando encerramentos/prioridade/liberação de RAM, modal **Detalhes** (com estado atual e arquivos do lote vinculado quando houver `BatchId`), botão **Abrir área**, **Exportar CSV…** (UTF-8 com BOM e proteção contra *formula injection*) e **Limpar histórico…** com confirmação segura (mantendo Quarentena e diários intactos).

## 3.2.0 (2026-12-09)

- **Recuperação NTFS avançada (`$ATTRIBUTE_LIST` + detecção TRIM + data + prévia):** o motor NTFS agora costura extensões de `$ATTRIBUTE_LIST` (`0x20`) tanto da `$MFT` quanto de arquivos grandes fragmentados, sinaliza arquivos cujo primeiro cluster foi zerado por TRIM (`zerado (TRIM)` em destaque), exibe a coluna **Alterado** (`ModifiedUtc`), filtra por categoria (`Imagens`, `Vídeos`, `Documentos`, `Programas`, `Compactados`, `Áudio`, `Outros`) e oferece **Prévia** segura em memória para imagens e textos pequenos antes de gravar no disco.
- **Varredura profunda por assinatura (*File Carving*):** busca somente leitura em clusters livres para recuperar `JPG`, `PNG`, `GIF`, `WEBP`, `BMP`, `PDF`, `ZIP`/`DOCX`/`XLSX`/`PPTX`, `7Z`, `SQLite`, `MSI`, `MP4`, `WAV`, `MP3` e executáveis `EXE` (com validação de cabeçalho PE) mesmo quando o registro na tabela de arquivos já foi sobrescrito.
- **Cópias de Sombra do Windows (VSS) + Pen Drives / Cartões (`exFAT` e `FAT32`):** leitura somente leitura de snapshots `HarddiskVolumeShadowCopy` (capaz de recuperar arquivos apagados mesmo em SSD com TRIM) e suporte nativo somente leitura para unidades removíveis `exFAT` e `FAT32` com reconstrução de LFN.
- **Desinstalação profunda 100% reversível (backup automático `.reg` na Quarentena):** antes de remover chaves ou valores do Registro na limpeza profunda, o Vazante grava backup automático (`.reg` 5.00 + manifesto JSON sob allowlist) vinculado ao lote da Quarentena; restaurar o lote devolve arquivos e registro, e backups avulsos de registro aparecem na aba **Quarentena** para restauração ou exclusão.

## 3.1.0 (2026-12-09)

- **Desinstalação profunda de sobras (estilo Geek Uninstaller, com segurança Vazante):** após o desinstalador oficial terminar (ou sob demanda via botão **Limpar sobras...**, inclusive para apps sem desinstalador), varre `InstallLocation`, `AppData\Local`/`Roaming`, `ProgramData`, `Program Files`, atalhos `.lnk` do Menu Iniciar/Área de Trabalho, chaves órfãs `Uninstall`/`HKCU\Software`/`HKLM\SOFTWARE` (64 e 32 bits) e entradas `Run` ligadas ao app. Exibe modal revisável e marcável (foco em `Manter`), envia arquivos/pastas/atalhos para a **Quarentena reversível** e remove apenas chaves de registro dentro de allowlist estrita (bloqueando pastas de sistema, nomes genéricos, junctions/reparse points e chaves críticas do Windows/Microsoft/Vazante).
- **Ícones reais dos programas:** extração nativa via `shell32.dll` (`ExtractIconExW` + `DestroyIcon`, cache congelado de `BitmapSource`, sem `System.Drawing`) exibida à esquerda do nome em Programas, com fallback em monograma alinhado ao tema quando não há ícone no disco.
- **Filtros em abas e busca instantânea nas listas:** abas de filtro em **Programas** (`Todos` / `Com desinstalador` / `Grandes >= 100 MB` + busca por nome ou fabricante), **Recuperação** (`Todos` / `recuperável` / `parcial` / `irrecuperável` + busca) e **Atividade** (`Todos` / `Arquivos` / `Lixeira` / `Programas` / `Recuperação` + busca), além de filtro instantâneo de texto em **Armazenamento**, **Limpeza**, **Lixeira**, **Organizar** e **Desempenho** (nome ou PID).

## 3.0.0 (2026-12-09)

- **Sistema de design *Atlas de Marés* (Escuro e Claro):** chassi azul-marinho quase neutro (`#121720`) no Escuro, branco-refúgio (`#F1F3F7`) no Claro e acento framboesa contido (`#FDA3BE` / `#94234A`), com contraste verificado em sRGB em todos os pares (`>= 5,91:1` em estados e `>= 7,27:1` nos 12 blocos do mapa).
- **Treemap contíguo + bloco `Livre` com linhas horizontais de água:** retângulos encostados (`Gap = 0`) com fronteiras inteiras, rótulos adaptativos (`>= 144×62` nome + bytes, `>= 104×36` só nome, abaixo mudo com tooltip) e placa opaca atrás do texto no espaço livre.
- **Sidebar responsiva e controles refinados:** largura adaptativa (`200 / 216 / 240 DIP`) com suporte a 2 linhas em alemão e rolagem vertical; seletores de unidade delineados com ícone; abas de modo com fundo `Realce` e sublinhado `2 DIP`; campo de busca com lupa; botão de tema compacto (`40 DIP`); raios calibrados (`6 / 8 / 12` e `0` em linhas/blocos); separadores horizontais `1 DIP` nas tabelas.
- **Tipografia completa embutida (SIL OFL 1.1):** adicionados pesos `500` (`SchibstedGrotesk-Medium.ttf` e `IBMPlexMono-Medium.ttf`); valores numéricos (`Arquivos`, `PID`, `Versão`, `Itens`, `Tamanho`), caminhos e resumos alinhados em `IBM Plex Mono 16 / 500`.
- **Todas as 9 telas e janelas auxiliares alinhadas:** `RecBad` dedicado para *irrecuperável* em Recuperação, barra determinada de uso de RAM em Desempenho, dock *"Dá para liberar"* em 3 colunas com alvos `40 DIP`, e janelas `SetupWindow` e `Notify` atualizadas.
- **Nova marca 3.0 (*Margem revelada*):** símbolo geométrico negativo `32×32` (e variante alinhada a pixels pares para `<= 24 px`), `vazante.ico` em 7 tamanhos, `splash.png` e kit vetorial SVG atualizados.

## 2.0.0 (2026-12-09)

- **Identidade visual Cartógrafo Industrial (Híbrido 1 + 3):** nova paleta acromática fria no Escuro (`#0F1114`) e papel milimetrado no Claro (`#F5F6F7`) com Laranja Sinalização (`#FF6B1A` / `#B83B08`) e 11 cores cartográficas distintas no mapa de blocos (todos os pares `>= 4,8:1`).
- **Tipografia dupla embutida (OFL):** `IBM Plex Mono` (Regular e Bold) adicionada ao lado da `Schibsted Grotesk` para bytes, percentuais, contagens, totais e caminhos.
- **Treemap panorâmico + Dock inferior horizontal:** "Dá para liberar" migrado da coluna lateral para um dock inferior horizontal de 2 colunas, eliminando vazios verticais e devolvendo largura total ao mapa; blocos exibem `%` no canto superior direito e o espaço `Livre` usa hachura arquitetônica vetorial de 45° (`DrawingBrush`).
- **Geometria afiada e controles tipificados:** `CornerRadius="2"` nos controles e `0` em linhas de tabela e barras; menu lateral em superfície `Painel` (`248 px`) com indicador discreto em `Ambar`; abas de modo com sublinhado inferior seco; busca rebaixada; remoção de `ScaleTransform` ao clicar em botões; modais destrutivos endurecidos com véu escuro (`Scrim`) e faixa superior de alerta.
- **Nova marca 2.0:** três barras horizontais em degrau decrescente chanfradas a 45° (`Logo`, `LogoPequeno`, `vazante.ico`, `splash.png` e kit vetorial atualizados).

## 1.4.0 (2026-12-09)

- Tema Claro (paleta pergaminho quente derivada de Olive Garden Feast + Fiery Ocean, contraste `>= 4,5:1` medido em todas as 9 áreas, diálogos e recuperação) com alternância ao vivo na barra de título (`Claro` / `Escuro`) e persistência em `tema.txt` (removido junto das preferências na desinstalação opcional).

## 1.3.0 (2026-12-09)

- Bloco "Outros" aberto por tipo de arquivo em Armazenamento (soma exata, sem extensão separada, teto de 40 tipos + Demais tipos).
- Menu lateral com 9 ícones vetoriais lineares (estilo Fluent System Icons, MIT, embutidos em `Theme.xaml`) e marca refinada (`LogoPequeno` ativo em 16–24 px, `vazante.ico` em 7 resoluções e `splash.png` realinhado).
- Visão geral com faixa de capacidade da unidade (usado, total, livre e barra sólida proporcional).
- Armazenamento com breadcrumb clicável em subpastas e abas de modo distintas das pílulas de unidade.
- Cabeçalhos de tabela clicáveis para ordenação em todas as listas, "Marcar tudo / Desmarcar" em Limpeza, Lixeira e Recuperação, resumos de totais em Quarentena e Lixeira, e diferenciação visual de estado em Recuperação.
- Seletor de idioma com chevron vetorial; diálogos modais com contorno sutil.
- Maximização síncrona da janela (DPI 125% sem atraso) e saída/entrada determinística de avisos e diálogos animados.
- Otimização para PCs fracos: `ArrayPool` em `Native.FinalPathOf` e `AlignedStream`, `Freeze()` de recursos WPF no startup e descarte (`IDisposable`) de `CancellationTokenSource` nas telas.
- Endurecimento de segurança e Release: bloqueio de UNC/URI/controle em `Programs.Split`, bloqueio de path traversal em `Journal.PathOf`, build `Release` determinístico sem PDB nem caminhos locais embutidos.
- README em pt-BR e inglês atualizado com capturas de caminho neutro.

## 1.2.0 (2026-12-07)

- Tela com erro de releitura não oferece mais ações sobre a lista antiga.
- Quarentena e Histórico abrem com o primeiro item selecionado.
- Armazenamento com duas linhas de controles; Lixeira não desloca botões ao marcar.
- Programas mantém o fabricante quando não há desinstalador.
- Bloco do mapa que junta os itens pequenos passa a se chamar Menores.
- Mapa de blocos com área proporcional aos bytes; itens pequenos somados num bloco só.
- Listas em tabela com cabeçalho; um só seletor de unidade; ações aparecem com a seleção.
- Sem número gigante: o total fica junto de "Revisar limpeza". Textos explicativos cortados.
- Menu em grupos e idioma num controle só. "Excluir" como único termo; erro próprio ao falhar a desinstalação.
- Organizar reaproveita a pasta da categoria (em qualquer dos 5 idiomas) e cria com o nome do idioma atual.
- Texto mínimo 16. Janelas de instalação na altura do conteúdo.

## 1.1.0 (não publicada)
- Interface refeita: mapa de blocos por categoria, nova identidade, fonte Schibsted Grotesk.
- Janelas próprias de instalar e desinstalar; downgrade recusado; opção de remover dados (desmarcada).
- Idioma na primeira abertura, dicas, esqueleto de carregamento e animações que respeitam o Windows.
- Seletor de pasta usa a pasta destacada (antes devolvia a de cima).
- Plural nos 5 idiomas; progresso limitado a um aviso a cada 90 ms; saída do EcoQoS.

## 1.0.0
- Primeira versão: análise, limpeza com quarentena, organizar com desfazer, programas, Lixeira, recuperação NTFS, desempenho e atividade.
