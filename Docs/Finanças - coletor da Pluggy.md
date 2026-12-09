# Finanças — coletor da Pluggy (T05) e regras de finanças (T06)

Projeto `src/Allstats.Sources.Finance`, testes em `tests/Allstats.Sources.Finance.Tests`. Liga-se no host com `services.AddAllstatsFinanceSource()` (depois de `AddAllstatsCore` e `AddAllstatsData`): registra o cliente tipado e o `FinanceCollector` como `ICollector`.

## O que o coletor faz

`SourceId = finance`, intervalo padrão de 6 h. Para cada Item ID das settings:

1. lê o item (`GET /items/{id}`) e as contas (`/accounts?itemId=`);
2. lê as transações de cada conta (`/v2/transactions`, paginação por cursor) desde a **última coleta com sucesso menos 30 dias**; na primeira vez, ou para um Item ID que ainda não tem contas gravadas, 365 dias;
3. lê as faturas dos cartões (`/bills?accountId=`) e os investimentos (`/investments?itemId=`);
4. faz upsert de tudo. Descrição e estabelecimento seguem em texto puro para o repositório, que os cifra;
5. reconcilia a janela de cada conta (abaixo).

No fim grava o retrato do dia em `finance_daily`: saldo total = contas correntes e poupanças; investido = soma dos investimentos; dívida de cartão = saldos dos cartões; patrimônio = saldo + investido − dívida. Só entram as contas dos Item IDs configurados, e o retrato não é gravado se nenhuma conta é conhecida.

## Erros

| Situação | Resultado |
|---|---|
| Client ID/Secret ou Item ID ausente | `NotConfigured` (nada é enviado à Pluggy) |
| 401 ou 403 | `Unauthorized`; um 401 num recurso renova a `apiKey` e tenta uma vez |
| 429 | `RateLimited`, com o `Retry-After` (segundos ou data) |
| falha de rede ou timeout (10 s) | `Network` |
| 5xx, outros 4xx, resposta ilegível | `ProviderError` |
| item pedindo ação, com falha, desatualizado ou com consentimento vencido | grava o que veio, grava o retrato e termina com `ProviderError`: "A conexão com o banco precisa ser atualizada no Meu Pluggy." |

Os erros de `ProviderError` de um item não impedem a leitura dos outros; os demais encerram a coleta na hora. As mensagens são fixas: nunca levam URL, ID, valor, descrição nem segredo, e o cliente não escreve log (o log de requisições do `HttpClient` é removido, porque imprimiria a URL com o Item ID).

## Regras do Wallet traduzidas

- `/auth` com `apiKey` de 2 h em memória, renovada 10 min antes; cabeçalho `X-API-KEY`; páginas de 500; `/v2/transactions` com `accountId`, `dateFrom`, `dateTo` e cursor `after` codificado de forma estrita.
- O cliente **não segue redirecionamentos** (`ApiHttpHandler`): um 3xx volta como falha, em vez de levar o cabeçalho `X-API-KEY` a outro domínio. Vale para todos os clientes de API (Pluggy, Google, Strava, Cloudflare).
- Sinal: conta corrente e poupança seguem o `type` (`DEBIT` sai, `CREDIT` entra; sem tipo, o sinal). **Cartão é o oposto**: valor positivo é compra (`Out`), negativo é pagamento ou estorno (`In`). O valor gravado é sempre positivo.
- Datas: um timestamp exatamente às 00:00 UTC é uma data de calendário e mantém o dia; qualquer outro é um instante real e é lido em `America/Sao_Paulo`. Data sem horário (`2026-12-10`) vale 00:00 UTC; timestamp sem fuso vale UTC; outro formato é erro.
- Dinheiro em `decimal`, arredondado ao centavo, meio para o par (como o `Money` do Wallet).
- Tipo da conta, status do item, tipo do investimento e a tabela de bancos do Meu Pluggy (código COMPE antes da primeira barra; XP e Rico pelo nome da conta).
- Faturas e investimentos recusados (403 com a chave aceita) não derrubam a coleta e não apagam o que já estava gravado.
- Posição de investimento totalmente resgatada fica com saldo zero.

## O que ficou de fora ou muda

- **Estado da fatura.** A Pluggy só entrega faturas fechadas e não diz se foram pagas. Vencimento de hoje em diante vira `Closed`; vencimento passado vira `Paid`. O saldo do cartão é o que mostra a dívida de verdade.
- **Janela por item.** Além do "desde a última coleta", um Item ID que ainda não tem contas gravadas lê 365 dias, para um item novo não nascer com só 30.
- **Estabelecimento.** O Wallet não lê `merchant`; o Allstats guarda `merchant.name` (ou `businessName`) cifrado.
- Não vieram: webhooks, connect token, exclusão de item, auditoria de chamadas, limites de uso do "Atualizar" (o agendador e o `Retry-After` cuidam disso) e o número final da conta.

## Reconciliação da janela (T06)

A Pluggy pode apagar uma transação e recriá-la com outro ID. Depois de ler a janela de uma conta, o coletor chama `IFinanceTransactionRepository.DeleteMissingAsync(conta, de, até, idsLidos)` e remove o que estava gravado naquele intervalo e não voltou (mesma ideia da marcação de "removida" do Wallet). Só remove quando **tudo** isto vale:

- o item está `Ready` e o consentimento não venceu; um item `UPDATING`, com erro, desatualizado ou com consentimento vencido nunca é reconciliado;
- a leitura da conta terminou sem falha (uma página que falha no meio não apaga nada);
- a Pluggy devolveu pelo menos uma transação para a conta (resposta vazia não apaga o histórico);
- o intervalo vai da data inicial da janela até **ontem**. Hoje fica de fora, porque a Pluggy data em UTC e o dia do Allstats é o de São Paulo: uma transação do fim do dia não pode ser apagada por engano.

Só as contas lidas são tocadas, e só dentro da janela; o que é mais antigo ou de outra conta fica como está. A contagem de gravados da coleta não inclui as remoções. A segunda coleta seguida não remove nada.

## Gasto real (T06)

"Gasto" (mês, categorias e maiores despesas do `FinanceOverview`) soma só as saídas (`Out`) e **não conta**:

- **transferência entre contas próprias**: categoria `Same person transfer`, nas duas pernas (a que sai de uma conta e a que entra na outra). Isto **não está no Wallet**, que não tem essa exclusão; foi pedido para o Allstats. A detecção é só pela categoria: duas pernas sem a categoria não são casadas por valor e data;
- **pagamento de fatura** (categoria `Credit card payment`) saindo de conta corrente ou poupança. O gasto do cartão já entra pelas compras; contar o pagamento dobraria o valor.

Compras no cartão contam. Um **estorno no cartão não abate** o gasto do mês nem da categoria, como no Wallet, que só soma saídas. O estorno abate apenas a fatura aberta (abaixo). Transações sem categoria ficam numa entrada só, "Sem categoria".

## Fatura aberta por ciclo (T06)

A Pluggy só entrega faturas fechadas, então a fatura em andamento é estimada a partir da última fatura **não aberta** do cartão (status diferente de `Open`, pago ou não):

- o ciclo começa no dia seguinte ao fechamento dessa fatura; o fechamento estimado e o vencimento estimado são o fechamento e o vencimento dela mais um mês (dia limitado ao fim do mês, 31/01 vira 28/02);
- sem data de fechamento, usa-se o vencimento menos 7 dias; fechamento em fim de semana é mantido como veio;
- o total é a soma das compras do cartão com data entre o início do ciclo e hoje, **menos** estornos e pagamentos recebidos (pagamentos de fatura ficam de fora da soma) e pode ficar negativo; um ciclo sem movimento dá zero;
- não há vínculo transação–fatura na Pluggy: as compras são atribuídas ao ciclo pela data;
- cartão sem nenhuma fatura fechada não tem fatura aberta nem próxima;
- a próxima fatura é a de vencimento mais próximo com status `Closed` ou `Overdue`;
- o limite disponível e o limite total vêm da conta do cartão (a Pluggy pode não informar).

## Contrato `FinanceOverview` (T06)

Cresceu de forma compatível com a tela da T03: `Cards` (lista de `CardOverview`: conta, instituição, nome, limite, disponível, dívida, `OpenBill` e `NextBill`), `CategorySpending.Label` e `TopExpense.CategoryLabel` (calculados). Nada existente mudou de forma. `FinanceCategories` (em `Allstats.Core.Overview`) traz a tabela de categorias do Wallet em português; categoria desconhecida mostra o texto original e a ausente, "Sem categoria".

## Demonstração (T06)

O `DemoDataGenerator` agora gera categorias com os nomes em inglês da Pluggy, transferências entre contas próprias nos dois sentidos, um pagamento de fatura (duas pernas), um estorno no cartão e compras dentro do ciclo aberto. A fatura futura da demonstração fica `Open` (aparece nos vencimentos) e é ignorada como base do ciclo.

## Limitações conhecidas

- Fatura vencida é gravada como `Paid` (a Pluggy não informa pagamento); o saldo do cartão é a dívida real.
- A transferência entre contas próprias só é reconhecida pela categoria da Pluggy.
