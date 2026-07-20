locals {
  # Deterministic, globally-unique suffix derived from the resource group ID so
  # the storage account / function app / bot names don't collide across tenants.
  suffix = substr(sha1(var.resource_group_id), 0, 6)

  storage_account_name    = substr("st${var.name_prefix}${local.suffix}", 0, 24)
  function_app_name       = "func-${var.name_prefix}-teams-${local.suffix}"
  bot_name                = "bot-${var.name_prefix}-teams-${local.suffix}"
  plan_name               = "plan-${var.name_prefix}-teams"
  func_identity_name      = "id-${var.name_prefix}-teams-func"
  thread_map_table        = "threadmap"
  alert_incident_table    = "alertincidents"
  alert_destination_table = "alertdestinations"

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

data "azuread_service_principal" "microsoft_graph" {
  count = length(var.alert_subscriber_aad_group_ids) > 0 ? 1 : 0

  client_id = "00000003-0000-0000-c000-000000000000"
}

resource "azuread_app_role_assignment" "func_graph_group_membership" {
  for_each = length(var.alert_subscriber_aad_group_ids) > 0 ? toset([
    "GroupMember.Read.All",
    "User.ReadBasic.All",
  ]) : toset([])

  app_role_id         = data.azuread_service_principal.microsoft_graph[0].app_role_ids[each.value]
  principal_object_id = azurerm_user_assigned_identity.func.principal_id
  resource_object_id  = data.azuread_service_principal.microsoft_graph[0].object_id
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
  tags                            = var.tags
}

resource "azurerm_storage_container" "deploy" {
  name                  = "deployment"
  storage_account_id    = azurerm_storage_account.func.id
  container_access_type = "private"
}

resource "azurerm_storage_table" "threadmap" {
  name               = local.thread_map_table
  storage_account_id = azurerm_storage_account.func.id
}

resource "azurerm_storage_table" "alertincidents" {
  name               = local.alert_incident_table
  storage_account_id = azurerm_storage_account.func.id
}

resource "azurerm_storage_table" "alertdestinations" {
  name               = local.alert_destination_table
  storage_account_id = azurerm_storage_account.func.id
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

  storage_container_type      = "blobContainer"
  storage_container_endpoint  = "${azurerm_storage_account.func.primary_blob_endpoint}${azurerm_storage_container.deploy.name}"
  storage_authentication_type = "StorageAccountConnectionString"
  storage_access_key          = azurerm_storage_account.func.primary_access_key

  runtime_name           = "dotnet-isolated"
  runtime_version        = var.functions_runtime_version
  instance_memory_in_mb  = var.function_instance_memory_mb
  maximum_instance_count = var.function_max_instance_count

  identity {
    type         = "SystemAssigned, UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.func.id]
  }

  site_config {
    application_insights_connection_string = var.application_insights_connection_string
  }

  app_settings = {
    # Durable Functions + WebJobs state.
    AzureWebJobsStorage = azurerm_storage_account.func.primary_connection_string

    # Bot Framework authentication via user-assigned managed identity.
    MicrosoftAppType     = "UserAssignedMSI"
    MicrosoftAppId       = azurerm_user_assigned_identity.func.client_id
    MicrosoftAppTenantId = var.tenant_id

    # SRE Agent data-plane target + the identity used to call it.
    SRE_AGENT_ENDPOINT     = var.sre_agent_endpoint
    SRE_AGENT_RESOURCE_ID  = var.sre_agent_id
    SRE_AGENT_MI_CLIENT_ID = azurerm_user_assigned_identity.func.client_id

    # Teams <-> SRE thread mapping table.
    THREAD_MAP_TABLE = azurerm_storage_table.threadmap.name

    ALERT_INCIDENT_TABLE                = azurerm_storage_table.alertincidents.name
    ALERT_DESTINATION_TABLE             = azurerm_storage_table.alertdestinations.name
    ALERT_SEVERITIES                    = join(",", var.alert_severities)
    ALERT_MAX_CONCURRENT_INVESTIGATIONS = tostring(var.alert_max_concurrent_investigations)
    ALERT_RETENTION_DAYS                = tostring(var.alert_retention_days)
    ALERT_CLEANUP_SCHEDULE              = "0 0 2 * * *"
    ALERT_SUBSCRIBER_AAD_OBJECT_IDS     = join(",", var.alert_subscriber_aad_object_ids)
    ALERT_SUBSCRIBER_AAD_GROUP_IDS      = join(",", var.alert_subscriber_aad_group_ids)
  }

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
  microsoft_app_id        = azurerm_user_assigned_identity.func.client_id
  microsoft_app_type      = "UserAssignedMSI"
  microsoft_app_msi_id    = azurerm_user_assigned_identity.func.id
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

data "azurerm_function_app_host_keys" "func" {
  count = var.enable_alert_investigations ? 1 : 0

  name                = azurerm_function_app_flex_consumption.func.name
  resource_group_name = var.resource_group_name
}

resource "azurerm_monitor_action_group" "sre_alerts" {
  count = var.enable_alert_investigations ? 1 : 0

  name                = "ag-${var.name_prefix}-sre-investigation"
  resource_group_name = var.resource_group_name
  short_name          = "sre-alerts"
  tags                = var.tags

  azure_function_receiver {
    name                     = "sre-agent-alert-ingress"
    function_app_resource_id = azurerm_function_app_flex_consumption.func.id
    function_name            = "AlertIngress"
    http_trigger_url         = "https://${azurerm_function_app_flex_consumption.func.default_hostname}/api/alerts?code=${data.azurerm_function_app_host_keys.func[0].default_function_key}"
    use_common_alert_schema  = true
  }
}

resource "azurerm_monitor_alert_processing_rule_action_group" "sre_alerts" {
  count = var.enable_alert_investigations ? 1 : 0

  name                 = "apr-${var.name_prefix}-sre-investigation"
  resource_group_name  = var.resource_group_name
  scopes               = var.alert_scope_resource_ids
  add_action_group_ids = [azurerm_monitor_action_group.sre_alerts[0].id]
  description          = "Route configured Azure Monitor alert severities to the SRE Agent Teams bridge."
  enabled              = true
  tags                 = var.tags

  condition {
    severity {
      operator = "Equals"
      values   = var.alert_severities
    }
  }
}

# ---------------------------------------------------------------------------
# RBAC — the bridge's identity may invoke the SRE Agent (chat / start threads)
# and read/write its own storage (Durable state + thread map).
# ---------------------------------------------------------------------------
resource "azurerm_role_assignment" "func_sre_user" {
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
  role_definition_name = "Storage Blob Data Contributor"
  principal_id         = azurerm_user_assigned_identity.func.principal_id
  principal_type       = "ServicePrincipal"
}
