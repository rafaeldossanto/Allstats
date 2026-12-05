# Servidor MCP (T13)

O `Allstats.Mcp` é um servidor [MCP](https://modelcontextprotocol.io) remoto e **somente leitura** sobre o mesmo MongoDB do app. Ele deixa um assistente (o Claude, pelo conector personalizado) consultar finanças, uso de IA, sites, saúde e treinos do Strava. O servidor não grava nada no banco, nem cria a chave de dados: se ela não bater com a do banco, ele não sobe.

- Endpoint: `POST /mcp`, transporte HTTP *streamable* sem estado.
- Liveness: `GET /healthz` responde `ok`, sem token e sem tocar no banco.
- Qualquer outra rota responde 401 sem token e 404 com token.

## Ferramentas

Todas são marcadas como somente leitura e idempotentes. As datas usam `yyyy-MM-dd`; sem datas, valem os últimos 30 dias. Um intervalo aceita no máximo 400 dias, e as listas devolvem no máximo 1000 itens, avisando com `truncated: true` quando cortam. Um campo que não decifra volta `null`, com `decrypt_error: true`.

| Ferramenta | O que devolve |
|---|---|
| `allstats_status` | O dia de hoje, o estado de cada fonte (última coleta, último sucesso, tipo do último erro) e o dia mais recente guardado em cada área |
| `finance_overview` | O mesmo resumo do cartão de finanças |
| `finance_accounts` | Contas, com tipo, instituição e saldo |
| `finance_transactions` | Transações de um período (`from`, `to`, `account_id`, `limit`) |
| `finance_bills` | Faturas do cartão (`limit`) |
| `finance_investments` | Investimentos |
| `finance_daily` | Snapshots diários de saldo e patrimônio (`from`, `to`) |
| `ai_status` | O mesmo resumo do cartão de IA |
| `ai_usage_daily` | Uso diário por provedor (`from`, `to`, `provider`) |
| `sites_overview` | O mesmo resumo do cartão de sites |
| `sites_analytics_daily` | Requisições e visitantes por dia (`from`, `to`, `site`) |
| `sites_checks` | Checagens de disponibilidade (`site`, `hours` até 720, `limit`) |
| `health_overview` | O mesmo resumo do cartão de saúde |
| `health_daily` | Resumo diário: passos, sono, FC de repouso etc. (`from`, `to`) |
| `health_types` | Tipos de dado que existem no banco |
| `health_rollups` | Agregados diários de um tipo (`type`, `from`, `to`) |
| `health_intraday` | Janelas de 5 minutos de um tipo num dia (`type`, `date`) |
| `health_points` | Pontos brutos de um tipo (`type`, `from`, `to`, até 31 dias) |
| `strava_athlete` | Perfil, estatísticas e zonas |
| `strava_activities` | Atividades de um período (`from`, `to`, `limit`) |
| `strava_activity` | Detalhe de uma atividade e o resumo dos streams (`activity_id`) |

**O Strava sai sem lugar.** Mapa, polyline, coordenadas de início e fim e o stream `latlng` são removidos antes da resposta. Dos outros streams vão mínimo, média, máximo e 60 pontos reamostrados.

## Variáveis de ambiente

O servidor lê tudo do ambiente, nunca de um cofre, e nenhuma variável tem valor padrão para segredo. Os nomes de quando o app se chamava Cockpit (`COCKPIT_*`) ainda valem enquanto o `ALLSTATS_*` correspondente não existir.

| Variável | Obrigatória | O que é |
|---|---|---|
| `ALLSTATS_MONGO_URI` | sim | Connection string do Mongo, com usuário e senha |
| `ALLSTATS_DATA_KEY` | sim | A chave de dados do app, em Base64. É a mesma que está no Gerenciador de Credenciais como `Allstats:DataKey`: **nunca gere outra** para um banco que já tem dados |
| `ALLSTATS_MCP_TOKEN_SHA256` | sim | SHA-256 do token, em hexadecimal (64 caracteres). O token em si não fica no servidor |
| `ALLSTATS_MCP_TRUST_PROXY` | não | `true` atrás de um balanceador: o IP do cliente passa a vir do `X-Forwarded-For` |
| `ALLSTATS_MCP_REQUESTS_PER_MINUTE` | não | Limite por IP, de 1 a 10000 (padrão 120). Acima dele, 429 |
| `ALLSTATS_SETTINGS_DIR` | não | Pasta do `settings.json`. A imagem usa `/config` |
| `ALLSTATS_DATABASE` | não | Banco a ler, no lugar do `databaseName` do `settings.json` (padrão `allstats`). Um banco criado quando o app se chamava Cockpit: `cockpit` |
| `TZ` | não | Fuso do "hoje" nas respostas, por exemplo `America/Sao_Paulo` (padrão UTC) |

## Gerar o token

O token é uma senha longa e aleatória. Ela vai no conector do Claude; o servidor recebe só o hash. Os comandos mostram os dois valores no terminal e não gravam nada em arquivo.

PowerShell:

```powershell
$bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); $token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_'); "token:  $token"; "sha256: " + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($token)) | ForEach-Object { $_.ToString('x2') }))
```

bash:

```bash
token=$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '='); echo "token:  $token"; printf '%s' "$token" | sha256sum | cut -d' ' -f1 | sed 's/^/sha256: /'
```

Guarde o token no gerenciador de senhas. Para trocar, gere outro e atualize o hash no servidor; o antigo para de valer na hora.

## Rodar localmente

Com o `.env` preenchido (`ALLSTATS_MONGO_USER`, `ALLSTATS_MONGO_PASSWORD`, `ALLSTATS_DATA_KEY`, `ALLSTATS_MCP_TOKEN_SHA256`):

```powershell
docker compose -f compose.yaml -f compose.mcp.yaml up -d --build
```

O servidor fica só em `127.0.0.1:8080` (ou `ALLSTATS_MCP_PORT`). Para testar:

```powershell
curl.exe -s http://127.0.0.1:8080/healthz
```

O Claude não alcança `127.0.0.1`: o conector precisa de um endereço público com HTTPS. A hospedagem na nuvem fica para a T15.

## Ligar no Claude

Em claude.ai, *Configurações → Conectores → Adicionar conector personalizado*:

- URL: `https://<seu-host>/mcp`
- Autenticação: cabeçalho `Authorization` com o valor `Bearer <token>`

As chamadas chegam dos servidores da Anthropic, não do seu PC.

## Segurança

- **Somente leitura.** Nenhuma ferramenta grava; um teste confere que o banco fica igual depois de chamar todas.
- **Token com hash.** O servidor guarda só o SHA-256 e compara em tempo constante. Sem token ou com token errado, a resposta é 401 sem corpo útil.
- **Limite por IP** (120 por minuto por padrão), corpo de no máximo 1 MB e sem cabeçalho `Server`.
- **Logs sem dados.** O log de acesso registra método, rota, método JSON-RPC, nome da ferramenta, status, duração e IP, nunca argumentos ou respostas. Os logs internos do SDK do MCP, do ASP.NET Core e do driver do Mongo ficam em `Warning`, porque em nível de depuração eles escrevem as mensagens inteiras.
- **Mongo nunca público.** Só o servidor MCP fala com o banco, pela rede privada.
- **Na nuvem**, o balanceador termina o HTTPS e deve aceitar só as faixas de IP de saída da Anthropic (publicadas na documentação dela); ligue `ALLSTATS_MCP_TRUST_PROXY=true` só quando houver um balanceador na frente.
- **A chave de dados nunca é criada aqui.** Sem a marca do app no banco, sem a chave ou com uma chave diferente, o servidor recusa subir.
