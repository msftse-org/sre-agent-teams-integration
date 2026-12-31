# SRE Agent ↔ Microsoft Teams Integration

Trigger an **Azure SRE Agent** investigation from Microsoft Teams by mentioning
a bot, then receive investigation progress, findings, root-cause analysis, and
recommended next steps in the same conversation. The solution includes
Terraform infrastructure, an isolated Azure Functions bridge, and a Microsoft
Teams app package.

Milestone 2 implements authenticated echo and queued proactive replies for Teams
in Tenant A and Azure in Tenant B. See the [cross-tenant runbook and cost review](docs/cross-tenant-milestone-2.md).
The approved deployment is **partially provisioned** in Tenant B. Application
ownership and enforced storage networking blocked completion. A revised perimeter
recovery plan awaits review; application publishing and live Teams testing remain
pending. The [architecture assessment](docs/cross-tenant-assessment.md) records
the initial decisions.

The guide below describes the default **same-tenant SRE mode**. For the
messaging-only PoC use the separate runbook, variables and state. Review the
[upgrade precautions](docs/cross-tenant-milestone-2.md#same-tenant-upgrade-and-known-limits)
before updating an existing deployment.


> **Posture:** read-only diagnostics by default (`action_mode = ReadOnly`,
> `access_level = Low`). The agent proposes findings and root-cause analysis; it
> takes no action against your resources.

> **Default SRE mode:** supports investigations started manually from Teams. It does not include automatic Azure Monitor alert
> ingestion or the `/subscribe-alerts` commands.

---

## Table of contents

- [Why this exists](#why-this-exists)
- [Quick start](#quick-start)
- [Architecture](#architecture)
- [Request flow](#request-flow)
- [Resource inventory](#resource-inventory)
- [Project structure](#project-structure)
- [Prerequisites](#prerequisites)
- [Deployment guide](#deployment-guide)
- [Post-deployment validation](#post-deployment-validation)
- [Configuration reference](#configuration-reference)
- [Using the bot](#using-the-bot)
- [Operations](#operations)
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

- **Default same-tenant identity:** no app registration or client secret. The bot uses a
  **User-Assigned Managed Identity** (`UserAssignedMSI` bot type). The same
  identity is used to call the SRE Agent data plane. This works in tenants where
  non-admins cannot create service principals or app credentials.
- **Asynchronous by design.** The authenticated HTTP handler durably enqueues
  the work before acknowledging success; a queue-triggered worker runs the long investigation and
  posts back via a proactive message.
- **Multi-turn.** A Table Storage map links each Teams conversation to its SRE
  Agent thread, so follow-up questions continue the same investigation.

---

## Quick start

Use this path when you want Terraform to create the complete solution. Detailed
explanations and bring-your-own-resource examples follow later in this guide.

### 1. Verify your tools and Azure context

```bash
terraform version
dotnet --version
func --version
az version

az login
az account set --subscription "<subscription-id-or-name>"
az account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId}' -o table
```

### 2. Configure Terraform

From the repository root:

```bash
cp iac/terraform.tfvars.example iac/terraform.tfvars
```

Open `iac/terraform.tfvars` and set at least:

```hcl
subscription_id = "00000000-0000-0000-0000-000000000000"
location        = "eastus2"

managed_resource_group_ids = [
  "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-workload-prod",
]
```

The `managed_resource_group_ids` list identifies workloads the newly created
SRE Agent may investigate with specialized read-only roles. Keep
`action_mode = "ReadOnly"` and `access_level = "Low"` for the default posture.

### 3. Provision Azure resources

```bash
terraform -chdir=iac init
terraform -chdir=iac fmt -check -recursive
terraform -chdir=iac validate
terraform -chdir=iac plan -out=tfplan
terraform -chdir=iac apply tfplan
```

Always review the plan before applying it. Terraform state and the saved plan
can contain sensitive values and are intentionally ignored by Git.

### 4. Publish the Function code

```bash
DOTNET_ROLL_FORWARD=Major dotnet publish app/SreAgentTeamsBridge.csproj \
  --framework net8.0 --output app/publish/net8.0
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
(cd app/publish/net8.0 && func azure functionapp publish "$FUNCTION_APP" --dotnet-isolated --no-build)
```

### 5. Build the Teams app package

```bash
BOT_APP_ID="$(terraform -chdir=iac output -raw bot_app_id)"

sed "s/__BOT_APP_ID__/${BOT_APP_ID}/g" \
  teams-app/manifest.template.json > teams-app/manifest.json

rm -f teams-app/sre-agent-teams.zip
pushd teams-app
zip -j sre-agent-teams.zip manifest.json color.png outline.png
unzip -t sre-agent-teams.zip
popd
```

The ZIP must contain exactly `manifest.json`, `color.png`, and `outline.png` at
its root. Upload `teams-app/sre-agent-teams.zip` through **Teams → Apps → Manage
your apps → Upload an app → Upload a custom app**, or provide it to your Teams
administrator for publication in the organization app catalog.

### 6. Test the deployment

```bash
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
curl --fail-with-body \
  "https://${FUNCTION_APP}.azurewebsites.net/api/health"
```

Expected response:

```json
{"status":"ready","service":"sre-agent-teams-bridge"}
```

Add **SRE-Agent-Bot** to a Teams chat or channel and send:

```text
@SRE-Agent-Bot investigate why the selected Azure workload is unhealthy
```

The bot should acknowledge the activity through the Agents SDK, post progress
as separate Teams messages, and eventually post the final findings.

---

## Architecture

The repository supports two deployment topologies. Select an image to open the
full-resolution diagram.

**Single-tenant architecture** — Teams, the bot, Functions, storage, and the
Azure SRE Agent are in one Entra tenant.

[![Single-tenant Teams SRE Agent architecture](docs/architecture/single-tenant-architecture.png)](docs/architecture/single-tenant-architecture.png)

**Cross-tenant architecture** — the Teams user is in Tenant A while the Azure
bot, bridge, storage, and SRE Agent are in Tenant B, with explicit Entra
federation and authorization.

[![Cross-tenant Teams SRE Agent architecture](docs/architecture/cross-tenant-architecture.png)](docs/architecture/cross-tenant-architecture.png)

Both diagrams show the synchronous Teams path, the queued proactive path, and
the managed-identity/observability relationships.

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

## Resource inventory

All resources are deployed into a single resource group (default
`rg-sre-agent-teams`) and tagged `managed_by=terraform`. No security bypass tag is added by default.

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
| Flex Consumption plan + Function App | `modules/bot_bridge` | Hosts the Agents SDK handler + queue worker. |
| Azure Bot Service + Teams channel | `modules/bot_bridge` | Teams channel registration; messaging endpoint → `/api/messages`. |

---

## Project structure

```text
.
├── AGENT.md                   # Architecture and engineering conventions
├── README.md                  # Setup and usage
├── ERRORS.md                  # Validation failures, fixes and active blockers
├── app/                       # Isolated Functions: net8.0 and net10.0 artifacts
│   ├── Bot/                   # Agents SDK adapter and activity handler
│   ├── Functions/             # HTTP endpoint, queue worker and health
│   ├── Models/                # Versioned jobs, correlation, SRE results/progress
│   ├── Security/              # JWT configuration and tenant/user authorization
│   ├── Services/              # Queue, receipts, proactive messaging, SRE and state
│   ├── BridgeServices.cs      # Shared startup and SDK connection configuration
│   ├── Program.cs
│   ├── SreAgentTeamsBridge.csproj
│   ├── host.json
│   ├── local.settings.json.sample
│   └── cross-tenant.local.settings.json.sample
├── docs/architecture/         # Single-tenant and cross-tenant architecture diagrams
├── docs/                      # Assessment and milestone 2 runbook/cost review
├── iac/
│   ├── modules/
│   │   ├── bot_bridge/        # Functions, storage, Bot and channel
│   │   ├── bot_identity/      # Cross-tenant app, federation and dedicated Bot UAMI
│   │   ├── identity/          # SRE Agent workload identity
│   │   ├── monitoring/        # Log Analytics and Application Insights
│   │   ├── rbac/              # SRE workload/user roles
│   │   └── sre_agent/         # Managed or BYO Azure SRE Agent
│   ├── tests/                 # Mocked mode regression tests
│   ├── main.tf
│   ├── variables.tf
│   ├── outputs.tf
│   ├── providers.tf
│   ├── terraform.tfvars.example
│   └── cross-tenant.tfvars.example
├── scripts/                   # Review-only plan and Teams ZIP generation
├── tests/                     # Messaging security and optional Azurite tests
└── teams-app/                 # Original manifest template, icons and SVG sources
```

Generated and local-only files such as Terraform state, `terraform.tfvars`,
build output, `teams-app/manifest.json`, and the Teams ZIP are git-ignored.

---

## Prerequisites

### Required tools

| Tool | Minimum / expected version | Purpose |
| --- | --- | --- |
| [Terraform](https://developer.hashicorp.com/terraform/install) | `>= 1.9.0` | Provision Azure resources and RBAC. |
| [.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | .NET 10 SDK; build explicitly for `net8.0` or `net10.0` | Build the isolated-worker Function app. |
| [Azure Functions Core Tools](https://learn.microsoft.com/azure/azure-functions/functions-run-local) | v4 | Publish the Function app. |
| [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) | Current supported release | Authenticate and select the target subscription. |
| `zip`, `unzip`, and `sed` | Standard command-line tools | Generate and validate the Teams package. |

The .NET 8 artifact is retained for existing deployments. New deployments should
use the supported .NET 10 runtime and matching `net10.0` artifact.
If a newer .NET SDK refuses to run the .NET 8 build, prefix the command with
`DOTNET_ROLL_FORWARD=Major`, as shown in the quick start.

### Azure and Teams requirements

| Requirement | Why it is needed |
| --- | --- |
| Azure subscription | Hosts the SRE Agent and bridge resources. |
| Supported Azure region | Azure SRE Agent currently supports `swedencentral`, `eastus2`, and `australiaeast` in this configuration. |
| Permission to create resources | Required for the resource group, identities, monitoring, storage, Function App, and Bot Service. |
| Permission to assign Azure roles | Required for subscription Reader, workload read roles, bridge access, and storage data roles. `Owner` is the simplest deployment role; otherwise use an equivalent custom permission set. |
| Teams custom-app upload | Required to sideload the ZIP, or a Teams administrator must publish it. |
| Teams and Azure in the same Entra tenant | Required for the default mode; cross-tenant echo uses the separate runbook. |

### Decide what Terraform should own

Before applying, choose one supported model:

| Model | SRE Agent | Application Insights | Log Analytics |
| --- | --- | --- | --- |
| Full deployment | Create | Create | Create |
| Existing SRE Agent | Reuse | Create or reuse | Create, reuse, or retain App Insights linkage |
| Existing monitoring | Create or reuse | Reuse | Existing component keeps its current workspace |
| Mixed monitoring | Create or reuse | Create | Reuse an existing workspace |

When reusing resources, the deployment identity needs read access to them. A
BYO SRE Agent must already have the identity and workload permissions needed for
investigations.

---

## Deployment guide

### 1. Clone and select the customer configuration

```bash
git clone <repository-url>
cd sre-agent-teams-integration
git status --short --branch
```

This guide describes the default same-tenant mode, which provides manually triggered Teams
investigations. Confirm the branch before provisioning.

### 2. Authenticate to Azure

```bash
az login
az account set --subscription "<subscription-id-or-name>"
az account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId}' -o table
```

The subscription reported by the final command must match `subscription_id` in
Terraform.

### 3. Create the variable file

```bash
cp iac/terraform.tfvars.example iac/terraform.tfvars
```

`iac/terraform.tfvars` is local and ignored by Git because it normally contains
customer-specific subscription, resource-group, and Entra object IDs.

#### Option A: create all resources

Keep the default `create_*` values and set the customer subscription and target
resource groups:

```hcl
subscription_id      = "<subscription-guid>"
location             = "eastus2"
resource_group_name  = "rg-sre-agent-teams"
create_resource_group = true

name_prefix = "sreagent"
agent_name  = "sre-agent-teams"

managed_resource_group_ids = [
  "/subscriptions/<subscription-guid>/resourceGroups/<workload-rg>",
]

action_mode  = "ReadOnly"
access_level = "Low"

create_sre_agent                 = true
create_application_insights      = true
create_log_analytics_workspace   = true
```

#### Option B: use an existing SRE Agent

```hcl
create_sre_agent      = false
existing_sre_agent_id = "/subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.App/agents/<agent-name>"
```

Terraform reads the agent resource ID and data-plane endpoint, then grants the
new bridge identity `SRE Agent Standard User` on that agent. Terraform does not
change the existing agent's identity, managed resources, action configuration,
or diagnostic RBAC.

#### Option C: use existing Application Insights

```hcl
create_application_insights                       = false
existing_application_insights_name                = "appi-existing"
existing_application_insights_resource_group_name = "rg-monitoring"
```

The existing component keeps its current Log Analytics workspace association.
`create_log_analytics_workspace` and `existing_log_analytics_workspace_id` are
ignored in this mode.

#### Option D: create Application Insights with an existing workspace

```hcl
create_application_insights = true

create_log_analytics_workspace      = false
existing_log_analytics_workspace_id = "/subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.OperationalInsights/workspaces/<workspace-name>"
```

Options B, C, and D may be combined.

> Changing a deployed resource from `create_* = true` to BYO can make Terraform
> propose destroying the resource it previously managed. Always inspect a saved
> plan before applying such a transition.

### 4. Initialize, validate, plan, and apply

```bash
terraform -chdir=iac init
terraform -chdir=iac fmt -check -recursive
terraform -chdir=iac validate
terraform -chdir=iac plan -out=tfplan
terraform -chdir=iac show tfplan
terraform -chdir=iac apply tfplan
```

Provisioning the preview SRE Agent can take several minutes. When the apply
finishes, inspect the outputs:

```bash
terraform -chdir=iac output
terraform -chdir=iac output -raw agent_provisioning_state
terraform -chdir=iac output -raw agent_endpoint
terraform -chdir=iac output -raw function_app_name
terraform -chdir=iac output -raw bot_app_id
terraform -chdir=iac output -raw messaging_endpoint
```

> The SRE Agent is created via `azapi` with `schema_validation_enabled = false`
> because `Microsoft.App/agents` is a preview type not yet in the typed schema.

### 5. Build and publish the Function app

```bash
DOTNET_ROLL_FORWARD=Major dotnet publish app/SreAgentTeamsBridge.csproj \
  --framework net8.0 --output app/publish/net8.0
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
(cd app/publish/net8.0 && func azure functionapp publish "$FUNCTION_APP" --dotnet-isolated --no-build)
```

The Terraform module already sets every app setting the code reads
(`MicrosoftAppType/Id/TenantId`, `SRE_AGENT_ENDPOINT`, `SRE_AGENT_RESOURCE_ID`,
`SRE_AGENT_MI_CLIENT_ID`, `THREAD_MAP_TABLE`, `AzureWebJobsStorage`), so no extra
configuration is required after publish.

Verify the host is up:

```bash
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
curl --fail-with-body --silent --show-error \
  "https://${FUNCTION_APP}.azurewebsites.net/api/health"
```

List the deployed Functions:

```bash
az functionapp function list \
  --name "${FUNCTION_APP}" \
  --resource-group "$(terraform -chdir=iac output -raw resource_group_name)" \
  --query '[].name' -o tsv
```

Expected Functions are `Health`, `Messages`, and `ProcessInvestigation`.

### 6. Generate and validate the Teams package

```bash
BOT_APP_ID="$(terraform -chdir=iac output -raw bot_app_id)"

sed "s/__BOT_APP_ID__/${BOT_APP_ID}/g" \
  teams-app/manifest.template.json > teams-app/manifest.json

if grep -q '__BOT_APP_ID__' teams-app/manifest.json; then
  echo 'Unresolved bot ID placeholder'
  exit 1
fi

rm -f teams-app/sre-agent-teams.zip
pushd teams-app
zip -j sre-agent-teams.zip manifest.json color.png outline.png
unzip -t sre-agent-teams.zip
unzip -Z1 sre-agent-teams.zip
popd
```

Before uploading, verify the IDs embedded in the package:

```bash
unzip -p teams-app/sre-agent-teams.zip manifest.json | \
  jq '{version, id, botId: .bots[0].botId}'
```

Both `id` and `botId` must equal the Terraform `bot_app_id` output. If `jq` is
not installed, inspect the generated `teams-app/manifest.json` manually.

Before customer publication, review the `developer` block, application names,
descriptions, icons, privacy URL, and terms-of-use URL in
`teams-app/manifest.template.json`. Replace the sample Microsoft URLs with the
customer's approved public URLs when required by the customer's Teams app
governance process, then regenerate the package.

### 7. Install in Teams

1. Open **Teams → Apps → Manage your apps**.
2. Select **Upload an app → Upload a custom app**.
3. Choose `teams-app/sre-agent-teams.zip`.
4. Add **SRE-Agent-Bot** to a personal chat, group chat, or team/channel.
5. If custom app upload is disabled, give the ZIP to a Teams administrator for
   validation and publication in the organization app catalog.

When replacing an existing package, Teams generally expects a higher manifest
`version`. Increase the version in `teams-app/manifest.template.json`, rebuild
the ZIP, and upload it again.

---

## Post-deployment validation

Complete these checks before handing the solution to users.

| Check | Expected result |
| --- | --- |
| `terraform -chdir=iac plan -detailed-exitcode` | Exit code `0` and `No changes`. |
| Function health endpoint | JSON response with `"status":"ready"`. |
| Function list | `Health`, `Messages`, and `ProcessInvestigation`. |
| Teams package | Exactly three root files; no `__BOT_APP_ID__` placeholder. |
| First investigation | Progress and final findings appear in the originating Teams conversation. |
| Follow-up question | Reuses the same SRE Agent thread and prior context. |
| `/start` | Clears the mapped thread so the next question starts fresh. |

Suggested smoke test:

```text
@SRE-Agent-Bot investigate the health of resources you can access and summarize any active reliability risks
```

Then ask a related follow-up in the same conversation to verify context:

```text
@SRE-Agent-Bot focus on the highest-impact issue and explain the evidence
```

Finally reset the conversation:

```text
@SRE-Agent-Bot /start
```

If the bot responds but reports permission warnings, the bridge is working; add
the required read-only Azure or workload authorization to the SRE Agent identity
and retry.

---

## Configuration reference

### Terraform variables (root)

| Variable | Default | Description |
| --- | --- | --- |
| `subscription_id` | — (required) | Target subscription GUID. |
| `deployment_tenant_id` | `null` | Explicit deployment tenant; required for cross-tenant mode. |
| `bot_identity_tenant_id` | `null` | Bot app tenant, defaulting to deployment tenant. |
| `deployment_mode` | `same_tenant` | Existing MI Bot, or `cross_tenant` application-backed Bot. |
| `backend_mode` | `sre` | `echo` omits all SRE resources/lookups and runs messaging only. |
| `functions_runtime_version` | `8.0` | Compatibility default; new PoC requires `10.0` and a matching artifact. |
| `allowed_teams_tenant_ids` | `[]` | Default resolves to home tenant; cross-tenant mode requires an explicit list. |
| `allowed_teams_users` | `{}` | Tenant GUID → allowed user GUIDs; empty denies all cross-tenant users. |
| `log_analytics_daily_quota_gb` | `-1` | Workspace ingestion cap; PoC example uses 1 GB/day. |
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
| `approved_group_object_id` | `""` | Entra group granted *SRE Agent Standard User*. |
| `sre_agent_reader_user_object_ids` | `[]` | Entra users granted *SRE Agent Reader* for Azure portal access. |
| `action_mode` | `ReadOnly` | `ReadOnly` \| `Review` \| `Automatic`. |
| `access_level` | `Low` | `Low` \| `High`. |
| `default_model_provider` | `MicrosoftFoundry` | `MicrosoftFoundry` or `Anthropic`. |
| `default_model_name` | `Automatic` | Model name, or `Automatic` to let the service select it. |
| `monthly_agent_unit_limit` | `10000` | Monthly SRE Agent unit cap. |
| `upgrade_channel` | `Stable` | `Stable` or `Preview`. |
| `deploy_teams_bridge` | `true` | Toggle the Bot + Function + Storage bridge. |
| `bot_display_name` | `SRE-Agent-Bot` | User-visible Azure Bot and Teams display name. |
| `bot_sku` | `F0` | `F0` (free) \| `S1`. |
| `log_analytics_retention_days` | `30` | Workspace retention. |
| `tags` | Project defaults | Tags applied to Terraform-created resources; no security bypass tag is added by default. |

### Function app settings (set by Terraform)

| Setting | Meaning |
| --- | --- |
| `MicrosoftAppType` | Registration metadata: `UserAssignedMSI` by default, `SingleTenant` for the new PoC. |
| `MicrosoftAppId` | Bridge UAMI **client** id (also the bot app id). |
| `MicrosoftAppTenantId` | Tenant GUID. |
| `SRE_AGENT_ENDPOINT` | Agent data-plane URL (`*.azuresre.ai`). Validated at startup. |
| `SRE_AGENT_RESOURCE_ID` | Agent ARM resource ID (agent name parsed from it). |
| `SRE_AGENT_MI_CLIENT_ID` | UAMI client id used to fetch the data-plane token. |
| `THREAD_MAP_TABLE` | Table name (default `threadmap`). |
| `AzureWebJobsStorage` | Default same-tenant storage connection string. PoC uses identity-based `AzureWebJobsStorage__*` settings. |
| `BRIDGE_DEPLOYMENT_MODE` / `BRIDGE_BACKEND` | Select identity mode and `sre`/`echo` behavior. |
| `TEAMS_ALLOWED_TENANT_IDS` | Comma-separated tenant GUIDs. |
| `TEAMS_ALLOWED_USERS` | Comma-separated `tenantId:userObjectId` pairs. |
| `BOT_FEDERATED_MI_CLIENT_ID` | Bot assertion UAMI client ID, required in cross-tenant mode. |
| `BRIDGE_STORAGE_MI_CLIENT_ID` | PoC storage UAMI client ID. |

---

## Using the bot

| Action | What happens |
| --- | --- |
| `@sre-agent why is AKS CPU high?` | Starts (or continues) an investigation and posts the findings back. |
| `@sre-agent /start` | Clears the mapped thread and starts a **fresh** conversation. |
| `@sre-agent /start <question>` | Starts a fresh conversation seeded with `<question>`. |
| `@sre-agent` (no text) | Replies with usage help. |

Follow-up `@mention`s in the same Teams conversation continue the same SRE Agent
thread, preserving context.

The command word `investigate` is optional; any non-empty text after the bot
mention is sent as the investigation prompt.

---

## Operations

### Redeploy application code

Terraform does not publish the .NET binaries. After application changes:

```bash
DOTNET_ROLL_FORWARD=Major dotnet publish app/SreAgentTeamsBridge.csproj \
  --framework net8.0 --output app/publish/net8.0
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
(cd app/publish/net8.0 && func azure functionapp publish "$FUNCTION_APP" --dotnet-isolated --no-build)
```

### Apply infrastructure changes

```bash
terraform -chdir=iac fmt -check -recursive
terraform -chdir=iac validate
terraform -chdir=iac plan -out=tfplan
terraform -chdir=iac apply tfplan
```

### Check runtime health

```bash
FUNCTION_APP="$(terraform -chdir=iac output -raw function_app_name)"
curl --fail-with-body \
  "https://${FUNCTION_APP}.azurewebsites.net/api/health"
```

Use the Application Insights component from `terraform -chdir=iac output -raw
application_insights_id` for transaction search, exceptions, dependencies, and
live metrics.

---

## Security

- **Read-only by default** — `action_mode = ReadOnly`, `access_level = Low`. The
  agent surfaces findings and recommendations but takes no action.
- **Same-tenant managed identity** — the bot and the data-plane caller both
  use a User-Assigned Managed Identity. There is no client secret to rotate.
- **Least-privilege RBAC** — a newly created agent identity gets subscription
  `Reader`. It also gets `Reader`, `Monitoring Reader`, `Log Analytics Reader`,
  and `Azure Kubernetes Service Cluster User Role` on each resource group in
  `managed_resource_group_ids`. The bridge identity
  gets *SRE Agent Standard User* on the agent and data roles only on its own
  storage account. For an existing SRE Agent, its identity and diagnostic RBAC
  remain externally managed; this configuration still grants the bridge access
  to the agent.
- **User role assignment** — `approved_group_object_id` grants an Entra group
  direct `SRE Agent Standard User` RBAC on the agent. It does **not** filter
  messages received by the Teams bot. The runtime enforces its tenant/user allowlists;
  use Teams app policies and chat/team membership to control installation and shared
  conversation visibility. Cross-tenant echo requires explicit users and personal scope.
- **Portal reader assignments** — `sre_agent_reader_user_object_ids` grants
  individual Entra users direct `SRE Agent Reader` RBAC on the agent. General
  roles such as subscription `Owner` do not satisfy the SRE Agent portal's
  service-specific access check.
- **Endpoint validation** — `SreAgentClient` refuses any endpoint that is not
  HTTPS under `*.azuresre.ai`.
- **Storage hardening** — TLS 1.2 minimum, no public blob access, private
  deployment container.

> The `/api/messages` endpoint is `AuthorizationLevel.Anonymous` by design; it is
> protected by explicit **JWT bearer channel authentication** before the Agents
> SDK pipeline, followed by tenant/user authorization; it does not use a function key.

---

## Cost

Baseline footprint is intentionally small: Flex Consumption Functions (pay per
execution), a Standard LRS storage account, Bot Service `F0` (free), and a
Log Analytics/App Insights workspace (pay per GB ingested, 30-day retention).
SRE mode adds fixed always-on and variable active Agent charges. The
`monthly_agent_unit_limit` setting (default `10000`) is not a total Azure spend cap.
The messaging-only PoC has no Agent charge; see its [cost review](docs/cross-tenant-milestone-2.md#cost-review).

---

## Troubleshooting

| Symptom | Likely cause / fix |
| --- | --- |
| Bot never replies in Teams | Confirm the Function code is deployed (`/api/health` returns `ready`) and the manifest `botId` matches `bot_app_id`. |
| Health is ready but no Functions appear | Republish with Functions Core Tools and `--dotnet-isolated`; then restart the Function App if trigger synchronization is delayed. |
| Teams rejects the package | Confirm the ZIP contains only the manifest and two PNG icons at its root, both IDs match `bot_app_id`, and no placeholder remains. For an update, increment the manifest version. |
| Terraform cannot assign roles | The deploying principal lacks `Microsoft.Authorization/roleAssignments/write` at the required scope. Use Owner or an approved custom role. |
| Existing SRE Agent lookup fails | Verify `existing_sre_agent_id`, subscription context, and read access to the existing resource. |
| `SRE_AGENT_ENDPOINT must be an HTTPS URL under *.azuresre.ai` | App setting missing/incorrect — re-check Terraform outputs. |
| `401/403` from the data plane | The bridge UAMI is missing *SRE Agent Standard User* on the agent, or the token scope is wrong (the bridge uses `59f0a04a-b322-4310-adc9-39ac41e9631e/.default`). Allow a few minutes for role propagation. |
| "investigation failed before completing" | Check the Function App's Application Insights traces; the raw agent error is logged. |
| Investigation times out | Complex investigations may exceed the 10-minute cap; re-run or split the question. |
| Teams shows progress but no portal-style **Grant permissions** button | Teams receives text activities, not the SRE portal's interactive OBO control. Grant the SRE Agent identity the required Azure role, then retry. |
| Workload-health checks report forbidden kubeconfig access | Subscription `Reader` does not include AKS `listClusterUserCredential`. Add the cluster's resource group to `managed_resource_group_ids` and apply Terraform, or grant the agent identity `Azure Kubernetes Service Cluster User Role` at the cluster/resource-group scope. The cluster may also require Kubernetes/Azure RBAC authorization for the requested read operations. |
| A tool needs delegated scopes | Teams reports the affected cluster and `requiredScopes`, but cannot complete the portal's on-behalf-of consent flow. Use the SRE portal to grant delegated permission or grant the managed identity equivalent persistent RBAC. |
| Teams upload blocked | Custom app upload disabled in tenant — ask a Teams admin to approve/publish. |

Logs: **Application Insights** (transaction search / live metrics) attached to
both the agent and the Function app.

---

## Teardown

```bash
terraform -chdir=iac plan -destroy -out=destroy.tfplan
terraform -chdir=iac show destroy.tfplan
terraform -chdir=iac apply destroy.tfplan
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
- Queue `batchSize = 1` limits concurrency per Function host, not globally per
  Teams conversation. Avoid sending overlapping prompts in the same
  conversation; scaled-out workers can process them concurrently.
- Teams bot invocation is not filtered by `approved_group_object_id`; use Teams
  app policies and conversation membership to control availability.
- Progress appears as separate proactive Teams messages; Teams does not receive
  the SRE portal's token stream or interactive approval cards.
- Portal-only OBO permission prompts cannot be completed inside Teams. The
  bridge surfaces their required scopes as text warnings instead.
- Responses longer than 24k characters are truncated in the Teams reply.
