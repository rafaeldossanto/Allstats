# Servidor na AWS: uma EC2 com docker compose (T15)

Uma instância EC2 roda o MongoDB, o worker de coleta e o servidor MCP, com o Caddy na frente fazendo o HTTPS. O Claude (inclusive o Duet) chama o MCP pela internet, mas só das faixas de IPs de saída da Anthropic; o PC chega ao banco pela Tailscale. O que o worker e o MCP fazem está em `Docs/Servidor.md` e `Docs/MCP.md`; aqui está a infraestrutura e a subida.

```
 Claude (Anthropic) ────────HTTPS 443──► Caddy ──► MCP ──lê──► MongoDB ◄──grava── worker ──► Pluggy, Google,
 Let's Encrypt ──────────── HTTP 80 ───► Caddy (só o desafio do certificado)          ▲        Strava, Cloudflare
                                                                                     │                │
 PC (app, só IA) ──────────── Tailscale ──────────────────────────────────────────────┘     AWS Secrets Manager
```

## O que fica no repositório

| Arquivo | O que é |
|---|---|
| `deploy/aws/allstats.yaml` | CloudFormation: grupo de segurança, role da instância, EC2, volume de dados, IP fixo, snapshots diários |
| `deploy/aws/bootstrap.sh` | Prepara a instância no primeiro boot: volume de dados, swap, Docker, Tailscale, pasta de configuração |
| `deploy/aws/allstats.sh` | O comando `allstats` da instância: `up`, `update`, `ps`, `logs`, `check`, `check-token`, `down` |
| `deploy/aws/env.example` | Os nomes das variáveis do servidor (os valores ficam só na instância) |
| `deploy/aws/Caddyfile` | HTTPS na frente do MCP; só `/mcp` passa |
| `compose.cloud.yaml` | O que muda na nuvem: Caddy, worker na rede do host, MCP atrás do proxy, um usuário do Mongo por serviço, o banco no volume de dados |

## Segurança

- **Portas.** A 443 só para as duas faixas de saída da Anthropic, `160.79.104.0/21` e `153.61.208.0/20` (parâmetros `McpAllowedCidr` e `McpAllowedCidr2`; a lista oficial está em https://platform.claude.com/docs/en/api/ip-addresses). A 80 fica aberta porque a Let's Encrypt valida o domínio por ela, e lá o Caddy só responde o desafio e redireciona para HTTPS. Não há porta 22: a entrada na máquina é pelo Session Manager da AWS.
- **Banco.** O MongoDB publica só em `127.0.0.1` da instância. O PC chega a ele pela Tailscale (`tailscale serve`), nunca pela internet, e a política da tailnet deixa só o PC chegar à porta 27017 da instância. O tráfego vai cifrado pelo WireGuard. Cada serviço entra com o seu usuário: o worker lê e grava o banco do app, o MCP só lê, o app do PC lê e grava o banco e a cópia de demonstração, e o root só cuida dos usuários.
- **Credenciais da AWS.** A role da instância tem só o mínimo do Session Manager, a leitura dos secrets das fontes (Pluggy, Cloudflare, Google e Strava) e a gravação dos dois refresh tokens, que o Google e o Strava trocam. Ela não lê a chave de dados nem outro secret qualquer. O IMDSv2 tem limite de um salto, então os contêineres na rede do Docker (Mongo, MCP, Caddy) não alcançam as credenciais; só o worker, que roda na rede do host, alcança.
- **Código.** A instância roda um commit revisado, pelo SHA completo (`RepositoryCommit` e `allstats update <commit>`), nunca uma branch ou tag, que podem mudar de lugar. As imagens (`mongo`, `caddy`, SDK e runtimes do .NET) estão fixadas por digest; o Dependabot propõe as atualizações uma vez por mês, como PR para o `dev`.
- **Disco.** Os dois volumes são cifrados com a chave padrão do EBS da conta. No volume de dados fica só o MongoDB (`/data/mongo`), com snapshot diário (os 7 últimos) e um snapshot final se a stack for apagada. O Docker fica no disco do sistema, que não tem snapshot, porque guarda a configuração de cada contêiner, e com ela a chave de dados e as senhas. O Docker não sobe sem o volume de dados montado, para nunca começar com um banco vazio no disco do sistema.
- **Quem lê os snapshots.** Os campos sensíveis vão cifrados pelo app, mas o banco tem também dados em claro, como os números diários de saúde. Quem tem acesso de EC2 na conta pode criar um volume a partir de um snapshot e lê-los. Use a conta só para isto, com MFA. O histórico de eventos do CloudTrail (90 dias, já ligado em toda conta) mostra quem criou volumes, copiou snapshots ou leu secrets; para guardar por mais tempo, crie uma trilha.
- **Segredos.** Os das fontes ficam no AWS Secrets Manager. Os do servidor (senhas do Mongo, chave de dados, hash do token) ficam em `/opt/allstats/config/.env`, com permissão só do root. O `settings.json` fica ao lado, só para leitura do usuário dos contêineres. Nada disso entra no repositório.

## Custo

Na ordem de US$ 20 a 30 por mês em São Paulo (`sa-east-1`): a `t4g.small`, os dois volumes gp3, o IPv4 público, os snapshots e uns dez secrets. Outras regiões costumam sair mais baratas. Confira na calculadora da AWS antes de subir.

## Antes de começar

- **O commit revisado.** A instância baixa o repositório no primeiro boot e roda exatamente o commit que você passar em `RepositoryCommit`. Junte o `dev` no `main` pelo fluxo de sempre e pegue o SHA do `main`:

  ```powershell
  git fetch origin; git rev-parse origin/main
  ```

- **No PC:** AWS CLI com um perfil que crie stacks, roles e secrets; o plugin do Session Manager para a AWS CLI; `mongodump` e `mongorestore` (MongoDB Database Tools).
- **Uma conta na Tailscale**, com o PC já nela, e acesso de administrador à política da tailnet.
- **Um nome no seu domínio** para o MCP, por exemplo `mcp.example.com`. O Claude só aceita HTTPS com certificado válido.
- **O passo 1 de `Docs/Servidor.md`:** o projeto do Google publicado como "Em produção".

## Subida, passo a passo

Os comandos com `$env:` são no PowerShell do PC. Os com `sudo` são na instância, dentro da sessão do Session Manager.

### 1. Criar a stack

Escolha a região e ache a AMI do Ubuntu 24.04 arm64 dela:

```powershell
$env:AWS_PROFILE = "<seu-perfil>"; $env:AWS_REGION = "<sua-região>"
```

```powershell
aws ssm get-parameter --name /aws/service/canonical/ubuntu/server/24.04/stable/current/arm64/hvm/ebs-gp3/ami-id --query Parameter.Value --output text
```

Ache uma subnet pública da VPC padrão (anote o `SubnetId` e o `VpcId`):

```powershell
aws ec2 describe-subnets --filters Name=default-for-az,Values=true --query "Subnets[].[SubnetId,VpcId,AvailabilityZone]" --output table
```

Crie a stack, da raiz do repositório:

```powershell
aws cloudformation deploy --stack-name allstats --template-file deploy/aws/allstats.yaml --capabilities CAPABILITY_IAM --parameter-overrides VpcId=<vpc> SubnetId=<subnet> ImageId=<ami> RepositoryCommit=<sha>
```

Acrescente `InstanceType=t4g.medium` se quiser folga. Ao terminar, pegue as saídas:

```powershell
aws cloudformation describe-stacks --stack-name allstats --query "Stacks[0].Outputs" --output table
```

### 2. Apontar o nome para o IP

No seu DNS, crie um registro `A` do nome do MCP para o `PublicIp`. Na Cloudflare, deixe **só DNS** (nuvem cinza): pelo proxy deles, as chamadas chegariam dos IPs da Cloudflare, que o grupo de segurança barra, e o certificado não sairia.

### 3. Entrar na instância

```powershell
aws ssm start-session --target <InstanceId>
```

O primeiro boot leva uns minutos. Ele terminou quando `sudo tail -n 3 /var/log/cloud-init-output.log` mostra `Allstats bootstrap done`.

### 4. Ligar a Tailscale

Primeiro, a política da tailnet (painel da Tailscale → *Access controls*). A política padrão deixa todo aparelho falar com todos. Troque-a por esta, com o IP do PC na Tailscale (`tailscale ip -4` no PC); se você já tem uma política sua, acrescente só a tag e a segunda regra:

```json
{
  "tagOwners": {
    "tag:allstats": [],
  },
  "grants": [
    // Os seus aparelhos continuam falando entre si (aparelhos com tag ficam de fora).
    { "src": ["autogroup:member"], "dst": ["autogroup:self"], "ip": ["*"] },
    // Só o PC chega ao servidor, e só ao MongoDB.
    { "src": ["<IP do PC na Tailscale>"], "dst": ["tag:allstats"], "ip": ["tcp:27017"] },
  ],
}
```

Na instância, entre na tailnet já com a tag:

```bash
sudo tailscale up --advertise-tags=tag:allstats
```

Abra o link que ele mostra e autorize a máquina. Com a tag, a chave da máquina não expira. Depois, deixe o Mongo da instância visível na tailnet, para quem a política deixar:

```bash
sudo tailscale serve --bg --tcp 27017 tcp://127.0.0.1:27017
```

Anote o nome da máquina na Tailscale (`tailscale status`): o PC vai usá-lo no lugar do `localhost`.

### 5. Copiar os segredos das fontes

No PC, o `seed-secrets` do passo 2 de `Docs/Servidor.md`. Ele também leva a chave de dados para `allstats/DataKey`. A instância não a lê de lá (a role não deixa): ela está lá para você levá-la ao `.env` no passo 6 sem digitá-la.

### 6. Preencher a configuração

```bash
sudo nano /opt/allstats/config/.env
```

Gere cada senha no PC, guarde-a no seu gerenciador de senhas e cole no `.env`. Este comando gera uma senha aleatória (só letras, números, `-` e `_`, então ela vai numa connection string sem escape) e a põe na área de transferência, sem mostrá-la:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b).TrimEnd('=').Replace('+', '-').Replace('/', '_') | Set-Clipboard
```

- `ALLSTATS_MONGO_USER`: o nome do root, por exemplo `root`; `ALLSTATS_MONGO_PASSWORD`: a senha dele. O Mongo cria o root na primeira subida, e a senha vale daí em diante: um snapshot restaurado numa instância nova só abre com ela.
- `ALLSTATS_WORKER_MONGO_PASSWORD`, `ALLSTATS_MCP_MONGO_PASSWORD` e `ALLSTATS_APP_MONGO_PASSWORD`: uma senha para cada serviço. A do app vai também na connection string do PC (passo 9).
- `ALLSTATS_DATA_KEY`: a mesma chave do PC. Copie-a do Secrets Manager direto para a área de transferência, sem que ela apareça na tela:

  ```powershell
  aws secretsmanager get-secret-value --secret-id allstats/DataKey --query SecretString --output text | Set-Clipboard
  ```

  Depois de colar, limpe a área de transferência com `Set-Clipboard -Value ' '` e, se o histórico dela (Win+V) estiver ligado, apague o item lá também.
- `ALLSTATS_MCP_TOKEN_SHA256`: gere o token como em "Gerar o token" de `Docs/MCP.md`. O hash vai aqui; o token vai no gerenciador de senhas e no conector do Claude.
- `ALLSTATS_MCP_HOST`: o nome do passo 2.
- `ALLSTATS_DATABASE`: o `databaseName` do `settings.json` do PC (`cockpit` para dados de quando o app se chamava Cockpit). Os usuários dos serviços só alcançam esse banco, e o `allstats` confere que é o mesmo do `settings.json` do worker.
- `TZ`: o fuso do PC, por exemplo `America/Sao_Paulo`.
- `AWS_REGION`: a região dos secrets.

Depois, o `settings.json` do worker. Copie o conteúdo do `%APPDATA%\Allstats\settings.json` do PC e cole:

```bash
sudo nano /opt/allstats/config/settings.json
```

### 7. Subir só o banco

```bash
sudo allstats up mongo
```

Na primeira vez, o Mongo cria o root; em toda subida, o `allstats` cria ou atualiza os três usuários dos serviços e mostra o que cada um pode, sem as senhas. O MCP e o worker ainda não: sem a marca do app no banco, os dois se recusam a subir.

Confira a política da tailnet: no PC, `Test-NetConnection <nome-na-tailscale> -Port 27017` deve mostrar `TcpTestSucceeded : True`, e de outro computador da tailnet a mesma porta não deve abrir. No painel da Tailscale, *Access controls* → *Preview rules* mostra o mesmo para cada aparelho.

### 8. Levar o banco

Feche o app no PC, para nada mais ser gravado no banco local. O dump leva os seus dados (os campos sensíveis cifrados, o resto em claro): gere-o na pasta temporária, nunca no repositório ou numa pasta sincronizada como o OneDrive, e apague-o no fim. No PC:

```powershell
$dump = Join-Path $env:TEMP "allstats-migracao.archive"
```

```powershell
mongodump --uri "mongodb://127.0.0.1:27017/?authSource=admin" --username <usuário do Mongo local> --db <databaseName> --archive=$dump
```

Sem `--password`, ele pede a senha (a do `.env` do PC) sem mostrá-la e sem deixá-la no histórico do PowerShell. Depois, leve o dump para a nuvem com o usuário do app, que pede a senha `ALLSTATS_APP_MONGO_PASSWORD`:

```powershell
mongorestore --uri "mongodb://<nome-na-tailscale>:27017/?authSource=admin" --username allstats-app --nsInclude "<databaseName>.*" --archive=$dump
```

Se ele recusar por falta de permissão, repita com o root do servidor (`--username <ALLSTATS_MONGO_USER>`): a documentação do MongoDB cita o papel `restore`, e o usuário do app tem só `readWrite`. No fim, ele diz quantos documentos restaurou e quantos falharam. Com `0 document(s) failed to restore`, apague o dump:

```powershell
Remove-Item $dump
```

Com os dados no lugar, suba o MCP e o HTTPS, ainda sem o worker:

```bash
sudo allstats up mongo mcp caddy
```

```bash
sudo allstats check
```

O `check` chama `https://<host>/mcp` sem token pela própria instância e espera 401. Se o certificado não saiu, veja `sudo allstats logs caddy`: o DNS do passo 2 ainda não propagou, ou está passando pelo proxy da Cloudflare.

### 9. Virar o PC para a nuvem

Abra o app e, em Configurações:

1. Troque a connection string do Mongo para `mongodb://allstats-app:<senha do app>@<nome-na-tailscale>:27017/?authSource=admin`.
2. Ligue "Coleta no servidor" (Configurações → Geral). A partir daí, o PC coleta só o uso de IA.

Faça isso **antes** de subir o worker. Se o PC continuar coletando no banco local enquanto o worker coleta no da nuvem, a trava de coleta não vale entre os dois. O Strava troca o refresh token a cada uso, e um dos dois perde o login.

### 10. Subir o worker

```bash
sudo allstats up
```

```bash
sudo allstats ps
```

Todos devem aparecer como `healthy`. O worker mostra cada coleta em `sudo allstats logs worker`, sem dados; no app do PC, o status das fontes passa a vir do que ele grava.

### 11. Ligar no Claude

Siga "Ligar no Claude (inclusive o Duet)" de `Docs/MCP.md`, com a URL `https://<host>/mcp` e o cabeçalho `Authorization: Bearer <token>`. Peça "me dá a visão geral do Allstats": ele deve chamar `allstats_overview`.

## Atualizar

Depois de um merge revisado no `main`, pegue o SHA dele no PC (`git fetch origin; git rev-parse origin/main`) e, na instância:

```bash
sudo allstats update <commit>
```

Ele aceita só o SHA completo (40 caracteres): baixa o repositório, passa exatamente para aquele commit, atualiza os usuários do Mongo, recompila as imagens e reinicia o que mudou. O banco não é tocado. As imagens base só mudam quando um commit muda o digest delas, como nos PRs do Dependabot.

## Trocar uma senha ou o token do MCP

- **Senha de um serviço** (worker, MCP ou app): gere outra, troque no `.env` e rode `sudo allstats up`. Ele atualiza o usuário no Mongo e recria os contêineres com a senha nova. A do app, troque também no PC.
- **Senha do root:** ela vale desde a primeira subida, e mudar o `.env` não muda a do banco. Se precisar trocá-la, troque primeiro no banco (`db.changeUserPassword`) e só depois no `.env`.
- **Token do MCP:** gere outro como em "Gerar o token" de `Docs/MCP.md`, ponha o hash novo em `ALLSTATS_MCP_TOKEN_SHA256` e rode `sudo allstats up mcp`. O MCP lê o hash só ao subir, e esse comando recria o contêiner. Confira com `sudo allstats check-token`, que pede um token sem mostrá-lo: o antigo deve dar `Refused` e o novo, `Accepted`. Depois, troque o token no conector do Claude.

## Restaurar de um snapshot

1. No console da EC2, crie um volume a partir do snapshot, na mesma zona da instância.
2. Pare tudo com `sudo allstats down` e pare a instância.
3. Desanexe o volume `allstats-data` atual e anexe o novo como `/dev/sdf`. Ele tem o mesmo rótulo (`allstats-data`), então é montado em `/data` sozinho.
4. Ligue a instância e rode `sudo allstats up`. O banco volta como estava no snapshot, com os usuários de então; o `allstats` acerta as senhas dos serviços pelo `.env`.

Numa instância nova, o `.env` precisa da mesma senha do root (`ALLSTATS_MONGO_PASSWORD`) e da mesma chave de dados: o snapshot não traz nenhuma das duas.

## Apagar

`aws cloudformation delete-stack --stack-name allstats` apaga a instância, o IP e as roles, mas tira antes um snapshot final do volume de dados. Os secrets do Secrets Manager e os snapshots ficam e continuam cobrando até você apagá-los.
