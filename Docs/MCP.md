# Servidor MCP (T13)

O `Mystats.Mcp` é um servidor [MCP](https://modelcontextprotocol.io) remoto e **somente leitura** sobre o mesmo MongoDB do app. Ele deixa um assistente (o Claude, inclusive o Duet, pelo conector personalizado) consultar finanças, uso de IA, sites, saúde e treinos do Strava: os mesmos números das telas do app, as análises que somam e comparam períodos, e o arquivo bruto. O servidor não grava nada no banco, nem cria a chave de dados: se ela não bater com a do banco, ele não sobe.

- Endpoint: `POST /mcp`, transporte HTTP *streamable* sem estado.
- Liveness: `GET /healthz` responde `ok`, sem token e sem tocar no banco.
- Qualquer outra rota responde 401 sem token e 404 com token.

## Ferramentas

Todas são marcadas como somente leitura, não destrutivas, idempotentes e sem mundo aberto (`readOnlyHint`, `destructiveHint: false`, `idempotentHint`, `openWorldHint: false`), com título. As datas usam `yyyy-MM-dd`; sem datas, valem os últimos 30 dias. Um intervalo aceita no máximo 400 dias, e as listas devolvem no máximo 1000 itens, avisando com `truncated: true` quando cortam. Várias aceitam `month` (`yyyy-MM`) no lugar de `from`/`to`; o mês atual vai até hoje. Um campo que não decifra volta `null`, com `decrypt_error: true`.

**Tamanho das respostas.** O Claude corta o resultado de uma ferramenta em uns 150 mil caracteres (e o Claude Code em 25 mil tokens). Uma lista que passaria de 90 mil caracteres perde itens do fim e volta com `truncated: true`, sempre como JSON válido.

**Comparações.** As ferramentas que comparam com o "período anterior" usam, para um `month`, o mesmo trecho do mês anterior (dias 1 a 20 contra 1 a 20, como a tela de finanças); para `from`/`to`, o mesmo número de dias logo antes.

### Visão geral

| Ferramenta | O que devolve |
|---|---|
| `mystats_overview` | Tudo de uma vez, enxuto: finanças, IA, sites, saúde, treinos, avisos ativos e os próximos 7 dias. O primeiro passo para "como estou?" |
| `mystats_status` | O dia de hoje e o fuso, o estado de cada fonte (última coleta, último sucesso, tipo do último erro, falhas seguidas, intervalo e se está atrasada) e o dia mais recente guardado em cada área |
| `mystats_alerts` | Os avisos do sino, do mais urgente para o menos, com a explicação de cada um e os limites que disparam |
| `mystats_agenda` | O que vem nos próximos dias: faturas, limites de IA que reiniciam, ciclos de assinatura e certificados (`days` até 60, `limit`) |
| `mystats_activity` | O calendário de atividade (53 semanas) em tokens e em gastos, com os destaques (`metric`) |

### Finanças

"Gasto" é a regra do app: compras no cartão e débitos em conta, sem pagamento de fatura e sem transferência entre contas próprias.

| Ferramenta | O que devolve |
|---|---|
| `finance_overview` | O mesmo resumo da tela de finanças, com os cartões (fatura aberta estimada e próxima fatura fechada) |
| `finance_accounts` | Contas, com tipo, instituição, moeda e saldo |
| `finance_transactions` | Transações de um período, com busca por texto (sem diferenciar maiúsculas e acentos) e filtros de conta, categoria, direção, valor e só gastos; os totais somam tudo o que casou (`from`, `to`, `month`, `account_id`, `query`, `category`, `direction`, `min_amount`, `max_amount`, `spending_only`, `limit`) |
| `finance_spending` | Gastos agrupados por categoria, estabelecimento, conta, mês, semana, dia da semana ou dia, com a parte de cada grupo e a comparação com o período anterior (`group_by`, `compare`, mais os filtros) |
| `finance_cashflow` | Por mês: entradas, gastos, sobra, taxa de poupança e patrimônio no fim do mês (`months` até 24, `to_month`) |
| `finance_recurring` | Quem cobra todo mês ou toda semana: cadência, valores, próxima cobrança, se parece assinatura e se está ativo (`months`, `min_months`) |
| `finance_bills` | Faturas fechadas do cartão, com o nome do cartão (`limit`) |
| `finance_investments` | Investimentos, com a parte de cada um no total |
| `finance_daily` | Snapshots diários de saldo e patrimônio (`from`, `to`) |

### Uso de IA

| Ferramenta | O que devolve |
|---|---|
| `ai_overview` | O mesmo resumo da tela de IA: tokens de hoje, 7 e 30 dias, limites, quando reiniciam, plano e custo por milhão |
| `ai_status` | O estado de cada provedor como o coletor gravou |
| `ai_usage_daily` | Uso diário por provedor (`from`, `to`, `provider`) |
| `ai_usage_summary` | Tokens agrupados por provedor, mês, semana, dia da semana ou dia, com o dia de maior uso e a comparação com o período anterior |

### Sites

| Ferramenta | O que devolve |
|---|---|
| `sites_overview` | O mesmo resumo da tela de sites |
| `sites_analytics_daily` | Requisições e visitantes por dia (`from`, `to`, `site`) |
| `sites_checks` | Checagens de disponibilidade (`site`, `hours` até 720, `limit`) |

### Saúde e treinos

| Ferramenta | O que devolve |
|---|---|
| `health_overview` | O mesmo resumo da tela de saúde |
| `health_daily` | Resumo diário: passos, sono, FC de repouso etc. (`from`, `to`) |
| `health_sleep` | Noite a noite: duração, horários no fuso local, fases e eficiência; médias, horários médios, a meta e a dívida de sono do período e das últimas 7 noites |
| `health_summary` | Cada métrica no período: média, mínimo, máximo, total, último valor e a comparação com o período anterior |
| `health_types` | Tipos de dado que existem no banco |
| `health_rollups` | Agregados diários de um tipo (`type`, `from`, `to`) |
| `health_intraday` | Janelas de 5 minutos de um tipo num dia (`type`, `date`) |
| `health_points` | Pontos brutos de um tipo (`type`, `from`, `to`, até 31 dias) |
| `strava_training` | O bloco de treinos da tela de saúde: recentes, 12 semanas, sequência, totais do ano, recordes e equipamentos. Inclui as sessões do Google Health que o Strava não tem (`source: google`); o Strava tem prioridade |
| `strava_totals` | Atividades somadas por grupo de esporte, tipo, semana ou mês: distância, tempo, ritmo, velocidade, FC média, esforço e calorias, com a comparação com o período anterior (`group_by`, `sport`) |
| `strava_athlete` | Perfil, estatísticas e zonas |
| `strava_activities` | Atividades de um período (`from`, `to`, `limit`) |
| `strava_activity` | Detalhe de uma atividade (ou o resumo do Strava, se o detalhe ainda não veio) e cada série com mínimo, média, máximo e os pontos (`activity_id`, `samples`: 60 por padrão, até 20000; a série inteira se couber) |

**O Strava sai sem lugar.** O perfil, as estatísticas, as zonas e o detalhe das atividades passam por uma lista de campos permitidos (`StravaFields`): o que não está nela, inclusive um campo que o Strava venha a criar, fica de fora. Assim não saem mapa, coordenadas, cidade, estado, país, fuso, descrição, clubes, fotos, nome e id dos segmentos (dos esforços em segmentos vão só os números) nem o stream `latlng`. Dos outros streams vão mínimo, média, máximo e 60 pontos reamostrados.

## Prompts e guia

O servidor também oferece prompts prontos, que levam o assistente às ferramentas certas (não carregam dados):

| Prompt | Para quê |
|---|---|
| `resumo_do_dia` | Como está tudo hoje, com os avisos e o que vem |
| `revisao_semanal` | Os últimos 7 dias contra os 7 anteriores |
| `revisao_financeira` | Um mês de finanças (`month` opcional): categorias, estabelecimentos, sobra, assinaturas e faturas |
| `checkup_de_saude` | Saúde, sono e treinos (`days` opcional, de 7 a 90) |
| `uso_de_ia` | Uso de cada IA, limites e custo por milhão |

E um recurso, `mystats://guia` (Markdown): o que cada área guarda, as unidades, datas e fuso, a regra de gasto, a dívida de sono, os limites das respostas e a tabela de categorias da Pluggy com os nomes em português. As instruções do servidor apontam para ele.

## Variáveis de ambiente

O servidor lê tudo do ambiente, nunca de um cofre, e nenhuma variável tem valor padrão para segredo. Os nomes de quando o app se chamava Allstats ou Cockpit (`ALLSTATS_*`, `COCKPIT_*`) ainda valem enquanto o `MYSTATS_*` correspondente não existir.

| Variável | Obrigatória | O que é |
|---|---|---|
| `MYSTATS_MONGO_URI` | sim | Connection string do Mongo, com usuário e senha |
| `MYSTATS_DATA_KEY` | sim | A chave de dados do app, em Base64. É a mesma que está no Gerenciador de Credenciais como `Mystats:DataKey`: **nunca gere outra** para um banco que já tem dados |
| `MYSTATS_MCP_TOKEN_SHA256` | sim | SHA-256 do token, em hexadecimal (64 caracteres). O token em si não fica no servidor |
| `MYSTATS_MCP_TRUST_PROXY` | não | `true` atrás de um proxy: o IP do cliente passa a vir do `X-Forwarded-For`, mas só nas conexões vindas de `MYSTATS_MCP_TRUSTED_PROXIES` |
| `MYSTATS_MCP_TRUSTED_PROXIES` | com o anterior | IPs ou faixas CIDR do proxy, separados por vírgula. Na EC2, o endereço fixo do Caddy (`compose.cloud.yaml`). Sem ela, o servidor não sobe com `MYSTATS_MCP_TRUST_PROXY=true` |
| `MYSTATS_MCP_REQUESTS_PER_MINUTE` | não | Limite por IP, de 1 a 10000 (padrão 120). Acima dele, 429 |
| `MYSTATS_SETTINGS_DIR` | não | Pasta do `settings.json`. A imagem usa `/config` |
| `MYSTATS_DATABASE` | não | Banco a ler, no lugar do `databaseName` do `settings.json` (padrão `mystats`). Um banco criado quando o app se chamava Allstats ou Cockpit: `allstats` ou `cockpit` |
| `TZ` | sim | O mesmo fuso do PC e do worker, por exemplo `America/Sao_Paulo`: é ele que diz qual é o "hoje" e o mês corrente nas respostas. O compose não sobe sem ele |

## Gerar o token

O token é uma senha longa e aleatória. Ela vai no conector do Claude; o servidor recebe só o hash. Nenhum dos comandos grava em arquivo.

PowerShell, que põe o token na área de transferência (cole-o no gerenciador de senhas) e mostra só o hash:

```powershell
$bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); $token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_'); $token | Set-Clipboard; "sha256: " + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($token)) | ForEach-Object { $_.ToString('x2') })); Remove-Variable token
```

bash, que mostra os dois:

```bash
token=$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '='); echo "token:  $token"; printf '%s' "$token" | sha256sum | cut -d' ' -f1 | sed 's/^/sha256: /'
```

Guarde o token no gerenciador de senhas. Para trocar, gere outro, ponha o hash novo no servidor e **reinicie o MCP**: ele lê o hash só ao subir, então o token antigo vale até o reinício. Na EC2, `sudo mystats up mcp` recria o contêiner, e `sudo mystats check-token` confere qual token o servidor aceita (`Docs/AWS.md`). Localmente, `docker compose -f compose.yaml -f compose.mcp.yaml up -d mcp`.

## Rodar localmente

Com o `.env` preenchido (`MYSTATS_MONGO_USER`, `MYSTATS_MONGO_PASSWORD`, `MYSTATS_DATA_KEY`, `MYSTATS_MCP_TOKEN_SHA256`):

```powershell
docker compose -f compose.yaml -f compose.mcp.yaml up -d --build
```

O servidor fica só em `127.0.0.1:8080` (ou `MYSTATS_MCP_PORT`). Para testar:

```powershell
curl.exe -s http://127.0.0.1:8080/healthz
```

O Claude não alcança `127.0.0.1`: o conector precisa de um endereço público com HTTPS. A hospedagem na nuvem fica para a T15.

## Ligar no Claude (inclusive o Duet)

O conector é o mesmo em toda superfície do Claude que aceite conectores personalizados (claude.ai, os apps de desktop e de celular e o Duet). Em *Configurações → Conectores → Adicionar conector personalizado*:

- URL: `https://<seu-host>/mcp`
- Autenticação: credencial fixa no cabeçalho `Authorization`, com o valor `Bearer <token>`. O Claude aceita esse tipo (cabeçalho estático) em conectores personalizados; nunca ponha o token na URL.

As chamadas chegam dos servidores da Anthropic, não do seu PC, pelas faixas de saída dela: `160.79.104.0/21` e `153.61.208.0/20` (lista oficial em https://platform.claude.com/docs/en/api/ip-addresses). O transporte é HTTP *streamable* sem estado.

Depois de ligar, teste com o prompt `resumo_do_dia` ou pergunte "como estou hoje?": o assistente deve chamar `mystats_overview`.

## Segurança

- **Somente leitura.** Nenhuma ferramenta grava; um teste confere que o banco fica igual depois de chamar todas.
- **Token com hash.** O servidor guarda só o SHA-256 e compara em tempo constante. Sem token ou com token errado, a resposta é 401 sem corpo útil.
- **Limites.** Por IP, 120 pedidos por minuto (padrão). Para o servidor todo, 4 pedidos de cada vez e 32 esperando; acima disso, 429. O corpo vai até 1 MB, e a resposta não tem cabeçalho `Server`. As ferramentas pesadas leem só o que cabe na resposta: as listas de atividades do Strava não trazem o JSON bruto, e `health_points` lê um dia por vez e para quando a resposta enche.
- **Logs sem dados.** O log de acesso registra método, rota, método JSON-RPC, nome da ferramenta ou do prompt, status, duração e IP, nunca argumentos (nem o texto buscado) ou respostas. O corpo só é lido depois de conferido o token, e só até 64 KB, para achar o método e o nome da ferramenta. Os logs internos do SDK do MCP, do ASP.NET Core e do driver do Mongo ficam em `Warning`, porque em nível de depuração eles escrevem as mensagens inteiras.
- **Mongo nunca público.** Só o servidor MCP fala com o banco, pela rede privada; na EC2, com um usuário que só lê.
- **Na nuvem**, o proxy termina o HTTPS e deve aceitar só as faixas de saída da Anthropic (`160.79.104.0/21` e `153.61.208.0/20`; confira na lista oficial se mudaram). O `X-Forwarded-For` vale só nas conexões do proxy (`MYSTATS_MCP_TRUSTED_PROXIES`): quem chegar ao MCP por outro caminho não escolhe o próprio IP no limite por IP.
- **A chave de dados nunca é criada aqui.** Sem a marca do app no banco, sem a chave ou com uma chave diferente, o servidor recusa subir.
