output "log_analytics_workspace_id" {
  description = "Resource ID of the Log Analytics workspace backing Application Insights (created or existing). Null when bringing your own Application Insights without a supplied workspace."
  value       = var.create_application_insights ? local.workspace_id : try(data.azurerm_application_insights.existing[0].workspace_id, null)
}

output "application_insights_id" {
  description = "Resource ID of the Application Insights component (created or existing)."
  value       = var.create_application_insights ? azurerm_application_insights.this[0].id : data.azurerm_application_insights.existing[0].id
}

output "application_insights_connection_string" {
  description = "Application Insights connection string used by the SRE Agent for tracing."
  value       = var.create_application_insights ? azurerm_application_insights.this[0].connection_string : data.azurerm_application_insights.existing[0].connection_string
  sensitive   = true
}
