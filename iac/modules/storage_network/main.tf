resource "azurerm_network_security_perimeter" "storage" {
  name                = "nsp-${var.name_prefix}-storage"
  resource_group_name = var.resource_group_name
  location            = var.location
  tags                = var.tags
}

resource "azurerm_network_security_perimeter_profile" "storage" {
  name                          = "managed-identity-storage"
  network_security_perimeter_id = azurerm_network_security_perimeter.storage.id
}

# Network reachability only. Storage RBAC separately restricts data access to
# the Function storage identity; no anonymous, IP-range or cross-tenant rule.
resource "azurerm_network_security_perimeter_access_rule" "functions" {
  name                                  = "allow-platform-subscription-identities"
  network_security_perimeter_profile_id = azurerm_network_security_perimeter_profile.storage.id
  direction                             = "Inbound"
  subscription_ids                      = ["/subscriptions/${var.subscription_id}"]
}

resource "azurerm_network_security_perimeter_association" "storage" {
  name                                  = "function-storage"
  network_security_perimeter_profile_id = azurerm_network_security_perimeter_profile.storage.id
  resource_id                           = var.storage_account_id
  access_mode                           = "Enforced"
  depends_on                            = [azurerm_network_security_perimeter_access_rule.functions]
}

# AzureRM's storage boolean represents both Enabled and SecuredByPerimeter as
# true. Set the exact ARM enum after the enforced association is ready.
resource "azapi_update_resource" "secured_storage" {
  type        = "Microsoft.Storage/storageAccounts@2025-06-01"
  resource_id = var.storage_account_id
  body = {
    properties = { publicNetworkAccess = "SecuredByPerimeter" }
  }
  depends_on = [azurerm_network_security_perimeter_association.storage]
}
