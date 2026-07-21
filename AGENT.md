# SRE Agent Teams Integration

Internal project tracker for the Terraform-managed Azure SRE Agent bridge that serves Microsoft Teams through Azure Bot Service and Azure Functions.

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

Generated and local-only files such as `terraform.tfstate`, `terraform.tfvars`, build output, `teams-app/manifest.json`, and the Teams ZIP are intentionally excluded from the structure.

## Architecture

| Component | Responsibility |
| --- | --- |
| Azure Bot Service | Receives Teams activities and authenticates them with Bot Framework. |
| Azure Monitor Action Group | Sends common-schema Fired and Resolved events to the Function-key-protected alert ingress. |
| Alert processing rule | Adds the SRE Action Group to configured severities at subscription scope in all-RG mode or selected resource-group scopes in explicit mode. |
| `AlertIngress` Function | Validates, filters, deduplicates, announces, and queues Azure Monitor alert events. |
| `Messages` Function | Normalizes Teams mentions and commands, authorizes alert destination changes, and enqueues manual investigations without holding the Teams HTTP request open. |
| Storage queue | Decouples Teams acknowledgement from investigations that may run for minutes. |
| `ProcessInvestigation` Function | Starts or continues an SRE thread, polls it, sends proactive progress, and posts the final answer. |
| Table Storage | Maps Teams conversations, alert destinations, deduplicated events, SRE alert threads, and concurrency leases. |
| Azure SRE Agent | Performs read-only Azure investigations through its own managed identity. |
| Application Insights | Receives Function and agent telemetry used for correlation and troubleshooting. |

The SRE Agent and monitoring modules support both managed and bring-your-own
(BYO) resources. In BYO agent mode, Terraform reads the existing agent's ARM
resource and data-plane endpoint but does not create its identity or manage that
identity's diagnostic RBAC. In BYO Application Insights mode, Terraform reads
the existing component and retains its existing Log Analytics workspace link.

## Key decisions

- Use a custom Bot Service and Function bridge because native Teams onboarding requires interactive OAuth that may be blocked by Conditional Access.
- Use a user-assigned managed identity for both Bot Service and SRE data-plane calls; do not create a client secret or separate app registration.
- Keep long-running work on a queue-triggered Function and use proactive Bot Framework messages for progress and final replies.
- Route Azure Monitor alerts through a common-schema Action Group and a scoped alert processing rule; do not create or mutate alert rules.
- In all-RG mode, discover current resource groups for the SRE knowledge graph while using subscription scope for alert routing and inherited diagnostic RBAC. This covers future RG alerts immediately; rerunning Terraform refreshes the knowledge-graph inventory.
- Require an allowlisted Entra user or transitive member of a configured Entra group/DL to register one proactive Teams destination with `/subscribe-alerts`.
- Resolve the sender from the authenticated Teams conversation member record when an activity omits `From.AadObjectId`; fail closed if Bot Connector cannot return a verified Entra object ID. The Teams account object ID can differ from the operator's active Azure CLI account.
- Check group membership through Microsoft Graph in batches of 20 using the bridge UAMI and least-privileged `User.ReadBasic.All` plus `GroupMember.Read.All`; fail closed on Graph errors.
- Deduplicate Action Group retries and use one SRE thread per Azure alert ID. Resolved events notify Teams without starting a second investigation.
- Bound alert-triggered agent calls with three Table Storage lease slots and retain incident metadata for 30 days.
- Reuse SRE threads per Teams conversation; `/start` deletes the mapping and starts fresh context.
- Treat progress delivery as best-effort. Parsing or posting a progress event must never abort the underlying investigation.
- Determine SRE completion from the messages envelope `state == Idle`, then require four stable polls. Individual progress, reasoning, and tool messages may all have `isComplete == true` and are not authoritative completion signals.
- Suppress `Reasoning` messages. Stream concise user-facing progress and tool descriptions as separate Teams activities; this is proactive event streaming, not token-by-token editing of one message.
- Classify tool failures from explicit status, error detail, and authorization evidence. A kubectl event with `status=Cancelled`, forbidden output, and `requiredScopes` becomes a permission warning even when `error` is null.
- Deduplicate warnings and append them under `Issues encountered` in the final response.
- Provision the preview `Microsoft.App/agents@2025-05-01-preview` resource through `azapi` with schema validation disabled.
- Keep BYO resource ownership explicit through `create_*` switches. Existing SRE Agent identity/RBAC and existing Application Insights workspace linkage remain externally managed; the bridge still receives the resolved agent endpoint, resource ID, and telemetry connection string.

## RBAC model

| Principal | Scope | Roles |
| --- | --- | --- |
| New SRE Agent identity | Subscription | `Reader`; in all-RG mode also `Monitoring Reader`, `Log Analytics Reader`, `Azure Kubernetes Service Cluster User Role` |
| New SRE Agent identity | Each explicit `managed_resource_group_ids` entry | Specialized read-only roles when all-RG mode is disabled |
| Bridge identity | SRE Agent resource | `SRE Agent Standard User` |
| Bridge identity | Bridge storage account | `Storage Table Data Contributor`, `Storage Blob Data Contributor` |
| Bridge identity | Microsoft Graph | `User.ReadBasic.All`, `GroupMember.Read.All` only when group/DL authorization is configured |
| Optional approved Entra group | SRE Agent resource | `SRE Agent Standard User` |

Subscription Reader supports ARM discovery but does not grant the AKS `listClusterUserCredential` action. Workload-level kubectl checks require `Azure Kubernetes Service Cluster User Role` at the affected cluster or a containing resource group, plus any in-cluster authorization required by that cluster's RBAC mode.

When `create_sre_agent = false`, the first two rows are not managed by this
configuration. The existing agent owner remains responsible for its identity
and Azure/workload authorization. Bridge and optional approved-group role
assignments remain managed at the existing agent resource scope.

## Configuration

- Terraform version: `>= 1.9.0`.
- Function runtime: .NET 8 isolated on Flex Consumption.
- Investigation timeout: 10 minutes in the SRE client; Function host timeout: 15 minutes.
- Queue concurrency: one message at a time per Function host (`batchSize = 1`).
- Alert concurrency: three distributed Table Storage lease slots by default.
- Default SRE posture: `action_mode = ReadOnly`, `access_level = Low`.
- Subscription-wide discovery: opt in with `manage_all_resource_groups = true`; explicit RG IDs remain supported.
- Every Terraform-created resource inherits `SecurityControl=Ignore` from the default tags.
- BYO SRE Agent: set `create_sre_agent = false` and provide a full `existing_sre_agent_id`.
- BYO Application Insights: set `create_application_insights = false` and provide `existing_application_insights_name` plus `existing_application_insights_resource_group_name`; its existing workspace linkage is retained.
- Existing Log Analytics with new Application Insights: leave `create_application_insights = true`, set `create_log_analytics_workspace = false`, and provide `existing_log_analytics_workspace_id`.
- Changing a managed resource's `create_*` switch to BYO removes the formerly managed resource from this configuration. Always review a saved Terraform plan before applying that transition.

## Conventions

- Keep infrastructure in focused Terraform modules and expose cross-module values through root outputs.
- Preserve managed-identity authentication and avoid secrets in source or documentation.
- Keep user-facing setup in `README.md`, dated work history in `CHANGELOG.md`, and architectural rationale here.
- Validate application changes with `dotnet build` and a behavior-scoped check when message parsing or polling changes.
- Deploy the bridge with `func azure functionapp publish <function-app> --dotnet-isolated`.
- Validate automatic alerts in two stages: use the Azure Monitor Action Group test for transport, then a stateful Sev0-Sev2 alert (or controlled common-schema pair) for Fired, RCA, and Resolved lifecycle behavior.