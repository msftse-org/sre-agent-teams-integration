variable "name_prefix" {
  type        = string
  description = "Short prefix for the bot federation identity."
}
variable "display_name" {
  type        = string
  description = "Display name of the bot application registration."
}
variable "tenant_id" {
  type        = string
  description = "Entra tenant hosting both the application and its managed identity."
}
variable "resource_group_name" {
  type        = string
  description = "Resource group for the federation managed identity."
}
variable "location" {
  type        = string
  description = "Azure region for the managed identity."
}
variable "tags" {
  type        = map(string)
  description = "Reviewed resource tags."
}
