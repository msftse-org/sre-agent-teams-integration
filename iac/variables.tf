variable "subscription_id" {
  type        = string
  description = "Azure subscription ID where the SRE Agent foundation is deployed."

  validation {
    condition     = can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", var.subscription_id))
    error_message = "subscription_id must be a valid GUID."
  }
}

variable "location" {
  type        = string
  description = "Azure region. Azure SRE Agent is only available in a limited set of regions."
  default     = "eastus2"

  validation {
    condition     = contains(["swedencentral", "eastus2", "australiaeast"], var.location)
    error_message = "SRE Agent is only supported in swedencentral, eastus2, or australiaeast."
  }
}

variable "resource_group_name" {
  type        = string
  description = "Name of the resource group that hosts the SRE Agent and its supporting resources."
  default     = "rg-sre-agent-teams"
}

variable "create_resource_group" {
  type        = bool
  description = "Whether to create the resource group. Set to false to use an existing one."
  default     = true
}

variable "name_prefix" {
  type        = string
  description = "Short prefix used to name resources (managed identity, workspace, App Insights)."
  default     = "sreagent"

  validation {
    condition     = can(regex("^[a-z0-9]{3,12}$", var.name_prefix))
    error_message = "name_prefix must be 3-12 lowercase alphanumeric characters."
  }
}

variable "agent_name" {
  type        = string
  description = "Name of the Azure SRE Agent resource."
  default     = "sre-agent-teams"
}

variable "managed_resource_group_ids" {
  type        = list(string)
  description = "Resource group IDs the agent is allowed to read/investigate (e.g. the RG containing your AKS cluster). The agent's managed identity gets read-only roles on each."
  default     = []
}

variable "approved_group_object_id" {
  type        = string
  description = "Entra ID security group object ID whose members may use (chat/@mention) the SRE Agent. Assigned the 'SRE Agent User' role on the agent. Leave empty to skip."
  default     = ""
}

variable "action_mode" {
  type        = string
  description = "SRE Agent action mode. Use ReadOnly for pure read-only diagnostics; Review to allow approval-gated actions."
  default     = "ReadOnly"

  validation {
    condition     = contains(["ReadOnly", "Review", "Automatic"], var.action_mode)
    error_message = "action_mode must be one of ReadOnly, Review, or Automatic."
  }
}

variable "access_level" {
  type        = string
  description = "SRE Agent access level (Low = read-only surface, High = privileged operations)."
  default     = "Low"

  validation {
    condition     = contains(["Low", "High"], var.access_level)
    error_message = "access_level must be Low or High."
  }
}

variable "default_model_provider" {
  type        = string
  description = "Default model provider for the agent."
  default     = "MicrosoftFoundry"

  validation {
    condition     = contains(["Anthropic", "MicrosoftFoundry"], var.default_model_provider)
    error_message = "default_model_provider must be Anthropic or MicrosoftFoundry."
  }
}

variable "default_model_name" {
  type        = string
  description = "Default model name (for example, 'Automatic' to let the service choose)."
  default     = "Automatic"
}

variable "monthly_agent_unit_limit" {
  type        = number
  description = "Monthly active agent-unit cap for the agent."
  default     = 10000
}

variable "upgrade_channel" {
  type        = string
  description = "Agent upgrade channel."
  default     = "Stable"

  validation {
    condition     = contains(["Stable", "Preview"], var.upgrade_channel)
    error_message = "upgrade_channel must be Stable or Preview."
  }
}

variable "log_analytics_retention_days" {
  type        = number
  description = "Retention in days for the Log Analytics workspace backing Application Insights."
  default     = 30
}

variable "deploy_teams_bridge" {
  type        = bool
  description = "Whether to deploy the Teams <-> SRE Agent bridge (Bot Service + Function App + Storage)."
  default     = true
}

variable "bot_display_name" {
  type        = string
  description = "Display name of the Azure Bot / Teams app."
  default     = "SRE Agent Teams Bot"
}

variable "bot_sku" {
  type        = string
  description = "Azure Bot Service SKU (F0 = free, S1 = standard)."
  default     = "F0"

  validation {
    condition     = contains(["F0", "S1"], var.bot_sku)
    error_message = "bot_sku must be F0 or S1."
  }
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to all resources."
  default = {
    workload        = "sre-agent-teams"
    managed_by      = "terraform"
    SecurityControl = "Ignore"
  }
}
