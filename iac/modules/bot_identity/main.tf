resource "azurerm_user_assigned_identity" "bot" {
  name                = "id-${var.name_prefix}-bot"
  resource_group_name = var.resource_group_name
  location            = var.location
  tags                = var.tags
}

resource "azuread_application" "bot" {
  display_name            = var.display_name
  sign_in_audience        = "AzureADMultipleOrgs"
  prevent_duplicate_names = true
  owners                  = var.owner_object_ids
}

resource "azuread_service_principal" "bot" {
  client_id = azuread_application.bot.client_id
  owners    = var.owner_object_ids
}

resource "azuread_application_federated_identity_credential" "bot" {
  application_id = azuread_application.bot.id
  display_name   = "azure-functions-managed-identity"
  description    = "Secretless Bot Connector authentication from the dedicated Functions bot identity."
  issuer         = "https://login.microsoftonline.com/${var.tenant_id}/v2.0"
  subject        = azurerm_user_assigned_identity.bot.principal_id
  audiences      = ["api://AzureADTokenExchange"]
}
