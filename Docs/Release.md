# Como gerar uma release

O dono empurra uma tag, o GitHub Actions monta o instalador e cria a release **como rascunho**, e o dono revisa e publica. Nenhuma sessão de IA cria tags nem releases.

## Passo a passo

1. Garanta que a `main` (ou o commit que quer lançar) está verde no CI.
2. Crie e empurre a tag, no formato exato `vMAIOR.MENOR.PATCH`:

   ```powershell
   git tag v1.0.0
   git push origin v1.0.0
   ```

   A versão do app e do instalador vem **da tag**: nada é fixo no código. Uma tag fora desse formato (por exemplo `v1.0.0-rc1`) faz o workflow parar.
3. O workflow [`release.yml`](../.github/workflows/release.yml) roda (só para tags `v*` empurradas pelo dono do repositório):
   - `build` (Windows, só leitura): roda os testes de `Allstats.Tests`, publica o app self-contained `win-x64`, compila o `installer/Allstats.iss` com o Inno Setup e gera o `Allstats-Setup.exe.sha256`;
   - `draft-release` (único job com `contents: write`): confere o `.sha256` e cria a release como **rascunho** com o instalador e o `.sha256`.
4. Abra a release em *Releases* no GitHub, confira os arquivos e as notas e clique em **Publish release**. Só depois de publicada ela aparece para a atualização automática.

Para gerar o instalador na sua máquina, sem instalar nada (precisa do Inno Setup 6):

```powershell
./installer/build.ps1 -Version 1.0.0
```

O resultado fica em `installer/dist/` (ignorado pelo git).

## Segurança

- O workflow só usa o `GITHUB_TOKEN`, sem outro segredo. As permissões padrão são `contents: read`; só o job `draft-release` escreve.
- As Actions estão fixadas por SHA do commit, com a versão em comentário. Ao atualizar uma, confira o SHA da nova versão.
- O Inno Setup vem na imagem do runner; se não estiver lá, o workflow o instala pelo Chocolatey (pacote da comunidade, sem versão fixada).
- O instalador não é assinado (não há certificado de assinatura): o Windows SmartScreen pode avisar. O `.sha256` permite conferir o arquivo.

## Como a atualização automática decide

- Lê `GET https://api.github.com/repos/<dono>/Allstats/releases/latest`, que só devolve a última release **publicada e que não é pré-lançamento**. A API pública não mostra rascunhos, e o código ignora `draft` e `prerelease` de novo por garantia.
- Compara a versão da tag com a do app (`1.4` e `1.4.0` são a mesma).
- Procura o asset `Allstats-Setup.exe` em `https://github.com` e o SHA-256 dele: o campo `digest` que o GitHub calcula ou, se faltar, o conteúdo do `Allstats-Setup.exe.sha256`.
- Só baixa quando o usuário clica em "Atualizar", para uma pasta temporária, confere o SHA-256 e então roda o instalador com `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1`. Hash diferente: o arquivo é apagado e nada roda. Sem rede: nada acontece.
- O repositório é uma constante pública (`GitHubReleases.DefaultRepository`), não um segredo. Não há telemetria.

## O que o instalador faz e não faz

- Instala em `%LOCALAPPDATA%\Programs\Allstats`, sem administrador, e cria o atalho no menu Iniciar.
- "Abrir com o Windows" (opcional) cria `Startup\Allstats.lnk` com `--tray`, o mesmo atalho do botão em Configurações.
- O desinstalador remove o programa e o atalho de inicialização. **Não** apaga `%LOCALAPPDATA%\Allstats`, o cofre do Windows nem o banco. Numa desinstalação interativa ele só pergunta se quer apagar a pasta local, com "Não" como resposta padrão; numa silenciosa nunca apaga.
