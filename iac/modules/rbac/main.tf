variable "agent_principal_id" {
  type        = string
  description = "Principal ID of the agent's user-assigned managed identity."
  default     = null
}

variable "manage_identity_rbac" {
  type        = bool
  description = "Whether to manage the agent identity's read-only roles (subscription Reader + per-RG roles). Set false when bringing your own SRE Agent, which already has its own identity and RBAC."
  default     = true
}

variable "manage_all_resource_groups" {
  type        = bool
  description = "Whether specialized read-only roles are assigned at subscription scope for inheritance by every resource group."
  default     = false
}

variable "subscription_id" {
  type        = string
  description = "Subscription ID where the agent receives the Reader role."
}

variable "managed_resource_group_ids" {
  type        = list(string)
  description = "Resource group IDs the agent's managed identity gets read-only roles on."
}

variable "agent_id" {
  type        = string
  description = "Resource ID of the SRE Agent (scope for user-facing SRE Agent roles)."
}

variable "approved_group_object_id" {
  type        = string
  description = "Entra security group object ID granted the 'SRE Agent User' role. Empty to skip."
}

# Read-only roles the agent needs to investigate resources (mirrors the roles the
# portal wizard assigns for a Reader-level agent). Applied to every managed RG.
locals {
  reader_roles = [
    "Reader",
    "Monitoring Reader",
    "Log Analytics Reader",
    "Azure Kubernetes Service Cluster User Role",
  ]

  # Cartesian product of (managed RG) x (role) keyed for for_each stability.
  subscription_diagnostic_roles = var.manage_identity_rbac && var.manage_all_resource_groups ? toset([
    "Monitoring Reader",
    "Log Analytics Reader",
    "Azure Kubernetes Service Cluster User Role",
  ]) : toset([])

  rg_role_assignments = var.manage_identity_rbac && !var.manage_all_resource_groups ? {
    for pair in setproduct(var.managed_resource_group_ids, local.reader_roles) :
    "${pair[0]}|${pair[1]}" => {
      scope = pair[0]
      role  = pair[1]
    }
  } : {}
}

resource "azurerm_role_assignment" "agent_subscription_reader" {
  count = var.manage_identity_rbac ? 1 : 0

  scope                = "/subscriptions/${var.subscription_id}"
  role_definition_name = "Reader"
  principal_id         = var.agent_principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "agent_subscription_diagnostic_roles" {
  for_each = local.subscription_diagnostic_roles

  scope                = "/subscriptions/${var.subscription_id}"
  role_definition_name = each.value
  principal_id         = var.agent_principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "agent_reader" {
  for_each = local.rg_role_assignments

  scope                = each.value.scope
  role_definition_name = each.value.role
  principal_id         = var.agent_principal_id
  principal_type       = "ServicePrincipal"
}

# Allow an approved Entra security group to use (chat / @mention) the agent.
resource "azurerm_role_assignment" "agent_users" {
  count = var.approved_group_object_id == "" ? 0 : 1

  scope                = var.agent_id
  role_definition_name = "SRE Agent Standard User"
  principal_id         = var.approved_group_object_id
  principal_type       = "Group"
}
