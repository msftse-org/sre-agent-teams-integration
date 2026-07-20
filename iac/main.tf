data "azurerm_client_config" "current" {}

data "azapi_resource_list" "managed_resource_groups" {
  count = var.manage_all_resource_groups ? 1 : 0

  type      = "Microsoft.Resources/resourceGroups@2024-03-01"
  parent_id = "/subscriptions/${var.subscription_id}"
  response_export_values = {
    ids = "value[].id"
  }
}

locals {
  resource_group_name = var.create_resource_group ? azurerm_resource_group.this[0].name : data.azurerm_resource_group.existing[0].name
  resource_group_id   = var.create_resource_group ? azurerm_resource_group.this[0].id : data.azurerm_resource_group.existing[0].id
  discovered_resource_group_ids = var.manage_all_resource_groups ? [
    for resource_group_id in data.azapi_resource_list.managed_resource_groups[0].output.ids : resource_group_id
  ] : []
  effective_managed_resource_group_ids = sort(distinct(concat(
    var.managed_resource_group_ids,
    local.discovered_resource_group_ids,
  )))
  alert_scope_resource_ids = var.manage_all_resource_groups ? [
    "/subscriptions/${data.azurerm_client_config.current.subscription_id}"
  ] : local.effective_managed_resource_group_ids
}

resource "azurerm_resource_group" "this" {
  count = var.create_resource_group ? 1 : 0

  name     = var.resource_group_name
  location = var.location
  tags     = var.tags
}

data "azurerm_resource_group" "existing" {
  count = var.create_resource_group ? 0 : 1

  name = var.resource_group_name
}

module "identity" {
  source = "./modules/identity"
  count  = var.create_sre_agent ? 1 : 0

  name_prefix         = var.name_prefix
  resource_group_name = local.resource_group_name
  location            = var.location
  tags                = var.tags
}

module "monitoring" {
  source = "./modules/monitoring"

  name_prefix         = var.name_prefix
  resource_group_name = local.resource_group_name
  location            = var.location
  retention_days      = var.log_analytics_retention_days
  tags                = var.tags

  create_application_insights                       = var.create_application_insights
  existing_application_insights_name                = var.existing_application_insights_name
  existing_application_insights_resource_group_name = var.existing_application_insights_resource_group_name
  create_log_analytics_workspace                    = var.create_log_analytics_workspace
  existing_log_analytics_workspace_id               = var.existing_log_analytics_workspace_id
}

# Grant the agent identity Reader across the subscription, plus specialized
# read-only roles on any explicitly managed resource groups. When bringing your
# own SRE Agent, its identity RBAC is left untouched (manage_identity_rbac);
# only the optional approved-group assignment on the agent scope is applied.
module "rbac" {
  source = "./modules/rbac"

  agent_principal_id         = try(module.identity[0].principal_id, null)
  manage_identity_rbac       = var.create_sre_agent
  manage_all_resource_groups = var.manage_all_resource_groups
  subscription_id            = data.azurerm_client_config.current.subscription_id
  managed_resource_group_ids = local.effective_managed_resource_group_ids
  agent_id                   = module.sre_agent.id
  approved_group_object_id   = var.approved_group_object_id
}

module "sre_agent" {
  source = "./modules/sre_agent"

  create            = var.create_sre_agent
  existing_agent_id = var.existing_sre_agent_id

  agent_name                 = var.agent_name
  resource_group_id          = local.resource_group_id
  location                   = var.location
  identity_id                = try(module.identity[0].id, null)
  managed_resource_group_ids = local.effective_managed_resource_group_ids
  action_mode                = var.action_mode
  access_level               = var.access_level
  default_model_provider     = var.default_model_provider
  default_model_name         = var.default_model_name
  upgrade_channel            = var.upgrade_channel
  application_insights_id    = module.monitoring.application_insights_id
  monthly_agent_unit_limit   = var.monthly_agent_unit_limit
  tags                       = var.tags
}

# Teams <-> SRE Agent bridge: Bot Service (Teams channel) -> Flex Consumption
# Function App (Bot Framework handler + Durable orchestrator) -> Storage table
# thread map. The bridge lets users @mention the bot in Teams to start an SRE
# investigation and get the result posted back into the conversation.
module "bot_bridge" {
  source = "./modules/bot_bridge"
  count  = var.deploy_teams_bridge ? 1 : 0

  name_prefix         = var.name_prefix
  resource_group_name = local.resource_group_name
  resource_group_id   = local.resource_group_id
  location            = var.location
  tenant_id           = data.azurerm_client_config.current.tenant_id
  tags                = var.tags

  bot_display_name = var.bot_display_name
  bot_sku          = var.bot_sku

  enable_alert_investigations         = var.enable_alert_investigations
  alert_scope_resource_ids            = local.alert_scope_resource_ids
  alert_severities                    = var.alert_severities
  alert_max_concurrent_investigations = var.alert_max_concurrent_investigations
  alert_retention_days                = var.alert_retention_days
  alert_subscriber_aad_object_ids     = var.alert_subscriber_aad_object_ids
  alert_subscriber_aad_group_ids      = var.alert_subscriber_aad_group_ids

  sre_agent_id                           = module.sre_agent.id
  sre_agent_endpoint                     = module.sre_agent.agent_endpoint
  application_insights_connection_string = module.monitoring.application_insights_connection_string
}
