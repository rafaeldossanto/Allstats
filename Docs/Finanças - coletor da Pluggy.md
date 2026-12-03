# Finanças — coletor da Pluggy (T05)

Projeto `src/Cockpit.Sources.Finance`, testes em `tests/Cockpit.Sources.Finance.Tests`. Liga-se no host com `services.AddCockpitFinanceSource()` (depois de `AddCockpitCore` e `AddCockpitData`): registra o cliente tipado e o `FinanceCollector` como `ICollector`.

## O que o coletor faz

`SourceId = finance`, intervalo padrão de 6 h. Para cada Item ID das settings:

1. lê o item (`GET /items/{id}`) e as contas (`/accounts?itemId=`);
2. lê as transações de cada conta (`/v2/transactions`, paginação por cursor) desde a **última coleta com sucesso menos 30 dias**; na primeira vez, ou para um Item ID que ainda não tem contas gravadas, 365 dias;
3. lê as faturas dos cartões (`/bills?accountId=`) e os investimentos (`/investments?itemId=`);
4. faz upsert de tudo. Descrição e estabelecimento seguem em texto puro para o repositório, que os cifra.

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
- Sinal: conta corrente e poupança seguem o `type` (`DEBIT` sai, `CREDIT` entra; sem tipo, o sinal). **Cartão é o oposto**: valor positivo é compra (`Out`), negativo é pagamento ou estorno (`In`). O valor gravado é sempre positivo.
- Datas: um timestamp exatamente às 00:00 UTC é uma data de calendário e mantém o dia; qualquer outro é um instante real e é lido em `America/Sao_Paulo`. Data sem horário (`2026-12-10`) vale 00:00 UTC; timestamp sem fuso vale UTC; outro formato é erro.
- Dinheiro em `decimal`, arredondado ao centavo, meio para o par (como o `Money` do Wallet).
- Tipo da conta, status do item, tipo do investimento e a tabela de bancos do Meu Pluggy (código COMPE antes da primeira barra; XP e Rico pelo nome da conta).
- Faturas e investimentos recusados (403 com a chave aceita) não derrubam a coleta e não apagam o que já estava gravado.
- Posição de investimento totalmente resgatada fica com saldo zero.

## O que ficou de fora ou muda

- **Reconciliação da janela.** O Wallet marca como removida a transação que existe na janela e não veio (a Pluggy pode apagar e recriar o ID). Os repositórios da T02 não têm remoção, então a transação recriada pode aparecer duas vezes. Fica para uma tarefa que acrescente remoção ao `IFinanceTransactionRepository`.
- **Estado da fatura.** A Pluggy só entrega faturas fechadas e não diz se foram pagas. Vencimento de hoje em diante vira `Closed`; vencimento passado vira `Paid`. O saldo do cartão é o que mostra a dívida de verdade.
- **Janela por item.** Além do "desde a última coleta", um Item ID que ainda não tem contas gravadas lê 365 dias, para um item novo não nascer com só 30.
- **Estabelecimento.** O Wallet não lê `merchant`; o Cockpit guarda `merchant.name` (ou `businessName`) cifrado.
- Não vieram: webhooks, connect token, exclusão de item, auditoria de chamadas, limites de uso do "Atualizar" (o agendador e o `Retry-After` cuidam disso) e o número final da conta.
