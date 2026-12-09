# Vazante: sistema de design (3.0 — Atlas de Marés)

Aprovado pelo dono e implementado em etapas (Tema/Shell/Visão geral -> 8 telas -> Marca *Margem revelada*).
Fonte única no código: `src/Vazante.App/AppTheme.cs` (paletas Escuro e Claro + textura horizontal do bloco Livre), `Theme.xaml` (tokens, marca 3.0, estilos), `Ui.cs` (escala e controles), `Treemap.cs` e `OverviewScreen.cs`.

## Ideia
O Vazante abre como um instrumento silencioso de leitura do disco: superfícies em azul-marinho quase neutro no Escuro (`#121720`) e branco-refúgio no Claro (`#F1F3F7`), com acento framboesa contido (`#FDA3BE` / `#94234A`) para foco, seleção e ação principal. As categorias ocupam a área de cor num mapa contíguo sem fendas, enquanto o espaço `Livre` usa linhas horizontais esparsas de água (`1 DIP` a cada `8 DIP`) com placa opaca atrás do texto.

## Cores (todos os pares verificados em sRGB >= 4,5:1)

| Chave | Escuro | Claro | Uso |
|---|---|---|---|
| `Fundo` | `#121720` | `#F1F3F7` | janela base, linhas pares |
| `Painel` | `#1B222E` | `#FFFFFF` | menu lateral, barra superior, dock, diálogos, botões secundários, zebra |
| `Realce` | `#272F3E` | `#E3E8F1` | hover, seleção de menu/abas/linhas |
| `Borda` | `#394456` | `#BBC4D2` | divisores sutis e separadores horizontais `1 DIP` |
| `BordaControle` | `#8594A9` | `#556579` | contorno de botões, campos de busca, checkboxes e seletores |
| `Scrim` | `#A6000000` | `#990D1420` | véu opaco atrás de diálogos modais |
| `Texto` | `#F4F6FA` | `#151D2A` | texto principal (`>= 12,8:1`) |
| `Texto2` | `#B9C4D3` | `#465365` | metadados, caminhos, secundário (`>= 6,36:1`) |
| `Ambar` (Acento) | `#FDA3BE` | `#94234A` | ação principal, marca, sublinhado de aba, seleção |
| `Tinta` (SobreAcento) | `#24111A` | `#FFFFFF` | texto sobre `Ambar` (`9,54:1` / `8,08:1`) |
| `Vermelho` (Perigo) | `#B22139` | `#A81935` | exclusão definitiva (texto `SobrePerigo` `#FFFFFF`, `>= 6,63:1`) |
| `CorFoco` | `#FDA3BE` | `#94234A` | anel de foco `2 DIP` |
| `CapacidadeTrilho` / `Uso` | `#374559` / `#FDA3BE` | `#CED7E5` / `#94234A` | barras de capacidade de disco e memória RAM |
| `RecGood` / `RecPartial` / `RecBad` | `#93DEAC` / `#F9D186` / `#FF9BAA` | `#18603B` / `#745000` / `#A81935` | estados em Recuperação (`>= 5,91:1`) |

### Treemap (12 blocos, todos >= 7,27:1)
- `CatSystem`: `#384863` (`#FFFFFF`) / `#D2DBF0` (`#101820`)
- `CatPrograms`: `#415970` (`#FFFFFF`) / `#D9E5EF` (`#101820`)
- `CatGames`: `#614970` (`#FFFFFF`) / `#EBDDF2` (`#101820`)
- `CatVideos`: `#9DC7D7` (`#101820`) / `#AAD6E4` (`#101820`)
- `CatImages`: `#A8D8BE` (`#101820`) / `#BCE3C8` (`#101820`)
- `CatDocuments`: `#D5BF94` (`#101820`) / `#F1D9A7` (`#101820`)
- `CatAudio`: `#CBB5E4` (`#101820`) / `#E2CDF0` (`#101820`)
- `CatArchives`: `#7C4453` (`#FFFFFF`) / `#F0D0D5` (`#101820`)
- `CatOther`: `#404C53` (`#FFFFFF`) / `#D6DFE2` (`#101820`)
- `CatSmall`: `#545568` (`#FFFFFF`) / `#DDE0EF` (`#101820`)
- `CatUnread`: `#D6AA8F` (`#101820`) / `#F5D7C3` (`#101820`)
- `LivreFundo` + `LivreLinha`: `#283449` + `#647389` (`#FFFFFF`) / `#E9EEF6` + `#A0AEC1` (`#101820`)

Alternância ao vivo entre **Escuro** e **Claro** na barra de título (`tema.txt` em `%LOCALAPPDATA%\Vazante`).

## Tipografia
Fontes estáticas embutidas (SIL OFL 1.1):
- **Schibsted Grotesk** (400, 500, 600, 700, 800): títulos (`26 DIP` Bold), títulos de modal (`20 DIP` SemiBold), seções, menus e textos (`16 DIP`).
- **IBM Plex Mono** (400, 500, 700): bytes, percentuais, contagens (`Arquivos`, `Itens`), `PID`, `Versão`, capacidade, totais e caminhos (`16 DIP` Medium).

## Forma e Componentes
- **Raios:** `6 DIP` em botões, abas, campos, itens de menu, tooltips e menus; `8 DIP` em contornos de grupo, dock e banners; `12 DIP` em diálogos modais; `0 DIP` em linhas de tabela e blocos do Treemap.
- **Marca 3.0 (*Margem revelada*):** base quadrada arredondada `x=3..29, y=3..29, r=6` (grade `32×32`) com recorte negativo (`EvenOdd`) de dois canais horizontais unidos por degrau; variante `LogoPequeno` alinhada a coordenadas pares para nitidez pixel-perfect em `16×16`.
- **Sidebar responsiva:** `200 DIP` (`< 1152`), `216 DIP` (`1152..1439`), `240 DIP` (`>= 1440`), com rolagem vertical automática e quebra de texto em 2 linhas para idiomas longos (alemão); seleção silenciosa em `Realce` + `SemiBold` sem faixa vertical colorida.
- **Treemap contíguo:** retângulos encostados (`Gap = 0`) com snapping coordenado em DIP inteiros; `>= 144×62` mostra nome + bytes; `>= 104×36` mostra só nome; abaixo disso usa tooltip e nome de automação; `Livre` exibe placa opaca `LivreFundo` atrás do texto sobre as linhas horizontais de água.
- **Dock "Dá para liberar":** largura total sob o Treemap, cabeçalho com `Total` + `Revisar limpeza`, aviso em linha própria e grade de até 3 colunas com alvos `>= 40 DIP`.
- **Interação:** hover troca preenchimento, pressed aplica contorno interno sem `ScaleTransform` nem deslocamento, foco usa anel `2 DIP` em `CorFoco`.

## Voz e Proibido
Sem travessão, sem emoji, frases literais. Um verbo só para apagar de vez: "Excluir". Proibidos: gradiente decorativo, vidro/blur/Mica, glow neon, tira lateral colorida, quadradinho de legenda, barra por linha de tabela, `ScaleTransform` em botões, diálogo do Windows e código de erro na tela.
