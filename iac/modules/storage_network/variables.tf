variable "name_prefix" {
  type        = string
  description = "Short prefix for the dedicated PoC storage perimeter."
}
variable "resource_group_name" {
  type        = string
  description = "PoC resource group; no external resources are associated."
}
variable "location" {
  type        = string
  description = "Azure region for the perimeter."
}
variable "tags" {
  type        = map(string)
  description = "Reviewed resource tags without security exceptions."
}
variable "subscription_id" {
  type        = string
  description = "Tenant B subscription whose managed identities can reach storage at the network layer."
}
variable "storage_account_id" {
  type        = string
  description = "Only the new PoC storage account is associated."
}
