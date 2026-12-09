# Vazante: sistema de design (2.0 — Cartógrafo Industrial, Híbrido 1 + 3)

Aprovado pelo dono a partir do parecer crítico de direção de arte.
Fonte única no código: `src/Vazante.App/AppTheme.cs` (paletas Escuro e Claro + hachura vetorial), `Theme.xaml` (tokens, marca 2.0, estilos), `Ui.cs` (escala e controles), `Treemap.cs` e `OverviewScreen.cs` (mapa panorâmico + dock horizontal).

## Ideia
O disco é um mapa cartográfico de precisão: a área do bloco é proporcional aos bytes, com leitura imediata por categoria, hachura arquitetônica de 45° no espaço livre e números alinhados em fonte monoespaçada.
Sem número-herói: o total fica no dock horizontal junto de "Revisar limpeza".

## Cores (todos os pares >= 4,8:1, medidos na árvore visual)

Paleta **Cartógrafo Industrial**: chassi acromático frio no Escuro (`#0F1114`), papel milimetrado no Claro (`#F5F6F7`), **Laranja Sinalização Internacional** (`#FF6B1A` / `#B83B08`) como pulso único de marca e ação principal, e categorias cartográficas de alta distinção.

| Chave | Escuro | Claro | Uso |
|---|---|---|---|
| Fundo | `#0F1114` | `#F5F6F7` | janela base, campos de busca |
| Painel | `#171A1F` | `#EAECEF` | menu lateral, barra superior, dock, diálogos, zebra |
| Realce | `#232830` | `#DCE0E5` | botão comum, hover, item ativo do menu |
| Borda | `#3A424F` | `#B4BDC9` | contornos estruturais de 1 px, hachura, desabilitados |
| Texto | `#F4F6F8` | `#0D1117` | texto principal, unidade selecionada |
| Texto2 | `#A9B3C1` | `#424B57` | caminhos, metadados, abas inativas |
| Ambar | `#FF6B1A` | `#B83B08` | ação principal, marca 2.0, total, sublinhado ativo, seleção |
| Tinta | `#0B0D10` | `#FFFFFF` | texto sobre `Ambar` e blocos claros/vivos do mapa |
| Vermelho | `#D91E2A` | `#B91C1C` | exclusão definitiva (texto `SobrePerigo` `#FFFFFF`) |
| Scrim | `#DC050608` | `#A60D1117` | véu opaco atrás dos diálogos modais |
| CatVideos | `#FF7A2F` | `#B83B08` | Vídeos (`Tinta`) |
| CatGames | `#58A6FF` | `#1D4ED8` | Jogos (`Tinta`) |
| CatPrograms | `#E5E7EB` | `#1E293B` | Programas (`Tinta`) |
| CatSystem | `#9CA3AF` | `#475569` | Sistema (`Tinta`) |
| CatImages | `#F2C94C` | `#854D0E` | Imagens (`Tinta`) |
| CatAudio | `#5EC2A6` | `#0F766E` | Áudio (`Tinta`) |
| CatDocuments | `#C4CEDB` | `#334155` | Documentos (`Tinta`) |
| CatArchives | `#D98A6C` | `#9A3412` | Compactados (`Tinta`) |
| CatOther | `#323842` | `#CFD6DF` | Outros (`Texto`) |
| CatSmall | `#232830` | `#DCE2EA` | Menores (`Texto`) |
| CatUnread | `#1B1F26` | `#E7EBF0` | Não lido (`Texto2`) |
| RecGood / RecPartial | `#4ADE80` / `#F2C94C` | `#15633A` / `#9A4A08` | estados recuperável e parcial em Recuperação |

Alternância ao vivo entre **Escuro** e **Claro** na barra de título (`tema.txt` em `%LOCALAPPDATA%\Vazante`).

## Tipografia
Sistema duplo embutido (SIL OFL 1.1):
- **Schibsted Grotesk** (400, 600, 700, 800): títulos, rótulos, navegação e frases.
- **IBM Plex Mono** (400, 700): bytes, percentuais, contagens, capacidade, totais e caminhos — garantindo alinhamento tabular real.
Escala: 16 (mínimo), 17 (corpo e menu), 19, 26 (valor do bloco e título de diálogo), 38 (título).

## Forma
- Geometria afiada: `CornerRadius="2"` em blocos do mapa, botões, dock, campos, menu e diálogos; `CornerRadius="0"` em linhas de tabela, barra de capacidade e abas de modo.
- Grade de 4; separação clara entre barra superior (`Painel` + borda `1 px`), menu lateral (`Painel`, `248 px`, borda direita `1 px`) e área de trabalho (`Fundo`).
- Alvos de 40 (mínimo 32 em cabeçalhos, breadcrumb e células do dock). Foco visível próprio (`2 px`, raio `2`).
- Diálogos destrutivos usam véu escuro mesmo no Tema Claro (`Scrim`), moldura de `2 px` e faixa superior interna de `4 px` em `Vermelho`.

## Componentes
- **Marca 2.0**: três barras horizontais em degrau decrescente com chanfro de 45° (régua de nível / vazante) em `Ambar` com nome `Vazante` em `Texto`; variante `LogoPequeno` (2 barras) em `<= 24 px`.
- **Menu lateral (`248 px`)**: fundo contínuo `Painel`, ícones lineares (20x20, MIT), item ativo discreto (`Realce` + borda `1 px` + ícone e ponto quadrado de `6 px` à direita em `Ambar`).
- **Topo tipificado**: unidades em bloco técnico invertido no ativo (`Aba`), abas de modo com sublinhado inferior seco de `2 px` em `Ambar` (`Modo`), ações separadas em botões com borda `1 px`, busca rebaixada em `Fundo`.
- **Treemap panorâmico**: largura total da tela, fenda de `3 px`, percentual no canto superior direito e peso em `IBM Plex Mono` na base; `Livre` preenchido com hachura diagonal vetorial de 45° (`DrawingBrush`).
- **Dock inferior horizontal ("Dá para liberar")**: grade 2x3 compacta de fontes clicáveis à esquerda + divisor vertical `1 px` + `Total` em `IBM Plex Mono`, aviso da quarentena e `Revisar limpeza` à direita, eliminando vazios verticais e devolvendo largura útil ao mapa.
- **Tabelas**: cabeçalhos ordenáveis com seta vetorial, linhas de 40 sem arredondamento, zebra, calha reservada, coluna de tamanho em `IBM Plex Mono`.

## Movimento
Entrada 180 ms (ease-out quart), saída 120 ms (diálogo e aviso). Clique usa mudança seca de borda/opacidade sem `ScaleTransform` (nunca encolhe texto). Esqueleto e barra indeterminada pulsam só quando o Windows permite animação (`SystemParameters.ClientAreaAnimation`).

## Voz
Sem travessão, sem emoji, frases literais. Um verbo só para apagar de vez: "Excluir". Nunca prometer liberar espaço num clique.

## Proibido
Gradiente, vidro, tira lateral colorida, quadradinho de legenda, linha fina entre linhas de lista, número-herói, diálogo do Windows, código de erro na tela, `ScaleTransform` encolhendo texto.
