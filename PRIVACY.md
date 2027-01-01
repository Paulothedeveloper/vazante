# Privacidade / Privacy

Contato / contact: contato@paulocodex.com

## Português

O Vazante roda só no seu computador. Não tem conta, telemetria nem anúncio. A única conexão de rede opcional acontece **somente quando você clica no botão Atualizar** no rodapé da barra lateral, consultando `api.github.com` / `github.com` (repositório oficial do Vazante) para verificar e baixar novas versões verificadas por SHA-256.

**O que ele lê**, quando você usa a tela correspondente: nomes, tamanhos e datas de arquivos e pastas; pastas de cache conhecidas; itens da sua Lixeira; lista de programas instalados; processos e memória; em Recuperação (com administrador), a tabela de arquivos de uma unidade NTFS.

**O que ele grava**, em `%LOCALAPPDATA%\Vazante`:

| Arquivo | Conteúdo |
|---|---|
| `diarios\*.jsonl` | origem e destino de cada arquivo movido, para desfazer |
| `atividade.jsonl` | histórico mostrado na tela Atividade |
| `idioma.txt`, `tema.txt`, `dicas.txt` | idioma, tema (escuro ou claro) e dicas já vistas |
| `vazante.log` | erros, com caminhos, nome de usuário e do computador removidos |

A quarentena fica na pasta `_VAZANTE-QUARENTENA` de outro disco interno com espaço (legível só pela sua conta, administradores e sistema) ou, sem outro disco, da própria unidade.

**Apagar:** ao desinstalar, a opção "Remover também preferências, histórico e registro de erros" (desmarcada por padrão) apaga os quatro últimos e os diários que não desfazem mais nada. A quarentena e os diários do que ainda dá para desfazer nunca são apagados.

## English

Vazante runs only on your computer. No account, telemetry or ads. The only optional network request happens **only when you click the Updates button** in the sidebar footer, querying `api.github.com` / `github.com` (the official Vazante repository) to check for and download SHA-256 verified releases.

**It reads**, when you use the matching screen: file and folder names, sizes and dates; known cache folders; your Recycle Bin items; installed programs; processes and memory; in Recovery (as administrator), the file table of an NTFS drive.

**It writes** to `%LOCALAPPDATA%\Vazante`: undo journals (`diarios`), activity history (`atividade.jsonl`), language, theme and seen tips (`idioma.txt`, `tema.txt`, `dicas.txt`) and an error log with paths, user and computer names removed (`vazante.log`). Quarantined files go to `_VAZANTE-QUARENTENA` on another internal drive with room (readable only by your account, administrators and the system) or, without one, on their own drive.

**Deleting:** the uninstaller option to also remove preferences, history and error log is unchecked by default. Quarantine and journals of anything you can still undo are never deleted.
