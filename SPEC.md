# Central de operações de robôs: spec da etapa 1

Nome: `kuebiko`, o deus-espantalho japonês que não anda, mas sabe tudo o que acontece. Licença: MIT.

## 1. Objetivo

Quando um robô para no meio de uma missão, mostrar a um operador **que ele parou, desde quando, a causa provável e as evidências**.

A etapa 1 usa um robô simulado, três falhas provocadas e regras determinísticas. **Não há IA nesta etapa.** O diagnóstico por regras será a linha de base contra a qual a IA será comparada na etapa 2.

### Fora de escopo

- LLM, chat ou qualquer chamada a modelo
- Envio de comandos ao robô pela API ou pela tela (o sistema só observa)
- Mais de um robô rodando no simulador (o modelo de dados já aceita vários)
- Login, multi-tenant, Kubernetes, deploy em nuvem
- Visualização 3D na tela web
- Robô físico

## 2. Arquitetura

```
Gazebo + Nav2 (ROS 2)
        |
     bridge  --MQTT-->  Mosquitto  -->  API .NET  -->  PostgreSQL
                            ^              |
fake-robot (sem ROS) -------+           SignalR
                                           |
                                       Web React
```

| Componente | Tecnologia | Responsabilidade |
|---|---|---|
| `sim` | ROS 2 Jazzy, Nav2, TurtleBot3, Gazebo sem interface | Simular o robô e a navegação |
| `bridge` | Python, rclpy, paho-mqtt | Traduzir ROS para o contrato MQTT |
| `fake-robot` | Python, sem ROS | Reproduzir mensagens gravadas no mesmo contrato |
| `scripts/probe` | Python, rclpy | Enviar as missões ao Nav2; nenhum componente do produto faz isso |
| `broker` | Mosquitto | Transporte MQTT |
| `api` | .NET 10, MQTTnet, EF Core, SignalR | Ingestão, detecção, diagnóstico, consulta |
| `db` | PostgreSQL | Persistência |
| `web` | React, TypeScript, Vite | Tela do operador |

Regras de arquitetura:

- A API **não conhece ROS**. Ela só conhece o contrato MQTT.
- Detecção e diagnóstico são funções puras: recebem estado, mensagens e relógio, sem acessar banco nem rede.
- Tudo roda com Docker Compose, no Docker Engine dentro do WSL2. Não depender do Docker Desktop.
- Dois perfis: `fake` (sem Gazebo, para o dia a dia e o CI) e `sim` (completo).
- Fixar versões de imagens e pacotes. Não usar `latest`.

## 3. Contrato MQTT

Envelope de toda mensagem:

```json
{
  "schemaVersion": 1,
  "messageId": "uuid",
  "robotId": "tb3-01",
  "timestamp": "2027-01-10T14:03:22.120Z",
  "type": "telemetry",
  "payload": {}
}
```

`timestamp` é o relógio real em UTC, não o tempo do simulador.

`type` é `telemetry`, `config`, `status` ou, no tópico `events`, o nome do evento. O payload de `status` é `{ "status": "online" }` ou `{ "status": "offline" }`. Os schemas em `contract/schemas/` são a definição exata.

| Tópico | QoS | Retida | Quando |
|---|---|---|---|
| `robots/{id}/telemetry` | 0 | não | 1 vez por segundo |
| `robots/{id}/events` | 1 | não | Quando algo acontece |
| `robots/{id}/config` | 1 | sim | Ao iniciar e a cada mudança |
| `robots/{id}/status` | 1 | sim | `online` ao conectar, `offline` via Last Will |

O status `offline` do Last Will é publicado pelo broker com um envelope montado na conexão. Por isso, para essa mensagem, a API usa o horário de recebimento, não o `timestamp`.

**Telemetry**

```json
{
  "pose": { "x": 1.20, "y": -0.45, "yaw": 0.31 },
  "odometer": 14.35,
  "linearSpeed": 0.18,
  "batteryPercent": 76.5,
  "nearObstacleRatio": 0.12,
  "missionId": "uuid ou null"
}
```

`nearObstacleRatio` é a fração das leituras válidas do laser abaixo de 1,0 m. Uma leitura `inf` (nada no alcance) é válida e distante.

`odometer` é a distância percorrida em metros, medida pela odometria, **sem contar as manobras de recuperação** do Nav2 (girar, recuar). Só aumenta, exceto quando o `bridge` reinicia e ele volta a zero. O movimento é medido por ele, e não por `pose`: com o robô cercado, a localização deriva e a pose muda com o robô parado (ver `docs/faults.md`).

`missionId` é o UUID que o Nav2 dá à missão. Fica `null` quando não há missão ativa.

**Events**: `mission_started`, `mission_succeeded`, `mission_aborted`, `battery_depleted`. Todos levam `missionId`; `mission_aborted` leva também `reason`, com o texto disponível no Nav2.

**Config**

```json
{
  "hash": "sha256 do conjunto ordenado",
  "values": {
    "local_costmap.robot_radius": 0.22,
    "global_costmap.robot_radius": 0.22
  }
}
```

A lista de chaves observadas fica em um arquivo de configuração do `bridge`.

## 4. As três falhas

Um script `scripts/fault` provoca e desfaz cada falha.

| Falha | Como provocar | O que o robô faz |
|---|---|---|
| `battery` | O `bridge` simula a bateria e a leva a 3% | Cancela a missão e emite `battery_depleted` |
| `obstacle` | Criar caixas no Gazebo em volta do robô | O Nav2 não encontra rota e aborta |
| `config` | Alterar `robot_radius` para um valor grande demais | O Nav2 não encontra rota e aborta |

`obstacle` e `config` são o caso interessante: **o sintoma é o mesmo, a causa não**. O diagnóstico precisa separar os dois pelas evidências.

Os valores exatos (tamanho das caixas, raio) devem ser definidos no marco M0, por experimento, e registrados em `docs/faults.md`.

## 5. Detecção

Estados do robô: `Offline`, `Idle`, `Navigating`, `Stopped`.

- `Navigating`: há missão ativa e o robô se move.
- `Stopped`: a missão foi abortada, a bateria acabou, ou há missão ativa e o `odometer` avançou menos de 0,10 m em 15 s.
- `Offline`: Last Will recebido ou nenhuma telemetria por 10 s.
- `Idle`: online e sem missão ativa.

Regras do estado:

- O movimento é medido com o `timestamp` das mensagens, e `Offline` com o horário de recebimento. Assim, uma diferença entre o relógio do robô e o da API não muda o estado.
- O robô fica em `Stopped` depois de um abort ou do fim da bateria até começar outra missão.
- Uma missão cancelada não gera evento: a API a dá por cancelada quando a telemetria traz `missionId` nulo ou de outra missão. O `mission_aborted` pode chegar depois dessa telemetria e, nesse caso, corrige o resultado.

Regras do incidente:

- Entrar em `Stopped` abre um incidente. Existe **no máximo um incidente aberto por robô**, garantido por índice único parcial no banco.
- `stoppedAt` é o momento do último avanço do `odometer`, não o da detecção. Manobras de recuperação não contam como movimento. Se o robô não avançou nada na missão, é o início dela: o tempo ocioso anterior não é parada.
- O incidente fecha quando uma missão avança 0,5 m ou termina com sucesso. Pode ser uma missão nova ou a mesma, se ela voltou a andar antes de abortar.
- `downtime = resolvedAt - stoppedAt`. Essa é a métrica de negócio do projeto.
- `Offline` durante um incidente não o fecha.
- Se a conexão cair sem incidente aberto, a tela mostra `Offline`, mas nenhum incidente é criado nesta etapa.
- Mensagem repetida (`messageId` já visto) é ignorada.

Os limites numéricos ficam em configuração, com esses valores como padrão.

## 6. Diagnóstico

O resultado contém `cause`, `evidence[]` e `ruleVersion`.

O diagnóstico é feito ao abrir o incidente e **refeito quando a missão aborta**. Um incidente aberto por falta de movimento costuma nascer `unknown` e receber a causa no abort, que pode vir 40 s depois.

| Causa | Condição |
|---|---|
| `battery_depleted` | Evento `battery_depleted` ou bateria em 5% ou menos na parada |
| `configuration` | Missão abortada **e** alguma chave observada mudou desde a última missão com sucesso |
| `obstacle` | Missão abortada **e** `nearObstacleRatio` de 0,8 ou mais na última telemetria antes do abort |
| `unknown` | Nenhuma condição ou mais de uma atendida |

- O diagnóstico só é refeito no abort da missão que abriu o incidente. O abort de outra missão, antes de o robô voltar a andar, faz parte da mesma parada.
- A bateria é avaliada só na abertura: se ela acabar depois, com o robô já parado, não foi a causa.
- Para `obstacle`, a última telemetria precisa ter menos de 10 s no momento do abort. Uma leitura antiga não prova nada.
- Se mais de uma condição for atendida, a causa é `unknown` e a tela lista todas as candidatas com suas evidências.
- **Errar a causa é pior que dizer `unknown`.** Nunca desempatar por palpite.
- Cada evidência guarda descrição, valor, horário e o `messageId` de origem.
- Sem missão anterior com sucesso, a comparação usa a primeira configuração recebida, e a evidência diz isso.

## 7. Persistência e API

Tabelas: `robots`, `missions`, `telemetry`, `robot_events`, `config_snapshots`, `incidents`, `incident_evidence`, `processed_messages`.

| Método | Rota | Retorno |
|---|---|---|
| GET | `/api/robots` | Lista com estado atual |
| GET | `/api/robots/{id}` | Estado, bateria, pose e configuração |
| GET | `/api/incidents?robotId=&status=` | Lista paginada |
| GET | `/api/incidents/{id}` | Detalhe com evidências e telemetria de 60 s antes e depois da parada |
| GET | `/health` | Estado da API, do banco e do broker |

Hub SignalR `/hubs/operations`: `robotUpdated`, `incidentOpened`, `incidentUpdated`.

Segurança: sem login nesta etapa. Por isso, todas as portas ficam presas a `127.0.0.1`, e o README avisa que não se deve expor o sistema.

A própria API emite traces, métricas e logs via OpenTelemetry, incluindo o tempo entre a parada e a abertura do incidente.

## 8. Tela

1. **Visão geral:** robôs, estado, bateria, missão e tempo parado.
2. **Incidente:** causa provável, evidências, linha do tempo e gráfico de velocidade e bateria em volta da parada.

Requisitos:

- Mostrar "causa provável", nunca "causa".
- `unknown` é um resultado normal, não uma tela de erro.
- Se a conexão SignalR cair, avisar que os dados podem estar desatualizados.
- Estado nunca indicado só por cor.

## 9. Testes

- **Unidade:** detecção e diagnóstico, com relógio controlado. Cobrir cada regra, o conflito entre duas regras e os limites exatos.
- **Contrato:** JSON Schema para cada mensagem, validado no `bridge`, no `fake-robot` e na API.
- **Integração:** API com Mosquitto e PostgreSQL reais em contêiner, alimentada por gravações.
- **Simulação:** script que roda os cenários no Gazebo e gera um relatório. Não bloqueia o CI.

Gravações em `fixtures/`: `normal`, `battery`, `obstacle`, `config`, `config_and_obstacle`, `disconnect`, `duplicate_messages`. As quatro primeiras devem vir do simulador real; as demais podem ser derivadas delas.

Cada gravação do simulador é feita também em rosbag2 (MCAP), na mesma execução, em `bags/`: laser, odometria, TF, costmaps, plano, comandos de velocidade, status das ações, logs e mudanças de parâmetros. Junto vai um `manifest.json` com a causa verdadeira, o instante em que foi provocada, as versões e a configuração usada. O produto não lê esses arquivos.

## 10. Critérios de aceite

- [x] `docker compose --profile fake up` sobe tudo, sem Gazebo, e mostra um incidente na tela.
- [x] `docker compose --profile sim up` sobe o sistema completo.
- [x] Em 10 execuções de cada falha no simulador, pelo menos 9 têm a causa correta.
- [x] Nessas 30 execuções, nenhuma aponta uma causa errada (`unknown` é aceito).
- [x] Em 10 missões normais, nenhum incidente é aberto.
- [x] Missão abortada ou bateria esgotada abre incidente em até 5 s; falta de movimento, em até 20 s.
- [x] Reiniciar a API durante um incidente não o duplica nem o perde.
- [x] `config_and_obstacle` resulta em `unknown` com as duas candidatas.
- [x] O relatório com os resultados reais, incluindo falhas, está em `docs/results/`.

## 11. Marcos

Cada marco é um PR ou uma sequência pequena de PRs.

| Marco | Entrega | Pronto quando |
|---|---|---|
| **M0. Prova do simulador** | Robô navegando em contêiner e três falhas feitas à mão | `docs/faults.md` descreve como reproduzir cada uma |
| **M1. Contrato e bridge** | Mensagens no MQTT, schemas e gravações | As quatro gravações reais estão no repositório |
| **M2. Ingestão e estado** | API, banco e os quatro estados do robô. Tabelas de ingestão, `/api/robots`, `/api/robots/{id}` e `/health` | Com a gravação `normal`, o robô passa por `Idle`, `Navigating` e `Idle`, nunca por `Stopped`, e as missões e a telemetria ficam salvas no banco |
| **M3. Incidente e diagnóstico** | Abertura e fechamento de incidentes, regras e evidências. Tabelas `incidents` e `incident_evidence` e rotas `/api/incidents` | Todas as gravações dão o resultado esperado |
| **M4. Tela** | Hub SignalR, visão geral e incidente ao vivo | Uma falha aparece sem recarregar a página |
| **M5. Medição** | Relatório, README e vídeo curto | Todos os critérios da seção 10 foram verificados |

**M0 vem antes de qualquer código de produto.** Se uma falha não se reproduzir de forma confiável, trocar a falha nesse momento e atualizar esta spec.

Ponto de partida do M0:

```bash
ros2 launch nav2_bringup tb3_simulation_launch.py headless:=True use_rviz:=False
```

## 12. Regras para o agente de código

1. Trabalhar em um marco por vez e parar ao final para revisão.
2. Antes de codar, listar dúvidas e suposições. Se a spec estiver errada, propor a mudança em vez de contornar.
3. Escrever os testes de detecção e diagnóstico antes da implementação.
4. Não adicionar dependência sem justificar no PR.
5. Não relaxar um limite nem alterar um teste só para fazê-lo passar.
6. Nunca afirmar que algo funciona no simulador sem ter executado.
7. Código, commits, README e ADRs em inglês.

### Registro do uso de IA

Manter `docs/ai-log.md`, com uma linha por PR:

| PR | Feito pela IA | Corrigido por humano | Pego por teste ou CI | Lição |
|---|---|---|---|---|

### ADRs escritos pelo autor, não pela IA

1. Por que MQTT entre o robô e o backend
2. Por que a API não conhece ROS
3. Por que diagnosticar por regras antes de usar IA
4. Por que `unknown` é melhor que um palpite

## 13. Depois desta etapa

A etapa 2 coloca a IA para investigar **somente os casos `unknown`**, com as mesmas evidências e gravações, e compara o resultado com esta linha de base. Só começa quando a seção 10 estiver completa.