output "bot_name" {
  description = "Name of the Azure Bot Service resource."
  value       = azurerm_bot_service_azure_bot.bot.name
}

output "bot_app_id" {
  description = "Bot application client ID (legacy managed-identity client ID in same-tenant mode)."
  value       = local.bot_app_id
}

output "function_app_name" {
  description = "Name of the Flex Consumption Function App hosting the bridge."
  value       = azurerm_function_app_flex_consumption.func.name
}

output "function_default_hostname" {
  description = "Default hostname of the Function App."
  value       = azurerm_function_app_flex_consumption.func.default_hostname
}

output "messaging_endpoint" {
  description = "Bot messaging endpoint (the Function App /api/messages handler)."
  value       = local.messaging_endpoint
}

output "function_identity_principal_id" {
  description = "Principal ID of the Function App's user-assigned identity (holds 'SRE Agent User')."
  value       = azurerm_user_assigned_identity.func.principal_id
}

output "function_identity_client_id" {
  description = "Client ID of the Function App's user-assigned identity."
  value       = azurerm_user_assigned_identity.func.client_id
}

output "storage_account_name" {
  description = "Name of the storage account backing the Function App and thread map."
  value       = azurerm_storage_account.func.name
}

output "bot_registration_type" {
  description = "Azure Bot resource registration type, distinct from Entra app audience."
  value       = azurerm_bot_service_azure_bot.bot.microsoft_app_type
}
