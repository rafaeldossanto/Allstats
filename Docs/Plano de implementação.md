# Allstats — plano de implementação

> Versão 1, 2026-12-02. Escrito para ficar no repositório público: nada aqui é dado pessoal.

## 1. O que é

Um painel para Windows que junta, numa tela só, o que o dono precisa acompanhar no dia a dia:

| Área | O que mostra | De onde vem |
|---|---|---|
| **Finanças** | saldo, patrimônio e evolução, gastos do mês por categoria, próximas faturas | Pluggy (Open Finance), lida direto pela API |
| **Uso de IA** | tokens de hoje, 5h, semana e ciclo por IA, % dos limites, assinaturas e custo por milhão de tokens | registros locais das IAs, com o mesmo código do MiniInfos |
| **Sites** | visitas e requisições por dia, se está no ar, tempo de resposta, validade do certificado | API GraphQL da Cloudflare + checagem própria |
| **Saúde** | passos, minutos em zona ativa, FC de repouso, VFC, SpO2, sono, peso | Google Health API (Fitbit) |

É **autocontido**: não depende do Wallet aberto nem do MiniInfos instalado. Refaz o mesmo comportamento, usando os dois como referência.

É **open source**. Qualquer pessoa pode baixar e usar com as próprias contas. Por isso nada é fixo para uma pessoa: domínios, Item IDs, IAs e contas são configuração, e há um **modo demonstração** com dados sintéticos.

## 2. Decisões

| # | Decisão | Por quê |
|---|---|---|
| D1 | **.NET 10 + WPF**, só Windows | O uso é no PC. O código do MiniInfos (C#) entra sem reescrever. |
| D2 | **Código de IA do MiniInfos por submódulo git** (`external/MiniInfos`), compilado como no `desktop/MiniInfos.Desktop.csproj` | É o mesmo código e o mesmo comportamento, sem cópia que diverge. Atualizar é subir o ponteiro do submódulo. |
| D3 | **MongoDB**, local num container durante a construção | Cada fonte tem um formato próprio, e documento evita migration. A nuvem fica para o fim (seção 7). |
| D4 | **Pluggy lida direto**, com a porta do Wallet traduzida para C# | A parte mais simples de portar: leituras REST. |
| D5 | **Acessos pela API da Cloudflare** | Os domínios já estão lá. Com proxy, a zona tem os números. Sem proxy, usa o Web Analytics. |
| D6 | **Saúde pela Google Health API** (`health.googleapis.com`, v4) | A API antiga do Fitbit foi desligada em 2026-11-02. A nova usa OAuth do Google. |
| D7 | **Repositório público**, com as regras da seção 4 | Como os outros projetos. |
| D8 | **Gráficos com LiveCharts2** (MIT) | Funciona em WPF e é mantido. |

## 3. Arquitetura

```
Allstats/
  src/
    Allstats.App/        WPF: janelas, cartões, bandeja, Configurações
    Allstats.Core/       domínio sem UI: config, agendador, coletores, regras
    Allstats.Data/       MongoDB: repositórios, índices, criptografia de campo
  tests/Allstats.Tests/
  external/MiniInfos/   submódulo (só leitura)
  compose.yaml          Mongo local, só em 127.0.0.1
  Docs/
```

**Fluxo.** Cada fonte tem um **coletor** (`ICollector`) com o seu intervalo. O coletor lê a fonte, grava no Mongo e registra a execução em `sync_runs`. As telas leem **só do Mongo**, nunca da fonte. Por isso o painel abre na hora e mostra o histórico mesmo sem rede.

**Coleções**

| Coleção | Chave única | Conteúdo |
|---|---|---|
| `finance_accounts`, `finance_transactions`, `finance_bills`, `finance_investments` | `(providerId)` | cópia da Pluggy, upsert |
| `finance_daily` | `(day)` | saldo e patrimônio do dia (o Open Finance não devolve saldo passado) |
| `ai_daily` | `(provider, day)` | tokens, limites lidos, assinaturas |
| `sites_daily` | `(site, day)` | visitas, requisições, páginas vistas |
| `sites_checks` | `(site, at)` | status, latência, dias até o certificado vencer; expira em 30 dias (índice TTL) |
| `health_daily` | `(day)` | um documento por dia com todas as métricas |
| `sync_runs` | `(source, startedAt)` | início, fim, status, erro sem dado pessoal |

**Criptografia de campo.** Descrições de transação e nomes de estabelecimento são gravados cifrados (AES-GCM). A chave de dados fica protegida por DPAPI (usuário do Windows). Isso já deixa o banco pronto para a nuvem: lá ele só veria texto cifrado.

## 4. Privacidade e segredos (colar em todo pedido de sessão)

- **Repositório público.** Nada pessoal em commit, PR, docs, fixture ou print: nomes fictícios (`Ana`), valores inventados, domínios `example.com`, IDs falsos.
- **Configuração num lugar só.** Variáveis de ambiente e o cofre só são lidos em `Allstats.Core/Config`. O resto recebe config injetada.
- **Segredos no Gerenciador de Credenciais do Windows**, com variável de ambiente como alternativa: credenciais da Pluggy, token da Cloudflare, cliente e refresh token do Google, connection string do Mongo. Nunca em arquivo do repositório nem em `settings.json`.
- **Nenhum segredo com valor padrão** em código, teste, fixture ou `compose.yaml`. `.env.example` só com nomes. `.env*` fora do git.
- **Nunca logar nem mostrar** segredo, token, connection string, descrição de transação ou valor de saúde. A tela de Configurações grava no cofre e mostra só "configurado".
- **Sessões de execução não leem dado real:** nem o Mongo local, nem `%LOCALAPPDATA%\Allstats`, `%LOCALAPPDATA%\MiniInfos`, `~/.claude`, nem as variáveis `PLUGGY_*`, `CLOUDFLARE_*`, `GOOGLE_*`, `ALLSTATS_*`. Testes usam dados fictícios e pasta temporária.
- **Nenhuma porta aberta para fora.** O Mongo publica só em `127.0.0.1` e exige usuário e senha. O login do Google abre um loopback efêmero, só durante o login.
- **Varredura de segredos:** gitleaks no CI e no pre-commit. No GitHub: secret scanning e push protection ligados.

## 5. Tarefas

Legenda: **S** = sessão de execução (Sonnet, esforço alto, em worktree), **D** = o dono faz (painel de terceiros, conta, segredo).

### Onda 0 — preparação (D)

**T00 — Repositório.** ✅ Feita em 2026-12-02: `Allstats` público no GitHub, com secret scanning e push protection ligados. A pasta local foi ligada a ele por `git init` e remoto SSH. Falta o primeiro commit (esta pasta `Docs`), que dá a base para as worktrees das sessões.

### Onda 1 — base (S, em sequência: tocam os mesmos arquivos)

**T01 — Esqueleto.** ✅ PR #1, integrada na `dev` em 2026-12-02. Solução .NET 10 com os 3 projetos e os testes. Submódulo do MiniInfos em `external/`. `compose.yaml` com Mongo 8 (`127.0.0.1:27017`, usuário e senha vindos do `.env`, volume nomeado). `.gitignore`, `.env.example`, `.gitleaks.toml`, hook de pre-commit, CI (build, testes, gitleaks), README, AGENTS.md com as regras da seção 4, licença igual à do MiniInfos.
*Pronto quando:* `dotnet build` e `dotnet test` passam; `docker compose up -d` sobe o Mongo só em loopback; o CI passa; o gitleaks não acha nada.

**T02 — Config, cofre, dados, modelo e consultas.** ✅ PR #2, integrada na `dev` em 2026-12-02. A base que todas as outras tarefas usam:
- módulo de config, com leitura de ambiente e do Gerenciador de Credenciais, e o catálogo de segredos;
- chave de dados no cofre e criptografia de campo AES-GCM;
- `TimeProvider` no lugar de relógio próprio;
- a interface `ICollector` e o agendador: intervalo por fonte, "atualizar agora", nunca duas coletas da mesma fonte ao mesmo tempo, backoff em erro e registro em `sync_runs`;
- `Allstats.Data` com **todos os documentos da seção 3**, repositórios e índices (inclusive o TTL);
- as **consultas de leitura de cada área** (`FinanceOverview`, `AiOverview`, `SitesOverview`, `HealthOverview`), que as telas usam;
- o modo demonstração: um banco separado preenchido com dados sintéticos das 4 áreas.

Com isso, as telas (T03) e os coletores (T04, T05, T08, T10) trabalham em paralelo sobre o mesmo contrato.
*Pronto quando:* os testes cobrem o cofre (com fake), a criptografia (ida e volta; chave ou campo errado falha), o agendador, os repositórios e as consultas (Mongo de teste via Testcontainers).

**T03 — Casca do app.** ✅ PR #5, integrada na `dev` em 2026-12-03. Janela principal com tema escuro (azul e limão, como o Wallet), cartões por área e uma aba por área. **As telas leem só as consultas da T02.** Por isso funcionam no modo demonstração e passam a mostrar dados reais assim que cada coletor grava no banco, sem mudar a tela. Estados de cada cartão: carregando, não configurado, erro, "atualizado há X min". Bandeja, abrir com o Windows, tela de Configurações (liga e desliga fontes; campos de segredo gravam no cofre e nunca mostram o valor). Se o Mongo não responder, a tela avisa e oferece subir o container.
*Pronto quando:* o app abre no modo demonstração com as 4 áreas preenchidas.

### Onda 2 — fontes (S, até 3 em paralelo; cada uma na sua pasta)

**T04 — Uso de IA.** ✅ PR #3, integrada na `dev` em 2026-12-03. Compilar os provedores do MiniInfos pelo submódulo, com a mesma lista de fontes do `desktop/MiniInfos.Desktop.csproj` (o mínimo que compila). Pasta de dados própria: definir `MINIINFOS_DATA_DIR` para `%LOCALAPPDATA%\Allstats\ai` antes do primeiro uso. Assim os livros-caixa nunca brigam com os do MiniInfos instalado. Importação única dos livros-caixa do MiniInfos, copiando os arquivos sem nunca escrever na pasta dele. Coletor a cada 1 min gravando `ai_daily` no formato da T02: tokens de hoje, 5h, semana e ciclo por IA, % dos limites, assinaturas e custo por milhão (via `SubscriptionDashboard`). Sem tela: o cartão da T03 já lê esse formato.
*Pronto quando:* os testes rodam com `MINIINFOS_DATA_DIR` temporário e registros fictícios.

**T05 — Finanças: leitura da Pluggy.** ✅ PR #4, integrada na `dev` em 2026-12-03. Portar de `Wallet/core/.../provider/` (`FinancialDataProvider`, `PluggyClient`, `PluggyDtos`, `PluggyMapper`, `PluggyDate`): `/auth` (apiKey de 2 h em cache), `/items/{id}`, `/accounts`, `/v2/transactions`, `/bills`, `/investments`, com paginação. Item IDs na configuração. Coletor 1 vez por dia (o Meu Pluggy atualiza a cada 24 h) e no "atualizar agora". Upsert por id do provedor e snapshot em `finance_daily`. Dinheiro em `decimal`, nunca `double`.
*Pronto quando:* os testes usam respostas HTTP fictícias, sem chamar a Pluggy.

**T06 — Finanças: regras e cartão** (depois da T05). ✅ PR #7, integrada na `dev` em 2026-12-03. Portar as regras do Wallet (o pedido da sessão traz o texto delas): saldo total, patrimônio e evolução, gastos do mês por categoria contra o mês anterior, próximas faturas pelos ciclos do cartão e maiores gastos.
*Pronto quando:* cada regra tem teste com datas de borda (virada de mês, fatura fechada e aberta).

**T07 — Sites: preparação na Cloudflare (D, uns 15 min).** Para cada domínio, ver se o registro do site está **com proxy** (nuvem laranja) ou **só DNS**. Criar um API token **só leitura**: *Zone → Analytics → Read* nas zonas e, se for usar o Web Analytics, *Account → Account Analytics → Read*. Onde não houver proxy, ligar o Web Analytics e colar o script no site; no MiniInfos, isso pede também uma linha na política de privacidade.

**T08 — Sites: coletor e cartão** (depois da T07). ✅ PR #6, integrada na `dev` em 2026-12-03, testada só com respostas fictícias; o teste com a conta real espera a T07. Cliente GraphQL (`api.cloudflare.com/client/v4/graphql`): por zona, requisições e visitantes únicos por dia; por site do Web Analytics, visitas e páginas vistas. Checagem própria a cada 5 min (status, latência, dias até o certificado vencer). Opcional: downloads das releases de repositórios configurados, pela API do GitHub. Snapshot diário, para não depender da retenção da Cloudflare.
*Pronto quando:* os testes usam respostas GraphQL fictícias.

**T09 — Saúde: preparação no Google Cloud (D, uns 20 min).** Criar um projeto, ativar a Google Health API, montar a tela de consentimento (*External*, o próprio dono como usuário) e marcar os escopos `…/auth/googlehealth.activity_and_fitness.readonly`, `.health_metrics_and_measurements.readonly` e `.sleep.readonly`. Criar o cliente OAuth. **Publicar como "Em produção" sem verificação** (só o dono usa; o limite é 100 usuários). Em "Teste", o refresh token vence a cada 7 dias. Quem baixar o Allstats faz o próprio projeto.

**T10 — Saúde: login, coletor e cartão** (depois da T09). ✅ PR #8, integrada na `dev` em 2026-12-03, testada só com respostas fictícias; o login real espera a T09 (o que foi confirmado e o que é suposição está em `Docs/Saúde - coletor.md`). OAuth 2.0 com PKCE pelo navegador do sistema e redirect em loopback (`127.0.0.1`, porta efêmera). A documentação só descreve o cliente "Web Server"; testar primeiro o tipo "App para computador" e cair para o outro se for recusado. Refresh token no cofre. `dataPoints:dailyRollUp` para passos, minutos em zona ativa, FC de repouso, VFC, SpO2, sono, peso e distância. No primeiro login, preenche 90 dias de histórico. Coleta a cada 2 h, com backoff no 429 (limite de 5 req/s por usuário). Cartão: hoje contra a média de 7 e de 30 dias.
*Pronto quando:* os testes usam respostas fictícias, e o token expirado leva para "entrar de novo", sem quebrar o painel.

### Onda 3 — fechamento (S)

**T11 — Visão geral e alertas.** ✅ PR #9, integrada na `dev` em 2026-12-03. Faixa no topo com o principal de cada área. Alertas: fatura vencendo, limite de IA acima de 90%, site fora do ar, certificado vencendo em menos de 14 dias, login do Google expirado, coleta atrasada. Implementado em `Allstats.Core/Alerts` (regras puras, limites em `AllstatsSettings.Alerts`), `AlertsViewModel`, lista na visão geral, ponto vermelho na bandeja e notificação só para alerta novo, com texto genérico (sem valor nem nome) e opção para desligar nas Configurações.

**T12 — Instalador e atualização.** ✅ PR #10, integrada na `dev` em 2026-12-03; o `.iss` ainda não foi compilado fora do CI de release. Instalador Inno Setup como o do MiniInfos, release no GitHub nascendo como draft, atualização automática. Prints só do modo demonstração. Implementado em `installer/` (Inno Setup, por usuário, sem admin, o desinstalador não apaga dados), `.github/workflows/release.yml` (tag `v*`, release como rascunho com instalador e `.sha256`), `Allstats.Core/Updates` (leitura da última release publicada, download e conferência do SHA-256, a cada 24 h, com chave para desligar) e `Docs/Release.md`. Sem prints.

### Onda 4 — acesso pelo Claude (S)

O Claude (inclusive o Duet) consulta os dados por um servidor MCP remoto, só leitura. Na nuvem ficam o banco, o servidor MCP e um worker que coleta as fontes que não dependem do PC; o uso de IA continua sendo coletado no PC, que passa a ler e gravar no banco da nuvem pela Tailscale.

**T13 — Servidor MCP somente leitura.** ✅ Completo em 2026-12-07 (a primeira versão, com 21 ferramentas de leitura bruta, era só para testar): 34 ferramentas, com a visão geral, os avisos, a agenda e o calendário do app, análises que somam e comparam períodos (gastos agrupados, entradas e sobra por mês, recorrentes, uso de IA, sono e dívida de sono, tendências de saúde, totais de treino), busca nas transações, respostas cortadas para caber no limite do Claude, 5 prompts e o guia `allstats://guia`. `src/Allstats.Mcp` (ASP.NET Core, SDK oficial `ModelContextProtocol.AspNetCore`), ferramentas sobre finanças, IA, sites, saúde e Strava, lendo o mesmo Mongo e decifrando com a mesma chave de dados (carregada sem nunca gravar: `DataKeyManager.InitializeReadOnlyAsync`). Token bearer guardado só como SHA-256, limite por IP, log de acesso sem dados, Strava sem coordenadas. Imagem Docker sem root e `compose.mcp.yaml` só em loopback. Detalhes em `Docs/MCP.md`.
*Pronto quando:* os testes cobrem autenticação, limite, recusa de subida (sem marca, chave ausente ou errada), logs sem dados, cada ferramenta com dados fictícios e um banco que não muda depois de chamar todas; a imagem compila no CI.

**T14 — Worker na nuvem** (depois da T13). `src/Allstats.Worker` (host genérico, contêiner Linux) roda os coletores de finanças, saúde, Strava e sites com o mesmo agendador do app, sobre um banco que o app já criou (`DatabaseInitializer.InitializeExistingAsync`, nunca gera chave). Segredos no AWS Secrets Manager (`src/Allstats.Vault.Aws`, `ALLSTATS_VAULT=aws`, um secret `allstats/<Chave>` por segredo) e o comando `seed-secrets` para copiá-los do PC. Trava por fonte em `collector_leases`, usada pelo app e pelo worker, e `holder` em `sync_runs`. Configurações num `settings.json` montado só para leitura (`ALLSTATS_SETTINGS_PATH`). No app, "Coleta no servidor" (`collection.mode = Remote`): o PC coleta só IA e mostra o status das outras fontes a partir de `sync_runs`. Imagem Docker e `compose.worker.yaml`. Detalhes em `Docs/Servidor.md`.
*Pronto quando:* os testes cobrem o cofre da AWS (cliente falso), o `seed-secrets` (nunca imprime valores), a trava (Mongo de teste, inclusive concorrência), o worker subindo e recusando (sem marca, chave errada, demonstração), o modo remoto só com IA e o status lido de `sync_runs`; a imagem compila no CI.

**T15 — Infraestrutura na AWS** (depois da T14). Banco, servidor MCP e worker; HTTPS aberto só para as faixas de IP da Anthropic; Mongo só na rede privada; a role IAM do worker com `GetSecretValue` e `PutSecretValue` em `allstats/*`; o PC chegando ao banco pela Tailscale.
*Feito em 2026-12-07 (falta subir):* uma EC2 Graviton com docker compose, em vez de ECS e balanceador, por custo. CloudFormation em `deploy/aws/allstats.yaml` (sem SSH, entrada pelo Session Manager; IMDSv2 com um salto, então só o worker, na rede do host, recebe a role; volume de dados cifrado com snapshot diário e snapshot final ao apagar). O HTTPS é o Caddy com Let's Encrypt: a 443 só para `160.79.104.0/21` e a 80 aberta só para o desafio do certificado. O Mongo chega ao PC por `tailscale serve`. `deploy/aws/bootstrap.sh` prepara a máquina e o comando `allstats` (`deploy/aws/allstats.sh`) sobe, atualiza e confere. Passo a passo em `Docs/AWS.md`.

## 6. Ordem

```
T00 (D) ─► T01 ─► T02 ─┬─► T03 (telas) ─────────────┐
                       ├─► T04 (IA) ────────────────┤
                       ├─► T05 ─► T06 (finanças) ───┤
T07 (D) ───────────────┼─► T08 (sites) ─────────────┼─► T11 ─► T12
T09 (D) ───────────────┴─► T10 (saúde) ─────────────┘

T13 (MCP) ─► T14 (worker) ─► T15 (AWS)
```

Depois da T02, telas e coletores andam em paralelo (no máximo 3 sessões ao mesmo tempo), porque todos usam o contrato dela. T08 e T10 podem ser codadas e testadas com dados fictícios antes da T07 e da T09; só o teste com a conta real espera por elas.

## 7. Banco na nuvem (decisão adiada para depois da T12)

**Decidido em 2026-12-05:** o banco vai para a AWS, com o worker e o servidor MCP (onda 4). O que segue é o raciocínio de antes, que continua valendo como cuidado.

Hoje o Allstats roda no PC e lê tudo de lá. A nuvem só se paga se aparecer um motivo, como ver o painel no celular ou coletar com o PC desligado. Antes de decidir:

- Ela tira do PC os extratos e os dados de saúde, o oposto do que vale hoje para o Wallet ("zero informação exposta"). Se for, os campos sensíveis já sobem cifrados (seção 3), com acesso restrito por IP e usuário só do Allstats.
- Trocar é configuração: a connection string vem do cofre e a camada `Allstats.Data` não muda.
- Para quem baixar o open source, exigir Docker ou um Mongo é uma barreira. Se pesar, dá para oferecer um banco embutido atrás da mesma interface.

## 8. Pendências e riscos

- **Histórico de patrimônio começa do zero** no Allstats, porque o Open Finance não devolve saldo passado. Opcional: importar uma vez do "Baixar meus dados" do Wallet.
- **Fitbit Air** não aparece citado na documentação da Google Health API. Confirmar na T10 que os dados dele chegam por ela (o app Google Health sincroniza para a nuvem).
- **Código do MiniInfos muda** e pode quebrar a compilação ao subir o submódulo. Subir sempre numa sessão com os testes da T04.
- **Docker precisa estar rodando** para o painel ter dados enquanto o banco for local.
