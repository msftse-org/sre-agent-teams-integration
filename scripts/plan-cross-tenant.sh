#!/usr/bin/env bash
# Review-only: deliberately contains no apply, publish or remote Git operations.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"
umask 077
mkdir -p iac/.poc
chmod 700 iac/.poc
export TF_DATA_DIR="$root/iac/.poc/terraform"
az account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId}' -o table
terraform -chdir=iac fmt -check -recursive
terraform -chdir=iac init -input=false -lockfile=readonly -reconfigure -backend-config=path=.poc/messaging.tfstate
terraform -chdir=iac validate
terraform -chdir=iac plan -input=false -var-file=cross-tenant.local.tfvars -out=.poc/messaging.tfplan -no-color > iac/.poc/messaging-plan.txt
terraform -chdir=iac show -json .poc/messaging.tfplan > iac/.poc/messaging-plan.json
chmod 600 iac/.poc/messaging.tfplan iac/.poc/messaging-plan.txt iac/.poc/messaging-plan.json
python3 scripts/review-poc-plan.py iac/.poc/messaging-plan.json
printf '\nReview iac/.poc/messaging-plan.txt and the cost estimate. Nothing has been deployed.\n'
