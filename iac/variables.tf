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
    condition     = var.backend_mode == "echo" || var.create_sre_agent || var.existing_sre_agent_id != ""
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
  description = "Resource group IDs the agent is allowed to read/investigate (e.g. the RG containing your AKS cluster). The agent's managed identity gets read-only roles on each."
  default     = []
}

variable "approved_group_object_id" {
  type        = string
  description = "Entra ID security group object ID whose members may use (chat/@mention) the SRE Agent. Assigned the 'SRE Agent Standard User' role on the agent. Leave empty to skip."
  default     = ""
}

variable "sre_agent_reader_user_object_ids" {
  type        = list(string)
  description = "Entra user object IDs granted the 'SRE Agent Reader' role on the agent so they can open it in the Azure portal."
  default     = []

  validation {
    condition     = alltrue([for id in var.sre_agent_reader_user_object_ids : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", id))])
    error_message = "Each sre_agent_reader_user_object_ids entry must be an Entra object ID in GUID format."
  }
}

variable "sre_agent_standard_user_object_ids" {
  type        = set(string)
  description = "Entra user object IDs allowed to start SRE Agent investigations."
  default     = []
  validation {
    condition     = alltrue([for id in var.sre_agent_standard_user_object_ids : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", id))])
    error_message = "Each sre_agent_standard_user_object_ids entry must be an Entra object ID in GUID format."
  }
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

variable "tags" {
  type        = map(string)
  description = "Tags applied to all resources."
  default = {
    workload   = "sre-agent-teams"
    managed_by = "terraform"

  }
}

variable "deployment_tenant_id" {
  type        = string
  description = "Azure deployment tenant. Required explicitly for cross-tenant deployments; null retains CLI context in same-tenant mode."
  default     = null
  validation {
    condition     = var.deployment_tenant_id == null ? true : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", var.deployment_tenant_id))
    error_message = "deployment_tenant_id must be a tenant GUID."
  }
}

variable "bot_identity_tenant_id" {
  type        = string
  description = "Tenant containing the bot application and federation identity. Defaults to the deployment tenant."
  default     = null
}

variable "deployment_mode" {
  type        = string
  description = "same_tenant preserves the managed-identity Bot; cross_tenant creates an application-backed federated Bot."
  default     = "same_tenant"
  validation {
    condition     = contains(["same_tenant", "cross_tenant"], var.deployment_mode)
    error_message = "deployment_mode must be same_tenant or cross_tenant."
  }
  validation {
    condition     = var.deployment_mode != "cross_tenant" || (var.deployment_tenant_id != null && var.create_resource_group)
    error_message = "Cross-tenant mode requires an explicit deployment tenant and a new resource group."
  }
  validation {
    condition     = var.deployment_mode != "cross_tenant" || var.bot_identity_tenant_id == null || var.bot_identity_tenant_id == var.deployment_tenant_id
    error_message = "The federated Bot application and identity must reside in the deployment tenant."
  }
  validation {
    condition     = var.deployment_mode != "cross_tenant" || lookup(var.tags, "SecurityControl", "") != "Ignore"
    error_message = "The cross-tenant PoC must not inherit SecurityControl=Ignore. Supply reviewed tags."
  }
}

variable "backend_mode" {
  type        = string
  description = "sre retains investigations; echo deploys messaging only with no SRE Agent, identity or agent RBAC."
  default     = "sre"
  validation {
    condition     = contains(["sre", "echo"], var.backend_mode)
    error_message = "backend_mode must be sre or echo."
  }
}

variable "allowed_teams_tenant_ids" {
  type        = set(string)
  description = "Allowed Teams activity tenants. Required in cross-tenant mode; same-tenant mode defaults to the bot identity tenant."
  default     = []
  validation {
    condition     = alltrue([for id in var.allowed_teams_tenant_ids : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", id))]) && (var.deployment_mode != "cross_tenant" || length(var.allowed_teams_tenant_ids) > 0)
    error_message = "Use explicit allowed tenant GUIDs for cross-tenant messaging."
  }
}

variable "allowed_teams_users" {
  type        = map(set(string))
  description = "Map of allowed Teams tenant GUID to allowed user object GUIDs. Empty denies all users in cross-tenant mode."
  default     = {}
  validation {
    condition = alltrue([for tenant, users in var.allowed_teams_users :
      contains(var.allowed_teams_tenant_ids, tenant) && alltrue([for id in users : can(regex("^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", id))])
    ])
    error_message = "User entries must be GUIDs under an explicitly allowed tenant."
  }
}

variable "log_analytics_daily_quota_gb" {
  type        = number
  description = "Workspace daily ingestion cap in GB; -1 preserves uncapped same-tenant behavior. A cap can overshoot and is not a spend limit."
  default     = -1
  validation {
    condition     = var.log_analytics_daily_quota_gb == -1 || var.log_analytics_daily_quota_gb >= 1
    error_message = "Set -1 for no cap or at least 1 GB/day."
  }
}

variable "functions_runtime_version" {
  type        = string
  description = "Isolated .NET runtime. Existing mode defaults to 8.0 for compatibility; use supported 10.0 for the new PoC. Publish the matching target framework."
  default     = "8.0"
  validation {
    condition     = contains(["8.0", "10.0"], var.functions_runtime_version)
    error_message = "Use runtime 8.0 or 10.0 with the matching application artifact."
  }
  validation {
    condition     = var.deployment_mode != "cross_tenant" || var.functions_runtime_version == "10.0"
    error_message = "The new cross-tenant PoC requires the supported .NET 10 runtime."
  }
}

variable "storage_perimeter_enabled" {
  type        = bool
  description = "Proposed policy-compliant networking: enforced storage perimeter with Tenant B managed-identity ingress only."
  default     = false
  validation {
    condition     = !var.storage_perimeter_enabled || var.deployment_mode == "cross_tenant"
    error_message = "Storage perimeter mode is implemented for the keyless cross-tenant deployment only."
  }
}
