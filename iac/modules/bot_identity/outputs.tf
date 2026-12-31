output "application_client_id" {
  value       = azuread_application.bot.client_id
  description = "Bot app ID; used in Bot Service, the SDK and bots[].botId."
  depends_on  = [azuread_service_principal.bot, azuread_application_federated_identity_credential.bot]
}
output "identity_client_id" {
  value       = azurerm_user_assigned_identity.bot.client_id
  description = "UAMI client ID used to obtain a federated assertion."
}
output "identity_resource_id" {
  value       = azurerm_user_assigned_identity.bot.id
  description = "UAMI resource ID to attach to Functions."
}
