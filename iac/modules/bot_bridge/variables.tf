variable "name_prefix" {
  type        = string
  description = "Short prefix used to name bridge resources."
}

variable "resource_group_name" {
  type        = string
  description = "Resource group that hosts the bridge resources."
}

variable "resource_group_id" {
  type        = string
  description = "Resource ID of the resource group (used to derive a globally-unique suffix)."
}

variable "location" {
  type        = string
  description = "Azure region for the storage account, plan, and function app."
}

variable "tenant_id" {
  type        = string
  description = "Entra ID tenant ID (the bot is a single-tenant app registered in this tenant)."
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to all bridge resources."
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

variable "sre_agent_id" {
  type        = string
  description = "Resource ID of the SRE Agent the bridge triggers (scope for the 'SRE Agent User' role)."
}

variable "sre_agent_endpoint" {
  type        = string
  description = "Data-plane endpoint of the SRE Agent (https://*.azuresre.ai)."
}

variable "application_insights_connection_string" {
  type        = string
  description = "Application Insights connection string for Function App telemetry."
  sensitive   = true
}

variable "functions_runtime_version" {
  type        = string
  description = ".NET isolated runtime version for the Function App."
  default     = "8.0"
}

variable "function_instance_memory_mb" {
  type        = number
  description = "Per-instance memory (MB) for the Flex Consumption function app."
  default     = 2048
}

variable "function_max_instance_count" {
  type        = number
  description = "Maximum instance count for the Flex Consumption function app."
  default     = 40
}

variable "enable_alert_investigations" {
  type        = bool
  description = "Whether Azure Monitor alerts invoke the SRE Agent through an Action Group and alert processing rule."
  default     = false
}

variable "alert_scope_resource_ids" {
  type        = list(string)
  description = "Azure resource IDs whose matching alerts receive the SRE investigation Action Group."
  default     = []
}

variable "alert_severities" {
  type        = list(string)
  description = "Azure Monitor severities that trigger automatic SRE investigations."
  default     = ["Sev0", "Sev1", "Sev2"]
}

variable "alert_max_concurrent_investigations" {
  type        = number
  description = "Maximum number of alert-triggered SRE investigations allowed concurrently."
  default     = 3
}

variable "alert_retention_days" {
  type        = number
  description = "Number of days to retain alert event and investigation metadata."
  default     = 30
}

variable "alert_subscriber_aad_object_ids" {
  type        = list(string)
  description = "Entra user object IDs authorized to register or remove the Teams alert destination."
  default     = []
}

variable "alert_subscriber_aad_group_ids" {
  type        = list(string)
  description = "Entra group or distribution-list object IDs whose transitive user members may register or remove the Teams alert destination."
  default     = []
}
