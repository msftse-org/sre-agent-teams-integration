# Milestone 2: authenticated echo and queued proactive replies


Status: **deployed and live-tested in Tenant B**. The original messaging plan
and the Azure SRE Agent integration are applied; no Tenant A Azure resources
were changed.

## Azure SRE Agent integration

The bridge supports `cross_tenant + sre` while preserving echo mode as the
fallback. The SRE Agent uses `Review` action mode and `Low` access level. Its
managed identity has read-only roles on the PoC resource group; the Function
identity has only the SRE Agent Standard User role. The approved test user has
SRE Agent Reader and Standard User roles scoped to this agent.

Each Teams request creates one durable job and reuses the mapped SRE thread.
`/start` resets the thread. `stop`, `/stop`, and `stop investigation` create a
durable cancellation marker checked before work and between progress polls.
Invalid or revoked jobs are dropped instead of retried indefinitely.

Live Teams testing confirmed queueing, SRE progress, and proactive findings.
The agent reported a limited `Microsoft.Web/sites/publishxml/action` diagnostic
permission; the deployment keeps the read-only posture instead of granting a
broad write-capable role.

## Deployment recovery awaiting review

The initial apply encountered two independent blockers:

- The new Entra application has no owner. Service principal and federated
  credential creation returned 403. A narrowly scoped attempt to add the
  deploying user as owner also returned 403. After the user activated their Entra administrator role, the scoped owner-add
  retry succeeded and a fresh Graph owner query verified ownership. Remaining
  SP/FIC provisioning has not yet been retried.
- Tenant governance modifies new storage accounts to disable public networking.
  The account remains disabled. The policy explicitly permits
  `SecuredByPerimeter`; no exemption or bypass tag has been requested.

The proposed recovery adds an **Enforced Network Security Perimeter** around
only the PoC storage account. Its inbound rule admits managed identities from
only the Tenant B subscription; storage data RBAC still restricts access to the
Function storage identity. It sets the final storage network mode to
`SecuredByPerimeter` after enforcement is established. The AzureRM boolean
reconciliation appears as an update in the plan; governance retains Disabled
until the explicit secured-mode update. The Function waits for this dependency.
See [Storage perimeter support](https://learn.microsoft.com/en-us/azure/storage/common/storage-network-security-perimeter).

Cross-tenant table creation now uses the ARM table resource through AzAPI,
avoiding the AzureRM table implementation's data-plane/shared-key ACL operation.
The existing same-tenant table resource is retained with a moved address.
Application and service principal owners are now explicit in configuration.

The saved proposed recovery contains **11 creates, 2 updates, no deletes**,
including five perimeter configuration resources. It has **not been applied**.
The original approval covered the initial plan; revised networking needs review.
Microsoft's [pricing clarification](https://learn.microsoft.com/en-in/answers/questions/5644683/how-much-does-it-cost-azure-network-security-perim)
states no separate perimeter charge. The $5–10/month allowance remains the
planning estimate, subject to actual storage, telemetry and execution usage.

All three mocked Terraform tests pass, including enforced perimeter, subscription
scope and secured-mode assertions. The .NET 10 publish artifact is built. The
actual-ID personal-scope Teams ZIP passes the official 1.22 schema and archive
checks; it is not ready for live use until backend provisioning and publishing
finish. Live authenticated and proactive delivery remain unverified.

## What is implemented

The bridge uses Microsoft 365 Agents SDK 1.10.90. It still runs as isolated Azure
Functions and uses the existing Storage Queue and proactive conversation flow.
No Foundry, Agent Framework, orchestration, Graph, SharePoint or new AI backend
has been introduced.

`deployment_mode = "cross_tenant"` and `backend_mode = "echo"` select:

- An Azure Bot **SingleTenant resource**, backed by a Tenant B Entra application
  with `AzureADMultipleOrgs` audience and a home service principal.
- A dedicated Bot UAMI trusted through an application federated credential. The
  SDK exchanges its assertion using the Tenant B authority. There is no password.
- A separate Function storage UAMI, with Blob Data Owner, Queue Data Contributor
  and Table Data Contributor roles scoped to this new account. Bot UAMI has no
  storage or SRE role. Both identities share the Function host trust boundary.
- Managed-identity host, deployment, queue and table connections; shared storage
  key authentication is disabled. Public HTTPS ingress is required for Bot
  delivery; the proposed recovery restricts storage through an enforced perimeter.
- No SRE Agent, agent workload identity, SRE RBAC, existing-agent lookup or SRE
  configuration. An echo request does not construct the SRE client or thread map.

The initial PoC uses .NET 10 on Flex Consumption. A .NET 8 artifact and the
existing same-tenant runtime default are retained for compatibility. New
cross-tenant plans require 10.0 because .NET 8's published Functions support end
is November 10, 2026. See [Functions runtime versions][runtime]. Publish the
artifact matching the configured runtime.

The deployed trust boundary and message flow are shown below. Select an image
to open the full-resolution diagram.

[![Cross-tenant Teams SRE Agent architecture](architecture/cross-tenant-architecture.png)](architecture/cross-tenant-architecture.png)

The same runtime components without the Tenant A/Tenant B federation boundary:

[![Single-tenant Teams SRE Agent architecture](architecture/single-tenant-architecture.png)](architecture/single-tenant-architecture.png)

```mermaid
sequenceDiagram
    participant T as Tenant A Teams
    participant B as Tenant B Bot Service
    participant F as Messages Function
    participant Q as Storage Queue
    participant W as Queue worker
    participant R as Delivery receipts Table
    T->>B: personal chat message
    B->>F: Connector-signed activity
    F->>F: JWT then channel, tenant, user and destination checks
    F->>Q: await durable enqueue
    F->>B: Echo + correlation reference
    B->>T: immediate reply
    F-->>B: HTTP 200 after processing
    Q->>W: versioned echo job
    W->>W: recheck authorization
    W->>R: acquire conditional delivery lease
    W->>B: authenticated proactive echo
    B->>T: queued reply + same reference
    W->>R: mark delivered
```

Functions does not automatically run ordinary ASP.NET authorization middleware.
`MessagesFunction` explicitly invokes the real JWT bearer handler before parsing
or processing an activity. Validation requires the configured app audience,
Microsoft Bot Connector issuer, RS256 signature, expiration/lifetime and a
Teams-endorsed signing key from HTTPS OpenID metadata. It then binds the activity
service URL to the validated token and restricts the channel to `msteams`.
No anonymous test switch exists in production code. The adapter uses the SDK's
awaited core pipeline rather than its default in-memory HTTP background queue.
See [SDK migration guidance][migration] and [Connector authentication][connector].

Only personal conversations from configured tenants/users are accepted in
cross-tenant mode. Sender object ID must be present; display names and fallback
IDs are never used for authorization. Missing or conflicting tenant data fails
closed. Queue jobs carry tenant, sender, bot, activity, conversation reference,
operation, schema version and deterministic correlation ID. These are rechecked
before backend work and before proactive delivery. The worker only routes to
captured public-cloud Teams service hosts; it never sends credentials to an
arbitrary URL. Activity identity is service-authenticated Teams context, not a
separately authenticated delegated user access token.

## Configure the isolated PoC

The supplied local test-environment file is `iac/cross-tenant.local.tfvars` and is
ignored by Git. A portable [sanitized example](../iac/cross-tenant.tfvars.example)
is committed. Subscription/tenant/user IDs, saved plans, state and plan JSON must
remain local. Nothing is configured to deploy infrastructure into Tenant A.

New environments can start with:

```bash
cp iac/cross-tenant.tfvars.example iac/cross-tenant.local.tfvars
```

Edit subscription and both identity tenant settings to Tenant B. Set
`allowed_teams_tenant_ids` to Tenant A. Configure named test users like this:

```hcl
allowed_teams_users = {
  "<tenant-a-guid>" = ["<test-user-object-guid>"]
}
```

These values are Entra **user object IDs** in Tenant A, not app IDs or tenant IDs.
Find them in Entra admin center → Users → select the test user → Object ID.
The private local configuration now allows one explicitly supplied Tenant A test
user. User IDs are not committed. The updated allowlist must appear in a successful
refreshed plan before approval; an empty map still denies all cross-tenant users.
No Teams user needs Azure RBAC in B.

Tenant B deployment requires Azure resource and role-assignment administration
and permission to create/manage the Entra application, its home service principal
and federated credential. No Graph permissions are requested for the Bot itself.
Tenant A needs custom app installation allowed for the test users, or an admin
review/upload. SSO and delegated consent are not added. Actual Tenant A enterprise
app/consent behavior and corporate policy requirements remain live-test items.

## Plan and approval boundary

From the repository root, run the review-only script:

```bash
scripts/plan-cross-tenant.sh
```

It prints `az account show`, initializes a separate Terraform data directory and
local backend, validates, saves a plan and JSON, and checks for unexpected changes.
It contains **no apply or publishing command**. The providers use explicit Tenant
B/subscription settings and disable automatic resource-provider registration for
this mode. The current workspace/subscription context was checked against the
supplied test environment.

| Local artifact | Purpose |
| --- | --- |
| `iac/cross-tenant.local.tfvars` | Private PoC inputs |
| `iac/.poc/terraform/` | Separate Terraform initialization/backend metadata |
| `iac/.poc/messaging.tfstate` | Separate state path, empty/uncreated until apply |
| `iac/.poc/messaging.tfplan` | Saved plan for approval |
| `iac/.poc/messaging-plan.txt` | Human-readable review |
| `iac/.poc/messaging-plan.json` | Machine review; may contain sensitive values |
| `iac/.poc/plan-ready.json` | Successful-refresh marker and SHA-256 of the exact reviewed plan |

The refreshed plan was successfully generated and reviewed on **2026-12-31**:
**18 creates, 0 updates, 0 deletes**. It includes the private allowlist for one
Tenant A test user. Targeted Graph-scoped sign-in resolved the authentication
blocker; see [the error journal](../ERRORS.md) for the verified resolution.
That original plan was approved and partially applied. Its readiness marker has
been removed; use the separately saved recovery review for the remaining work.
The script only replaces final artifacts after a successful reviewed refresh.
Without a matching readiness marker, treat an older snapshot as stale.

The reviewed inventory is:

| Inventory | Count |
| --- | ---: |
| Resource group | 1 |
| Bot Service + Teams channel | 2 |
| Flex plan + Function App (.NET 10, HTTPS only, 2 GB instances) | 2 |
| Storage account + private deployment container + thread map table | 3 |
| Function/storage and Bot federation UAMIs | 2 |
| Account-scoped storage role assignments | 3 |
| Entra application + home service principal + federated credential | 3 |
| Application Insights + Log Analytics | 2 |
| **Total** | **18** |

The application/host also creates `sre-investigations`, its poison queue as needed,
and the `deliveryreceipts` table at runtime. These storage data objects are not
additional billable service instances or Terraform-managed resources. The bot
application output waits for its home service principal and federation credential
before dependent provisioning.

This is a plan, not proof of provisioning permissions, capacity, identity token
exchange, storage RBAC propagation, or Azure host startup. No existing resource
state was loaded into this PoC. Do not switch a deployed SRE environment to echo:
that could remove managed SRE resources from its configuration. Use only the
isolated state. Do not apply a different/new plan under an old approval.

After explicit approval, the exact saved plan can be applied with its separate
initialization directory. Application publishing is also a deployment operation
and remains pending until recovery completes. The artifact was built with:

```bash
dotnet publish app/SreAgentTeamsBridge.csproj --framework net10.0 \
  --output app/publish/cross-tenant
```

After approval and successful provisioning, publish from that output directory
with `func azure functionapp publish <poc-function-app> --dotnet-isolated --no-build`.
Do not run that command before approval. Using a prebuilt directory avoids
ambiguous builds of the multitargeted project.

## Cost review

Estimate finalized: 2026-12-31 (rates retrieved during December 30–31). East US 2, USD public pay-as-you-go retail prices;
actual subscription offer, tax and discounts can differ. Public API responses
are saved under local `iac/.poc/*-rates.json`. See the [Retail Prices API][retail],
[Functions pricing][functions-price] and [Bot pricing][bot-price].

Planning assumptions: **10,000 user messages/month**, two Function executions per
message, **one second per execution at 2 GB**, 0.5 GB/month of logs, up to 1 GB of
stored data and light storage transactions. Free grants are excluded from the
calculation so other workloads consuming them do not invalidate it.

| Cost driver | Retail basis / estimate |
| --- | --- |
| Functions execution time | 40,000 GB-s × $0.000026 = **$1.04/month** |
| Functions executions | 20,000 × $0.40/million = **$0.008/month** |
| Log Analytics ingestion | 0.5 GB × $2.76 = **$1.38/month** |
| Storage capacity and light operations | Budget **under $1/month** for these assumptions |
| Bot F0 / Teams standard channel | **$0 messaging charge**; hosting above is separate |
| Managed identities, app/SP/FIC, RG, RBAC | No separately metered compute instance |
| SRE Agent | **$0: not deployed by this milestone** |

Expected light-test total is approximately **$3–5/month**. A **$5–10/month planning
allowance** provides some room for retries, startup work and extra logs. This is
not a spending cap: duration, volume, storage polling, data transfer and telemetry
can increase costs. Eligible unused Functions/free ingestion allowances can reduce
charges. The Function maximum of 40 instances is a scale limit, not 40 reserved
instances; no Always Ready capacity is configured.

The PoC workspace has a **1 GB/day ingestion cap**, 30-day retention, and no
`SecurityControl=Ignore` exception. At sustained cap-level ingestion, logs alone
would be about $82.80 per 30-day month at the above rate. Daily caps can overshoot
and do not cap Function, storage or total subscription spend. Monitor actual
usage after deployment; the estimate does not approve SRE Agent's later fixed or
active charges. SRE integration will require a separate plan and cost review.

## Teams ZIP generation after deployment

Read the deployed bot app ID using the **PoC** Terraform data directory, then:

```bash
export TF_DATA_DIR="$PWD/iac/.poc/terraform"
BOT_APP_ID="$(terraform -chdir=iac output -raw bot_app_id)"
python3 scripts/build-teams-package.py --cross-tenant \
  --bot-app-id "$BOT_APP_ID" --output teams-app/sre-cross-tenant-poc.zip
unzip -t teams-app/sre-cross-tenant-poc.zip
unzip -Z1 teams-app/sre-cross-tenant-poc.zip
```

The ZIP contains exactly `manifest.json`, `color.png`, `outline.png`. The bot ID
is the **application client ID**, not either UAMI ID. The PoC has a distinct,
stable Teams app GUID derived from the bot ID, display name, version `2.0.0`, and
personal-only scopes. `--app-id` and `--version` can override packaging identity
and version. No additional manifest permissions are requested. Without
`--cross-tenant`, the script preserves the original manifest behavior and scopes.
Existing sed/zip generation remains valid for the default same-tenant package.
No Developer Portal dependency is introduced.

Manually upload the ZIP in Tenant A Teams → Apps → Manage your apps → Upload an
app → Upload a custom app. If blocked, ask the Teams administrator to review the
package and policy; do not change tenant-wide policy automatically.

Send `hello`. Expected observations (not yet live-tested): immediate `Echo: hello`
and a later `Queued echo: hello` with the same reference. `/start` is simply text
in echo mode. No investigation is invoked. Validate incoming activity auth and
proactive delivery independently. Then test an unlisted user and verify that no
job or reply is produced.

## Local validation and remaining live tests

| Check executed | Result |
| --- | --- |
| .NET 8 and .NET 10 messaging tests | 31 passed for each target; 62 executions |
| Real JWT handler with synthetic signing metadata | Invalid/missing/expired token, audience, issuer, signature, channel endorsement and service URL rejected |
| Application authorization tests | Wrong/missing/conflicting tenant, missing/unlisted user, wrong bot/channel/group/URL rejected |
| SDK pipeline with fake Connector | Immediate reply, versioned queue round-trip and proactive reply preserve destination/context |
| Worker failure tests | Revoked authorization rejected; failed send not recorded as complete; completed replay suppressed |
| Actual local Azurite operations | Queue encoding round-trip, receipt lease/completion and isolated Table mapping passed |
| Same-tenant local regressions | Existing MI connection resolves; SRE mode still queues investigations; user/tenant mapping separation works |
| Local Functions Core Tools | Host starts; health returns 200; absent and malformed bearer return 401 |
| Terraform formatting/init/validate | Passed |
| Mocked Terraform mode tests | 2 passed; default same-tenant SRE retained, cross-tenant echo omits SRE |
| Actual Tenant B Terraform plan | Original approved apply partial; proposed recovery 11 creates, 2 updates, no deletes or SRE; networking review pending |
| Python package/plan safety tests | 7 passed; includes failed/successful refresh artifact handling |
| Both package modes with synthetic bot IDs | Exact three-file ZIP; official Teams 1.22 schema passed |
| Final NuGet vulnerability query | No reported vulnerable packages from configured source after fixed-version overrides |

These are code, simulation, emulator and planning checks. They do **not** pass
CT-01 through CT-16 as live acceptance tests. Specifically, Tenant A installation,
actual Microsoft-signed activity delivery, Azure UAMI federation and storage
access, outbound Connector authorization, Teams visibility, and App Insights live
correlation remain unexecuted. CT-02 has synthetic package evidence only. SRE
acceptance criteria are deferred until live basic messaging passes.

Reproduce local checks with:

```bash
# Pure local tests: emulator tests are explicitly skipped unless enabled.
DOTNET_ROLL_FORWARD=Major dotnet test tests/SreAgentTeamsBridge.Tests

# With an isolated local Azurite emulator listening on default ports:
RUN_AZURITE_TESTS=1 DOTNET_ROLL_FORWARD=Major \
  dotnet test tests/SreAgentTeamsBridge.Tests

terraform -chdir=iac test
python3 -m unittest discover -s tests -p 'test_*.py'
```

Azurite tests clear their local `sre-investigations` queue. Use a disposable
emulator, never a production connection string. Synthetic-token tests override
metadata only in the test service container; no test key or bypass is deployed.
Patched `System.Text.Json` and `Microsoft.Bcl.Cryptography` 10.0.16 override
vulnerable transitive minima. See [Microsoft advisory 1][advisory1] and
[Microsoft advisory 2][advisory2]. Package auditing is not a full security review
of the installed SDK/runtime or deployment environment.

## Same-tenant upgrade and known limits

- Defaults remain `same_tenant` / `sre` / Bot `UserAssignedMSI`, with the existing
  shared-key storage path. The same-tenant application settings are translated
  into Agents SDK `UserManagedIdentity` configuration. `MicrosoftAppType` remains
  useful registration metadata; the new SDK does not consume it as old auth setup.
- Existing SRE polling, progress, results, follow-ups and `/start` remain. No
  existing deployment was upgraded or live-regression-tested. To publish an
  existing .NET 8 deployment, explicitly build `--framework net8.0` and publish
  its output directory with `--no-build`; prefer a supported runtime upgrade when
  the owner schedules it.
- **Drain existing investigation queues before upgrading application code.**
  Legacy jobs lack explicit authorization context and are intentionally rejected.
  Review poison queues; do not replay old jobs into the new handler blindly.
- **Thread maps use a new tenant/bot/user/conversation key namespace.** Old entries
  are retained but not read. First use starts a new SRE thread; no unsafe fallback
  to formerly shared context occurs. Approved state migration can be separate work.
- Echo receipt leases suppress completed/concurrent repeats, but Connector send
  and Table completion are not atomic. A crash after send can produce a duplicate.
  A failed attempt leaves a short lease; subsequent queue retries can reclaim it.
  Receipts currently need an operator retention/cleanup policy.
- Immediate and queued replies can arrive in either order. A successful enqueue
  followed by a failed immediate reply can also cause an HTTP retry. No exactly-once
  delivery guarantee is claimed. SRE-specific replay protection and `/start`
  concurrency generations remain milestone 4 work.
- This endpoint deliberately accepts the public Bot Connector issuer and two
  public-cloud Teams service hosts. Sovereign clouds, direct agent/user tokens,
  and any future Teams issuer/routing changes require a reviewed configuration/code
  change; do not widen trust just to suppress a 401/403.
- User allowlist changes are rechecked by workers after updated configuration is
  loaded (Function configuration changes/restart), not through a live directory
  membership lookup. No user SSO, per-resource delegated authorization or Graph
  membership discovery is implemented.
- A 401 indicates service authentication failure; a 403 indicates activity or
  user/destination authorization failure. Inspect metadata/correlation and policy,
  without enabling token/prompt logging. For queue failures check managed-identity
  roles/propagation and the poison queue. For proactive 403 verify installation and
  captured tenant/user/conversation context as well as bot federation.
- No apply, application publish, Tenant A installation, push or cleanup command
  was executed. Cleanup after an approved deployment must use a separately reviewed
  Terraform destroy plan against this PoC state only; remove the Teams app manually.

[runtime]: https://learn.microsoft.com/azure/azure-functions/functions-versions
[migration]: https://learn.microsoft.com/en-us/microsoft-365/agents-sdk/bf-migration-dotnet
[connector]: https://learn.microsoft.com/en-us/azure/bot-service/rest-api/bot-framework-rest-connector-authentication
[functions-price]: https://azure.microsoft.com/en-us/pricing/details/functions/
[bot-price]: https://azure.microsoft.com/en-us/pricing/details/bot-services/
[retail]: https://learn.microsoft.com/en-us/rest/api/cost-management/retail-prices/azure-retail-prices
[advisory1]: https://github.com/advisories/GHSA-jhxf-6qff-p2jg
[advisory2]: https://github.com/advisories/GHSA-mr7c-36pq-2g89
