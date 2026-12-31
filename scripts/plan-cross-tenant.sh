#!/usr/bin/env bash
# Review-only: deliberately contains no apply, publish or remote Git operations.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"
umask 077
mkdir -p iac/.poc
chmod 700 iac/.poc
export TF_DATA_DIR="$root/iac/.poc/terraform"
# A failed refresh must never replace a previously reviewed plan or mark it ready.
rm -f iac/.poc/plan-ready.json
candidate="$(mktemp -d "$root/iac/.poc/review.XXXXXX")"
trap 'rm -rf "$candidate"' EXIT
az account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId}' -o table
terraform -chdir=iac fmt -check -recursive
terraform -chdir=iac init -input=false -lockfile=readonly -reconfigure -backend-config=path=.poc/messaging.tfstate
terraform -chdir=iac validate
terraform -chdir=iac plan -input=false -var-file=cross-tenant.local.tfvars -out="$candidate/messaging.tfplan" -no-color > "$candidate/messaging-plan.txt"
terraform -chdir=iac show -json "$candidate/messaging.tfplan" > "$candidate/messaging-plan.json"
python3 scripts/review-poc-plan.py "$candidate/messaging-plan.json"
mv "$candidate/messaging.tfplan" iac/.poc/messaging.tfplan
mv "$candidate/messaging-plan.txt" iac/.poc/messaging-plan.txt
mv "$candidate/messaging-plan.json" iac/.poc/messaging-plan.json
chmod 600 iac/.poc/messaging.tfplan iac/.poc/messaging-plan.txt iac/.poc/messaging-plan.json
python3 - <<'READY'
import datetime, hashlib, json
from pathlib import Path
plan = Path('iac/.poc/messaging.tfplan')
Path('iac/.poc/plan-ready.json').write_text(json.dumps({
    'created_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'plan_sha256': hashlib.sha256(plan.read_bytes()).hexdigest()
}, indent=2) + '\n')
READY
printf '\nReview iac/.poc/messaging-plan.txt and the cost estimate. Nothing has been deployed.\n'
