# Cockpit

Painel para Windows, open source, que junta numa tela só o que você acompanha no dia a dia:

- **Finanças**: saldo, patrimônio e gastos do mês, via Pluggy (Open Finance).
- **Uso de IA**: tokens e limites por assistente de IA, com o código do [MiniInfos](https://github.com/rafaeldossanto/MiniInfos).
- **Sites**: visitas, disponibilidade e validade do certificado, via Cloudflare.
- **Saúde**: passos, sono, frequência cardíaca e outras métricas, via Google Health API, e treinos (pace, subida, recordes, equipamentos), via Strava.

Nada é fixo para uma pessoa: contas, domínios e fontes são configuração, e há um modo demonstração com dados sintéticos.

> **Estado: primeira versão.** As quatro áreas já coletam e aparecem na tela: finanças (Pluggy: saldo, patrimônio, gastos do mês e faturas), uso de IA, sites (checagem própria e Cloudflare) e saúde (Google Health API e treinos do Strava). A visão geral junta o principal de cada área, os alertas, o calendário de atividade e os próximos dias. Há modo demonstração, instalador e atualização automática. Limitações: o instalador não é assinado (o SmartScreen pode avisar) e o MongoDB é instalado à parte (veja "MongoDB local" abaixo).

## Instalar

Baixe o `Cockpit-Setup.exe` da [última release](https://github.com/rafaeldossanto/Cockpit/releases/latest) e rode. A instalação é por usuário, sem administrador, em `%LOCALAPPDATA%\Programs\Cockpit`, com atalho no menu Iniciar e a opção de abrir com o Windows (inicia escondido na bandeja). Ao lado do instalador há o `Cockpit-Setup.exe.sha256`: para conferir o arquivo, compare com `Get-FileHash .\Cockpit-Setup.exe -Algorithm SHA256`.

O Cockpit ainda precisa de um MongoDB (veja "MongoDB local" abaixo). Desinstalar não apaga o banco nem as credenciais do Gerenciador de Credenciais do Windows, e a pasta `%LOCALAPPDATA%\Cockpit` só é apagada se você responder "Sim" à pergunta do desinstalador (a resposta padrão é "Não").

### Atualização automática

Ao abrir e a cada 24 horas o app pergunta ao GitHub (API pública, sem conta, sem token e sem telemetria) se há uma release **publicada** mais nova. Rascunhos e pré-lançamentos são ignorados. Se houver, aparece um aviso discreto na janela; nada é baixado nem executado até você clicar em "Atualizar". Aí o instalador é baixado para uma pasta temporária, o SHA-256 dele é conferido com o da release (se não bater, o arquivo é apagado e nada roda) e só então ele roda em modo silencioso, fecha o app e abre a versão nova. Dá para desligar a checagem em Configurações. Detalhes e como gerar uma release: [Docs/Release.md](Docs/Release.md).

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

Os testes de `tests/Cockpit.Data.Tests` sobem um MongoDB descartável com Testcontainers, então precisam do Docker rodando. No CI eles rodam num job próprio em Linux, porque o runner Windows do GitHub não executa container Linux.

## Configuração

Tudo que não é segredo fica em `settings.json` (`%APPDATA%\Cockpit`): modo demonstração, nome do banco, liga/desliga e intervalo de cada fonte, Item IDs da Pluggy e a lista de sites. Os dados locais ficam em `%LOCALAPPDATA%\Cockpit`. Para trocar as pastas (por exemplo nos testes), defina `COCKPIT_SETTINGS_DIR` e `COCKPIT_DATA_DIR`.

**Segredos nunca vão para arquivo.** Ficam no Gerenciador de Credenciais do Windows (entrada `Cockpit:<nome>`), e a variável de ambiente correspondente serve de alternativa. O cofre tem prioridade sobre a variável. Só o módulo `Cockpit.Core/Config` lê cofre e ambiente.

| Segredo | Variável de ambiente |
|---|---|
| `MongoConnectionString` | `COCKPIT_MONGO_URI` |
| `PluggyClientId` | `PLUGGY_CLIENT_ID` |
| `PluggyClientSecret` | `PLUGGY_CLIENT_SECRET` |
| `CloudflareApiToken` | `COCKPIT_CLOUDFLARE_API_TOKEN` |
| `GoogleClientId` | `COCKPIT_GOOGLE_CLIENT_ID` |
| `GoogleClientSecret` | `COCKPIT_GOOGLE_CLIENT_SECRET` |
| `GoogleRefreshToken` | nenhuma (só o cofre) |
| `DataKey` | nenhuma (só o cofre) |

A `DataKey` (32 bytes aleatórios) cifra a descrição e o estabelecimento das transações. Ela é gerada uma única vez, quando o banco ainda não tem marca de chave. **Guarde uma cópia:** se o banco tiver dados cifrados e a chave sumir do cofre (ou for outra), o Cockpit para com um erro claro e não gera chave nova, porque isso deixaria os dados ilegíveis.

Instantes são gravados em UTC; o "dia" é a data local do PC (`yyyy-MM-dd`). Valores em dinheiro são `decimal` (gravados como `Decimal128`).

### Telas

Abra o `Cockpit.App` (`dotnet run --project src/Cockpit.App`). Sem connection string do MongoDB, o app mostra o painel "Primeiros passos": suba o banco (veja abaixo), cole a connection string (ela vai para o cofre e nunca mais aparece) e, se quiser, comece no modo demonstração. Se o banco cair, uma faixa no topo oferece "Tentar de novo". Cada área mostra o estado da sua fonte ("atualizado há 5 min", "atualizando…", "não configurado", erro ou "desligado") e um botão "Atualizar agora"; as telas releem o banco a cada 60 s e quando uma fonte termina com sucesso. O botão de olho no topo troca dinheiro e números de saúde por `••••` para compartilhar a tela. A instância é única por usuário e o app pode fechar para a bandeja.

Para verificar o app sem tocar nos seus dados, rode-o com `COCKPIT_SETTINGS_DIR` e `COCKPIT_DATA_DIR` numa pasta temporária, `COCKPIT_MONGO_URI` apontando para um Mongo descartável e `COCKPIT_VAULT_PREFIX` (**só para testes**) trocando o prefixo `Cockpit:` do cofre, por exemplo `Cockpit-Smoke-<guid>:`. Depois apague as entradas desse prefixo no Gerenciador de Credenciais.

### Alertas

A visão geral abre com uma faixa com o principal de cada área e, logo abaixo, a lista de alertas, cada um com um botão para a aba da área. Os alertas são: fatura não paga vencendo em até 3 dias, limite de IA acima de 90%, site fora do ar, certificado vencendo em menos de 14 dias, login do Google expirado e coleta atrasada (fonte ligada sem sucesso há mais de 3 intervalos dela). Fonte desligada ou não configurada não gera alerta. Os limites ficam em `settings.json`, na seção `alerts` (`billDueDays`, `aiLimitPercent`, `certificateDays`, `staleIntervalMultiplier`, `notificationsEnabled`).

O ícone da bandeja ganha um ponto vermelho e a contagem no texto, e o Windows mostra uma notificação só quando surge um alerta novo. O texto dela é genérico (por exemplo "Uma fatura vence em breve."), sem valor em dinheiro, valor de saúde nem nome, porque aparece na tela bloqueada. Em Configurações dá para desligar as notificações. No modo demonstração a lista aparece, mas nenhuma notificação é enviada.

### Modo demonstração

Com `demoMode` ligado o Cockpit usa o banco `cockpit_demo` (nunca o real), mostra dois sites fictícios e não roda nenhum coletor. O `DemoDataSeeder` preenche esse banco com 90 dias de dados sintéticos de todas as áreas, de forma determinística e repetível.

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
tests/Cockpit.Tests/       testes de unidade (Windows, sem Docker)
tests/Cockpit.Data.Tests/  testes com MongoDB real (Docker)
external/MiniInfos/ submódulo (somente leitura)
compose.yaml        MongoDB local
Docs/               plano e documentação
```

## Licença

[MIT](LICENSE)
