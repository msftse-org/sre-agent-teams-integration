variable "enabled" {
  type        = bool
  description = "Enable SRE Agent resources and existing-agent lookups. False for messaging-only deployments."
  default     = true
}

variable "agent_name" {
  type        = string
  description = "Name of the Azure SRE Agent resource."
}

variable "create" {
  type        = bool
  description = "Create a new SRE Agent. Set false to reference an existing agent via existing_agent_id."
  default     = true
}

variable "existing_agent_id" {
  type        = string
  description = "Resource ID of an existing Microsoft.App/agents SRE Agent to reference when create = false."
  default     = ""
}

variable "resource_group_id" {
  type        = string
  description = "Resource ID of the parent resource group."
}

variable "location" {
  type        = string
  description = "Azure region for the SRE Agent."
}

variable "identity_id" {
  type        = string
  description = "Resource ID of the user-assigned managed identity the agent uses to access resources."
}

variable "managed_resource_group_ids" {
  type        = list(string)
  description = "Resource group IDs the agent is allowed to read/investigate."
}

variable "action_mode" {
  type        = string
  description = "Agent action mode (ReadOnly, Review, Automatic)."
}

variable "access_level" {
  type        = string
  description = "Agent access level (Low, High)."
}

variable "default_model_provider" {
  type        = string
  description = "Default model provider."
}

variable "default_model_name" {
  type        = string
  description = "Default model name."
}

variable "upgrade_channel" {
  type        = string
  description = "Agent upgrade channel."
}

variable "application_insights_id" {
  type        = string
  description = "Resource ID of the Application Insights component for agent tracing."
}

variable "monthly_agent_unit_limit" {
  type        = number
  description = "Monthly active agent-unit cap."
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to the agent."
}

# Azure SRE Agent (Microsoft.App/agents) is a preview resource that is not yet in
# the typed azurerm/azapi schema, so we provision it via azapi with schema
# validation disabled. The body mirrors the shape returned by a live agent (GET)
# on api-version 2025-05-01-preview. Re-validate after API upgrades (preview).
resource "azapi_resource" "sre_agent" {
  type      = "Microsoft.App/agents@2025-05-01-preview"
  name      = var.agent_name
  parent_id = var.resource_group_id
  location  = var.location
  tags      = var.tags

  count = var.enabled && var.create ? 1 : 0

  identity {
    type         = "SystemAssigned, UserAssigned"
    identity_ids = [var.identity_id]
  }

  body = {
    properties = {
      # Read/propose posture: agent surfaces findings; actions are gated.
      # Pair with accessLevel = Low for a read-only surface.
      actionConfiguration = {
        mode        = var.action_mode
        accessLevel = var.access_level
        identity    = var.identity_id
      }
      defaultModel = {
        provider = var.default_model_provider
        name     = var.default_model_name
      }
      upgradeChannel = var.upgrade_channel
      knowledgeGraphConfiguration = {
        identity         = var.identity_id
        managedResources = var.managed_resource_group_ids
      }
      logConfiguration = {
        applicationInsightsConfiguration = {
          applicationInsightsResourceId = var.application_insights_id
        }
      }
      monthlyAgentUnitLimit = var.monthly_agent_unit_limit
    }
  }

  schema_validation_enabled = false

  response_export_values = [
    "properties.agentEndpoint",
    "properties.provisioningState",
    "properties.powerState",
    "properties.outboundIpAddresses",
  ]
}

# Bring-your-own SRE Agent: read the existing agent to surface its data-plane
# endpoint and resource ID to the RBAC and Teams bridge modules.
data "azapi_resource" "existing" {
  count = var.enabled && !var.create ? 1 : 0

  type        = "Microsoft.App/agents@2025-05-01-preview"
  resource_id = var.existing_agent_id

  response_export_values = [
    "properties.agentEndpoint",
    "properties.provisioningState",
    "properties.outboundIpAddresses",
  ]
}
