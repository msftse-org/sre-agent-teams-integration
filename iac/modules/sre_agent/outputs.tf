output "id" {
  description = "Resource ID of the SRE Agent."
  value       = azapi_resource.sre_agent.id
}

output "name" {
  description = "Name of the SRE Agent."
  value       = azapi_resource.sre_agent.name
}

output "agent_endpoint" {
  description = "Data-plane endpoint of the SRE Agent (*.azuresre.ai)."
  value       = try(azapi_resource.sre_agent.output.properties.agentEndpoint, null)
}

output "provisioning_state" {
  description = "Provisioning state of the SRE Agent."
  value       = try(azapi_resource.sre_agent.output.properties.provisioningState, null)
}

output "outbound_ip_addresses" {
  description = "Outbound IP addresses of the agent, for firewall allow lists."
  value       = try(azapi_resource.sre_agent.output.properties.outboundIpAddresses, null)
}
