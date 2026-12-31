terraform {
  required_version = ">= 1.9.0"

  # Default remains local state; the PoC init supplies a dedicated path.
  backend "local" {}

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.20"
    }
    azapi = {
      source  = "Azure/azapi"
      version = "~> 2.2"
    }
    azuread = {
      source  = "hashicorp/azuread"
      version = "~> 3.0"
    }
    null = {
      source  = "hashicorp/null"
      version = "~> 3.2"
    }
    local = {
      source  = "hashicorp/local"
      version = "~> 2.5"
    }
  }
}

provider "azurerm" {
  subscription_id                 = var.subscription_id
  tenant_id                       = var.deployment_tenant_id
  resource_provider_registrations = var.deployment_mode == "cross_tenant" ? "none" : null
  storage_use_azuread             = var.deployment_mode == "cross_tenant"
  features {}
}

provider "azapi" {
  skip_provider_registration = var.deployment_mode == "cross_tenant"
  subscription_id            = var.subscription_id
  tenant_id                  = var.deployment_tenant_id
}

provider "azuread" {
  tenant_id = var.bot_identity_tenant_id != null ? var.bot_identity_tenant_id : var.deployment_tenant_id
}

