# SRE Agent ↔ Microsoft Teams Integration

Trigger an **Azure SRE Agent** investigation directly from Microsoft Teams by
`@mention`-ing a bot, or automatically investigate qualifying Azure Monitor
alerts and post their progress, RCA, and resolution into one Teams
conversation. The solution ships as Infrastructure-as-Code (Terraform), a .NET
8 Azure Functions bridge, and a Teams app package.

> **Posture:** read-only diagnostics by default (`action_mode = ReadOnly`,
> `access_level = Low`). The agent proposes findings and root-cause analysis; it
> takes no action against your resources.

---

## Table of contents

- [Why this exists](#why-this-exists)
- [Architecture](#architecture)
- [Request flow](#request-flow)
- [Automatic alert investigations](#automatic-alert-investigations)
- [Resource inventory](#resource-inventory)
- [Project structure](#project-structure)
- [Prerequisites](#prerequisites)
- [Deploy](#deploy)
  - [1. Provision infrastructure (Terraform)](#1-provision-infrastructure-terraform)
  - [2. Deploy the Function app code](#2-deploy-the-function-app-code)
  - [3. Package and install the Teams app](#3-package-and-install-the-teams-app)
- [Configuration reference](#configuration-reference)
- [Using the bot](#using-the-bot)
- [Security](#security)
- [Cost](#cost)
- [Troubleshooting](#troubleshooting)
- [Teardown](#teardown)
- [Known limitations](#known-limitations)

---

## Why this exists

Azure SRE Agent lists "Teams — tag your agent in a channel" as a native thread
source, but at the time of writing there are no documented setup steps for the
native inbound `@mention` trigger, and completing the turnkey Teams connector
requires interactive OAuth from a **managed device** (blocked by conditional
access in many tenants).

This repo is the **custom bridge fallback**: an Azure Bot Service (Teams
channel) forwards messages to an Azure Functions app that calls the SRE Agent
**data plane**, waits for the investigation to complete (which can run several
minutes — well beyond Teams' ~15 s acknowledgement window), and then
proactively posts the result back into the Teams conversation.

Key design decisions:

- **No Entra app registration or client secret.** The bot uses a
  **User-Assigned Managed Identity** (`UserAssignedMSI` bot type). The same
  identity is used to call the SRE Agent data plane. This works in tenants where
  non-admins cannot create service principals or app credentials.
- **Asynchronous by design.** The HTTP handler acknowledges immediately and
  enqueues the work; a queue-triggered worker runs the long investigation and
  posts back via a proactive message.
- **Multi-turn.** A Table Storage map links each Teams conversation to its SRE
  Agent thread, so follow-up questions continue the same investigation.

---

## Architecture

[![SRE Agent and Microsoft Teams Azure architecture](diagrams/sre-agent-azure-resources.png)](diagrams/sre-agent-azure-resources.drawio)

Select the diagram to open the editable diagrams.net source.

---

## Request flow

```mermaid
sequenceDiagram
    autonumber
    participant U as Teams user
    participant B as Azure Bot Service
    participant M as Messages fn
    participant Q as Storage Queue
    participant W as ProcessInvestigation fn
    participant T as Table (threadmap)
    participant S as SRE Agent (data plane)

    U->>B: @sre-agent why is AKS CPU high?
    B->>M: POST /api/messages
    M->>M: strip @mention, build InvestigationJob
    M->>Q: enqueue job
    M-->>B: 200 (ack immediately)

    Q->>W: dequeue job
    W->>T: look up existing SRE thread for this conversation
    alt new conversation or /start
        W->>S: POST api/v1/threads (start message)
        S-->>W: threadId
    else follow-up
        W->>S: POST api/v1/threads/{id}/messages
    end
    loop poll until envelope state is Idle and stable (<= 10 min)
      W->>S: GET messages
      S-->>W: envelope state + progress / tool / question / final messages
      W-->>U: proactive progress or permission warning
    end
    W->>T: upsert Teams thread ↔ SRE thread
    W->>B: ContinueConversation (proactive)
    B-->>U: posts investigation findings
```

Notes on the worker's control loop (see
[app/Services/SreAgentClient.cs](app/Services/SreAgentClient.cs)):

- Polls until the messages envelope reports **`state = Idle`** and the final
  response is stable across 4 consecutive polls. Message-level `isComplete`
  cannot be used alone because SRE progress, reasoning, and tool events also set
  it to `true`.
- Streams user-facing progress and concise tool status as separate proactive
  Teams activities. Internal `Reasoning` events are suppressed. This is event
  streaming, not token-by-token editing of a single Teams message.
- Auto-nudges the agent past **progress-only or "do you want me to…" replies**
  (up to 20 follow-ups) so a single `@mention` yields a complete answer without
  the user having to keep prompting.
- Surfaces **pending approvals / questions** as `needs-input` rather than
  hanging.
- Detects permission failures embedded in tool payloads, including AKS kubectl
  events that report `Cancelled`, `error: null`, forbidden kubeconfig output,
  and required delegated scopes. Distinct warnings are streamed once and also
  included in the final answer.
- Treats progress parsing and proactive delivery as best-effort so they cannot
  prevent the final investigation response.
- Hard **10-minute timeout** per investigation; the queue/host timeout is 15 min.

---

## Automatic alert investigations

When enabled, an Azure Monitor alert processing rule adds a Function-backed
Action Group to matching alerts across the subscription in all-RG mode, or in
the explicit `managed_resource_group_ids` scopes. The Action Group sends the
common alert schema to `/api/alerts`; Fired events are
deduplicated and queued for SRE investigation, while Resolved events update the
registered Teams conversation without starting another investigation.

Teams receives the alert details, queued/started progress, tool and permission
updates, and the final response under **Root cause analysis**. Alert-triggered
investigations use a separate SRE thread per Azure alert ID and a distributed
three-slot lease by default, so an alert storm cannot start unbounded agent work.

```mermaid
flowchart TD
  A[Azure Monitor alert: Sev0-Sev2] --> P[Alert processing rule]
  P --> G[Action Group]
  G --> I[Function /api/alerts]
  I --> D{New lifecycle event?}
  D -->|Duplicate| X[Ignore retry]
  D -->|Fired| T[Notify Teams]
  T --> Q[Queue investigation]
  Q --> W[Investigation worker]
  W --> S[Azure SRE Agent]
  S --> R[Progress and RCA in Teams]
  D -->|Resolved| Z[Notify Teams and mark Resolved]
  Z --> N[No second investigation]
```

Enable the flow in `terraform.tfvars`:

```hcl
manage_all_resource_groups  = true
enable_alert_investigations = true
alert_severities            = ["Sev0", "Sev1", "Sev2"]
alert_subscriber_aad_object_ids = [
  "<entra-user-object-id-authorized-to-register-the-channel>",
]
alert_subscriber_aad_group_ids = [
  "<entra-group-or-distribution-list-object-id>",
]
```

Either list may be empty, but at least one user or group/DL ID is required when
alert investigations are enabled. Use the object ID of the account that signs
in to **Teams**. It may differ from the identity currently selected in Azure
CLI, especially across tenants or guest/member accounts. The bridge resolves a
missing activity object ID through the authenticated Bot Connector conversation
member record and still fails closed if no verified Entra identity is available.

Group membership checks are transitive and support groups provisioned in
Microsoft Entra ID. Find a mail-enabled group or distribution-list object ID
with:

```bash
az ad group list \
  --filter "mail eq 'sre-alert-admins@contoso.com'" \
  --query '[0].id' \
  --output tsv
```

Exchange dynamic distribution groups or lists that are not represented as an
Entra group with resolvable membership cannot be used.

With `manage_all_resource_groups = true`, Terraform discovers every current
resource group for the SRE Agent knowledge graph. The alert processing rule and
specialized read-only RBAC use subscription scope, so alerts and permissions
also cover resource groups created later. Run `terraform apply` again after
creating resource groups to add them to the agent's explicit knowledge-graph
inventory. Keep the option `false` and populate `managed_resource_group_ids`
when only selected groups should be investigated.

After applying Terraform, deploying the Function code, and installing Teams app
package `1.0.5` or newer, run this once in the destination conversation:

```text
/subscribe-alerts
```

Expected response:

```text
This conversation will receive Azure alert notifications, investigation progress, and RCA results.
```

The processing rule routes existing matching alert rules; it does not create
metric or log alert rules. Azure Monitor only sends Resolved notifications for
alert types configured to resolve and emit state transitions.

### Validate the alert flow

1. In Azure Monitor, test `ag-sreagent-sre-investigation` and confirm its Azure
  Function receiver succeeds. This proves Action Group transport and
  `/api/alerts` delivery, but the generated sample may not be a qualifying
  Sev0-Sev2 incident.
2. Fire a stateful Sev0-Sev2 alert against a non-production test resource.
3. Confirm Teams receives the fired notification, queued/started progress, and
  **Root cause analysis**.
4. Resolve the same alert and confirm Teams receives the resolution update with
  no second investigation.

Azure Monitor alert processing rules can take up to 30 minutes to propagate.

---

## Resource inventory

All resources are deployed into a single resource group (default
`rg-sre-agent-teams`) and tagged `SecurityControl=Ignore`, `managed_by=terraform`.

| Resource | Terraform module | Purpose |
| --- | --- | --- |
| Resource group | root `main.tf` | Container for the solution (optional — can reuse existing). |
| User-assigned managed identity (agent) | `modules/identity` | Identity created for a new SRE Agent; omitted when reusing an existing agent. |
| Log Analytics workspace | `modules/monitoring` | Backing store created for Application Insights, or replaced by an existing workspace. |
| Application Insights (workspace-based) | `modules/monitoring` | Created or reused tracing component for the agent and Function app. |
| Azure SRE Agent (`Microsoft.App/agents`) | `modules/sre_agent` | Created through `azapi` with preview API `2025-05-01-preview`, or read from an existing resource ID. |
| Role assignments | `modules/rbac` | Subscription `Reader` + read-only roles on managed RGs; optional Entra group → *SRE Agent Standard User*. |
| User-assigned managed identity (bridge) | `modules/bot_bridge` | Bot identity **and** SRE data-plane caller (no app registration needed). |
| Storage account (+ queue, table, blob) | `modules/bot_bridge` | Function runtime, investigation queue, Teams↔SRE thread map. |
| Flex Consumption plan + Function App | `modules/bot_bridge` | Hosts the Bot Framework handler + queue worker. |
| Azure Bot Service + Teams channel | `modules/bot_bridge` | Teams channel registration; messaging endpoint → `/api/messages`. |
| Azure Monitor Action Group | `modules/bot_bridge` | Sends common-schema Fired and Resolved events to `/api/alerts`. |
| Alert processing rule | `modules/bot_bridge` | Adds the Action Group to selected severities in managed resource groups. |

---

## Project structure

```text
.
├── AGENT.md                   # Internal architecture, decisions, and conventions
├── CHANGELOG.md               # Internal append-only change history
├── README.md                  # Public setup and usage documentation
├── app/                       # .NET 8 isolated Azure Functions bridge
│   ├── Bot/                   # Bot Framework adapter and activity handler
│   ├── Functions/             # HTTP, queue worker, and health functions
│   ├── Models/                # Queue, result, and progress records
│   ├── Services/              # SRE, alert orchestration/state, Teams identity, and queues
│   ├── Program.cs             # Host and dependency injection setup
│   ├── SreAgentTeamsBridge.csproj
│   ├── host.json              # Function timeout and queue settings
│   └── local.settings.json.sample
├── diagrams/                  # Editable architecture diagram and rendered preview
│   ├── sre-agent-azure-resources.drawio
│   └── sre-agent-azure-resources.png
├── iac/                       # Terraform root module
│   ├── modules/
│   │   ├── bot_bridge/        # Identity, storage, Function App, Bot, Teams channel
│   │   ├── identity/          # SRE Agent user-assigned identity
│   │   ├── monitoring/        # Log Analytics and Application Insights
│   │   ├── rbac/              # Agent, bridge, and user role assignments
│   │   └── sre_agent/         # Microsoft.App/agents preview resource
│   ├── main.tf
│   ├── outputs.tf
│   ├── providers.tf
│   ├── terraform.tfvars.example
│   └── variables.tf
├── tests/                     # xUnit parser, authorization, command, and alert-flow tests
│   └── SreAgentTeamsBridge.Tests/
└── teams-app/                 # Teams app package sources
    ├── assets/                # SVG icon sources
    ├── color.png
    ├── manifest.template.json
    └── outline.png
```

Generated and local-only files such as Terraform state, `terraform.tfvars`,
build output, `teams-app/manifest.json`, and the Teams ZIP are git-ignored.

---

## Prerequisites

- An Azure subscription; you are **Owner** (or can assign roles) on it.
- Azure SRE Agent is only available in **`swedencentral`, `eastus2`, or
  `australiaeast`**.
- Tooling:
  - [Terraform](https://developer.hashicorp.com/terraform/install) `>= 1.9`
  - [.NET SDK 8](https://dotnet.microsoft.com/download/dotnet/8.0)
  - [Azure Functions Core Tools v4](https://learn.microsoft.com/azure/azure-functions/functions-run-local)
  - [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) (`az login`)
- Rights to **upload/sideload a Teams app** (or a Teams admin to approve it).

---

## Deploy

### 1. Provision infrastructure (Terraform)

```bash
cd iac
cp terraform.tfvars.example terraform.tfvars   # fill in your values
az login
terraform init
terraform apply
```

Fill in at least `subscription_id`. Set `manage_all_resource_groups = true` for
dynamic subscription-wide coverage, or add selected IDs to
`managed_resource_group_ids`. Capture the outputs you'll need next:

```bash
terraform output -raw function_app_name
terraform output -raw bot_app_id          # = UAMI client id, used in the Teams manifest
terraform output -raw agent_endpoint
```

> The SRE Agent is created via `azapi` with `schema_validation_enabled = false`
> because `Microsoft.App/agents` is a preview type not yet in the typed schema.
> Provisioning takes ~2 minutes.

#### Reuse existing resources

The default configuration creates the SRE Agent, Application Insights, and Log
Analytics workspace. To connect the Teams bridge to an existing SRE Agent:

```hcl
create_sre_agent      = false
existing_sre_agent_id = "/subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.App/agents/<agent-name>"
```

Terraform reads the existing agent's endpoint and resource ID. It does not
create or modify that agent's identity or diagnostic RBAC; the existing agent
owner must maintain its Azure and workload permissions.

To reuse an existing Application Insights component and its current Log
Analytics workspace linkage:

```hcl
create_application_insights                       = false
existing_application_insights_name                = "appi-existing"
existing_application_insights_resource_group_name = "rg-monitoring"
```

Alternatively, create a new Application Insights component backed by an
existing Log Analytics workspace:

```hcl
create_application_insights = true

create_log_analytics_workspace      = false
existing_log_analytics_workspace_id = "/subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.OperationalInsights/workspaces/<workspace-name>"
```

When `create_application_insights = false`, the Log Analytics creation switch
and workspace ID are ignored because the existing component retains its own
workspace association. The deploying identity needs read access to every BYO
resource.

> Changing an existing deployment from managed resources to BYO resources can
> cause Terraform to destroy resources it previously created. Save and review
> the complete plan before applying such a transition.

### 2. Deploy the Function app code

```bash
cd ../app
func azure functionapp publish \
  "$(terraform -chdir=../iac output -raw function_app_name)" \
  --dotnet-isolated
```

The Terraform module already sets every app setting the code reads
(`MicrosoftAppType/Id/TenantId`, `SRE_AGENT_ENDPOINT`, `SRE_AGENT_RESOURCE_ID`,
`SRE_AGENT_MI_CLIENT_ID`, `THREAD_MAP_TABLE`, `AzureWebJobsStorage`), so no extra
configuration is required after publish.

Verify the host is up:

```bash
curl "https://$(terraform -chdir=../iac output -raw function_app_name).azurewebsites.net/api/health"
# {"status":"ready","service":"sre-agent-teams-bridge"}
```

### 3. Package and install the Teams app

```bash
cd ../teams-app
# Substitute the bot app id (= bot_app_id output) into the manifest.
sed "s/__BOT_APP_ID__/$(terraform -chdir=../iac output -raw bot_app_id)/g" \
  manifest.template.json > manifest.json

# Zip the manifest + icons into an installable package.
rm -f sre-agent-teams.zip
zip -j sre-agent-teams.zip manifest.json color.png outline.png

# Confirm no template token remains and both IDs match.
unzip -p sre-agent-teams.zip manifest.json | \
  jq '{version, id, botId: .bots[0].botId}'
```

Upload `sre-agent-teams.zip` in Teams (**Apps → Manage your apps → Upload a
custom app**) or have a Teams admin publish it to your org catalog. Add the app
to a channel or chat, then `@mention` it.

---

## Configuration reference

### Terraform variables (root)

| Variable | Default | Description |
| --- | --- | --- |
| `subscription_id` | — (required) | Target subscription GUID. |
| `location` | `eastus2` | `swedencentral` \| `eastus2` \| `australiaeast`. |
| `resource_group_name` | `rg-sre-agent-teams` | RG to create or reuse. |
| `create_resource_group` | `true` | Set `false` to use an existing RG. |
| `name_prefix` | `sreagent` | 3–12 lowercase alphanumerics for resource names. |
| `agent_name` | `sre-agent-teams` | SRE Agent resource name. |
| `create_sre_agent` | `true` | Set `false` to reuse an existing SRE Agent without managing its identity or diagnostic RBAC. |
| `existing_sre_agent_id` | `""` | Full `Microsoft.App/agents` resource ID required when `create_sre_agent = false`. |
| `create_application_insights` | `true` | Set `false` to reuse an existing Application Insights component. |
| `existing_application_insights_name` | `""` | Existing component name required when Application Insights creation is disabled. |
| `existing_application_insights_resource_group_name` | `""` | Resource group containing the existing Application Insights component. |
| `create_log_analytics_workspace` | `true` | Set `false` to back a newly created Application Insights component with an existing workspace. |
| `existing_log_analytics_workspace_id` | `""` | Full workspace resource ID required when creating Application Insights without a new workspace. |
| `managed_resource_group_ids` | `[]` | RG IDs the agent may read/investigate. |
| `manage_all_resource_groups` | `false` | Discover all current RGs and use subscription-scoped alert routing and inherited read-only roles. |
| `approved_group_object_id` | `""` | Entra group granted *SRE Agent Standard User*. |
| `action_mode` | `ReadOnly` | `ReadOnly` \| `Review` \| `Automatic`. |
| `access_level` | `Low` | `Low` \| `High`. |
| `deploy_teams_bridge` | `true` | Toggle the Bot + Function + Storage bridge. |
| `bot_display_name` | `SRE-Agent-Bot` | User-visible Azure Bot and Teams display name. |
| `bot_sku` | `F0` | `F0` (free) \| `S1`. |
| `log_analytics_retention_days` | `30` | Workspace retention. |
| `enable_alert_investigations` | `false` | Create the alert Action Group and scoped processing rule. |
| `alert_severities` | `Sev0`–`Sev2` | Severities that start automatic investigations. |
| `alert_max_concurrent_investigations` | `3` | Global alert-investigation lease slots. |
| `alert_retention_days` | `30` | Alert event, deduplication, and SRE thread metadata retention. |
| `alert_subscriber_aad_object_ids` | `[]` | Entra users allowed to register the Teams alert destination. |
| `alert_subscriber_aad_group_ids` | `[]` | Entra groups or DLs whose transitive user members may register the destination. |

### Function app settings (set by Terraform)

| Setting | Meaning |
| --- | --- |
| `MicrosoftAppType` | `UserAssignedMSI`. |
| `MicrosoftAppId` | Bridge UAMI **client** id (also the bot app id). |
| `MicrosoftAppTenantId` | Tenant GUID. |
| `SRE_AGENT_ENDPOINT` | Agent data-plane URL (`*.azuresre.ai`). Validated at startup. |
| `SRE_AGENT_RESOURCE_ID` | Agent ARM resource ID (agent name parsed from it). |
| `SRE_AGENT_MI_CLIENT_ID` | UAMI client id used to fetch the data-plane token. |
| `THREAD_MAP_TABLE` | Table name (default `threadmap`). |
| `ALERT_INCIDENT_TABLE` | Deduplication, lifecycle, SRE thread, and concurrency state. |
| `ALERT_DESTINATION_TABLE` | Registered proactive Teams conversation reference. |
| `ALERT_SEVERITIES` | Comma-separated automatic investigation severities. |
| `ALERT_MAX_CONCURRENT_INVESTIGATIONS` | Distributed alert investigation limit. |
| `ALERT_RETENTION_DAYS` | Incident metadata retention. |
| `ALERT_SUBSCRIBER_AAD_OBJECT_IDS` | Users authorized to change the destination. |
| `ALERT_SUBSCRIBER_AAD_GROUP_IDS` | Entra group or DL IDs used for transitive membership authorization. |
| `AzureWebJobsStorage` | Storage connection string (queue + table + host state). |

---

## Using the bot

| Action | What happens |
| --- | --- |
| `@sre-agent why is AKS CPU high?` | Starts (or continues) an investigation and posts the findings back. |
| `@sre-agent /start` | Clears the mapped thread and starts a **fresh** conversation. |
| `@sre-agent /start <question>` | Starts a fresh conversation seeded with `<question>`. |
| `@sre-agent /subscribe-alerts` | Registers this conversation for automatic alerts, progress, and RCA. |
| `@sre-agent /unsubscribe-alerts` | Removes the automatic alert destination. |
| `@sre-agent` (no text) | Replies with usage help. |

Follow-up `@mention`s in the same Teams conversation continue the same SRE Agent
thread, preserving context.

---

## Security

- **Read-only by default** — `action_mode = ReadOnly`, `access_level = Low`. The
  agent surfaces findings and recommendations but takes no action.
- **No bot client secret / no app registration** — the bot and data-plane caller
  use a User-Assigned Managed Identity. The Action Group uses a Function host
  key because Azure Function actions do not support managed identity; Terraform
  treats the generated key as sensitive state.
- **Least-privileged group lookup** — when group/DL authorization is configured,
  Terraform grants the bridge identity Microsoft Graph application roles
  `User.ReadBasic.All` and `GroupMember.Read.All`. Graph failures fail closed;
  they never authorize the caller by default. Creating these assignments
  requires an identity allowed to grant Microsoft Graph application roles.
- **Least-privilege RBAC** — a newly created agent identity gets subscription
  `Reader`. It also gets `Reader`, `Monitoring Reader`, `Log Analytics Reader`,
  and `Azure Kubernetes Service Cluster User Role` on each resource group in
  `managed_resource_group_ids`. In all-RG mode, the specialized roles are
  assigned once at subscription scope and inherited by every resource group.
  The bridge identity
  gets *SRE Agent Standard User* on the agent and data roles only on its own
  storage account. For an existing SRE Agent, its identity and diagnostic RBAC
  remain externally managed; this configuration still grants the bridge access
  to the agent.
- **Access gating** — grant an Entra security group via `approved_group_object_id`
  to restrict who may invoke the agent.
- **Endpoint validation** — `SreAgentClient` refuses any endpoint that is not
  HTTPS under `*.azuresre.ai`.
- **Storage hardening** — TLS 1.2 minimum, no public blob access, private
  deployment container.

> The `/api/messages` endpoint is `AuthorizationLevel.Anonymous` by design; it is
> protected by **Bot Framework channel authentication** (JWT from the Bot
> Service), not a function key.
> The `/api/alerts` endpoint is independently protected with
> `AuthorizationLevel.Function` and only receives the common alert schema.

---

## Cost

Baseline footprint is intentionally small: Flex Consumption Functions (pay per
execution), a Standard LRS storage account, Bot Service `F0` (free), and a
Log Analytics/App Insights workspace (pay per GB ingested, 30-day retention).
The dominant variable cost is **SRE Agent unit consumption**, capped by
`monthly_agent_unit_limit` (default `10000`).

---

## Troubleshooting

| Symptom | Likely cause / fix |
| --- | --- |
| Bot never replies in Teams | Confirm the Function code is deployed (`/api/health` returns `ready`) and the manifest `botId` matches `bot_app_id`. |
| `SRE_AGENT_ENDPOINT must be an HTTPS URL under *.azuresre.ai` | App setting missing/incorrect — re-check Terraform outputs. |
| `401/403` from the data plane | The bridge UAMI is missing *SRE Agent Standard User* on the agent, or the token scope is wrong (the bridge uses `59f0a04a-b322-4310-adc9-39ac41e9631e/.default`). Allow a few minutes for role propagation. |
| "investigation failed before completing" | Check the Function App's Application Insights traces; the raw agent error is logged. |
| Investigation times out | Complex investigations may exceed the 10-minute cap; re-run or split the question. |
| Alert fires but Teams receives nothing | Confirm `enable_alert_investigations=true`, deploy the latest Function code, and run `/subscribe-alerts` as an authorized user or group/DL member. |
| `/subscribe-alerts` says unauthorized | Configure the object ID of the account signed in to Teams, which may differ from the active Azure CLI identity. Alternatively configure an Entra group/DL containing that Teams identity. Apply Terraform and deploy the Function; check Bot Connector or Graph authorization errors in Application Insights. |
| Teams package validation reports `__BOT_APP_ID__` | Rebuild the ZIP from the generated `manifest.json`. Confirm both top-level `id` and `bots[0].botId` match `terraform output -raw bot_app_id`. |
| Duplicate alerts do not start another investigation | Expected: Action Group retries are deduplicated by alert ID, condition, and lifecycle timestamps. |
| Teams shows progress but no portal-style **Grant permissions** button | Teams receives text activities, not the SRE portal's interactive OBO control. Grant the SRE Agent identity the required Azure role, then retry. |
| Workload-health checks report forbidden kubeconfig access | Subscription `Reader` does not include AKS `listClusterUserCredential`. Enable `manage_all_resource_groups`, add the cluster RG to `managed_resource_group_ids`, or grant `Azure Kubernetes Service Cluster User Role` at a containing scope. The cluster may also require Kubernetes/Azure RBAC authorization for the requested read operations. |
| A tool needs delegated scopes | Teams reports the affected cluster and `requiredScopes`, but cannot complete the portal's on-behalf-of consent flow. Use the SRE portal to grant delegated permission or grant the managed identity equivalent persistent RBAC. |
| Teams upload blocked | Custom app upload disabled in tenant — ask a Teams admin to approve/publish. |

Logs: **Application Insights** (transaction search / live metrics) attached to
both the agent and the Function app.

---

## Teardown

```bash
cd iac
terraform destroy
```

Resources supplied through BYO variables are data sources and are not deleted
by `terraform destroy`. Resources that this configuration created remain in its
state and are destroyed normally.

Then remove the custom Teams app from **Manage your apps** (and the org catalog
if published).

> If the SRE Agent ever gets wedged in `provisioningState = Failed` (e.g. after a
> manual portal VNet change), destroy may block on the agent resource while
> completing the rest. Retry after a few minutes or clear the agent from the
> portal.

---

## Known limitations

- The native Teams `@mention` thread source is not used; this bridge is the
  supported fallback until Microsoft documents native inbound setup.
- The SRE Agent is provisioned against a **preview** API
  (`Microsoft.App/agents@2025-05-01-preview`) with schema validation disabled —
  re-verify the body after API upgrades.
- Queue processing uses `batchSize = 1` per Function host. Alert-triggered SRE
  calls are additionally bounded by a distributed lease (three by default).
- Progress appears as separate proactive Teams messages; Teams does not receive
  the SRE portal's token stream or interactive approval cards.
- Portal-only OBO permission prompts cannot be completed inside Teams. The
  bridge surfaces their required scopes as text warnings instead.
- Responses longer than 24k characters are truncated in the Teams reply.
