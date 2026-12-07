# AGENTS.md

## Projeto
Vazante: WPF .NET 8. Motor em `src/Vazante.Core`, interface em `src/Vazante.App`, testes em `tests/`. Design em `DESIGN.md`, produto em `PRODUCT.md`.

## Regras
- Nunca testar em dado real: use `VAZANTE_SANDBOX` ou os testes. Nunca elevar em teste.
- Não afrouxar as proteções do motor (diário antes de mover, quarentena, identidade de arquivo, elevada só faz Recuperação).
- Texto visível nos 5 idiomas (`Strings.cs`), sem travessão e sem emoji. Plural: `{0|singular|plural}`.
- Fonte mínima 15; cores e estilos só do `Theme.xaml`.
- Versão só no `.csproj` do app.

## Fechamento de demanda
1. `dotnet build Vazante.sln -warnaserror`.
2. Motor e interface com 0 falhas (a interface mede o layout e grava `artifacts/telas`); olhar os prints.
3. Atualizar README, CHANGELOG e o vault do projeto.
4. Commit local. Push, publicação e instalação só com OK do dono.
