# Treinos — login do Strava e coletor

O Strava entra **dentro da aba Saúde**, como segunda fonte ao lado do Google: o Google dá o dia (passos, sono, FC de repouso, VFC…), o Strava dá o **treino** (esporte, pace, subida, esforço relativo, recordes, equipamentos, voltas e fluxos por segundo). Código em `src/Allstats.Sources.Health/Strava`, testes em `tests/Allstats.Sources.Health.Tests/StravaTests.cs`. `services.AddAllstatsHealthSource()` registra os dois coletores; o do Strava é a fonte `health.strava` ("Treinos (Strava)"), a cada **1 hora**.

Nenhum teste chama o Strava nem abre um navegador: respostas fictícias, relógio falso e listener em `127.0.0.1` de porta efêmera, como no Google.

## O que o dono precisa fazer (uma vez)

1. Em **strava.com/settings/api**, crie um app ("My API Application"):
   - *Application Name*: o que quiser (por exemplo "Allstats pessoal");
   - *Category*: "Data Importer" ou "Other";
   - *Website*: qualquer endereço seu (o Strava exige um);
   - ***Authorization Callback Domain*: `localhost`** (o Strava aceita `localhost` e `127.0.0.1` como domínio de volta; o Allstats usa `http://127.0.0.1:<porta aleatória>/`).
2. Copie o **Client ID** e o **Client Secret** da página do app.
3. No Allstats, em **Configurações → Segredos**, salve "Strava: Client ID" e "Strava: Client Secret" (Gerenciador de Credenciais do Windows; alternativas por variável de ambiente: `ALLSTATS_STRAVA_CLIENT_ID`, `ALLSTATS_STRAVA_CLIENT_SECRET`).
4. Em **Configurações → Treinos (Strava)**, clique em **Entrar com Strava** e **deixe marcada** a opção de ver os dados das atividades (inclusive as privadas). Sem `activity:read_all` o Allstats recusa o login e avisa.

Quem baixar o Allstats cria o próprio app no Strava: não existe um cliente embutido. A assinatura paga não muda a API (os limites de pedidos são do app, não da conta), mas alguns campos — por exemplo o esforço relativo e algumas análises — só vêm preenchidos para assinantes.

## Login (OAuth 2.0, navegador do sistema)

| Passo | O que o Allstats faz |
|---|---|
| 1 | Abre um listener **só** em `127.0.0.1`, porta efêmera, e gera um `state` aleatório. |
| 2 | Abre no navegador `https://www.strava.com/oauth/authorize?client_id=…&redirect_uri=http://127.0.0.1:PORTA/&response_type=code&approval_prompt=auto&scope=read,profile:read_all,activity:read_all&state=…`. |
| 3 | Espera **uma** volta (até 5 minutos). `state` diferente encerra o login. A volta traz `scope` com o que o dono deixou marcado; sem `activity:read_all`, nada é trocado nem guardado. |
| 4 | Fecha o listener e troca o código em `POST https://www.strava.com/oauth/token` (formulário: `client_id`, `client_secret`, `code`, `grant_type=authorization_code`). |
| 5 | Grava só o **refresh token** no cofre (`Allstats:StravaRefreshToken`). O access token (6 h) fica na memória e é renovado com `grant_type=refresh_token` antes de vencer. **O Strava pode trocar o refresh token a cada renovação**: o Allstats grava sempre o último que recebeu. |

**Sair** apaga o refresh token e chama `POST https://www.strava.com/oauth/deauthorize` (o app some de "Meus apps" no Strava). A mensagem diz se o Strava confirmou; se não confirmou, ela fica em vermelho e aponta `strava.com/settings/apps`. No modo "Coleta no servidor", o worker sai primeiro, porque o token que vale é o dele, trocado a cada renovação (`Docs/Servidor.md`, "Sair de uma conta no modo remoto"). Um refresh recusado (400/401) apaga o token e a fonte passa a "entre de novo"; o aviso "Entre de novo no Strava" aparece na Visão geral.

Nunca vão para log, mensagem, tela ou URL: o código, os tokens e o Client Secret. As mensagens são textos fixos em português.

## Coletor `health.strava` — a cada hora

Todos os pedidos são `GET` em `https://www.strava.com/api/v3/`:

1. **Atleta:** `athlete` (perfil, tênis e bicicletas com a distância de cada um), `athletes/{id}/stats` (totais recentes, do ano e de sempre) e `athlete/zones` (zonas de FC e potência). Guardados juntos em `strava_athlete`.
2. **Lista de atividades:** `athlete/activities?per_page=200&page=N`. Na primeira coleta, **todo o histórico**; depois, a partir da atividade mais nova menos **30 dias** (para pegar edições: nome, esporte, equipamento). Uma atividade guardada nessa janela que o Strava não lista mais foi apagada lá e é apagada aqui (com os fluxos).
3. **Detalhe e fluxos**, para cada atividade que ainda não os tem (as mais novas primeiro, até **30 por coleta**):
   - `activities/{id}?include_all_efforts=true`: calorias, voltas, parciais por km, segmentos, melhores esforços (1 km, 1 milha, 5 km, 10 km, meia, maratona…), aparelho, descrição;
   - `activities/{id}/streams?keys=time,distance,latlng,altitude,velocity_smooth,heartrate,cadence,watts,temp,moving,grade_smooth&key_by_type=true`: os fluxos por segundo (atividades manuais não têm, e não são pedidas).

   Um histórico longo chega aos poucos: a cada hora entram mais 30 atividades completas.

**Limite de pedidos.** O Strava responde em cada pedido `X-ReadRateLimit-Limit`/`-Usage` (ou `X-RateLimit-*`) no formato "15 minutos,dia" (o padrão de um app é 100 leituras por 15 minutos e 1.000 por dia). O Allstats para de pedir detalhes quando faltam **10** pedidos na janela de 15 minutos ou **50** no dia, e retoma na coleta seguinte. Um 429 vira "limite de pedidos" com a espera do `Retry-After` (ou até o fim da janela de 15 minutos).

## O que fica guardado (MongoDB local)

| Coleção | Conteúdo | Cifrado (`IFieldProtector`) |
|---|---|---|
| `strava_activities` | Uma por atividade: dia local, início, esporte, números (distância, tempo, subida, velocidades, FC, cadência, potência, esforço relativo, calorias, recordes), melhores esforços, o JSON resumido e o detalhado. | `name`, `summary` (inclui o traçado do mapa), `detail` |
| `strava_streams` | Os fluxos por segundo de cada atividade. | `streams` (inclui as coordenadas GPS) |
| `strava_athlete` | Perfil, estatísticas e zonas. | `athlete`, `stats`, `zones` |

O traçado e as coordenadas ficam **só cifrados**; a tela não mostra mapa.

## Tela (aba Saúde → "Treinos · Strava")

**O Strava tem prioridade nos treinos.** A seção também mostra as sessões de exercício do Google Health (`exercise` em `health_points`, do último ano), mas **só as que o Strava não tem**: uma sessão do Google cujo horário se sobrepõe ao de uma atividade do Strava (com 2 minutos de folga para relógios diferentes, qualquer que seja o esporte de cada lado) é descartada, e fica a do Strava, com os números dele (`TrainingRules.Merge`). Assim uma corrida ou caminhada gravada nos dois aparece uma vez só. Uma sessão sem par no Strava entra com "· Google" depois do esporte, conta nas semanas, no ano e na sequência, e o título vira "Treinos · Strava e Google" (ou "· Google" quando só há treinos do Google). Os recordes e os equipamentos continuam só do Strava; o resto da aba (passos, distância do dia, sono, FC…) continua vindo do Google.

- **Esta semana:** distância (ou tempo, se nenhuma semana tem distância), atividades, tempo, subida, esforço relativo e a comparação com a média das 4 semanas anteriores.
- **Últimas 12 semanas:** barras por semana, a atual em azul.
- **Recordes de corrida:** o melhor tempo em cada distância padrão, com pace e data.
- **Atividades recentes:** data, esporte, nome (★ quando bateu recorde), distância, tempo, pace (corrida) ou velocidade (pedal), FC média e subida.
- **No ano:** total por esporte (corrida, pedal, natação, caminhada e trilha, outros).
- **Equipamentos:** tênis e bicicletas com a distância; para tênis ativos, uma barra de desgaste sobre 800 km.

Com os valores ocultos (o olho), nomes, números e o gráfico são mascarados. O estado da fonte Strava aparece na própria seção e **não muda** o estado da aba Saúde (quem usa só o Google continua vendo "atualizado").

## Limites e pendências

- Testado só com respostas fictícias; o primeiro login real confirma os campos (`suffer_score`, `best_efforts`, `calories` vêm no detalhe e dependem do aparelho e da assinatura).
- Um login por vez (o novo substitui o anterior).
- O Strava não manda atividades de outros atletas, segmentos de terceiros nem dados de clubes: o Allstats não pede.
