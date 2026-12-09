# Servidor: worker, MCP e banco na nuvem (T14)

Com o servidor, o banco sai do PC. Os dados ficam em dia 24 horas por dia, mesmo com o PC desligado, e o Claude lê tudo pelo servidor MCP.

```
                 ┌──────────── nuvem (rede privada) ─────────────┐
 Pluggy, Google, │  Mystats.Worker ──grava──► MongoDB ◄──lê── Mystats.Mcp ◄── HTTPS ── Claude
 Strava,         │  (finanças, saúde,                ▲                      (balanceador, só IPs
 Cloudflare ────►│   Strava, sites)                  │                       da Anthropic)
                 └───────────────────────────────────┼───────────────────────┘
                                                     │ Tailscale
                                              PC: Mystats (modo "Coleta no servidor")
                                              lê o banco, coleta só o uso de IA
```

- **`Mystats.Worker`** roda os coletores de finanças, Google Health, Strava e sites, com os mesmos intervalos, backoff e respeito ao `Retry-After` do app. Ele é quem escreve no banco, mas nunca cria a chave de dados: sem a marca do app no banco, ou com a chave errada, ele não sobe.
- **O uso de IA continua no PC**, porque lê arquivos locais. No modo "Coleta no servidor", o app coleta só isso e mostra o status das outras fontes a partir do que o worker gravou em `sync_runs`.
- **Uma fonte, um coletor.** Antes de cada coleta, o processo pega a trava da fonte em `collector_leases`. Quem não consegue pular aquela vez, sem contar como erro. O app e o worker usam a mesma trava, então um PC mal configurado não coleta em dobro. Isso importa principalmente para o Strava, que troca o refresh token a cada uso.
- Cada execução em `sync_runs` diz quem rodou (`holder`): `app:<id>` ou `worker:<id>`, com um id aleatório por processo, sem nome de máquina.

## Variáveis do worker

Só os nomes; os valores nunca entram no repositório.

| Variável | Obrigatória | O que é |
|---|---|---|
| `MYSTATS_MONGO_URI` | sim | Connection string do Mongo da nuvem |
| `MYSTATS_DATA_KEY` | sim, ou `mystats/DataKey` no cofre | A chave de dados do app, em Base64: **a mesma do PC** |
| `MYSTATS_SETTINGS_PATH` | sim | Caminho do `settings.json` do servidor (a imagem usa `/config/settings.json`) |
| `MYSTATS_VAULT` | não | `aws` para ler os segredos do AWS Secrets Manager |
| `MYSTATS_VAULT_AWS_PREFIX` | não | Prefixo dos segredos na AWS (padrão `mystats/`) |
| `AWS_REGION` | não | Região dos segredos. As credenciais vêm da role IAM da máquina, nunca de arquivo |
| `MYSTATS_DATA_DIR` | não | Pasta do arquivo de batimento do health check (a imagem usa `/tmp/mystats`) |
| `TZ` | sim | **O mesmo fuso do PC**, por exemplo `America/Sao_Paulo`. O dia de cada registro (saúde, gastos, IA) é o dia local: com outro fuso, o worker gravaria os dias com outra virada e sobrescreveria os do PC. O compose não sobe sem ele |

Sem `MYSTATS_VAULT=aws`, os segredos das fontes vêm só do ambiente (`PLUGGY_CLIENT_ID` etc., a lista está no `.env.example`). Os refresh tokens do Google e do Strava não têm variável de ambiente: eles precisam do cofre da AWS.

## O arquivo de configurações

O worker lê um `settings.json` no mesmo formato do app (`%APPDATA%\Mystats\settings.json`), só para leitura, e percebe quando ele muda (a cada 30 segundos). Ele traz a lista de sites e os Item IDs da Pluggy, por isso **fica fora do repositório** e nunca entra em commit. Com `demoMode` ligado, o worker se recusa a subir. O campo `collection.mode` não vale para ele: o worker roda todas as fontes que tem. O `databaseName` precisa ser o mesmo do app: com dados de quando o app se chamava Cockpit, ele é `cockpit`, e o `settings.json` do PC já diz isso.

## Segredos no AWS Secrets Manager

Cada segredo é um secret com o nome `mystats/<Chave>`, com o valor em texto puro: `mystats/PluggyClientId`, `mystats/StravaRefreshToken`, `mystats/DataKey` etc. A connection string do Mongo não vai para lá: o servidor tem a dele.

O worker lê com cache de 5 minutos e grava uma versão nova quando o Google ou o Strava trocam o refresh token. Para apagar, ele grava uma marca que vale como "vazio", em vez de excluir o secret, que a AWS deixaria bloqueado por dias.

Permissões IAM:

- **Role do worker:** `secretsmanager:GetSecretValue` só nos secrets das fontes (`PluggyClientId`, `PluggyClientSecret`, `CloudflareApiToken`, `GoogleClientId`, `GoogleClientSecret`, `GoogleRefreshToken`, `StravaClientId`, `StravaClientSecret`, `StravaRefreshToken`) e `secretsmanager:PutSecretValue` só nos dois refresh tokens. O cofre do worker pede à AWS só esses nomes; a chave de dados e a connection string do Mongo vêm sempre do ambiente. Na EC2, a stack de `Docs/AWS.md` já cria a role assim.
- **Seu usuário, para o `seed-secrets`:** `GetSecretValue`, `PutSecretValue` e `CreateSecret` em `arn:aws:secretsmanager:<região>:<conta>:secret:mystats/*`.

## Passo a passo (uma vez)

1. **Publique o projeto do Google como "Em produção"** (Google Cloud → tela de consentimento OAuth). Em "Teste", o refresh token vence a cada 7 dias, e o worker ficaria pedindo login.
2. **Copie os segredos do PC para a AWS**, no Windows, com um perfil AWS que tenha as permissões acima:

   ```powershell
   $env:AWS_PROFILE = "<seu-perfil>"; $env:AWS_REGION = "<sua-região>"; dotnet run --project src/Mystats.Worker -c Release -- seed-secrets
   ```

   Ele lê as entradas `Mystats:*` do Gerenciador de Credenciais. Se o app veio do Allstats ou do Cockpit, abra-o uma vez antes: é na primeira abertura que ele copia os segredos para os nomes novos. Ele mostra só o nome de cada chave e se foi `copiado` ou está `ausente`, nunca os valores. O que já existe na AWS é mantido, porque o worker pode ter trocado o token; `--overwrite` substitui. Depois de entrar de novo no Google pelo app, copie só aquela chave: `seed-secrets --overwrite --only GoogleRefreshToken`.
3. **Leve as configurações:** copie o seu `settings.json` para o servidor, fora do repositório, e aponte `MYSTATS_SETTINGS_PATH` para ele.
4. **Leve o banco com a mesma chave:** `mongodump` do Mongo local e `mongorestore` no da nuvem. Os campos sensíveis já estão cifrados e continuam assim; a marca da chave vai junto, por isso o worker e o MCP precisam da **mesma** `MYSTATS_DATA_KEY` do PC. Na EC2, siga o passo 8 de `Docs/AWS.md`. O dump leva os seus dados: gere-o na pasta temporária (nunca no repositório ou no OneDrive), passe só `--username` para a ferramenta pedir a senha, e apague o arquivo no fim.

   ```powershell
   $dump = Join-Path $env:TEMP "mystats-migracao.archive"
   ```

   ```powershell
   mongodump --uri "mongodb://127.0.0.1:27017/?authSource=admin" --username <usuário local> --db mystats --archive=$dump
   ```

   ```powershell
   mongorestore --uri "<uri do Mongo da nuvem, sem usuário e senha>" --username <usuário da nuvem> --nsInclude "mystats.*" --archive=$dump
   ```

   Troque `mystats` pelo `databaseName` do seu `settings.json` (`allstats` ou `cockpit` com dados de quando o app tinha esses nomes). Depois, `Remove-Item $dump`.
5. **Suba o worker e o MCP.** Na nuvem, numa EC2: siga `Docs/AWS.md`, que tem a ordem certa destes passos com a infraestrutura. Localmente, para testar:

   ```powershell
   docker compose -f compose.yaml -f compose.mcp.yaml -f compose.worker.yaml up -d --build
   ```

   O MCP não tem `settings.json`: com outro banco que não o `mystats`, ponha o nome dele no `.env` (por exemplo `MYSTATS_DATABASE=cockpit`).

6. **No app do PC:** aponte a connection string do Mongo para o banco da nuvem (pela Tailscale) e ligue "Coleta no servidor" em Configurações → Geral. A partir daí, o PC coleta só o uso de IA.

## Sair de uma conta no modo remoto

No modo "Coleta no servidor", o login que vale é o do servidor: o refresh token está no AWS Secrets Manager, e o do Strava muda a cada renovação. Por isso **Sair** (Configurações → Saúde ou Strava) passa pelo worker antes de dizer que deu certo:

1. O app grava um pedido em `sign_out_requests`, só com a fonte e a hora, sempre no banco real (mesmo no modo demonstração, porque o worker não lê a cópia `_demo`). Os pedidos somem sozinhos depois de 30 dias.
2. O worker lê os pedidos a cada 30 segundos. Para cada um, ele pega a trava da fonte em `collector_leases` com um dono próprio (`worker-sign-out:<id>`), então nenhuma coleta roda nem grava um token novo enquanto ele sai. Se uma coleta está com a trava, o pedido espera a rodada seguinte.
3. Ele revoga o acesso no provedor (Google: `revoke`; Strava: `deauthorize`), apaga o refresh token no Secrets Manager (a marca de "vazio") e confere que o cofre não tem mais o token. Depois grava o resultado: `Revoked` (apagado e revogado), `Deleted` (apagado, mas o provedor não confirmou), `NothingStored` (não havia login) ou `Failed` (o token continua lá). O log diz só a fonte e o resultado.
4. O app lê o resultado a cada 2 segundos, por até 2 minutos. Depois apaga a cópia do PC, revoga também com ela e só então mostra a mensagem, que diz só o que foi confirmado. Se ninguém confirmou a revogação, ou se o servidor não conseguiu apagar ou não respondeu, a mensagem fica em vermelho e diz onde tirar o acesso à mão: `myaccount.google.com/connections` ou `strava.com/settings/apps`. Um pedido sem resposta continua no banco, e o worker o atende quando puder.

Para voltar a coletar, entre de novo pelo app e copie só aquela chave: `seed-secrets --only GoogleRefreshToken` (ou `StravaRefreshToken`). Depois de sair, a AWS guarda só a marca de vazio, então não precisa de `--overwrite`.

## Saúde do worker

O worker regrava um arquivo de batimento a cada 30 segundos, só depois de subir direito. O `HEALTHCHECK` da imagem (`dotnet Mystats.Worker.dll --healthcheck`) passa enquanto ele tem menos de 2 minutos. Se a subida falhar (configuração, chave, banco), o processo escreve uma linha segura no log e sai com código 1.

Os logs nunca levam segredo, token, connection string, descrição de transação ou valor de saúde. Os logs internos do .NET, do `HttpClient` e do driver do Mongo ficam em `Warning`.
