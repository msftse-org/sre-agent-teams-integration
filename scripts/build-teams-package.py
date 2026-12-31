#!/usr/bin/env python3
"""Build the existing three-file Teams package; cross-tenant PoC uses personal scope."""
import argparse
import json
import re
import struct
import uuid
import zipfile
from pathlib import Path


def build(bot_id, output, cross_tenant=False, app_id=None, version=None):
    root = Path(__file__).resolve().parents[1]
    bot_id = str(uuid.UUID(bot_id))
    if uuid.UUID(bot_id).int == 0:
        raise ValueError("Bot application ID must not be empty")
    manifest = json.loads((root / "teams-app/manifest.template.json").read_text().replace("__BOT_APP_ID__", bot_id))
    manifest["id"] = str(uuid.UUID(app_id)) if app_id else (
        str(uuid.uuid5(uuid.NAMESPACE_URL, f"sre-teams-cross-tenant:{bot_id}")) if cross_tenant else bot_id)
    if cross_tenant:
        if manifest["id"] == bot_id:
            raise ValueError("The PoC Teams app ID must be distinct from the bot ID")
        manifest["name"] = {"short": "SRE Cross-Tenant PoC", "full": "SRE Cross-Tenant Messaging PoC"}
        manifest["description"] = {
            "short": "Test authenticated cross-tenant Teams messaging.",
            "full": "Messaging-only PoC: immediate echo and queued proactive echo. No SRE investigation is performed."
        }
        manifest["version"] = version or "2.0.0"
        manifest["bots"][0]["scopes"] = ["personal"]
        manifest["bots"][0]["commandLists"] = [{
            "scopes": ["personal"],
            "commands": [{"title": "echo", "description": "Test immediate and queued echo replies"}]
        }]
        # Normal bot replies to an installed personal chat do not need extra manifest permissions.
        manifest.pop("permissions", None)
    elif version:
        manifest["version"] = version
    if not re.fullmatch(r"\d+\.\d+\.\d+", manifest["version"]):
        raise ValueError("Manifest version must be three numeric components")
    output = Path(output)
    if output.suffix.lower() != ".zip":
        raise ValueError("Output must be a .zip file")
    output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as package:
        package.writestr("manifest.json", json.dumps(manifest, indent=2) + "\n")
        for name, expected in [("color.png", (192, 192)), ("outline.png", (32, 32))]:
            data = (root / "teams-app" / name).read_bytes()
            if data[:8] != b"\x89PNG\r\n\x1a\n" or struct.unpack(">II", data[16:24]) != expected:
                raise ValueError(f"{name} must be a {expected[0]}px PNG")
            package.writestr(name, data)
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bot-app-id", required=True, help="Bot application client ID, not the federation UAMI client ID")
    parser.add_argument("--app-id", help="Optional distinct Teams app GUID; default is deterministic from the bot ID")
    parser.add_argument("--cross-tenant", action="store_true")
    parser.add_argument("--version")
    parser.add_argument("--output", default="teams-app/sre-agent-teams.zip")
    args = parser.parse_args()
    manifest = build(args.bot_app_id, args.output, args.cross_tenant, args.app_id, args.version)
    print(f"Created {args.output}: app {manifest['id']}, version {manifest['version']}, personal-only={args.cross_tenant}")


if __name__ == "__main__":
    main()
