data "azurerm_client_config" "current" {}

locals {
  sre_enabled         = var.backend_mode == "sre"
  resource_group_name = var.create_resource_group ? azurerm_resource_group.this[0].name : data.azurerm_resource_group.existing[0].name
  resource_group_id   = var.create_resource_group ? azurerm_resource_group.this[0].id : data.azurerm_resource_group.existing[0].id
}

resource "azurerm_resource_group" "this" {
  count = var.create_resource_group ? 1 : 0

  name     = var.resource_group_name
  location = var.location
  tags     = var.tags

  lifecycle {
    precondition {
      condition     = var.deployment_tenant_id == null || data.azurerm_client_config.current.tenant_id == var.deployment_tenant_id
      error_message = "The authenticated deployment tenant differs from the configured tenant."
    }
    precondition {
      condition     = data.azurerm_client_config.current.subscription_id == var.subscription_id
      error_message = "The authenticated deployment subscription differs from the configured subscription."
    }
  }
}

data "azurerm_resource_group" "existing" {
  count = var.create_resource_group ? 0 : 1

  name = var.resource_group_name
}

module "identity" {
  source = "./modules/identity"
  count  = local.sre_enabled && var.create_sre_agent ? 1 : 0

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
  daily_quota_gb      = var.log_analytics_daily_quota_gb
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
  source  = "./modules/rbac"
  enabled = local.sre_enabled

  agent_principal_id               = try(module.identity[0].principal_id, null)
  manage_identity_rbac             = local.sre_enabled && var.create_sre_agent
  subscription_id                  = data.azurerm_client_config.current.subscription_id
  managed_resource_group_ids       = var.managed_resource_group_ids
  agent_id                         = module.sre_agent.id
  approved_group_object_id         = var.approved_group_object_id
  sre_agent_reader_user_object_ids = var.sre_agent_reader_user_object_ids
  sre_agent_standard_user_object_ids = var.sre_agent_standard_user_object_ids
}

module "sre_agent" {
  source  = "./modules/sre_agent"
  enabled = local.sre_enabled

  create            = var.create_sre_agent
  existing_agent_id = var.existing_sre_agent_id

  agent_name                 = var.agent_name
  resource_group_id          = local.resource_group_id
  location                   = var.location
  identity_id                = try(module.identity[0].id, null)
  managed_resource_group_ids = var.managed_resource_group_ids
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

  name_prefix               = var.name_prefix
  resource_group_name       = local.resource_group_name
  resource_group_id         = local.resource_group_id
  location                  = var.location
  tenant_id                 = data.azurerm_client_config.current.tenant_id
  deployment_mode           = var.deployment_mode
  backend_mode              = var.backend_mode
  subscription_id           = var.subscription_id
  storage_perimeter_enabled = var.storage_perimeter_enabled
  functions_runtime_version = var.functions_runtime_version
  bot_application_id        = try(module.bot_identity[0].application_client_id, null)
  bot_mi_client_id          = try(module.bot_identity[0].identity_client_id, null)
  bot_mi_resource_id        = try(module.bot_identity[0].identity_resource_id, null)
  allowed_tenant_ids        = length(var.allowed_teams_tenant_ids) > 0 ? var.allowed_teams_tenant_ids : toset([data.azurerm_client_config.current.tenant_id])
  allowed_users             = flatten([for tenant, users in var.allowed_teams_users : [for user in users : "${tenant}:${user}"]])
  tags                      = var.tags

  bot_display_name = var.bot_display_name
  bot_sku          = var.bot_sku

  sre_agent_id                           = module.sre_agent.id
  sre_agent_endpoint                     = module.sre_agent.agent_endpoint
  application_insights_connection_string = module.monitoring.application_insights_connection_string
}

# New identity module is used only by the isolated cross-tenant PoC.
module "bot_identity" {
  source              = "./modules/bot_identity"
  count               = var.deployment_mode == "cross_tenant" && var.deploy_teams_bridge ? 1 : 0
  name_prefix         = var.name_prefix
  display_name        = var.bot_display_name
  owner_object_ids    = [data.azurerm_client_config.current.object_id]
  tenant_id           = var.deployment_tenant_id
  resource_group_name = local.resource_group_name
  location            = var.location
  tags                = var.tags
}
