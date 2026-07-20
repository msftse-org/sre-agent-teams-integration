output "resource_group_name" {
  description = "Resource group hosting the SRE Agent foundation."
  value       = local.resource_group_name
}

output "agent_id" {
  description = "Resource ID of the SRE Agent."
  value       = module.sre_agent.id
}

output "agent_name" {
  description = "Name of the SRE Agent."
  value       = module.sre_agent.name
}

output "agent_endpoint" {
  description = "Data-plane endpoint of the SRE Agent (*.azuresre.ai). Null until provisioning completes."
  value       = module.sre_agent.agent_endpoint
}

output "agent_provisioning_state" {
  description = "Provisioning state of the SRE Agent."
  value       = module.sre_agent.provisioning_state
}

output "agent_identity_principal_id" {
  description = "Principal ID of the managed identity available for the agent. Null when bringing your own SRE Agent."
  value       = try(module.identity[0].principal_id, null)
}

output "application_insights_id" {
  description = "Application Insights component available for agent tracing."
  value       = module.monitoring.application_insights_id
}

output "bot_name" {
  description = "Azure Bot Service resource name (null when the bridge is disabled)."
  value       = try(module.bot_bridge[0].bot_name, null)
}

output "bot_app_id" {
  description = "Bot Entra ID application (client) ID for the Teams app manifest."
  value       = try(module.bot_bridge[0].bot_app_id, null)
}

output "function_app_name" {
  description = "Name of the Function App hosting the Teams bridge."
  value       = try(module.bot_bridge[0].function_app_name, null)
}

output "messaging_endpoint" {
  description = "Bot messaging endpoint (Function App /api/messages)."
  value       = try(module.bot_bridge[0].messaging_endpoint, null)
}

output "bridge_identity_principal_id" {
  description = "Principal ID of the bridge Function App identity (holds 'SRE Agent User')."
  value       = try(module.bot_bridge[0].function_identity_principal_id, null)
}

output "alert_action_group_id" {
  description = "ID of the Azure Monitor Action Group used for automatic SRE investigations."
  value       = try(module.bot_bridge[0].alert_action_group_id, null)
}
