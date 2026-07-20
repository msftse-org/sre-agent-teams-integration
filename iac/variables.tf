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

variable "create_sre_agent" {
  type        = bool
  description = "Create a new Azure SRE Agent. Set false to reuse an existing agent (provide existing_sre_agent_id). When false, the agent's own identity and read-only RBAC are left untouched."
  default     = true
}

variable "existing_sre_agent_id" {
  type        = string
  description = "Resource ID of an existing Microsoft.App/agents SRE Agent to reuse when create_sre_agent = false."
  default     = ""

  validation {
    condition     = var.existing_sre_agent_id == "" || can(regex("/providers/Microsoft.App/agents/", var.existing_sre_agent_id))
    error_message = "existing_sre_agent_id must be a full Microsoft.App/agents resource ID."
  }

  validation {
    condition     = var.create_sre_agent || var.existing_sre_agent_id != ""
    error_message = "When create_sre_agent = false you must set existing_sre_agent_id."
  }
}

variable "create_application_insights" {
  type        = bool
  description = "Create a new Application Insights component for agent tracing. Set false to reuse an existing component (provide existing_application_insights_name and existing_application_insights_resource_group_name)."
  default     = true
}

variable "existing_application_insights_name" {
  type        = string
  description = "Name of an existing Application Insights component to reuse when create_application_insights = false."
  default     = ""
}

variable "existing_application_insights_resource_group_name" {
  type        = string
  description = "Resource group of the existing Application Insights component when create_application_insights = false."
  default     = ""

  validation {
    condition     = var.create_application_insights || (var.existing_application_insights_name != "" && var.existing_application_insights_resource_group_name != "")
    error_message = "When create_application_insights = false you must set existing_application_insights_name and existing_application_insights_resource_group_name."
  }
}

variable "create_log_analytics_workspace" {
  type        = bool
  description = "Create a new Log Analytics workspace to back a newly created Application Insights. Set false to attach the new component to an existing workspace (provide existing_log_analytics_workspace_id). Ignored when create_application_insights = false."
  default     = true
}

variable "existing_log_analytics_workspace_id" {
  type        = string
  description = "Resource ID of an existing Log Analytics workspace to back a newly created Application Insights when create_log_analytics_workspace = false."
  default     = ""

  validation {
    condition     = var.existing_log_analytics_workspace_id == "" || can(regex("/providers/Microsoft.OperationalInsights/workspaces/", var.existing_log_analytics_workspace_id))
    error_message = "existing_log_analytics_workspace_id must be a full Microsoft.OperationalInsights/workspaces resource ID."
  }

  validation {
    condition     = (!var.create_application_insights || var.create_log_analytics_workspace) || var.existing_log_analytics_workspace_id != ""
    error_message = "When create_application_insights = true and create_log_analytics_workspace = false you must set existing_log_analytics_workspace_id."
  }
}

variable "managed_resource_group_ids" {
  type        = list(string)
  description = "Additional resource group IDs the agent is allowed to read/investigate. These are combined with dynamically discovered groups when manage_all_resource_groups is true."
  default     = []
}

variable "manage_all_resource_groups" {
  type        = bool
  description = "Discover every resource group in the subscription for the SRE Agent and route alerts at subscription scope. Specialized read-only roles are inherited from the subscription."
  default     = false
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
  default     = "SRE-Agent-Bot"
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

variable "enable_alert_investigations" {
  type        = bool
  description = "Whether Sev0-Sev2 Azure Monitor alerts in managed resource groups automatically invoke the SRE Agent and report to Teams."
  default     = false

  validation {
    condition     = !var.enable_alert_investigations || var.manage_all_resource_groups || length(var.managed_resource_group_ids) > 0
    error_message = "Set manage_all_resource_groups to true or provide at least one managed_resource_group_ids scope when enable_alert_investigations is true."
  }
}

variable "alert_severities" {
  type        = list(string)
  description = "Azure Monitor severities that trigger automatic SRE investigations."
  default     = ["Sev0", "Sev1", "Sev2"]

  validation {
    condition     = length(var.alert_severities) > 0 && alltrue([for severity in var.alert_severities : contains(["Sev0", "Sev1", "Sev2", "Sev3", "Sev4"], severity)])
    error_message = "alert_severities must contain one or more values from Sev0 through Sev4."
  }
}

variable "alert_max_concurrent_investigations" {
  type        = number
  description = "Maximum number of alert-triggered SRE investigations allowed concurrently."
  default     = 3

  validation {
    condition     = var.alert_max_concurrent_investigations >= 1 && var.alert_max_concurrent_investigations <= 10
    error_message = "alert_max_concurrent_investigations must be between 1 and 10."
  }
}

variable "alert_retention_days" {
  type        = number
  description = "Number of days to retain alert event and investigation metadata."
  default     = 30

  validation {
    condition     = var.alert_retention_days >= 1 && var.alert_retention_days <= 365
    error_message = "alert_retention_days must be between 1 and 365."
  }
}

variable "alert_subscriber_aad_object_ids" {
  type        = list(string)
  description = "Entra user object IDs authorized to run /subscribe-alerts and /unsubscribe-alerts in Teams."
  default     = []

  validation {
    condition     = !var.enable_alert_investigations || length(var.alert_subscriber_aad_object_ids) > 0 || length(var.alert_subscriber_aad_group_ids) > 0
    error_message = "At least one alert_subscriber_aad_object_ids or alert_subscriber_aad_group_ids entry is required when enable_alert_investigations is true."
  }

  validation {
    condition     = alltrue([for object_id in var.alert_subscriber_aad_object_ids : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", object_id))])
    error_message = "Every alert_subscriber_aad_object_ids entry must be a valid Entra user object ID GUID."
  }
}

variable "alert_subscriber_aad_group_ids" {
  type        = list(string)
  description = "Entra group or distribution-list object IDs whose transitive user members may register or remove the Teams alert destination."
  default     = []

  validation {
    condition     = alltrue([for group_id in var.alert_subscriber_aad_group_ids : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", group_id))])
    error_message = "Every alert_subscriber_aad_group_ids entry must be a valid Entra group object ID GUID."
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
