# SRE Agent Teams Integration

Internal project tracker for the Terraform-managed Azure SRE Agent bridge that serves Microsoft Teams through Azure Bot Service and Azure Functions.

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
├── diagrams/                  # Existing draw.io source and rendered architecture
├── docs/                      # Assessment and milestone 2 runbook/cost review
├── iac/
│   ├── modules/
│   │   ├── bot_bridge/        # Functions, storage, Bot and channel
│   │   ├── bot_identity/      # Cross-tenant app, federation and dedicated Bot UAMI
│   │   ├── storage_network/   # Optional enforced PoC storage perimeter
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

Generated and local-only files such as `terraform.tfstate`, `terraform.tfvars`, build output, `teams-app/manifest.json`, and the Teams ZIP are intentionally excluded from the structure.

## Architecture

| Component | Responsibility |
| --- | --- |
| Azure Bot Service | Receives Teams activities and delivers them to explicit JWT validation and the Agents SDK pipeline. |
| `Messages` Function | Removes the bot mention and enqueues an investigation without holding the Teams HTTP request open. |
| Storage queue | Decouples Teams acknowledgement from investigations that may run for minutes. |
| `ProcessInvestigation` Function | Starts or continues an SRE thread, polls it, sends proactive progress, and posts the final answer. |
| Table Storage | Maps a stable hash of the Teams channel/conversation to an SRE thread ID. |
| Azure SRE Agent | Performs read-only Azure investigations through its own managed identity. |
| Application Insights | Receives Function and agent telemetry used for correlation and troubleshooting. |

The SRE Agent and monitoring modules support both managed and bring-your-own
(BYO) resources. In BYO agent mode, Terraform reads the existing agent's ARM
resource and data-plane endpoint but does not create its identity or manage that
identity's diagnostic RBAC. In BYO Application Insights mode, Terraform reads
the existing component and retains its existing Log Analytics workspace link.

## Key decisions

- Use a custom Bot Service and Function bridge because native Teams onboarding requires interactive OAuth that may be blocked by Conditional Access.
- Preserve the original shared UAMI in same-tenant SRE mode. Cross-tenant echo uses a separate app-backed federated Bot UAMI and storage UAMI; no app secret is created.
- Keep long-running work on a queue-triggered Function and use proactive Agents SDK messages for progress and final replies.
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
| New SRE Agent identity | Subscription | `Reader` |
| New SRE Agent identity | Each `managed_resource_group_ids` entry | `Reader`, `Monitoring Reader`, `Log Analytics Reader`, `Azure Kubernetes Service Cluster User Role` |
| Bridge identity | SRE Agent resource | `SRE Agent Standard User` |
| Bridge identity | Bridge storage account | `Storage Table Data Contributor`, `Storage Blob Data Contributor` |
| Optional approved Entra group | SRE Agent resource | `SRE Agent Standard User` |

Subscription Reader supports ARM discovery but does not grant the AKS `listClusterUserCredential` action. Workload-level kubectl checks require `Azure Kubernetes Service Cluster User Role` at the affected cluster or a containing resource group, plus any in-cluster authorization required by that cluster's RBAC mode.

When `create_sre_agent = false`, the first two rows are not managed by this
configuration. The existing agent owner remains responsible for its identity
and Azure/workload authorization. Bridge and optional approved-group role
assignments remain managed at the existing agent resource scope.

## Configuration

- Terraform version: `>= 1.9.0`.
- Function runtime: net8.0 compatibility and net10.0 artifacts on Flex Consumption; new cross-tenant PoC uses 10.0.
- Investigation timeout: 10 minutes in the SRE client; Function host timeout: 15 minutes.
- Queue concurrency: one message at a time per Function host (`batchSize = 1`).
- Default SRE posture: `action_mode = ReadOnly`, `access_level = Low`.
- No security bypass tag is added by default. Cross-tenant mode rejects `SecurityControl=Ignore`.
- BYO SRE Agent: set `create_sre_agent = false` and provide a full `existing_sre_agent_id`.
- BYO Application Insights: set `create_application_insights = false` and provide `existing_application_insights_name` plus `existing_application_insights_resource_group_name`; its existing workspace linkage is retained.
- Existing Log Analytics with new Application Insights: leave `create_application_insights = true`, set `create_log_analytics_workspace = false`, and provide `existing_log_analytics_workspace_id`.
- Changing a managed resource's `create_*` switch to BYO removes the formerly managed resource from this configuration. Always review a saved Terraform plan before applying that transition.

## Milestone 2 decisions

- `BridgeServices` explicitly configures MSAL user MI or application federation from existing identity settings. Authentication secrets and token PII logging are not enabled.
- Functions explicitly authenticates through the registered JWT bearer handler, then checks Teams identity before an awaited SDK `ChannelServiceAdapterBase` turn. The default HTTP adapter's in-memory background queue is not used.
- `BRIDGE_BACKEND=echo` has no SRE dependency construction; Terraform disables SRE resources, identity, RBAC and BYO lookups. Cross-tenant SRE is gated until the live messaging milestone succeeds.
- Cross-tenant mode fails closed for empty user allowlists and is limited to personal scope. Same-tenant mode defaults to home-tenant users and retains the SRE backend.
- Queue jobs are versioned and carry explicit authorization/destination context. The worker and proactive sender reauthorize. Existing queues must be drained before upgrading the job schema.
- Thread mapping v2 includes tenant, bot, user and conversation; old shared mappings are not read. Existing users start new SRE threads on upgrade.
- Echo delivery uses conditional Table leases and completed receipts; delivery remains at-least-once across Connector/Table failures. SRE idempotency and reset generations remain later work.
- PoC storage uses MI, HTTPS and no shared-key authentication. Its storage UAMI holds Blob Data Owner, Queue Data Contributor and Table Data Contributor only at the new storage account. Bot UAMI has no Azure data roles.
- Explicit providers, a dedicated local backend under `iac/.poc/`, and a create-only plan review protect existing deployments. `func_sre_user` has a moved block to retain its old state association when made conditional.
- Local tests use synthetic token keys/fake Connector clients and optional disposable Azurite. Live cross-tenant success is not inferred. See `docs/cross-tenant-milestone-2.md` for current validation and pending gates.

## Conventions

- Keep infrastructure in focused Terraform modules and expose cross-module values through root outputs.
- Preserve managed-identity authentication and avoid secrets in source or documentation.
- Keep user-facing setup in `README.md`, dated work history in `CHANGELOG.md`, and architectural rationale here.
- Validate application changes with `dotnet build` and a behavior-scoped check when message parsing or polling changes.
- Publish an explicitly selected target framework to a local output directory, then use `func azure functionapp publish <function-app> --dotnet-isolated --no-build` from that directory, only after deployment approval.
## Current PoC deployment recovery

Original approved apply is partial in the isolated local state. Preserve that
state. Entra app ownership is now verified after the user activated their admin role.
Review of the proposed enforced storage perimeter remains pending; no code is published. Never bypass storage governance.
Cross-tenant tables use ARM AzAPI; same-tenant tables retain AzureRM with a moved
address. See the milestone 2 runbook for verified status and remaining gates.
