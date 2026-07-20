output "id" {
  description = "Resource ID of the user-assigned managed identity."
  value       = azurerm_user_assigned_identity.agent.id
}

output "principal_id" {
  description = "Principal (object) ID of the managed identity, used for role assignments."
  value       = azurerm_user_assigned_identity.agent.principal_id
}

output "client_id" {
  description = "Client ID of the managed identity."
  value       = azurerm_user_assigned_identity.agent.client_id
}
