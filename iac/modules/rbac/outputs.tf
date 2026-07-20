output "reader_role_assignment_ids" {
  description = "IDs of the read-only role assignments granted to the agent identity."
  value = concat(
    [for ra in azurerm_role_assignment.agent_subscription_reader : ra.id],
    [for ra in azurerm_role_assignment.agent_reader : ra.id],
  )
}

output "agent_user_role_assignment_id" {
  description = "ID of the 'SRE Agent User' role assignment for the approved group, if created."
  value       = try(azurerm_role_assignment.agent_users[0].id, null)
}
