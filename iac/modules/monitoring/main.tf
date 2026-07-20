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

resource "azurerm_log_analytics_workspace" "this" {
  name                = "log-${var.name_prefix}"
  resource_group_name = var.resource_group_name
  location            = var.location
  sku                 = "PerGB2018"
  retention_in_days   = var.retention_days
  tags                = var.tags
}

resource "azurerm_application_insights" "this" {
  name                = "appi-${var.name_prefix}"
  resource_group_name = var.resource_group_name
  location            = var.location
  application_type    = "web"
  workspace_id        = azurerm_log_analytics_workspace.this.id
  tags                = var.tags
}
