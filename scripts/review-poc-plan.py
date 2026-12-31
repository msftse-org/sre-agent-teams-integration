#!/usr/bin/env python3
"""Reject changes outside a new messaging-only PoC; print an inventory for review."""
import json
import sys
from pathlib import Path


def review(plan):
    variables = {k: v["value"] for k, v in plan["variables"].items()}
    if variables["deployment_mode"] != "cross_tenant" or variables["backend_mode"] != "echo":
        raise ValueError("Expected cross_tenant / echo configuration")
    subscription = variables["subscription_id"]
    group = variables["resource_group_name"]
    creates = []
    for change in plan.get("resource_changes", []):
        actions = change["change"]["actions"]
        if actions not in (["create"], ["read"], ["no-op"]):
            raise ValueError(f"Unexpected {actions} at {change['address']}")
        if change["mode"] == "data":
            continue
        if any(part in change["address"] for part in ["module.sre_agent", "module.identity[", "module.rbac"]):
            raise ValueError(f"Unexpected SRE resource: {change['address']}")
        after = change["change"].get("after") or {}
        if after.get("resource_group_name", group) != group:
            raise ValueError(f"Resource outside PoC group: {change['address']}")
        scope = after.get("scope")
        if scope and not scope.lower().startswith(f"/subscriptions/{subscription}/resourcegroups/{group}/".lower()):
            raise ValueError(f"Role assignment outside PoC group: {change['address']}")
        if (after.get("tags") or {}).get("SecurityControl") == "Ignore":
            raise ValueError("Unreviewed SecurityControl exception")
        if actions == ["create"]:
            creates.append(change)
    print(f"Reviewed plan: {len(creates)} creates, no updates or deletes; messaging-only.")
    for change in creates:
        print(f"  {change['address']}")
    return creates


if __name__ == "__main__":
    review(json.loads(Path(sys.argv[1]).read_text()))
