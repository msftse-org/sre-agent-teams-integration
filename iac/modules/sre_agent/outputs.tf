output "id" {
  description = "Resource ID of the SRE Agent (created or existing)."
  value       = !var.enabled ? null : var.create ? azapi_resource.sre_agent[0].id : var.existing_agent_id
}

output "name" {
  description = "Name of the SRE Agent."
  value       = !var.enabled ? null : var.create ? azapi_resource.sre_agent[0].name : try(data.azapi_resource.existing[0].name, null)
}

output "agent_endpoint" {
  description = "Data-plane endpoint of the SRE Agent (*.azuresre.ai)."
  value       = !var.enabled ? null : var.create ? try(azapi_resource.sre_agent[0].output.properties.agentEndpoint, null) : try(data.azapi_resource.existing[0].output.properties.agentEndpoint, null)
}

output "provisioning_state" {
  description = "Provisioning state of the SRE Agent."
  value       = !var.enabled ? null : var.create ? try(azapi_resource.sre_agent[0].output.properties.provisioningState, null) : try(data.azapi_resource.existing[0].output.properties.provisioningState, null)
}

output "outbound_ip_addresses" {
  description = "Outbound IP addresses of the agent, for firewall allow lists."
  value       = !var.enabled ? null : var.create ? try(azapi_resource.sre_agent[0].output.properties.outboundIpAddresses, null) : try(data.azapi_resource.existing[0].output.properties.outboundIpAddresses, null)
}
