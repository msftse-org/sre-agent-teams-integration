locals {
  # Deterministic, globally-unique suffix derived from the resource group ID so
  # the storage account / function app / bot names don't collide across tenants.
  suffix = substr(sha1(var.resource_group_id), 0, 6)

  storage_account_name = substr("st${var.name_prefix}${local.suffix}", 0, 24)
  function_app_name    = "func-${var.name_prefix}-teams-${local.suffix}"
  bot_name             = "bot-${var.name_prefix}-teams-${local.suffix}"
  plan_name            = "plan-${var.name_prefix}-teams"
  func_identity_name   = "id-${var.name_prefix}-teams-func"
  thread_map_table     = "threadmap"
  cross_tenant         = var.deployment_mode == "cross_tenant"
  bot_app_id           = local.cross_tenant ? var.bot_application_id : azurerm_user_assigned_identity.func.client_id

  messaging_endpoint = "https://${azurerm_function_app_flex_consumption.func.default_hostname}/api/messages"
}

# ---------------------------------------------------------------------------
# Bridge identity — a user-assigned managed identity that serves BOTH as the
# Azure Bot Service identity (microsoft_app_type = UserAssignedMSI, so no Entra
# app registration / client secret is required) and as the credential the
# Function uses to call the SRE Agent data plane. This avoids creating directory
# app credentials, which is governed/blocked for non-admins in this tenant.
# ---------------------------------------------------------------------------
resource "azurerm_user_assigned_identity" "func" {
  name                = local.func_identity_name
  resource_group_name = var.resource_group_name
  location            = var.location
  tags                = var.tags
}

# ---------------------------------------------------------------------------
# Storage — Function App runtime + Durable Functions state + a Table that maps
# Teams conversation threads to SRE Agent investigation threads.
# ---------------------------------------------------------------------------
resource "azurerm_storage_account" "func" {
  name                            = local.storage_account_name
  resource_group_name             = var.resource_group_name
  location                        = var.location
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  allow_nested_items_to_be_public = false
  shared_access_key_enabled       = !local.cross_tenant
  https_traffic_only_enabled      = true
  # Governance requires Disabled until the enforced perimeter association is
  # present; the storage_network module then sets SecuredByPerimeter explicitly.
  public_network_access_enabled   = !var.storage_perimeter_enabled
  tags                            = var.tags
}

resource "azurerm_storage_container" "deploy" {
  name                  = "deployment"
  storage_account_id    = azurerm_storage_account.func.id
  container_access_type = "private"
}

module "storage_network" {
  source              = "../storage_network"
  count               = var.storage_perimeter_enabled ? 1 : 0
  name_prefix         = var.name_prefix
  resource_group_name = var.resource_group_name
  location            = var.location
  tags                = var.tags
  subscription_id     = var.subscription_id
  storage_account_id  = azurerm_storage_account.func.id
}

resource "azurerm_storage_table" "threadmap" {
  count              = local.cross_tenant ? 0 : 1
  name               = local.thread_map_table
  storage_account_id = azurerm_storage_account.func.id
}

# AzureRM's table resource still uses data-plane ACL operations requiring shared
# keys. Use ARM for the keyless PoC instead of enabling keys or broadening the
# deployer's storage data permissions.
resource "azapi_resource" "threadmap" {
  count     = local.cross_tenant ? 1 : 0
  type      = "Microsoft.Storage/storageAccounts/tableServices/tables@2025-06-01"
  name      = local.thread_map_table
  parent_id = "${azurerm_storage_account.func.id}/tableServices/default"
  body      = { properties = {} }
}

moved {
  from = azurerm_storage_table.threadmap
  to   = azurerm_storage_table.threadmap[0]
}

# ---------------------------------------------------------------------------
# Flex Consumption plan + Function App (Bot Framework message handler +
# Durable Functions orchestrator).
# ---------------------------------------------------------------------------
resource "azurerm_service_plan" "func" {
  name                = local.plan_name
  resource_group_name = var.resource_group_name
  location            = var.location
  os_type             = "Linux"
  sku_name            = "FC1"
  tags                = var.tags
}

resource "azurerm_function_app_flex_consumption" "func" {
  name                = local.function_app_name
  resource_group_name = var.resource_group_name
  location            = var.location
  service_plan_id     = azurerm_service_plan.func.id
  https_only          = true
  webdeploy_publish_basic_authentication_enabled = false

  storage_container_type            = "blobContainer"
  storage_container_endpoint        = "${azurerm_storage_account.func.primary_blob_endpoint}${azurerm_storage_container.deploy.name}"
  storage_authentication_type       = local.cross_tenant ? "UserAssignedIdentity" : "StorageAccountConnectionString"
  storage_access_key                = local.cross_tenant ? null : azurerm_storage_account.func.primary_access_key
  storage_user_assigned_identity_id = local.cross_tenant ? azurerm_user_assigned_identity.func.id : null

  runtime_name           = "dotnet-isolated"
  runtime_version        = var.functions_runtime_version
  instance_memory_in_mb  = var.function_instance_memory_mb
  maximum_instance_count = var.function_max_instance_count

  identity {
    type         = "SystemAssigned, UserAssigned"
    identity_ids = local.cross_tenant ? [azurerm_user_assigned_identity.func.id, var.bot_mi_resource_id] : [azurerm_user_assigned_identity.func.id]
  }

  site_config {
    application_insights_connection_string = var.application_insights_connection_string
  }

  app_settings = merge(local.cross_tenant ? {} : {
    # Durable Functions + WebJobs state for same-tenant connection-string mode.
    AzureWebJobsStorage = azurerm_storage_account.func.primary_connection_string
  }, {

    # Bot Framework authentication via user-assigned managed identity.
    MicrosoftAppType     = local.cross_tenant ? "SingleTenant" : "UserAssignedMSI"
    MicrosoftAppId       = local.bot_app_id
    MicrosoftAppTenantId = var.tenant_id

    # Teams <-> SRE thread mapping table.
    THREAD_MAP_TABLE                      = local.thread_map_table
    BRIDGE_DEPLOYMENT_MODE                = var.deployment_mode
    BRIDGE_BACKEND                        = var.backend_mode
    TEAMS_ALLOWED_TENANT_IDS              = join(",", sort(tolist(var.allowed_tenant_ids)))
    TEAMS_ALLOWED_USERS                   = join(",", sort(var.allowed_users))
    "Logging__LogLevel__Microsoft.Agents" = "Warning"
    }, local.cross_tenant ? {
    BOT_FEDERATED_MI_CLIENT_ID           = var.bot_mi_client_id
    BRIDGE_STORAGE_MI_CLIENT_ID          = azurerm_user_assigned_identity.func.client_id
    AzureWebJobsStorage__blobServiceUri  = azurerm_storage_account.func.primary_blob_endpoint
    AzureWebJobsStorage__queueServiceUri = azurerm_storage_account.func.primary_queue_endpoint
    AzureWebJobsStorage__tableServiceUri = azurerm_storage_account.func.primary_table_endpoint
    AzureWebJobsStorage__credential      = "managedidentity"
    AzureWebJobsStorage__clientId        = azurerm_user_assigned_identity.func.client_id
    } : {}, var.backend_mode == "sre" ? {
    SRE_AGENT_ENDPOINT     = var.sre_agent_endpoint
    SRE_AGENT_RESOURCE_ID  = var.sre_agent_id
    SRE_AGENT_MI_CLIENT_ID = azurerm_user_assigned_identity.func.client_id
  } : {})

  # Deployment storage must be accessible before the host is provisioned.
  depends_on = [azurerm_role_assignment.func_blob, azurerm_role_assignment.func_queue, module.storage_network]

  tags = var.tags

  lifecycle {
    # Flex Consumption does not return AzureWebJobsStorage in the app-settings
    # read-back, which otherwise causes a perpetual diff. The value is set on
    # create and used by the queue worker; ignore subsequent drift on it. Azure
    # also maintains the Application Insights hidden-link tag after deployment.
    ignore_changes = [
      app_settings["AzureWebJobsStorage"],
      tags["hidden-link: /app-insights-resource-id"],
    ]
  }
}

# ---------------------------------------------------------------------------
# Azure Bot Service (channel registration) + Microsoft Teams channel. The bot's
# messaging endpoint points at the Function App's /api/messages handler.
# ---------------------------------------------------------------------------
resource "azurerm_bot_service_azure_bot" "bot" {
  name                    = local.bot_name
  display_name            = var.bot_display_name
  resource_group_name     = var.resource_group_name
  location                = "global"
  microsoft_app_id        = local.bot_app_id
  microsoft_app_type      = local.cross_tenant ? "SingleTenant" : "UserAssignedMSI"
  microsoft_app_msi_id    = local.cross_tenant ? null : azurerm_user_assigned_identity.func.id
  microsoft_app_tenant_id = var.tenant_id
  sku                     = var.bot_sku
  endpoint                = local.messaging_endpoint
  tags                    = var.tags
}

resource "azurerm_bot_channel_ms_teams" "teams" {
  bot_name            = azurerm_bot_service_azure_bot.bot.name
  location            = azurerm_bot_service_azure_bot.bot.location
  resource_group_name = var.resource_group_name
}

# ---------------------------------------------------------------------------
# RBAC — the bridge's identity may invoke the SRE Agent (chat / start threads)
# and read/write its own storage (Durable state + thread map).
# ---------------------------------------------------------------------------
resource "azurerm_role_assignment" "func_sre_user" {
  count                = var.backend_mode == "sre" ? 1 : 0
  scope                = var.sre_agent_id
  role_definition_name = "SRE Agent Standard User"
  principal_id         = azurerm_user_assigned_identity.func.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "func_table" {
  scope                = azurerm_storage_account.func.id
  role_definition_name = "Storage Table Data Contributor"
  principal_id         = azurerm_user_assigned_identity.func.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "func_blob" {
  scope                = azurerm_storage_account.func.id
  role_definition_name = local.cross_tenant ? "Storage Blob Data Owner" : "Storage Blob Data Contributor"
  principal_id         = azurerm_user_assigned_identity.func.principal_id
  principal_type       = "ServicePrincipal"
}

moved {
  from = azurerm_role_assignment.func_sre_user
  to   = azurerm_role_assignment.func_sre_user[0]
}

resource "azurerm_role_assignment" "func_queue" {
  count                = local.cross_tenant ? 1 : 0
  scope                = azurerm_storage_account.func.id
  role_definition_name = "Storage Queue Data Contributor"
  principal_id         = azurerm_user_assigned_identity.func.principal_id
  principal_type       = "ServicePrincipal"
}
