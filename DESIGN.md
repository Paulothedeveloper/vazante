# Vazante: sistema de design (direção C, mapa de blocos)

Escolhida pelo dono. Referência: `09_Referencias-e-Pesquisa/direcao-C.png` no kit de apresentação.
Fonte única no código: `src/Vazante.App/Theme.xaml` (cores, estilos) e `Ui.cs` (escala, mapa de blocos).

## Ideia
O disco é um mapa: o tamanho do bloco é o peso. Blocos sólidos, número grande, frase curta.

## Cores
Paleta Coolors "Olive Garden Feast"; exclusão definitiva em "Fiery Ocean".

| Chave | HEX | Uso | Origem |
|---|---|---|---|
| Fundo | #1A2110 | janela | derivada |
| Painel | #283618 | painel, linhas, diálogos | Olive Garden Feast |
| Musgo | #606C38 | seleção de aba, contorno do livre, Programas | Olive Garden Feast |
| Texto | #FEFAE0 | texto, item ativo do menu, Sistema | Olive Garden Feast |
| Ambar | #DDA15E | ação principal, marca, Vídeos | Olive Garden Feast |
| Cobre | #BC6C25 | Jogos, borda de aviso de falha | Olive Garden Feast |
| Vermelho | #C1121F | só exclusão definitiva e desinstalar | Fiery Ocean |
| Texto2 | #C9CFAE | texto secundário | derivada |
| Realce | #3D4D22 | botão comum, hover, linha marcada | derivada |
| Borda | #4B5A2A | contorno de pílula, trilho de barra, "Não lido" | derivada |
| Salvia | #A3AD70 | texto desligado, Outros | derivada |
| Tinta | #14190C | texto sobre blocos claros | derivada |
| Areia / Folha / Capim / Barro | #EBCB9A / #D5DAB0 / #89954F / #D08A45 | Imagens, Documentos, Áudio, Compactados | derivadas |

Nenhum texto abaixo de 4,5:1 (medido na árvore visual).

## Tipografia
Schibsted Grotesk (OFL), TTFs estáticos embutidos: 400, 600, 700, 800.
Escala: 15 (mínimo), 17 (corpo e menu), 19, 26 (valor do bloco e título de diálogo), 38 (título), 56 (número destaque).
Algarismos proporcionais: o modo tabular desta fonte abre espaço em volta da vírgula; colunas de valor alinham à direita.

## Forma
Raio 8 (blocos, botões, linhas), 12 (diálogo, painel), pílula (abas e unidades). Grade de 4.
Separação por cor e respiro, não por linha fina. Exceção: divisórias do painel "Dá para liberar", como na referência.
Alvos de 40 (mínimo 32 nos idiomas). Foco: contorno creme de 2.

## Componentes
Menu lateral com item ativo em bloco claro. Mapa de blocos (`Treemap`): corte ao meio por peso, com piso para o texto
caber; se não couber, faixas. Livre é contorno tracejado. Aviso é um bloco; falha ganha contorno cobre.
Estados: esqueleto na primeira carga, conteúdo anterior enquanto relê, erro com "Tentar de novo", vazio com marca e frase.

## Movimento
Entrada 180 ms (ease-out quart), saída 120 ms (diálogo e aviso), pressionar 0,97. Esqueleto e barra indeterminada
pulsam só quando o Windows permite animação (`SystemParameters.ClientAreaAnimation`).

## Voz
Sem travessão, sem emoji. Nunca prometer liberar espaço num clique: quarentena só libera na exclusão definitiva.

## Proibido
Gradiente, vidro, tira lateral colorida, linha fina entre linhas de lista, diálogo do Windows, código de erro na tela.
