# Servidor na AWS: uma EC2 com docker compose (T15)

Uma instância EC2 roda o MongoDB, o worker de coleta e o servidor MCP, com o Caddy na frente fazendo o HTTPS. O Claude (inclusive o Duet) chama o MCP pela internet, mas só da faixa de IPs da Anthropic; o PC chega ao banco pela Tailscale. O que o worker e o MCP fazem está em `Docs/Servidor.md` e `Docs/MCP.md`; aqui está a infraestrutura e a subida.

```
 Claude (160.79.104.0/21) ──HTTPS 443──► Caddy ──► MCP ──lê──► MongoDB ◄──grava── worker ──► Pluggy, Google,
 Let's Encrypt ──────────── HTTP 80 ───► Caddy (só o desafio do certificado)          ▲        Strava, Cloudflare
                                                                                     │                │
 PC (app, só IA) ──────────── Tailscale ──────────────────────────────────────────────┘     AWS Secrets Manager
```

## O que fica no repositório

| Arquivo | O que é |
|---|---|
| `deploy/aws/allstats.yaml` | CloudFormation: grupo de segurança, role da instância, EC2, volume de dados, IP fixo, snapshots diários |
| `deploy/aws/bootstrap.sh` | Prepara a instância no primeiro boot: volume de dados, swap, Docker, Tailscale, pasta de configuração |
| `deploy/aws/allstats.sh` | O comando `allstats` da instância: `up`, `update`, `ps`, `logs`, `check`, `down` |
| `deploy/aws/env.example` | Os nomes das variáveis do servidor (os valores ficam só na instância) |
| `deploy/aws/Caddyfile` | HTTPS na frente do MCP; só `/mcp` passa |
| `compose.cloud.yaml` | O que muda na nuvem: Caddy, worker na rede do host, MCP atrás do proxy |

## Segurança

- **Portas.** 443 só para `160.79.104.0/21` (parâmetro `McpAllowedCidr`). A 80 fica aberta porque a Let's Encrypt valida o domínio por ela, e lá o Caddy só responde o desafio e redireciona para HTTPS. Não há porta 22: a entrada na máquina é pelo Session Manager da AWS.
- **Banco.** O MongoDB publica só em `127.0.0.1` da instância. O PC chega a ele pela Tailscale (`tailscale serve`), nunca pela internet. O tráfego vai cifrado pelo WireGuard e o Mongo exige usuário e senha.
- **Credenciais da AWS.** A role da instância só lê e atualiza os secrets `allstats/*`. O IMDSv2 tem limite de um salto, então os contêineres na rede do Docker (Mongo, MCP, Caddy) não alcançam as credenciais; só o worker, que roda na rede do host, alcança.
- **Disco.** Os dois volumes são cifrados. O banco e as imagens ficam no volume de dados, com snapshot diário (os 7 últimos), e um snapshot final se a stack for apagada. O Docker não sobe sem esse volume montado, para nunca começar com um banco vazio no disco do sistema.
- **Segredos.** Os das fontes ficam no AWS Secrets Manager. Os do servidor (senha do Mongo, chave de dados, hash do token) ficam em `/opt/allstats/config/.env`, com permissão só do root. O `settings.json` fica ao lado, só para leitura do usuário dos contêineres. Nada disso entra no repositório.

## Custo

Na ordem de US$ 20 a 30 por mês em São Paulo (`sa-east-1`): a `t4g.small`, os dois volumes gp3, o IPv4 público, os snapshots e uns dez secrets. Outras regiões costumam sair mais baratas. Confira na calculadora da AWS antes de subir.

## Antes de começar

- **O código na branch certa.** A instância baixa o repositório no primeiro boot (`RepositoryRef`, padrão `main`). Junte o `dev` no `main` antes, ou crie a stack com `RepositoryRef=dev`.
- **No PC:** AWS CLI com um perfil que crie stacks, roles e secrets; o plugin do Session Manager para a AWS CLI; `mongodump` e `mongorestore` (MongoDB Database Tools).
- **Uma conta na Tailscale**, com o PC já nela.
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
aws cloudformation deploy --stack-name allstats --template-file deploy/aws/allstats.yaml --capabilities CAPABILITY_IAM --parameter-overrides VpcId=<vpc> SubnetId=<subnet> ImageId=<ami>
```

Acrescente `InstanceType=t4g.medium` se quiser folga e `RepositoryRef=dev` se o `main` ainda não tem a T15. Ao terminar, pegue as saídas:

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

```bash
sudo tailscale up
```

Abra o link que ele mostra e autorize a máquina. Depois, deixe o Mongo da instância visível só na sua tailnet:

```bash
sudo tailscale serve --bg --tcp 27017 tcp://127.0.0.1:27017
```

Anote o nome da máquina na Tailscale (`tailscale status`): o PC vai usá-lo no lugar do `localhost`.

### 5. Copiar os segredos das fontes

No PC, o `seed-secrets` do passo 2 de `Docs/Servidor.md`. Ele também leva a chave de dados para `allstats/DataKey`.

### 6. Preencher a configuração

```bash
sudo nano /opt/allstats/config/.env
```

- `ALLSTATS_MONGO_USER` e `ALLSTATS_MONGO_PASSWORD`: um usuário e uma senha novos e fortes. O Mongo cria esse usuário na primeira subida.
- `ALLSTATS_DATA_KEY`: a mesma chave do PC. Para lê-la do Secrets Manager, no PC:

  ```powershell
  aws secretsmanager get-secret-value --secret-id allstats/DataKey --query SecretString --output text
  ```

- `ALLSTATS_MCP_TOKEN_SHA256`: gere o token como em "Gerar o token" de `Docs/MCP.md`. O hash vai aqui; o token vai no gerenciador de senhas e no conector do Claude.
- `ALLSTATS_MCP_HOST`: o nome do passo 2.
- `ALLSTATS_DATABASE`: o `databaseName` do `settings.json` do PC (`cockpit` para dados de quando o app se chamava Cockpit).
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

O MCP e o worker ainda não: sem a marca do app no banco, os dois se recusam a subir.

### 8. Levar o banco

Feche o app no PC, para nada mais ser gravado no banco local. Depois, no PC:

```powershell
mongodump --uri "<uri do Mongo local>" --db <databaseName> --archive=allstats.archive
```

```powershell
mongorestore --uri "mongodb://<usuário>:<senha>@<nome-na-tailscale>:27017/?authSource=admin" --archive=allstats.archive
```

Apague o `allstats.archive` depois. Com os dados no lugar, suba o MCP e o HTTPS, ainda sem o worker:

```bash
sudo allstats up mongo mcp caddy
```

```bash
sudo allstats check
```

O `check` chama `https://<host>/mcp` sem token pela própria instância e espera 401. Se o certificado não saiu, veja `sudo allstats logs caddy`: o DNS do passo 2 ainda não propagou, ou está passando pelo proxy da Cloudflare.

### 9. Virar o PC para a nuvem

Abra o app e, em Configurações:

1. Troque a connection string do Mongo para `mongodb://<usuário>:<senha>@<nome-na-tailscale>:27017/?authSource=admin`.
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

```bash
sudo allstats update
```

Baixa a branch atual, recompila as imagens e reinicia o que mudou. Para trocar de branch ou fixar uma tag, use `sudo allstats update <ref>`. O banco não é tocado.

## Restaurar de um snapshot

1. No console da EC2, crie um volume a partir do snapshot, na mesma zona da instância.
2. Pare tudo com `sudo allstats down` e pare a instância.
3. Desanexe o volume `allstats-data` atual e anexe o novo como `/dev/sdf`. Ele tem o mesmo rótulo (`allstats-data`), então é montado em `/data` sozinho.
4. Ligue a instância. O Docker volta com o banco do snapshot.

## Apagar

`aws cloudformation delete-stack --stack-name allstats` apaga a instância, o IP e as roles, mas tira antes um snapshot final do volume de dados. Os secrets do Secrets Manager e os snapshots ficam e continuam cobrando até você apagá-los.
