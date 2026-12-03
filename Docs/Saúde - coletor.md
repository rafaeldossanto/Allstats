# Saúde — login do Google e coletor (T10)

Projeto `src/Cockpit.Sources.Health`, testes em `tests/Cockpit.Sources.Health.Tests`. Liga-se no host com `services.AddCockpitHealthSource()` (depois de `AddCockpitCore` e `AddCockpitData`): registra o coletor `health` como `ICollector` (a cada **2 horas**), o login (`IHealthAccount`) e os clientes HTTP. Nenhum teste chama o Google nem abre um navegador: tudo usa respostas fictícias, um relógio falso e um listener em `127.0.0.1` de porta efêmera.

> **Confirmado vs. suposição.** Esta página separa o que foi **visto** nas páginas oficiais do Google (`developers.google.com/health` e `developers.google.com/identity/protocols/oauth2`, lidas em 2026-12-03) do que é **suposição** ainda por validar com a conta real. Quando a T09 estiver feita, o primeiro teste real fecha as suposições (veja "Para validar com a conta real").

## O que o dono precisa fazer (T09, uma vez)

1. No **Google Cloud Console**, crie um projeto e **ative a "Google Health API"** (`health.googleapis.com`).
2. Monte a **tela de consentimento** (*External*, você como usuário) e marque os três escopos de leitura:
   - `https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly`
   - `https://www.googleapis.com/auth/googlehealth.health_metrics_and_measurements.readonly`
   - `https://www.googleapis.com/auth/googlehealth.sleep.readonly`
3. **Publique o app como "Em produção"** (sem verificação: só você usa; o limite é 100 usuários). Em modo *Teste*, o refresh token vence a cada 7 dias e o Cockpit pede o login de novo toda semana.
4. Crie o **cliente OAuth**. Tente primeiro o tipo **"App para computador"** (*Desktop app*):
   - não precisa cadastrar redirecionamento; o Cockpit usa `http://127.0.0.1:<porta aleatória>/` e PKCE;
   - copie o **Client ID** e o **Client Secret** (num cliente de computador o segredo não é confidencial, mas o Cockpit o trata como segredo mesmo assim).
5. Se o Google recusar o tipo "App para computador" para a Health API, crie um cliente **"Aplicativo da Web"** (*Web Server*, o tipo que o guia de configuração da Health API descreve) e cadastre em "URIs de redirecionamento autorizados" **`http://127.0.0.1:PORTA/`** com uma porta fixa de sua escolha (por exemplo `53682`, entre 1024 e 65535). Depois, em Configurações → Saúde (Google), preencha "Porta fixa do login" com a mesma porta e salve.
6. No Cockpit, em **Configurações → Segredos**, salve o **Client ID** e o **Client Secret** (ficam no Gerenciador de Credenciais do Windows; variáveis de ambiente alternativas: `COCKPIT_GOOGLE_CLIENT_ID`, `COCKPIT_GOOGLE_CLIENT_SECRET`).
7. Em **Configurações → Saúde (Google)**, clique em **Entrar com Google**, escolha a conta e **deixe marcadas todas as permissões** pedidas. Se alguma faltar, o Cockpit recusa o login e avisa.
8. Abra o app **Google Health** com a mesma conta ao menos uma vez e confira que o relógio sincroniza (sem a conta vinculada a API responde `ACCOUNT_NOT_LINKED` e o Cockpit explica).

Quem baixar o Cockpit repete esses passos no próprio projeto do Google Cloud: não existe um cliente embutido.

## Login (OAuth 2.0 com PKCE, navegador do sistema)

| Passo | O que o Cockpit faz |
|---|---|
| 1 | Gera `code_verifier` (32 bytes aleatórios em base64url, 43 caracteres), `code_challenge` = `BASE64URL(SHA256(verifier))` (`S256`) e um `state` aleatório. |
| 2 | Abre um listener **só** em `127.0.0.1` (porta efêmera, ou a porta fixa das configurações). Usa `TcpListener` com uma resposta HTTP mínima, porque `HttpListener` pode exigir reserva de URL (administrador) no Windows. |
| 3 | Abre no navegador padrão `https://accounts.google.com/o/oauth2/v2/auth?client_id=…&redirect_uri=http://127.0.0.1:PORTA/&response_type=code&scope=<3 escopos .readonly>&code_challenge=…&code_challenge_method=S256&state=…&access_type=offline&prompt=consent`. |
| 4 | Espera **uma** volta (até 5 minutos, medidos com `TimeProvider`). Pedidos que não são a volta (por exemplo `/favicon.ico`) levam 404 e são ignorados. `state` diferente ou ausente **encerra o login** sem trocar o código. |
| 5 | Fecha o listener (a porta deixa de existir) e troca o código em `POST https://oauth2.googleapis.com/token` (formulário no corpo: `grant_type=authorization_code`, `code`, `code_verifier`, `client_id`, `client_secret`, `redirect_uri`). |
| 6 | Confere que os **três escopos** vieram e que houve `refresh_token`. Grava só o **refresh token** no cofre (`Cockpit:GoogleRefreshToken`). O **access token** fica apenas na memória (renovado com `grant_type=refresh_token` 2 min antes de vencer). |

Nunca vão para log, mensagem de erro, tela ou URL: o código de autorização, os tokens e o Client Secret. As mensagens de erro são textos fixos em português.

**Sair** apaga o refresh token do cofre e pede ao Google para revogá-lo (`POST https://oauth2.googleapis.com/revoke`, `token` no corpo; se falhar, o token local já foi apagado). Atenção: a documentação do Google diz que a revogação "remove todos os escopos concedidos ao projeto"; o Cockpit é o único cliente do seu projeto, então isso não afeta mais nada.

## Coletor `health` — a cada 2 horas

Grava em `health_daily` (um documento por **dia local**, `yyyy-MM-dd`). Para cada métrica, um pedido sequencial (com um intervalo mínimo de 250 ms entre pedidos, via `TimeProvider`, para ficar abaixo de 5 pedidos/s):

| Métrica | Pedido | Campo lido | Conversão |
|---|---|---|---|
| passos | `POST v4/users/me/dataTypes/steps/dataPoints:dailyRollUp` | `steps.countSum` (texto) | — |
| distância | `POST …/distance/dataPoints:dailyRollUp` | `distance.millimetersSum` | mm → km |
| minutos em zona ativa | `POST …/active-zone-minutes/dataPoints:dailyRollUp` | `activeZoneMinutes.sumInCardioHeartZone + sumInPeakHeartZone + sumInFatBurnHeartZone` | soma dos presentes |
| peso | `POST …/weight/dataPoints:dailyRollUp` | `weight.weightGramsAvg` | g → kg |
| FC de repouso | `GET …/daily-resting-heart-rate/dataPoints?filter=…` | `dailyRestingHeartRate.beatsPerMinute` | — |
| VFC | `GET …/daily-heart-rate-variability/dataPoints?filter=…` | `dailyHeartRateVariability.averageHeartRateVariabilityMilliseconds` | ms |
| SpO2 | `GET …/daily-oxygen-saturation/dataPoints?filter=…` | `dailyOxygenSaturation.averagePercentage` | % |
| sono | `GET …/sleep/dataPoints:reconcile?filter=…&pageSize=25` | `sleep.summary.minutesAsleep`, somado por dia | dia em que o sono **terminou** |

O corpo do `dailyRollUp` é `{"range":{"start":{"date":{year,month,day},"time":{…0}},"end":{…}},"windowSizeDays":1}` (`end` exclusivo, janelas de 1 dia). Os filtros usam só `>=`, `<` e `AND` (por exemplo `daily_resting_heart_rate.date >= "2026-03-01" AND daily_resting_heart_rate.date < "2026-03-11"`; no sono, `sleep.interval.civil_end_time`). As listas seguem `nextPageToken`.

- **Primeiro login: 90 dias.** Sem nenhuma coleta anterior bem-sucedida, lê 90 dias (hoje e os 89 anteriores; 90 é o limite de intervalo da API para esses tipos). As coletas seguintes leem do dia da última coleta bem-sucedida, no mínimo 7 dias e no máximo 90, para recolher sincronizações atrasadas do relógio.
- **Dia local.** Os dias do `dailyRollUp` e dos tipos diários são datas civis do fuso da conta, usadas como chegam. O dia do sono vem do horário de término do registro com o `endUtcOffset` do próprio registro (sem ele, o fuso do PC). "Hoje" é sempre o dia local do `TimeProvider`.
- **Sem dado não é zero.** Um dia sem nenhuma métrica não é gravado; uma métrica que a leitura não trouxe mantém o valor já gravado (mescla com o documento existente, pois o upsert substitui o documento inteiro).
- **Falha de uma métrica** (400/404 sem ser `ACCOUNT_NOT_LINKED`) não derruba as outras: elas são gravadas e o fim da coleta é um `ProviderError` que **nomeia as métricas** ("passos", "peso"…) sem dado nenhum.
- **429** (`RESOURCE_EXHAUSTED`): grava o que já foi lido e termina com `RateLimited`, com o `Retry-After` quando houver; sem ele, o backoff é o do agendador. **401**: renova o access token uma vez e repete. **403**: `Unauthorized` ("confira se a API do Google Health está ativada e entre de novo concedendo todas as permissões"). **5xx** e rede: erros fixos, sem URL.
- **Login perdido.** Se o Google responde `invalid_grant` ao renovar (token revogado ou vencido, inclusive os 7 dias do modo Teste), o Cockpit **apaga o refresh token do cofre** e a fonte passa a dizer "O login com o Google expirou ou foi revogado. Entre de novo." (`Unauthorized`): o cartão e a aba de saúde mostram esse aviso com o atalho para Configurações, **continuam exibindo os dados já guardados** e nada mais é pedido ao Google até um novo login. Sem login algum e sem coleta anterior, a fonte fica "não configurada".

## Tela

- **Configurações → Saúde (Google):** botões **Entrar com Google** / **Sair**, estado ("conectado (cofre)" / "não conectado"), a mensagem do último login e o campo opcional **Porta fixa do login** (só para o cliente tipo "Servidor web"). Depois de entrar, a coleta de saúde roda na hora (o histórico de 90 dias).
- **Cartão e aba de saúde:** o texto do estado do cartão passa a ser o aviso de "entrar de novo" (com "Abrir Configurações"); a aba mostra um aviso acima dos dados guardados, ou, sem dados, o estado vazio com a mesma orientação.

## O que foi confirmado nas páginas oficiais

- **Escopos** (`developers.google.com/health/scopes`): `https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly`, `….health_metrics_and_measurements.readonly` e `….sleep.readonly`. O escopo por tipo (passos e distância em atividade; FC, VFC, SpO2 e peso em métricas; sono em sono) vem da tabela de filtros.
- **`dailyRollUp`** (`…/reference/rest/v4/users.dataTypes.dataPoints/dailyRollUp`): é **`POST`** `https://health.googleapis.com/v4/users/me/dataTypes/{tipo}/dataPoints:dailyRollUp`; corpo com `range` (`start` inclusivo e `end` exclusivo, em data e hora civis), `windowSizeDays` (padrão 1), `pageSize` (padrão e máximo 90) e `pageToken`; resposta `{"rollupDataPoints":[…]}` com `civilStartTime`/`civilEndTime` e **um** campo de valor. O exemplo da página de filtros mostra o corpo com `date{year,month,day}` e `time{hours,minutes,seconds,nanos}`.
- **Valores** (páginas dos tipos): `steps.countSum` (texto), `distance.millimetersSum` (**milímetros**), `weight.weightGramsAvg` (**gramas**), `activeZoneMinutes.sumInCardioHeartZone/sumInPeakHeartZone/sumInFatBurnHeartZone`.
- **Sono** (guia de sono e de filtros): **não tem** `dailyRollUp`; as operações são `list`, `get`, `reconcile`, `create`, `update`, `batchDelete`. O ponto de dado traz `sleep.interval` (`startTime`, `endTime`, `startUtcOffset`, `endUtcOffset` como `"-14400s"`) e `sleep.summary.minutesAsleep` (texto, minutos). O filtro só aceita campos de **fim** (`sleep.interval.civil_end_time`), `>=`, `<` e `AND`; `pageSize` padrão e máximo **25**; a resposta traz `nextPageToken`. O guia recomenda `reconcile` para não contar em dobro.
- **Erros** (`…/rest/v4/errors`): `RESOURCE_EXHAUSTED` ↔ HTTP **429** ("Quota exceeded or rate limited"). `ACCOUNT_NOT_LINKED` (HTTP 400, `FAILED_PRECONDITION`) quando a conta não está vinculada ao app Google Health; `MISSING_OAUTH_SCOPE` → 403.
- **Configuração** (`…/health/setup`): ative a API no Cloud Console; o guia manda escolher **"Web Server"** em "De onde você está chamando?" e usar `https://www.google.com` como redirecionamento; apps novos têm limite de **100 usuários**; em modo Teste o refresh token vence em 7 dias; "ao implementar OAuth em apps móveis ou de computador, use sempre o navegador do sistema".
- **Dispositivos:** a página inicial diz que a API entrega dados do Fitbit, do Pixel Watch e de outros apps e dispositivos; **o Fitbit Air consta** nas listas de dispositivos de vários tipos (atividade, zona ativa, distância, sono, FC de repouso).
- **OAuth do Google** (`…/identity/protocols/oauth2/native-app`): endpoints `https://accounts.google.com/o/oauth2/v2/auth` e `https://oauth2.googleapis.com/token`; para apps de computador, redirecionamento em `http://127.0.0.1:porta` com "porta aleatória disponível" e tipo **"Desktop app"**; PKCE com `S256` (`code_challenge = BASE64URL(SHA256(verifier))`, verifier de 43 a 128 caracteres) e `code_verifier` na troca; `client_secret` é **opcional** no pedido de token; resposta com `access_token`, `expires_in`, `refresh_token`, `scope`, `token_type`; revogação em `https://oauth2.googleapis.com/revoke`. O redirecionamento deve ser **igual** a um cadastrado no cliente.

## O que é suposição (a validar com a conta real)

1. **Que o cliente "App para computador" é aceito pela Health API.** A documentação da Health API só descreve "Web Server" e não menciona "Desktop app", loopback nem PKCE. As páginas gerais de OAuth do Google valem para apps de computador, então o Cockpit tenta isso primeiro; se for recusado (`redirect_uri_mismatch`, `invalid_client`), use o cliente "Web Server" com a porta fixa (passo 5 acima). **Um cliente "Web Server" aceitar `http://127.0.0.1:PORTA/` também é suposição**: o guia geral só cita `http://localhost:8080` como exemplo para testes.
2. **Que o Google devolve `refresh_token` com `access_type=offline&prompt=consent`** num cliente de computador (a página de apps nativos diz que "refresh tokens são sempre devolvidos para apps instalados"; a de servidor web documenta `access_type=offline`). O Cockpit pede ambos.
3. **Pedir `client_secret` na troca.** Enviamos quando está salvo; a documentação diz "opcional".
4. **FC de repouso, VFC e SpO2 pelo `dataPoints` (lista), não pelo `dailyRollUp`.** A tabela de operações dos tipos diários só lista `list` e `reconcile` (sem rollup), enquanto a página do `dailyRollUp` cita `restingHeartRatePersonalRange` e `heartRateVariabilityPersonalRange` (faixa mínimo–máximo, sem média). Como a faixa não é o valor do dia, o Cockpit lê o ponto diário (`beatsPerMinute`, `averageHeartRateVariabilityMilliseconds`, `averagePercentage`). **Os nomes desses campos, a chave do ponto (`dailyRestingHeartRate`…) e o filtro `daily_oxygen_saturation.date` vêm de um resumo da referência, não de texto literal.** O filtro de `daily_resting_heart_rate.date` e `daily_heart_rate_variability.date` apareceu literalmente na página de filtros. Se o Google mudar, os testes de mapeamento (`HealthMapperTests`) mostram onde ajustar.
5. **"Minutos em zona ativa" = soma dos três campos** (`sumIn…HeartZone`). A documentação não traz um campo de total nem diz se o Google já pesa a zona de pico em dobro, como o app faz.
6. **Peso pelo `dailyRollUp`** (`weightGramsAvg`): visto na página do valor, mas a lista de operações do peso veio de um resumo.
7. **Limite de 5 pedidos por segundo por usuário.** **Não foi encontrado** nas páginas lidas (só a linha "429 Quota exceeded or rate limited" e a recomendação de backoff exponencial). O Cockpit espaça os pedidos em 250 ms e não presume `Retry-After`: usa o cabeçalho quando vier e, sem ele, o backoff do agendador.
8. **Paginação do `dailyRollUp`.** O corpo aceita `pageToken`, mas a resposta documentada não traz `nextPageToken`. O Cockpit segue `nextPageToken` se ele aparecer (até 20 páginas) e, como 90 dias cabem em um pedido de `pageSize` 90, não depende disso.
9. **O dia dos pontos do `dailyRollUp`** é a data civil do fuso da conta (o resumo da página de tipos diz "dia local do usuário"); não há campo de fuso no pedido.
10. **Unidade do sono** (`minutesAsleep` em minutos, como texto): vista em exemplos; a unidade da VFC (ms) vem do nome do campo.
11. **Dados do Fitbit Air chegam pela API:** a documentação lista o Fitbit Air, mas só a conta real confirma (a pendência da seção "Riscos" do plano).

## Para validar com a conta real (depois da T09)

1. Entre com o tipo "App para computador"; se falhar, troque para "Web Server" com porta fixa.
2. Confira a primeira coleta (90 dias): passos, distância, minutos em zona ativa, peso, FC de repouso, VFC, SpO2 e sono devem aparecer na aba Saúde. Uma métrica ausente aparece em "O Google recusou a leitura de: …" no estado da fonte.
3. Compare um dia com o app Google Health (principalmente minutos em zona ativa e sono).
4. Anote no PR/plano o que mudou (nomes de campos, tipo de cliente) e ajuste `HealthMapper` e os testes.

## Limites e pendências

- Sem sandbox: todos os ambientes da Health API são produção; por isso nenhum teste automático chama a API.
- O Cockpit lê só dados; os escopos são todos `.readonly`.
- Modo Teste do consentimento: refresh token de 7 dias. Publique em produção (sem verificação).
- Várias contas do Google não são suportadas: um login por vez (o novo login substitui o token).
