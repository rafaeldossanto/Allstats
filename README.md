# Cockpit

Painel para Windows, open source, que junta numa tela só o que você acompanha no dia a dia:

- **Finanças**: saldo, patrimônio e gastos do mês, via Pluggy (Open Finance).
- **Uso de IA**: tokens e limites por assistente de IA, com o código do [MiniInfos](https://github.com/rafaeldossanto/MiniInfos).
- **Sites**: visitas, disponibilidade e validade do certificado, via Cloudflare.
- **Saúde**: passos, sono, frequência cardíaca e outras métricas, via Google Health API.

Nada é fixo para uma pessoa: contas, domínios e fontes são configuração, e haverá um modo demonstração com dados sintéticos.

> **Estado: em construção.** Por enquanto existe só o esqueleto da solução (projetos, testes, CI e o Mongo local). Ainda não há telas nem coletores.

## Requisitos

- Windows 10 ou 11
- [.NET SDK 10](https://dotnet.microsoft.com/download) (a versão fixada está em `global.json`)
- Git
- Docker, para o MongoDB local

## Como clonar

O código de IA do MiniInfos vem por submódulo:

```powershell
git clone --recurse-submodules https://github.com/rafaeldossanto/Cockpit.git
```

Se já clonou sem o submódulo:

```powershell
git submodule update --init
```

## Compilar e testar

```powershell
dotnet build -c Release
dotnet test -c Release
```

## MongoDB local

O banco roda num container e só aceita conexões de `127.0.0.1`. Usuário e senha são obrigatórios e **não têm valor padrão**.

1. Copie o modelo e preencha com valores seus (o `.env` fica fora do git):

   ```powershell
   Copy-Item .env.example .env
   ```

2. Edite `.env`: defina `COCKPIT_MONGO_USER` e `COCKPIT_MONGO_PASSWORD`. Se a porta 27017 estiver ocupada, defina também `COCKPIT_MONGO_PORT`.

3. Suba o banco:

   ```powershell
   docker compose up -d --wait
   ```

Os dados ficam no volume `cockpit-mongo`. Para parar: `docker compose down` (acrescente `-v` só se quiser apagar os dados).

## Varredura de segredos

O repositório é público, então toda mudança passa pelo [gitleaks](https://github.com/gitleaks/gitleaks), no CI e, se você quiser, antes de cada commit:

```powershell
git config core.hooksPath .githooks
```

O hook usa o `gitleaks` se ele estiver instalado; se não estiver, só avisa e deixa o commit passar (o CI continua sendo a barreira).

## Estrutura

```
src/Cockpit.App/    WPF: janelas e telas
src/Cockpit.Core/   domínio sem UI
src/Cockpit.Data/   acesso ao MongoDB
tests/Cockpit.Tests/
external/MiniInfos/ submódulo (somente leitura)
compose.yaml        MongoDB local
Docs/               plano e documentação
```

## Licença

[MIT](LICENSE)
