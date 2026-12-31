# All providers are mocked: these tests never deploy or query Azure resources.
mock_provider "azurerm" {
  mock_data "azurerm_client_config" {
    defaults = {
      tenant_id       = "11111111-1111-4111-8111-111111111111"
      subscription_id = "22222222-2222-4222-8222-222222222222"
      object_id       = "44444444-4444-4444-8444-444444444444"
    }
  }
}
mock_provider "azapi" {}
mock_provider "azuread" {}
mock_provider "local" {}
mock_provider "null" {}

variables {
  subscription_id        = "22222222-2222-4222-8222-222222222222"
  deployment_tenant_id   = "11111111-1111-4111-8111-111111111111"
  bot_identity_tenant_id = "11111111-1111-4111-8111-111111111111"
  create_resource_group  = true
  create_sre_agent       = true
  tags                   = { environment = "local-test" }
}

run "existing_same_tenant_mode" {
  command = plan
  variables {
    deployment_mode = "same_tenant"
    backend_mode    = "sre"
  }
  assert {
    condition     = length(module.identity) == 1 && length(module.bot_identity) == 0
    error_message = "Same-tenant mode must retain the existing agent identity and omit the new application identity module."
  }
  assert {
    condition     = module.bot_bridge[0].bot_registration_type == "UserAssignedMSI"
    error_message = "Same-tenant registration must retain UserAssignedMSI."
  }
  assert {
    condition     = module.sre_agent.name == var.agent_name
    error_message = "The default SRE backend must remain enabled."
  }
}

run "cross_tenant_echo_omits_sre" {
  command = plan
  variables {
    functions_runtime_version = "10.0"
    deployment_mode           = "cross_tenant"
    backend_mode              = "echo"
    create_sre_agent          = false
    allowed_teams_tenant_ids  = ["33333333-3333-4333-8333-333333333333"]
  }
  assert {
    condition     = length(module.identity) == 0 && module.sre_agent.id == null && module.sre_agent.agent_endpoint == null
    error_message = "Messaging-only mode must omit SRE identity, agent and lookups."
  }
  assert {
    condition     = length(module.bot_identity) == 1 && module.bot_bridge[0].bot_registration_type == "SingleTenant"
    error_message = "Cross-tenant mode must use the app-backed SingleTenant Bot registration."
  }
}

run "perimeter_network_contract" {
  command = plan
  module {
    source = "./modules/storage_network"
  }
  variables {
    name_prefix         = "sretest"
    resource_group_name = "rg-sre-test"
    location            = "eastus2"
    storage_account_id  = "/subscriptions/22222222-2222-4222-8222-222222222222/resourceGroups/rg-sre-test/providers/Microsoft.Storage/storageAccounts/stsretest"
  }
  assert {
    condition     = azurerm_network_security_perimeter_association.storage.access_mode == "Enforced"
    error_message = "The proposed storage perimeter must enforce its access rules."
  }
  assert {
    condition     = azurerm_network_security_perimeter_access_rule.functions.direction == "Inbound" && length(azurerm_network_security_perimeter_access_rule.functions.subscription_ids) == 1 && contains(azurerm_network_security_perimeter_access_rule.functions.subscription_ids, "/subscriptions/22222222-2222-4222-8222-222222222222")
    error_message = "Only the platform subscription may be included in the inbound identity rule."
  }
  assert {
    condition     = azapi_update_resource.secured_storage.body.properties.publicNetworkAccess == "SecuredByPerimeter"
    error_message = "The storage ARM mode must be perimeter-secured, not unrestricted public access."
  }
}
