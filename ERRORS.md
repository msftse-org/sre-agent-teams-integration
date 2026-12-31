# Error Journal

Durable record of failed actions, errors, fixes, and prevention guidance for agents working in this repository. Newest entries appear first.

## Entries

### 2026-12-31 - Entra continuous-access challenge blocks final plan refresh

- **Status:** Resolved
- **Context:** AzureAD provider application duplicate-name check in `iac/modules/bot_identity/main.tf`; isolated PoC plan only.
- **Failed action:** `scripts/plan-cross-tenant.sh` while refreshing the final review plan.
- **Error:** HTTP 401 `InvalidAuthenticationToken`; `InteractionRequired`; `TokenCreatedWithOutdatedPolicies`.
- **Cause:** Microsoft Entra's returned error states that continuous access evaluation requires fresh interaction after policy changes. A successful earlier plan does not establish that the cached token is still usable.
- **Resolution:** The first device flow ended with `AADSTS70016` (authorization pending). After the user completed normal Tenant B sign-in, account context and direct Graph application lookups succeeded, but two provider plan attempts still returned the same policy challenge. Resource-form and scope-form CLI token requests returned different expiry metadata. A targeted `az login --tenant <tenant-b-id> --scope https://graph.microsoft.com/.default --use-device-code` completed on 2026-12-31. The subsequent provider plan succeeded with 18 creates and no updates/deletes; its private test-user inputs and matching plan-readiness digest were checked. No apply was attempted.
- **Prevention:** Reauthenticate in the intended tenant; keep provider registration disabled for review-only planning. Do not bypass corporate policy, skip an identity check to evade the challenge, or apply a stale plan. The plan helper now promotes artifacts only after a successful review.
- **Related:** `docs/cross-tenant-milestone-2.md`; private `iac/.poc/` artifacts.

### 2026-12-31 - Vulnerable transitive dependency minima in SDK migration

- **Status:** Resolved
- **Context:** Agents SDK 1.10.90 dependency graph; application project.
- **Failed action:** Final `dotnet list ... package --vulnerable --include-transitive` security verification.
- **Error:** High advisories `GHSA-jhxf-6qff-p2jg` and `GHSA-mr7c-36pq-2g89` reported for `Microsoft.Bcl.Cryptography` 10.0.2 and `System.Text.Json` 10.0.13.
- **Cause:** SDK transitive minimum versions were below Microsoft's patched package versions.
- **Resolution:** Directly pinned both packages to 10.0.16, restored and reran messaging/emulator tests for both frameworks. Final package query reported no vulnerable packages from the configured source.
- **Prevention:** Refresh vulnerability metadata and inspect the transitive graph after SDK changes; do not equate a successful build with a completed audit. Audit installed runtime/tooling separately from application packages.
- **Related:** Advisory links and package pins in the milestone 2 runbook/application project.

### 2026-12-30 - MSAL connection type must be a full type name, not assembly-qualified

- **Status:** Resolved
- **Context:** `BridgeServices` / Agents SDK `ConfigurationConnections`.
- **Failed action:** Same-tenant connection-resolution regression test.
- **Error:** `Type 'Microsoft.Agents.Authentication.Msal.MsalAuth, Microsoft.Agents.Authentication.Msal' not found in Assembly 'Microsoft.Agents.Authentication.Msal'`.
- **Cause:** The SDK loader receives assembly and type as separate fields; an assembly-qualified type string is invalid for this lookup.
- **Resolution:** Set `Assembly` to `Microsoft.Agents.Authentication.Msal` and `Type` to `Microsoft.Agents.Authentication.Msal.MsalAuth`. Both same-tenant MI and cross-tenant federated connections now resolve in tests.
- **Prevention:** Keep the connection-resolution tests; verify APIs against the pinned SDK release source.
- **Related:** `app/BridgeServices.cs`.

### 2026-12-30 - Agents schema and dependency differences surfaced during migration

- **Status:** Resolved
- **Context:** Agents SDK 1.10.90, application migration from Bot Framework.
- **Failed action:** Initial restore/build.
- **Error:** NU1605 `Azure.Identity` downgrade from required 1.21.0 to explicit 1.17.0; CS1061 because `ConversationReference.Bot` no longer exists.
- **Cause:** New SDK dependency requirements and model API names differ from the old SDK.
- **Resolution:** Aligned Azure.Identity to 1.21.0 and used `ConversationReference.Agent` (serialized under the compatible `bot` JSON property). Both target-framework builds and queue round-trip tests pass.
- **Prevention:** Inspect the pinned release schema and dependency constraints; preserve serializer-aware tests for queued references.
- **Related:** Application project and `TeamsAuthorization`/`ThreadMapStore`.

### 2026-12-30 - Sandbox network and subprocess restrictions affected validation

- **Status:** Workaround
- **Context:** Local Git, Azure CLI, Terraform providers, NuGet and loopback checks.
- **Failed action:** Initial network reads, CLI context query, provider validation and local curl checks within restricted execution.
- **Error:** DNS/connection failure, permission to write Azure CLI command logs denied, provider handshake failure, and inaccessible loopback endpoint.
- **Cause:** Execution restrictions; retries with scoped access succeeded. No evidence of an application authentication bypass or Azure resource failure.
- **Resolution:** Scoped execution enabled read-only network/CLI/provider and local-host checks. Generated WorkerExtensions NU1900 metadata warnings were cleared by a successful forced metadata restore and later audit. The direct NuGet endpoint was inaccessible; the preconfigured package feed supplied packages.
- **Prevention:** Use narrow execution approval for these checks; do not change machine-wide feeds or permissions, and never disable application JWT validation to fix an execution restriction.
- **Related:** No Azure deployment occurred.

### 2026-12-30 - Temporary Azurite telemetry produced unrelated network warnings

- **Status:** Workaround
- **Context:** Disposable local Azurite 3.35.0 emulator, outside application dependencies.
- **Failed action:** Emulator's own telemetry delivery while local storage tests were running.
- **Error:** Telemetry endpoint DNS/connectivity failures; dependency deprecation warnings and a telemetry logging warning during shutdown.
- **Cause:** Telemetry/network/tooling behavior in the temporary emulator. It was not a live Application Insights integration test.
- **Resolution:** Actual Blob/Queue/Table emulator services and all storage tests succeeded; temporary emulator and Functions hosts were stopped after verification.
- **Prevention:** Use a disposable emulator and disable its telemetry where supported. Do not describe emulator telemetry warnings as evidence of deployed Application Insights success or failure.
- **Related:** Optional Azurite tests and the unexecuted CT-14 live criterion.
