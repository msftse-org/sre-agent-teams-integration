# Cross-tenant PoC: architecture assessment

Historical milestone 1 snapshot; see the [implemented milestone 2 runbook](cross-tenant-milestone-2.md) for current code and validation.

Assessment date: 2026-12-30. Status: milestone 1 complete; proposed design only.
No cross-tenant runtime changes or Azure deployments have been made.

## Recommendation

Keep the existing Functions, queue, worker, Table Storage, SRE data-plane client,
monitoring, Terraform modules, and Teams ZIP distribution. Host all infrastructure
in the AI platform tenant (Tenant B). Install the ZIP in the corporate Teams
tenant (Tenant A).

For the isolated PoC, recommend an Azure Bot Service **SingleTenant resource**
linked to an Entra application in Tenant B with **AzureADMultipleOrgs** audience.
Use a dedicated user-assigned managed identity (UAMI) as that application's
federated credential. These settings describe different things: the Bot resource
type does not itself restrict Teams installation to one tenant. Current
[Teams registration guidance][registration] and [agent tenancy guidance][tenancy]
make this distinction explicitly. Code must still reject every unapproved tenant.

This is a documented architecture direction, not evidence that our particular
two-tenant deployment works. The app audience is recommended based on current
Teams guidance; do not infer that a multitenant registration alone supplies
authorization or completes cross-tenant integration.

Prefer a focused Microsoft 365 Agents SDK migration for the PoC's messaging and
authentication surface. This does not introduce an AI platform or orchestration
framework. Keep SRE Agent as the only backend. First prove the supported SDK's
HTTP authentication and federated outbound messaging on the Functions host before
changing investigation behavior.

## Repository and environment evidence

- Initial branch: `main`, clean working tree, base `1c9e189`.
- Configured origin: `https://github.com/msftse/sre-agent-teams-integration.git`.
  Both this URL and the brief's `msftse-org` URL returned the same main SHA.
  Origin was retained. Main was fetched, then `feature/cross-tenant-teams`
  was created from `FETCH_HEAD`; main was not modified.
- Reviewed all tracked application and Terraform source, `README.md`,
  `AGENT.md`, settings samples, manifest, ignore rules, and package instructions.
  There is no tracked `AGENTS.md`; `AGENT.md` contains project conventions.
- Azure account context matched the supplied Tenant B subscription and tenant.
  Exact environment identifiers remain outside tracked documentation.
- Read-only ARM inspection: `Microsoft.App` is registered; its `agents` resource
  type advertises East US 2 and the repository's `2025-05-01-preview` API, as well
  as newer APIs. This is not a quota/capacity or API-body compatibility test.
- The proposed `rg-sre-agent-teams-cross-tenant` did not exist at inspection time.
  No existing resources were changed or imported.

## Authentication choices and evidence

| Choice | Documented position | Assessment for this PoC |
| --- | --- | --- |
| Bot `SingleTenant` + application audience permitting multiple organizations | Current Teams documentation supports use across tenants; app audience and runtime authorization are separate | Recommended for the new isolated Bot |
| Bot `UserAssignedMSI` | Still described by Bot Service provisioning docs; current Teams guidance treats it as legacy and advises against new development | Preserve existing mode; cross-tenant operation of this exact legacy setup is unproven, so do not promise it works |
| Bot `MultiTenant` | New creation deprecated after July 31, 2025; existing bots may continue | Do not create one |
| Application + UAMI federation | Entra documents app trust of a managed identity; Agents SDK documents federated credential connections | Secretless preferred path; validate runtime integration before deploying |
| Application password | Available, but introduces credential custody and rotation | No password proposed or created; discuss secure management before any fallback |

See [Bot Service provisioning][bot-create] for the older three-type configuration.
There is a documentation inconsistency: [Agents SDK authentication][agents-auth]
still says to configure a multitenant Bot resource for multitenant authentication,
whereas the newer Teams registration guidance says SingleTenant supports Teams
agents across tenants. Follow the Teams-specific registration guidance for the
proposed resource, use Tenant B as the bot token authority, and explicitly test
both inbound and outbound authentication. Do not silently use the deprecated
resource type to reconcile the pages.

For federation, the app and UAMI reside together in Tenant B. The federated
credential's subject is the UAMI **principal/object ID**, not its client ID;
issuer is Tenant B's v2 issuer and global-cloud audience is
`api://AzureADTokenExchange`. See [Entra app trust guidance][federation].
No managed identity needs to cross into Tenant A to read Azure resources.

### SDK decision

The project uses `Microsoft.Bot.Builder.Integration.AspNet.Core` 4.23.1.
Microsoft states that the [Bot Framework SDK is archived][lifecycle] and support
tickets stopped after December 31, 2025. Continued technical operation is not a
claim of current SDK support.

Retaining it can reduce a temporary diagnostic experiment's code changes, but
does not meet a preference for a currently supported implementation. Adding a
federated credential in Terraform will not make the current
`ConfigurationBotFrameworkAuthentication` acquire tokens as the new app.
The existing configuration has no app-to-UAMI federation path.

The [Agents SDK migration guide][migration] provides adapter, schema, hosting,
serialization and authentication changes. Limit migration to those surfaces;
retain queue processing, SRE REST calls and polling. Its ASP.NET Core examples
are not proof of isolated Functions host compatibility: an authenticated echo
and queued proactive response must establish this before SRE work is connected.
If this hosting integration blocks progress, document it and discuss the smallest
hosting adjustment rather than rebuilding the application.

## Proposed flow and identity separation

```mermaid
flowchart TB
    subgraph A["Tenant A: corporate"]
        U[Approved Teams user]
        T[Teams app installed from ZIP]
        U --> T
    end
    subgraph B["Tenant B: AI platform"]
        BOT[Azure Bot: SingleTenant resource]
        APP[Entra application: AzureADMultipleOrgs]
        BMI[Bot federation UAMI]
        F[Functions: SDK authentication then tenant/user authorization]
        Q[Storage Queue]
        W[Investigation worker]
        MAP[Table: tenant and user scoped state]
        SMI[SRE caller UAMI]
        SRE[Azure SRE Agent: ReadOnly / Low]
        AMI[Agent workload UAMI]
        OBS[Application Insights / Log Analytics]
        BMI -->|Federated assertion| APP
        APP -.-> BOT
        BOT --> F --> Q --> W
        W <--> MAP
        W -->|Managed identity| SMI --> SRE
        SRE --> AMI
        W -->|Authenticated proactive reply| BOT
        F --> OBS
        W --> OBS
    end
    T <-->|Teams messaging| BOT
```

Use three distinct identities in Tenant B:

1. Bot federation UAMI: allowed to authenticate as the Bot application; no SRE
   or investigated-resource RBAC.
2. SRE caller UAMI: `SRE Agent Standard User` at the selected agent resource,
   without subscription-wide diagnostic privileges. This invokes the agent;
   it does not make Tenant A users Azure principals.
3. Agent workload UAMI: reads only approved workload scopes. Preserve the
   existing agent identity module and BYO ownership rules.

Both Function UAMIs are attached to the same compute, so separation limits role
coupling but does not isolate them from a compromise of that host. Give storage
access only to the actual storage client/runtime identity.

## Four trust boundaries

**Teams service to endpoint.** Keep a public HTTPS messaging endpoint reachable
by Bot Service. Function `AuthorizationLevel.Anonymous` allows service delivery;
the SDK must authenticate before any application handler, state change, or queue
write. Configure a nonempty expected app ID and enforce SDK signature, issuer,
audience, lifetime, service URL and channel validation. Reject non-Teams
activities. Do not substitute JSON tenant checks for bearer validation. See
[Connector authentication][connector-auth].

**Tenant A user authorization.** After SDK validation, extract Teams tenant and
sender Entra object ID. Require an explicit tenant allowlist and tenant-scoped
user allowlist; fail closed for missing, malformed or inconsistent identity
fields. Initially allow only the supplied Tenant A and named test users. Never
use display name, prompt text or a fallback `teams-user` as authorization.
Authenticate every applicable activity type, including conversation updates.

These are service-authenticated Teams activities carrying a sender identity,
not independently validated delegated user tokens. The initial brokered model
does not call Graph/SharePoint or act with user Azure credentials. SSO is a
separate capability; see [Teams permissions][permissions] and
[user SSO documentation][sso]. No Graph, RSC or SSO permissions are proposed.

**Functions to SRE Agent.** Use the dedicated caller UAMI with resource-scoped
RBAC. The agent's `ReadOnly`/`Low` posture and workload identity permissions are
the enforcement boundary. The client's auto-follow-up prompts must never be
treated as approval for remediation or used to bypass agent approvals.

**Worker to Teams.** Persist the authenticated conversation reference plus
tenant, sender, original activity ID and correlation ID. Revalidate queued
tenant/user restrictions before processing and outbound delivery. Use the bot
application credential and captured service URL; do not request a Tenant A user
token to post results. Preserve installation and conversation context. Inbound
success is not outbound success. See [proactive messaging][proactive].

For the initial sensitive-data test, permit **personal chats only**. A sender
allowlist does not prevent other group/channel members from seeing shared
replies. Group/channel delivery requires an approved audience model before
enabling those scopes in the PoC package. The existing package can retain its
scopes for the existing deployment mode.

## Required changes by component

| Component | Existing behavior / finding | Planned change |
| --- | --- | --- |
| `Program.cs`, adapter, HTTP function | Configured Bot Framework authentication; no explicit startup guard for missing identity | Supported adapter/auth setup; fail startup on incomplete production auth; verify negative HTTP tests |
| `SreAgentBot` | Any authenticated sender can enqueue; `/start` deletes state before user authorization | Authorize first; echo mode; synchronous acknowledgement; capture tenant, sender, activity and correlation |
| `InvestigationJob` | Prompt, sender and conversation reference; no explicit tenant or source activity ID | Versioned envelope with validated identity and operation type; reject invalid jobs |
| Queue client | Base64 Storage Queue payload, shared-key connection string | Retain queue; prefer identity-based access; isolate echo from SRE configuration and calls |
| Worker | Progress best-effort; final delivery failure retries entire job; SRE exceptions become messages and generally complete the queue item | Durable status and idempotency; distinguish investigation retry from delivery retry; reauthorize jobs |
| Thread map | Constant partition; hash of channel and conversation only | New key namespace including tenant, bot, user and conversation/thread; no unsafe fallback to old shared entries |
| `/start` | Immediate delete can race with queued work writing old mapping | Version/generation on context; stale jobs cannot restore or overwrite reset context |
| SRE client | HTTPS suffix check, MI, multi-turn REST, ten-minute linked cancellation, four stable Idle polls; Reasoning events suppressed | Reuse; validate current endpoint/API behavior live; remove sensitive response bodies from exceptions/logs |
| Storage | Private blobs and TLS 1.2, but public networking and account-key app/runtime access | Plan identity-based queue/table/runtime/deployment access and corresponding roles; assess networking without blocking Functions |
| RBAC | Agent gets subscription Reader; bridge table/blob grants exist but application clients use keys | Scope workload roles deliberately; add actual queue roles for MI path; do not assume existing RBAC removes key usage |
| Scaling/retries | Batch size one per host, max 40 hosts, three dequeues | No global ordering guarantee; per-context concurrency control, duplicate/retry/poison and timeout tests |
| Terraform providers | Subscription explicit; tenant inferred from CLI | Explicit deployment tenant on ARM/AzAPI/Entra providers; assert expected context and resource scopes |
| Tags | `SecurityControl=Ignore` inherited by default | Remove exception from PoC configuration; no approval to retain it |
| BYO modules | Agent and monitoring reuse already implemented | Preserve ownership; no existing resource modification without separate approval |
| Telemetry | Conversation/thread logs; raw SRE error bodies may enter exception logs | Metadata-only correlation; no prompt, findings, token, secret or response-body logging |

SHA-256 is used only to form deterministic Table Storage keys. Adding identity
context to those keys is a data-isolation change, not an authentication mechanism.

## Tenant responsibilities and package

**Tenant A:** install the ZIP for approved users. Existing org app availability,
custom upload/setup policy and any app access policy must permit it. If blocked,
the Teams administrator can review/upload the package; tenant-wide policy changes
remain subject to explicit approval. See [custom app governance][governance].
No Azure infrastructure, guest invitation, Azure RBAC, Graph application grant,
or SharePoint integration is proposed in A.

Do not pre-create an Enterprise Application or request administrator consent in
A just to try messaging. The referenced bot-only messaging/distribution docs do
not establish that requirement for this exact case. Treat whether installation
creates or requires a service principal/consent under A's current controls as a
live verification item, not a guarantee that none exists. Record any actual
prompt and approval requirement. Tenant B needs the bot app's home service
principal for app authentication; that is a different issue.

**Tenant B:** approve app registration/home service principal/federated credential
administration, Azure resource creation and scoped role assignment permissions.
Contributor alone does not grant role-assignment administration or Entra
application administration. Allow outbound Microsoft identity/Connector, storage,
SRE data plane and telemetry connectivity. No directory mutations have occurred.

Keep the package at exactly `manifest.json`, `color.png`, `outline.png` in the
ZIP root. Manual [Teams upload][upload] remains supported; no Developer Portal,
Copilot Studio or Work IQ dependency is established by the research.

Keep the existing manifest schema 1.22 unless validation identifies a required
change; newer schema availability alone is not a reason to upgrade. Give the
PoC a distinct Teams app GUID, `SRE Cross-Tenant PoC` name and version. Populate
`bots[].botId` with the **application client ID**, not either UAMI client ID.
Top-level app ID is a separate packaging identity. Restrict PoC bot/command scopes
to personal; preserve the default package path for same-tenant users. Review the
existing `identity` / `messageTeamMembers` permissions against actual features;
they are not Azure RBAC or delegated Graph grants. See [manifest reference][manifest].

## Terraform isolation and deployment gates

Introduce an explicit cross-tenant mode alongside the existing mode. Separate
deployment tenant, subscription, bot app tenant/client ID, allowed Teams tenants,
authorized users and SRE caller identity. Use a dedicated local ignored variables
file; current `.gitignore` does **not** ignore arbitrary `*.tfvars`, only
`terraform.tfvars` and `*.auto.tfvars`, so extend it before creating PoC inputs.
Commit only a sanitized example using placeholders.

Use `rg-sre-agent-teams-cross-tenant`, unique names, separate Terraform data
directory and explicit separate local state/backend. Never select or migrate
existing state. Assert that a proposed plan has only intended PoC creates, with
no modifications/deletions of existing resources, including BYO role assignments.

East US 2 is the initial candidate: repository default, currently documented in
[SRE Agent supported regions][regions], and advertised by Tenant B's ARM provider.
Subscription eligibility, policy, quota and Functions Flex availability still need
confirmation. The repository's three-region validation is narrower than current
regional documentation; expanding all regions is unnecessary for this PoC.

Milestone 2 should provision only messaging infrastructure: SRE creation, agent
RBAC and eager SRE dependency construction must be optional in echo mode.
Current `deploy_teams_bridge` does not disable the root SRE modules. Do not use
`terraform -target` as a substitute for an explicit messaging-only mode.

Run formatting, isolated init, validation and a saved plan after implementation.
Review the plan and obtain explicit cost/apply approval before deployment.
For the messaging-only plan estimate Bot tier, Functions executions/memory,
storage transactions/capacity, logs and egress. For milestone 3 add SRE's fixed
and active usage charges; the monthly agent-unit limit is not a total Azure spend
cap. [SRE billing documentation][billing] describes fixed charges even while
idle. A currency estimate must use the actual region, offer and planned usage;
none has been approved. No `terraform plan`, `apply`, publish or destroy was run.

## Implementation and validation sequence

1. Review this design and resolve the SDK/Functions federation spike. Prepare
   isolated variables/state, modes and packaging without deploying resources.
2. Implement messaging-only echo and queued proactive echo, authorization,
   correlation and separate identities. Run local unit/host/security checks.
   Generate/review the Azure plan and cost estimate; request apply approval.
3. After approved deployment, user installs the ZIP in Tenant A. Prove inbound
   SDK authentication, sender/tenant extraction, immediate reply and queued
   proactive reply. Record actual governance/consent requirements.
4. Only after messaging passes, prepare the SRE plan and its separate cost/approval
   gate; then connect existing investigation, progress, final, follow-up and reset.
5. Exercise failure paths, isolation and same-tenant regression; update runbook
   and acceptance evidence. Never describe local fixtures as live Teams tests.

For each live test capture time, deployed commit, redacted correlation/activity
IDs, observed result and relevant telemetry. Test malformed/absent bearer,
wrong audience/channel, denied/missing tenant/user, policy changes while jobs
are queued, concurrent follow-ups/reset, duplicate delivery, timeout, poison
queue, app uninstall and final-message retry independently.

## Validation recorded in this assessment

| Check | Actual result |
| --- | --- |
| Git baseline / feature isolation | Clean initial tree; branch created from fetched main |
| Tenant B account context | Matched expected tenant and subscription |
| Provider / proposed resource group | Microsoft.App registered; East US 2 advertised; proposed RG absent |
| `terraform -chdir=iac fmt -check -recursive` | Passed |
| `terraform -chdir=iac init -backend=false -input=false -lockfile=readonly` | Passed after network-enabled retry; no backend initialized |
| `terraform -chdir=iac validate` | Passed after retry with provider subprocess access |
| `DOTNET_ROLL_FORWARD=Major dotnet build app/SreAgentTeamsBridge.csproj --no-restore` | Passed, zero errors; two NU1900 warnings fetching generated WorkerExtensions vulnerability metadata |
| Automated behavior tests | Not run; repository has no tracked test project |
| Terraform plan / cost review / apply | Not run; architecture and isolated deployment configuration pending |
| Cross-tenant SDK/federation integration | Not executed |

Initial init failed because sandbox DNS could not reach the Terraform registry;
initial validation failed during provider subprocess handshake. Both succeeded
with scoped execution outside that restriction. Build success does not constitute
a completed dependency vulnerability review.

## Live acceptance register

Every live acceptance criterion remains **not run**. Context/provider inspection
is not deployment, package review is not installation, and a baseline build is
not a same-tenant regression test.

| ID | Required test | Status / dependency |
| --- | --- | --- |
| CT-01 | Tenant B Azure deployment | Not run; approved plan/cost required |
| CT-02 | Teams ZIP generation and validation | Not run; PoC packaging pending |
| CT-03 | Tenant A installation | Not run; manual Teams operation required |
| CT-04 | Authenticated incoming activity | Not run; live installation required |
| CT-05 | Tenant A identification | Not run |
| CT-06 | Basic response | Not run |
| CT-07 | Proactive response | Not run; separate outbound proof required |
| CT-08 | SRE investigation | Not run; CT-04 through CT-07 first |
| CT-09 | Progress updates | Not run |
| CT-10 | Final findings | Not run |
| CT-11 | Follow-up context | Not run |
| CT-12 | `/start` reset | Not run |
| CT-13 | Authorization rejection | Not run; local and live evidence separate |
| CT-14 | Application Insights correlation | Not run |
| CT-15 | Actual Tenant A dependencies/approvals | Not run; documented expectations above need live confirmation |
| CT-16 | Existing same-tenant regression | Not run; baseline build only |

[registration]: https://learn.microsoft.com/en-us/microsoftteams/platform/agents-in-teams/choose-agent-registration-type
[tenancy]: https://learn.microsoft.com/en-us/microsoftteams/platform/agents-in-teams/agent-tenancy
[bot-create]: https://learn.microsoft.com/en-us/azure/bot-service/abs-quickstart
[agents-auth]: https://learn.microsoft.com/en-us/microsoft-365/agents-sdk/configure-authentication-msal
[federation]: https://learn.microsoft.com/en-us/entra/workload-id/workload-identity-federation-config-app-trust-managed-identity
[lifecycle]: https://learn.microsoft.com/en-us/azure/bot-service/what-is-new
[migration]: https://learn.microsoft.com/en-us/microsoft-365/agents-sdk/bf-migration-dotnet
[connector-auth]: https://learn.microsoft.com/en-us/azure/bot-service/rest-api/bot-framework-rest-connector-authentication
[permissions]: https://learn.microsoft.com/en-us/microsoftteams/app-permissions
[sso]: https://learn.microsoft.com/en-us/microsoftteams/platform/bots/how-to/authentication/auth-aad-sso-bots
[proactive]: https://learn.microsoft.com/en-us/microsoftteams/platform/concepts/bots/bot-conversations/bots-conv-proactive
[governance]: https://learn.microsoft.com/en-us/microsoftteams/teams-custom-app-policies-and-settings
[upload]: https://learn.microsoft.com/en-us/microsoftteams/platform/concepts/deploy-and-publish/apps-upload
[manifest]: https://learn.microsoft.com/en-us/microsoftteams/platform/resources/schema/manifest-schema
[regions]: https://learn.microsoft.com/en-us/azure/sre-agent/supported-regions
[billing]: https://learn.microsoft.com/en-us/azure/sre-agent/billing
