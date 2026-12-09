# Guia dos dados do Allstats

O Allstats junta num banco só as finanças (Pluggy, Open Finance), o uso de IA, os sites (Cloudflare e checagem própria), a saúde (Google Health) e os treinos (Strava) de uma pessoa. Este servidor só lê: nenhuma ferramenta muda nada.

## Por onde começar

- `allstats_overview`: tudo de uma vez, enxuto. Bom para "como estou?".
- `allstats_status`: se cada fonte está em dia. Se uma fonte está atrasada (`late: true`) ou com erro, os números daquela área podem estar velhos: diga isso na resposta.
- `allstats_alerts` e `allstats_agenda`: o que pede atenção agora e o que vem nos próximos dias.
- Para perguntas de soma ou comparação, prefira as ferramentas que agregam (`finance_spending`, `finance_cashflow`, `ai_usage_summary`, `health_summary`, `strava_totals`) a puxar listas longas e somar.

## Datas e horas

- Um dia é a data local, `yyyy-MM-dd`, no fuso do servidor (`allstats_status` mostra qual). Instantes (`*_at`, `start`, `end`) vêm em UTC.
- Sem datas, as ferramentas usam os últimos 30 dias até hoje. Um intervalo tem no máximo 400 dias. Várias aceitam `month` (`yyyy-MM`) no lugar de `from`/`to`; o mês atual vai até hoje.
- Comparações com o "período anterior": para um `month`, o mesmo trecho do mês anterior (dias 1 a 7 contra 1 a 7); senão, o mesmo número de dias logo antes.

## Limites das respostas

- Listas trazem `count` e `truncated`. `truncated: true` quer dizer que havia mais: estreite as datas, use um filtro ou um `limit` maior (até 1000).
- Uma resposta tem no máximo uns 90 mil caracteres: o que não cabe sai do fim da lista, com `truncated: true`.
- Um campo cifrado que não decifra volta vazio, com `decrypt_error: true`; o resto continua.

## Finanças

- Valores em `decimal`, na moeda da conta (`currency` em `finance_accounts`, normalmente BRL). Uma transação tem valor positivo e direção: `in` (entrada) ou `out` (saída).
- **Gasto** é dinheiro que saiu de verdade: compras no cartão e débitos em conta, **sem** pagamento de fatura (as compras já estão no cartão) e **sem** transferência entre contas próprias. Estorno no cartão não reduz o gasto. Transações pendentes contam. É a regra das telas do app; `counts_as_spending` diz se uma transação entra.
- **Entradas** (`finance_cashflow`) são dinheiro que entrou nas contas que não são cartão, sem transferência entre contas próprias e sem pagamento de fatura. Resgates de investimento podem aparecer como entrada, conforme a categoria que o banco mandar.
- **Faturas**: a Pluggy só entrega faturas fechadas (`finance_bills`). A fatura em aberto de cada cartão é uma estimativa pelo ciclo da última fechada (`finance_overview` → `cards`).
- **Patrimônio** = saldo das contas + investido − dívida de cartão. A fotografia diária (`finance_daily`) só existe a partir do primeiro dia de coleta: o Open Finance não devolve saldo passado.
- **Recorrentes** (`finance_recurring`) é uma estimativa pelos nomes das transações; confirme antes de afirmar que algo é assinatura.
- Categorias vêm como a Pluggy manda (em inglês) e com o nome em português (`category_label`). A tabela está no fim deste guia.

## Uso de IA

- Tokens por provedor e dia: entrada, saída, cache lido, cache escrito e total.
- Limites: uso da janela de 5 horas e da semana, em porcentagem, e quando cada janela reinicia (UTC). Acima de 100% o serviço bloqueia até reiniciar.
- Assinatura: plano, preço por ciclo, início e fim do ciclo e custo por milhão de tokens (preço dividido pelos tokens do ciclo).

## Sites

- Disponibilidade: checagem própria a cada 5 minutos (no ar ou fora, status HTTP, latência, dias até o certificado vencer), guardada por 30 dias.
- Acessos: visitas, páginas vistas, requisições, visitantes únicos e bytes por dia, da Cloudflare.

## Saúde

| Métrica | Unidade |
|---|---|
| `steps` | passos no dia |
| `active_zone_minutes` | minutos em zona ativa |
| `distance` | km |
| `resting_heart_rate` | bpm |
| `heart_rate_variability` | ms |
| `spo2` | % |
| `sleep_minutes` | minutos dormindo |
| `weight` | kg |

- O sono pertence ao dia em que a pessoa acordou. Horários de deitar e acordar em `health_sleep` já vêm no fuso local; em `health_daily`, em UTC.
- **Dívida de sono**: a soma do que faltou para a meta (padrão 8 h) em cada noite com registro. Uma noite longa não paga uma curta, e uma noite sem registro é desconhecida, não zero.
- O arquivo bruto do Google Health também está disponível: `health_types` lista os tipos; `health_rollups` (por dia), `health_intraday` (janelas de 5 minutos) e `health_points` (registros brutos, até 31 dias).

## Treinos (Strava)

- O Strava tem prioridade nos treinos: `strava_training` e o resumo geral incluem as sessões de exercício do Google Health (`source: google`, id 0) só quando nenhuma atividade do Strava cobre o mesmo horário, então um treino gravado nos dois aparece uma vez, com os números do Strava. `strava_totals` e `strava_activities` leem só o Strava.
- Grupos de esporte: `run` (Run, TrailRun, VirtualRun), `ride` (Ride, MountainBikeRide, GravelRide, EBikeRide…), `swim`, `walk` (Walk, Hike) e `other`.
- Distâncias em metros nas atividades e em km nos totais; tempos em segundos nas atividades e em horas nos totais; ritmo em min/km; velocidade em m/s nas atividades e km/h nos totais.
- **Sem lugar**: o perfil, as estatísticas, as zonas e o detalhe das atividades saem só com os campos de uma lista fixa. Mapas, coordenadas, cidade, estado, país, fuso, descrição, clubes, fotos, nome e id dos segmentos e o stream de posição nunca saem deste servidor; dos esforços em segmentos vão só os números.

## Privacidade

Os dados são pessoais. Use-os para responder a quem perguntou e não repita descrições de transações, valores de saúde ou nomes de atividades além do que a resposta precisa.
