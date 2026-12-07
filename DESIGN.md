# Vazante — design

Conceito: carta de marés. A ocupação do disco é um nível d'água contra uma régua de profundidade. Seções abertas separadas por linha de 1px; sem cartões, gradiente, vidro, sombra ou emoji.
Base de paleta: ui-ux-pro-max (ferramenta de desenvolvedor, escura + verde-azulado + laranja de ação).

| Token | Cor | Uso |
|---|---|---|
| Fundo | #0F172A | janela |
| Superficie | #1E293B | trilho lateral, linha sob o mouse |
| Linha | #334155 | divisórias |
| Texto | #F8FAFC | principal |
| Texto2 | #A7B4C6 | secundário |
| Mare | #14B8A6 | ação, seleção, nível d'água (texto sobre ele: #0F172A) |
| Alerta | #F97316 | somente exclusão definitiva (texto sobre ele: #0F172A) |

Tipografia: IBM Plex Sans embutida (OFL), números tabulares. Corpo 13, secundário 12 (mínimo), título 24.
Medidas: espaçamento em múltiplos de 4; raio 4; alvo mínimo 32; foco visível 2px Mare.
Chrome: barra de título própria, scrollbar própria, diálogos próprios, sem MessageBox, sem tooltip amarelo.
Movimento: 150-200 ms ease-out só em entrada de tela e nível d'água; respeitar a opção do Windows de reduzir animação.
Idiomas: pt-BR, en, es, fr, de desde o primeiro texto.
Logo: três linhas de maré que baixam (a de cima cheia, as outras mais curtas), em Mare.
