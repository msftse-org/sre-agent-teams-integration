output "perimeter_id" {
  value       = azurerm_network_security_perimeter.storage.id
  description = "Resource ID of the enforced storage network perimeter."
}
