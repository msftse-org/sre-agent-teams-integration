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

variable "deployment_mode" {
  type        = string
  description = "Bot identity mode: same_tenant or cross_tenant."
  default     = "same_tenant"
}
variable "subscription_id" {
  type        = string
  description = "Azure platform subscription used by the optional identity-based network perimeter."
}
variable "storage_perimeter_enabled" {
  type        = bool
  description = "Use an enforced Network Security Perimeter for the PoC account when required by platform policy."
  default     = false
}
variable "backend_mode" {
  type        = string
  description = "Backend operation: sre or echo."
  default     = "sre"
}
variable "bot_application_id" {
  type        = string
  description = "Application client ID of the cross-tenant Bot."
  default     = null
}
variable "bot_mi_client_id" {
  type        = string
  description = "Bot federation UAMI client ID."
  default     = null
}
variable "bot_mi_resource_id" {
  type        = string
  description = "Bot federation UAMI resource ID."
  default     = null
}
variable "allowed_tenant_ids" {
  type        = set(string)
  description = "Allowed Teams tenant IDs."
}
variable "allowed_users" {
  type        = list(string)
  description = "Allowed tenantId:userObjectId pairs. Empty fails closed in cross-tenant mode."
  default     = []
}
