# Internal Changelog

Append-only internal history of implementation and infrastructure changes, newest entry first.

### 2026-07-21 — Bring-your-own SRE and monitoring documentation

- Documented reuse of an existing Azure SRE Agent, including endpoint discovery and preservation of its externally managed identity and diagnostic RBAC.
- Documented reuse of an existing Application Insights component or an existing Log Analytics workspace backing a newly created component.
- Added the BYO Terraform variables, supported combinations, ownership boundaries, and lifecycle warning to `AGENT.md` and `README.md`.

### 2026-07-21 — Teams identity and end-to-end alert validation

- Added robust Teams mention/command normalization and authenticated conversation-member lookup when incoming activities omit the sender's Entra object ID.
- Corrected direct-user authorization to use the Entra object ID returned for the Teams account rather than assuming it matches the active Azure CLI account.
- Rebuilt and validated Teams package `1.0.5` so both manifest `id` and `botId` use the deployed bot application ID.
- Validated destination persistence, Action Group delivery, Function ingress, Sev2 queueing, SRE investigation, RCA delivery, Resolved notification, and suppression of a second investigation.
- Confirmed 13 xUnit tests pass and the deployed Function health endpoint reports `ready`.

### 2026-07-21 — Distribution-list alert authorization

- Added transitive Entra group and distribution-list membership authorization for `/subscribe-alerts` and `/unsubscribe-alerts`.
- Added conditional managed-identity Graph permissions using least-privileged `User.ReadBasic.All` and `GroupMember.Read.All` application roles.
- Added fail-closed Graph handling, 20-group request batching, GUID validation, configuration samples, and focused authorization tests.

### 2026-07-21 — Dynamic subscription-wide coverage

- Added `manage_all_resource_groups` to discover current resource groups without maintaining a Terraform list.
- Changed all-RG alert routing to subscription scope so future resource groups are covered automatically.
- Assigned specialized read-only investigation roles at subscription scope in all-RG mode while retaining explicit per-RG mode.

### 2026-07-20 — Alert-driven SRE investigations

- Added Function-key-protected Azure Monitor common-schema ingestion with Sev0–Sev2 filtering, lifecycle deduplication, and Fired/Resolved handling.
- Added alert incident, Teams destination, SRE thread, 30-day retention, and distributed three-slot concurrency state in Table Storage.
- Added `/subscribe-alerts` and `/unsubscribe-alerts` authorization, proactive alert/progress/RCA delivery, Terraform Action Group and scoped alert processing rule resources, and Teams package `1.0.5` commands.
- Added xUnit coverage for alert parsing, retry deduplication, severity filtering, Fired queueing, and Resolved notifications.
- Updated the editable draw.io architecture and rendered README preview with the Azure Monitor alert path.

### 2026-07-20 — README architecture diagram

- Replaced the README Mermaid architecture block with the rendered draw.io architecture and linked it to the editable source.
- Corrected stale Durable Functions labels in the diagram to describe the deployed Storage Queue worker.

### 2026-07-20 — Teams rail icon

- Replaced the colored left-rail asset with a transparent white shield/status line icon that follows Teams outline-icon conventions.
- Bumped the Teams app package to `1.0.4` so clients can install the updated rail icon.

### 2026-07-20 — Bot display name

- Set the Azure Bot Service and Teams app display name to `SRE-Agent-Bot` while retaining the stable Azure resource name.
- Wired `bot_display_name` into the AzureRM Bot resource so future Terraform applies preserve the user-visible name.
- Bumped the Teams app package to `1.0.3` so clients can install the renamed metadata as an update.

### 2026-07-20 — Teams bridge, conversation memory, and resilient progress reporting

- Provisioned the Azure SRE Agent, managed identities, monitoring, subscription-wide Reader assignment, Azure Bot Service Teams channel, Flex Consumption Function App, and bridge storage with Terraform.
- Added the .NET 8 isolated Bot Framework bridge with queued investigations, proactive replies, persistent Teams-to-SRE thread mapping, and `/start` context reset.
- Added stable SRE polling, automatic continuation past progress-only responses, a 10-minute investigation timeout, and 24,000-character Teams response truncation.
- Changed completion detection to wait for the SRE messages envelope to become `Idle`; message-level `isComplete` is not sufficient because progress and reasoning events also use it.
- Added best-effort progress and tool-event streaming while isolating parser and proactive-message failures from final investigation delivery.
- Suppressed internal reasoning, normalized smart apostrophes in progress detection, preferred concise tool descriptions, and prevented successful tool calls from being reported as warnings.
- Added explicit AKS kubectl authorization warnings for cancelled executions with forbidden kubeconfig output and required delegated scopes, with warning deduplication and final-response aggregation.
- Added the Teams manifest for personal, team, and group-chat scopes with branded icons and `/start` command metadata.