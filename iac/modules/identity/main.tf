variable "name_prefix" {
  type        = string
  description = "Prefix for the managed identity name."
}

variable "resource_group_name" {
  type        = string
  description = "Resource group that hosts the managed identity."
}

variable "location" {
  type        = string
  description = "Azure region for the managed identity."
}

variable "tags" {
  type        = map(string)
  description = "Tags applied to the managed identity."
}

resource "azurerm_user_assigned_identity" "agent" {
  name                = "id-${var.name_prefix}-agent"
  resource_group_name = var.resource_group_name
  location            = var.location
  tags                = var.tags
}
