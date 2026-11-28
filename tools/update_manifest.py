import argparse
import json
from pathlib import Path


PLUGIN_GUID = "5c09f8ac-a8e3-48be-8f5a-1b61d83de7db"
PLUGIN_NAME = "Tradutor de legendas"
PLUGIN_DESCRIPTION = (
    "Traduz legendas SRT externas e faixas de texto embutidas usando um servidor "
    "local compatível com a API OpenAI, como o LM Studio. Criado por @jurandifr "
    "(https://www.linkedin.com/in/jurandifr/)."
)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--manifest", default="manifest.json")
    parser.add_argument("--version", required=True)
    parser.add_argument("--target-abi", default="10.10.0.0")
    parser.add_argument("--owner", required=True)
    parser.add_argument("--source-url", required=True)
    parser.add_argument("--checksum", required=True)
    parser.add_argument("--timestamp", required=True)
    parser.add_argument("--changelog", default="")
    args = parser.parse_args()

    manifest_path = Path(args.manifest)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    plugin = next((entry for entry in manifest if entry.get("guid") == PLUGIN_GUID), None)
    if plugin is None:
        plugin = {
            "guid": PLUGIN_GUID,
            "name": PLUGIN_NAME,
            "description": PLUGIN_DESCRIPTION,
            "overview": "Traduza legendas com um modelo local no LM Studio. Criado por @jurandifr.",
            "category": "General",
            "versions": [],
        }
        manifest.append(plugin)

    plugin["owner"] = args.owner
    versions = plugin.setdefault("versions", [])
    versions[:] = [entry for entry in versions if entry.get("version") != args.version]
    versions.insert(
        0,
        {
            "version": args.version,
            "changelog": args.changelog,
            "targetAbi": args.target_abi,
            "sourceUrl": args.source_url,
            "checksum": args.checksum,
            "timestamp": args.timestamp,
        },
    )
    manifest_path.write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )


if __name__ == "__main__":
    main()
