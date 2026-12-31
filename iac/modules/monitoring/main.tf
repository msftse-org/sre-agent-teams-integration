variable "name_prefix" {
  type        = string
  description = "Prefix for monitoring resource names."
}

variable "resource_group_name" {
  type        = string
  description = "Resource group that hosts monitoring resources."
}

variable "location" {
  type        = string
  description = "Azure region for monitoring resources."
}

variable "retention_days" {
  type        = number
  description = "Log Analytics workspace retention in days."
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to monitoring resources."
}

variable "create_application_insights" {
  type        = bool
  description = "Create a new Application Insights component. Set false to bring your own existing component."
  default     = true
}

variable "existing_application_insights_name" {
  type        = string
  description = "Name of an existing Application Insights component to use when create_application_insights = false."
  default     = ""
}

variable "existing_application_insights_resource_group_name" {
  type        = string
  description = "Resource group of the existing Application Insights component (used when create_application_insights = false)."
  default     = ""
}

variable "create_log_analytics_workspace" {
  type        = bool
  description = "Create a new Log Analytics workspace to back a newly created Application Insights. Set false to attach the new component to an existing workspace."
  default     = true
}

variable "existing_log_analytics_workspace_id" {
  type        = string
  description = "Resource ID of an existing Log Analytics workspace to back a newly created Application Insights when create_log_analytics_workspace = false."
  default     = ""
}

locals {
  # A workspace is only provisioned when we are creating Application Insights AND
  # not reusing an existing workspace. When Application Insights is brought in,
  # its own workspace linkage is retained and this module manages nothing.
  create_workspace = var.create_application_insights && var.create_log_analytics_workspace

  workspace_id = var.create_log_analytics_workspace ? try(azurerm_log_analytics_workspace.this[0].id, null) : var.existing_log_analytics_workspace_id
}

resource "azurerm_log_analytics_workspace" "this" {
  count = local.create_workspace ? 1 : 0

  name                = "log-${var.name_prefix}"
  resource_group_name = var.resource_group_name
  location            = var.location
  sku                 = "PerGB2018"
  retention_in_days   = var.retention_days
  daily_quota_gb      = var.daily_quota_gb
  tags                = var.tags
}

resource "azurerm_application_insights" "this" {
  count = var.create_application_insights ? 1 : 0

  name                = "appi-${var.name_prefix}"
  resource_group_name = var.resource_group_name
  location            = var.location
  application_type    = "web"
  workspace_id        = local.workspace_id
  tags                = var.tags
}

# Bring-your-own Application Insights: read the existing component so the agent
# and Teams bridge can reference its resource ID and connection string.
data "azurerm_application_insights" "existing" {
  count = var.create_application_insights ? 0 : 1

  name                = var.existing_application_insights_name
  resource_group_name = var.existing_application_insights_resource_group_name
}

variable "daily_quota_gb" {
  type        = number
  description = "Daily workspace ingestion cap in GB (-1 disables). Does not cap total Azure spend."
  default     = -1
}
