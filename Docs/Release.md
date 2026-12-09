# Como gerar uma release

O dono empurra uma tag, o GitHub Actions monta o instalador e cria a release **como rascunho**, e o dono assina o instalador no PC, revisa e publica. Nenhuma sessão de IA cria tags, releases ou a chave de assinatura.

## Uma vez: a chave de assinatura

A atualização automática só instala o que você assinou. A chave privada fica só no seu PC, nunca no GitHub: quem conseguir mexer numa release (o token do workflow, a sua conta) ainda não consegue fazer o app rodar outro instalador.

1. Crie o par de chaves, na raiz do repositório:

   ```powershell
   dotnet run installer/release-signing.cs -- new-key
   ```

   Ele pede uma senha (12 caracteres ou mais), grava a chave privada cifrada em `%USERPROFILE%\.allstats-release\release-signing.key` (fora do repositório; `--key <arquivo>` escolhe outro lugar) e a chave pública em `installer/release-signing.pub`, e mostra a impressão digital da chave. Guarde uma cópia da chave privada e a senha num gerenciador de senhas: sem elas, os apps instalados não aceitam mais atualizações automáticas.
2. Faça commit só de `installer/release-signing.pub`, num PR para a `dev`. Sem esse arquivo o workflow de release para, e um app compilado sem ele não procura atualizações.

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
4. Assine o instalador do rascunho e envie a assinatura:

   ```powershell
   $pasta = Join-Path $env:TEMP "allstats-release"
   ```

   ```powershell
   gh release download v1.0.0 --pattern "Allstats-Setup.exe*" --dir $pasta
   ```

   ```powershell
   dotnet run installer/release-signing.cs -- sign --version 1.0.0 --installer (Join-Path $pasta "Allstats-Setup.exe")
   ```

   ```powershell
   gh release upload v1.0.0 (Join-Path $pasta "Allstats-Setup.exe.sig")
   ```

   O `sign` pede a senha, confere o instalador com o `.sha256` e a sua chave privada com `installer/release-signing.pub`, e só então grava `Allstats-Setup.exe.sig`. Para conferir um arquivo depois: `dotnet run installer/release-signing.cs -- verify --version 1.0.0 --installer <arquivo>`.
5. Abra a release em *Releases* no GitHub, confira os arquivos (instalador, `.sha256` e `.sig`) e as notas e clique em **Publish release**. Só depois de publicada, e com uma assinatura válida, ela aparece para a atualização automática.

Para gerar o instalador na sua máquina, sem instalar nada (precisa do Inno Setup 6):

```powershell
./installer/build.ps1 -Version 1.0.0
```

O resultado fica em `installer/dist/` (ignorado pelo git).

## Segurança

- O workflow só usa o `GITHUB_TOKEN`, sem outro segredo. As permissões padrão são `contents: read`; só o job `draft-release` escreve.
- As Actions estão fixadas por SHA do commit, com a versão em comentário. Ao atualizar uma, confira o SHA da nova versão.
- O Inno Setup vem na imagem do runner; se não estiver lá, o workflow o instala pelo Chocolatey (pacote da comunidade, sem versão fixada).
- O instalador não tem assinatura de código do Windows (não há certificado): o SmartScreen pode avisar. A atualização automática usa outra assinatura, a sua (ECDSA P-256), descrita abaixo.
- A chave privada nunca vai para o GitHub nem para o CI; o CI só compila a ferramenta de assinatura. Para trocar de chave, a nova chave pública precisa chegar numa versão assinada com a antiga. Se a antiga se perder, os apps instalados param de se atualizar sozinhos, e a versão com a chave nova precisa ser instalada à mão.

## Como a atualização automática decide

- Lê `GET https://api.github.com/repos/<dono>/Allstats/releases/latest`, que só devolve a última release **publicada e que não é pré-lançamento**. A API pública não mostra rascunhos, e o código ignora `draft` e `prerelease` de novo por garantia.
- Compara a versão da tag com a do app (`1.4` e `1.4.0` são a mesma).
- Procura o asset `Allstats-Setup.exe` em `https://github.com` e o SHA-256 dele: o campo `digest` que o GitHub calcula ou, se faltar, o conteúdo do `Allstats-Setup.exe.sha256`.
- Só oferece a release que traz `Allstats-Setup.exe.sig` com a sua assinatura, conferida com a chave pública embutida no app. A assinatura cobre a versão, o nome do instalador e o SHA-256: assinatura de outra chave, de outra versão ou de outro arquivo faz a release ser ignorada.
- Só baixa quando o usuário clica em "Atualizar", para uma pasta temporária, confere de novo o SHA-256 e a assinatura com o arquivo baixado e então roda o instalador com `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1`. Hash ou assinatura diferente: o arquivo é apagado e nada roda. Sem rede: nada acontece.
- Um app compilado sem `installer/release-signing.pub` nunca procura atualizações.
- O repositório é uma constante pública (`GitHubReleases.DefaultRepository`), não um segredo. Não há telemetria.

## O que o instalador faz e não faz

- Instala em `%LOCALAPPDATA%\Programs\Allstats`, sem administrador, e cria o atalho no menu Iniciar.
- "Abrir com o Windows" (opcional) cria `Startup\Allstats.lnk` com `--tray`, o mesmo atalho do botão em Configurações.
- O desinstalador remove o programa e o atalho de inicialização. **Não** apaga `%LOCALAPPDATA%\Allstats`, o cofre do Windows nem o banco. Numa desinstalação interativa ele só pergunta se quer apagar a pasta local, com "Não" como resposta padrão; numa silenciosa nunca apaga.
