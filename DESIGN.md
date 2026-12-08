# Vazante: sistema de design (direção C, mapa de blocos)

Escolhida pelo dono. Referência: `09_Referencias-e-Pesquisa/direcao-C.png` no kit de apresentação.
Fonte única no código: `src/Vazante.App/Theme.xaml` (cores, estilos) e `Ui.cs` (escala, mapa de blocos).

## Ideia
O disco é um mapa: a área do bloco é proporcional aos bytes. Blocos sólidos, tabelas densas, frase curta.
Sem número-herói: o total fica numa linha junto do botão que o usa.

## Cores
Paleta Coolors "Olive Garden Feast"; exclusão definitiva em "Fiery Ocean". CMYK é conversão direta, sem perfil de impressão.

| Chave | HEX | RGB | HSL | CMYK | Uso | Origem |
|---|---|---|---|---|---|---|
| Fundo | #1A2110 | 26, 33, 16 | 85, 35%, 10% | 21, 0, 52, 87 | janela | derivada |
| Painel | #283618 | 40, 54, 24 | 88, 38%, 15% | 26, 0, 56, 79 | painel, diálogos, linhas alternadas | Olive Garden Feast |
| Musgo | #606C38 | 96, 108, 56 | 74, 32%, 32% | 11, 0, 48, 58 | aba escolhida, contorno do livre, Programas | Olive Garden Feast |
| Texto | #FEFAE0 | 254, 250, 224 | 52, 94%, 94% | 0, 2, 12, 0 | texto, item ativo do menu, Sistema | Olive Garden Feast |
| Ambar | #DDA15E | 221, 161, 94 | 32, 65%, 62% | 0, 27, 57, 13 | ação principal, marca, total, Vídeos | Olive Garden Feast |
| Cobre | #BC6C25 | 188, 108, 37 | 28, 67%, 44% | 0, 43, 80, 26 | Jogos, contorno de falha | Olive Garden Feast |
| Vermelho | #C1121F | 193, 18, 31 | 356, 83%, 41% | 0, 91, 84, 24 | só exclusão definitiva | Fiery Ocean |
| Texto2 | #C9CFAE | 201, 207, 174 | 71, 26%, 75% | 3, 0, 16, 19 | texto secundário | derivada |
| Realce | #3D4D22 | 61, 77, 34 | 82, 39%, 22% | 21, 0, 56, 70 | botão comum, hover, linha marcada, Menores | derivada |
| Borda | #4B5A2A | 75, 90, 42 | 79, 36%, 26% | 17, 0, 53, 65 | contorno de pílula e de botão desligado, Não lido | derivada |
| Salvia | #A3AD70 | 163, 173, 112 | 70, 27%, 56% | 6, 0, 35, 32 | texto desligado, Outros | derivada |
| Tinta | #14190C | 20, 25, 12 | 83, 35%, 7% | 20, 0, 52, 90 | texto sobre blocos claros | derivada |
| Areia | #EBCB9A | 235, 203, 154 | 36, 67%, 76% | 0, 14, 34, 8 | Imagens | derivada |
| Folha | #D5DAB0 | 213, 218, 176 | 67, 36%, 77% | 2, 0, 19, 15 | Documentos | derivada |
| Capim | #89954F | 137, 149, 79 | 70, 31%, 45% | 8, 0, 47, 42 | Áudio | derivada |
| Barro | #D08A45 | 208, 138, 69 | 30, 60%, 54% | 0, 34, 67, 18 | Compactados | derivada |

Nenhum texto abaixo de 4,5:1 (medido na árvore visual). Só tema escuro.

## Tipografia
Schibsted Grotesk (OFL), TTFs estáticos embutidos: 400, 600, 700, 800.
Escala: 16 (mínimo, também o texto secundário), 17 (corpo e menu), 19, 26 (valor do bloco e título de diálogo), 38 (título).
Algarismos proporcionais: o modo tabular desta fonte abre espaço em volta da vírgula; colunas de número alinham à direita.

## Forma
Raio em dois passos: 8 (blocos, botões, linhas, painel, diálogo) e 4 (marcas pequenas); pílula só em abas e unidades.
Grade de 4; 16 a 24 entre grupos. Sem divisórias: separação por cor e respiro. Alvos de 40. Foco: contorno creme de 2.

## Componentes
- Menu lateral com item ativo em bloco claro, em quatro grupos separados só por espaço: ver, liberar, recuperar, acompanhar.
- Idioma: um controle só na barra de título (e na janela de instalação), com a lista no próprio idioma de cada um.
- Mapa de blocos (`Treemap`): corte ao meio por bytes, área visível proporcional. O que não cabe com o próprio texto
  vira o bloco "Menores" com a soma (dica lista os itens). Menos de um pixel não é desenhado. Livre é contorno tracejado.
- Seletor de unidade: a mesma pílula na Visão geral e no Armazenamento.
- Ordem da tela: unidade, abas, ações. Ação sobre seleção só aparece com algo marcado. "Esvaziar" é botão comum.
- Listas são tabelas com cabeçalho de coluna, linhas de 40, zebra, calha de rolagem reservada. Sem barra por linha.
- Painel "Dá para liberar": nome e valor por linha, uma linha de total, o aviso da quarentena e "Revisar limpeza".
- Dica só aparece quando o texto foi cortado.
- Estados: esqueleto na primeira carga, conteúdo anterior enquanto relê, erro com "Tentar de novo", vazio com marca,
  frase e a ação que sai dele. Botão desligado em diálogo é só contorno.

## Movimento
Entrada 180 ms (ease-out quart), saída 120 ms (diálogo e aviso), pressionar 0,97. Esqueleto e barra indeterminada
pulsam só quando o Windows permite animação (`SystemParameters.ClientAreaAnimation`).

## Voz
Sem travessão, sem emoji, frases literais. Um verbo só para apagar de vez: "Excluir". Subtítulo só quando o título não basta
(Limpeza: o espaço volta ao excluir da quarentena). Nunca prometer liberar espaço num clique.

## Proibido
Gradiente, vidro, tira lateral colorida, quadradinho de legenda, linha fina entre linhas de lista, número-herói,
diálogo do Windows, código de erro na tela.
