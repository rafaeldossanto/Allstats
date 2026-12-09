# Sites — coletores (T08)

Projeto `src/Allstats.Sources.Sites`, testes em `tests/Allstats.Sources.Sites.Tests`. Liga-se no host com `services.AddAllstatsSitesSource()` (depois de `AddAllstatsCore` e `AddAllstatsData`): registra **dois** coletores como `ICollector`, a sonda HTTP e o cliente tipado da Cloudflare. Os dois leem os sites de `settings.json` (`sites`).

## Configuração

Cada site em `settings.json` pode ter estes campos (todos são identificadores, **nenhum é segredo**):

```json
{
  "sites": [
    {
      "id": "exemplo",
      "name": "Exemplo",
      "url": "https://exemplo.com",
      "cloudflareZoneId": "0123456789abcdef0123456789abcdef",
      "webAnalyticsSiteTag": "fedcba9876543210fedcba9876543210",
      "cloudflareAccountId": "00112233445566778899aabbccddeeff"
    }
  ]
}
```

| Campo | Para quê |
|---|---|
| `id` | chave do site no banco (`sites_daily.site`, `sites_checks.site`) |
| `url` | endereço checado pelo `sites.uptime` (`http` ou `https`) |
| `cloudflareZoneId` | site **com proxy** (nuvem laranja): números da zona |
| `webAnalyticsSiteTag` + `cloudflareAccountId` | site **sem proxy**, com o Web Analytics: visitas e páginas vistas. A consulta é por conta, então os dois são obrigatórios |

Um site pode ter os dois conjuntos. O token da Cloudflare **não** fica no arquivo: vai no Gerenciador de Credenciais (`Allstats:CloudflareApiToken`, pela tela de Configurações) ou na variável `ALLSTATS_CLOUDFLARE_API_TOKEN`.

### Token da Cloudflare, só leitura (passo a passo)

1. No painel da Cloudflare, abra **My Profile → API Tokens → Create Token → Create Custom Token**.
2. Dê um nome (por exemplo, `Allstats (leitura)`).
3. Em **Permissions**, acrescente:
   - **Zone → Analytics → Read** (zonas com proxy);
   - **Account → Account Analytics → Read** (Web Analytics).
4. Em **Zone Resources**, escolha *Include → Specific zone* (ou todas as zonas da conta) e, em **Account Resources**, *Include →* a sua conta. Não dê escrita a nada.
5. Crie o token e copie o valor **uma vez**: a Cloudflare não o mostra de novo. Cole-o na tela de Configurações do Allstats (ele só mostra "configurado").

Onde achar os identificadores:

- **Zone ID** e **Account ID**: na página de visão geral do domínio, na barra lateral direita, seção *API*.
- **Site tag do Web Analytics**: em *Web Analytics → Manage site*, é o último trecho do endereço da página (o `token` do script JavaScript **não** é o site tag). Esse dado vem de relatos da comunidade, não da documentação oficial: se a consulta voltar vazia, confira-o.

## `sites.uptime` — a cada 5 minutos

Para cada site com `id` e `url` válidos (`http`/`https`; ids repetidos valem uma vez), faz um `GET`:

- lê só os cabeçalhos da resposta (`ResponseHeadersRead`), com **10 s** de limite e até **5 redirecionamentos**; uma conexão nova por checagem, para o handshake TLS sempre acontecer;
- **só endereços públicos**: a sonda resolve o nome ela mesma e só conecta nos endereços públicos que obteve (`PublicAddress`), na primeira conexão e em cada redirecionamento, sem proxy. Loopback, redes privadas (10/8, 172.16/12, 192.168/16), 100.64/10 (CGNAT e Tailscale), link-local (169.254/16, onde fica o serviço de metadados da AWS), multicast, faixas reservadas e de documentação, e no IPv6 tudo fora de `2000::/3` (ULA, link-local) ficam de fora; um IPv4 dentro de IPv6 (mapeado ou NAT64) vale como IPv4. Um site que resolva ou redirecione para um desses endereços conta como fora do ar e **não recebe nenhuma conexão**. Na EC2 o worker usa a rede do host, então um site que mudasse de dono não consegue fazê-lo consultar serviços internos;
- **no ar** = status 2xx ou 3xx. 4xx, 5xx e "não respondeu" (recusou, esgotou o tempo, certificado rejeitado) gravam `isUp = false`. **Site fora do ar é dado, não erro do coletor**;
- **latência** em milissegundos até os cabeçalhos, medida com `TimeProvider.GetTimestamp`;
- **dias até o certificado vencer** (arredondado para baixo; negativo se já venceu) a partir do certificado apresentado no handshake. O callback de validação TLS só **registra** a validade e devolve o veredito normal (`SslPolicyErrors.None`): um certificado inválido continua derrubando a checagem, e os dias restantes ficam gravados;
- um laço de redirecionamentos termina no último 3xx, que conta como "no ar" (a regra é 2xx/3xx).

Grava em `sites_checks` (`site`, `at`, `isUp`, `httpStatus`, `latencyMs`, `certificateDaysLeft`; expira em 30 dias). Nenhum site configurado → `NotConfigured`. A sonda fica atrás de `ISiteProbe`, para testar com fake.

## `sites.analytics` — a cada 1 hora

`POST https://api.cloudflare.com/client/v4/graphql`, `Authorization: Bearer <token>`, um site por consulta, com as identificações em `variables` (nunca no texto da consulta).

**Zona** (`cloudflareZoneId`):

```graphql
query ($zoneTag: string, $from: Date!, $to: Date!) {
  viewer { zones(filter: { zoneTag: $zoneTag }) {
    httpRequests1dGroups(limit: 40, filter: { date_geq: $from, date_leq: $to }, orderBy: [date_ASC]) {
      dimensions { date }
      sum { requests pageViews bytes }
      uniq { uniques }
    }
  } }
}
```

**Web Analytics** (`webAnalyticsSiteTag` + `cloudflareAccountId`):

```graphql
query ($accountTag: string, $siteTag: string, $from: Date!, $to: Date!) {
  viewer { accounts(filter: { accountTag: $accountTag }) {
    rumPageloadEventsAdaptiveGroups(limit: 40, filter: { siteTag: $siteTag, date_geq: $from, date_leq: $to }, orderBy: [date_ASC]) {
      count
      sum { visits }
      dimensions { date }
    }
  } }
}
```

(No coletor a consulta vai numa linha só, como a Cloudflare pede.)

Mapeamento para `sites_daily`: zona → `requests`, `pageViews`, `uniqueVisitors` (`uniq.uniques`) e `bytes`; Web Analytics → `visits` (`sum.visits`) e `pageViews` (`count`). Quando o site tem os dois, as **páginas vistas e as visitas vêm do Web Analytics** (conta navegadores de verdade) e o resto vem da zona.

- **Janela:** um site que ainda não tem nenhum dia gravado nos últimos 30 dias lê **30 dias** (a janela termina hoje); depois, **os últimos 3 dias**, porque os dias recentes ainda mudam. Um site novo tem a sua própria janela de 30 dias.
- **O dia é a data da Cloudflare, em UTC** (`yyyy-MM-dd`), não o dia local do PC: perto da meia-noite de Brasília, o "hoje" da Cloudflare pode já ser o dia seguinte. As telas leem por dia local, então a diferença de até 3 horas aparece nesses dias de borda.
- A Cloudflare não devolve os dias sem tráfego: dentro da janela de uma consulta que deu certo, eles são gravados com **zero**. O que uma consulta que falhou não trouxe **mantém o valor já gravado**.

### Erros

| Situação | Resultado |
|---|---|
| sem token | `NotConfigured`: "O token da Cloudflare não está configurado." (nada é enviado) |
| nenhum site com zona, ou com site tag **e** ID da conta | `NotConfigured` |
| HTTP 401 ou 403 | `Unauthorized`, encerra a coleta |
| HTTP 429 | `RateLimited`, com o `Retry-After` (segundos ou data), encerra a coleta |
| rede ou tempo esgotado (20 s) | `Network`, encerra a coleta |
| HTTP 5xx, outro 4xx, JSON ilegível ou data inválida numa linha | `ProviderError` (resposta ilegível encerra a coleta; uma data inválida conta como erro do site) |
| `errors` no JSON do GraphQL de **um** site (dataset fora do plano, janela grande demais, zona que o token não vê) | segue com os outros sites, grava o que veio e termina com `ProviderError`: "A Cloudflare não devolveu os dados de um ou mais sites (o plano ou o período pode não permitir)." |

As mensagens são fixas, em português, e nunca levam domínio, zona, conta, token ou conteúdo da resposta. O cliente não escreve log e o log de requisições do `HttpClient` é removido. O texto dos `errors` do GraphQL nem é lido, porque pode citar a consulta.

## Limites e pendências

- **Os nomes do Web Analytics (`rumPageloadEventsAdaptiveGroups`, `siteTag`, `sum { visits }`, `count`, a dimensão `date`) não estão na documentação pública da Cloudflare.** Vêm de relatos e códigos de terceiros. A página oficial sobre o GraphQL (`developers.cloudflare.com/analytics/graphql-api/`) confirma o endpoint, o `Authorization: Bearer`, o formato `viewer { zones / accounts }`, o filtro `zoneTag`/`accountTag` e a forma do array `errors`. Ela **não cita** `httpRequests1dGroups`, mas descreve o conjunto vizinho `httpRequests1mGroups` com `sum { pageViews requests bytes }`, `uniq { uniques }`, `date_geq`/`date_leq` e uma dimensão `date`. Por isso a primeira coleta com a conta real é a prova final: se uma consulta falhar, o sintoma é o `ProviderError` do último item da tabela acima.
- A retenção do `httpRequests1dGroups` por plano não está na documentação lida; a janela de 30 dias é pequena de propósito. O Web Analytics guarda eventos brutos por pouco tempo e amostra os mais antigos, então o histórico do Allstats (o snapshot diário) é a cópia que importa.
- A documentação não cita o `Retry-After`; o coletor repassa o `Retry-After` ao agendador quando ele vier.
- O Web Analytics devolve números amostrados em sites pequenos (`sampleInterval`); o Allstats grava o que vem, sem corrigir.
- Fora desta tarefa: downloads das releases do GitHub (item opcional da T08) e o cartão da tela de Sites (T03).
