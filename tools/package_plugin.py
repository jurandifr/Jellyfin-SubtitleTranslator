import argparse
import json
import zipfile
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
    parser.add_argument("--version", required=True)
    parser.add_argument("--target-abi", default="10.10.0.0")
    parser.add_argument("--owner", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--assembly", required=True)
    args = parser.parse_args()

    assembly = Path(args.assembly)
    if not assembly.is_file():
        raise FileNotFoundError(f"Plugin assembly not found: {assembly}")

    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    metadata = {
        "guid": PLUGIN_GUID,
        "name": PLUGIN_NAME,
        "description": PLUGIN_DESCRIPTION,
        "overview": "Traduza legendas com um modelo local no LM Studio.",
        "owner": args.owner,
        "category": "General",
        "version": args.version,
        "targetAbi": args.target_abi,
    }

    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        archive.write(assembly, assembly.name)
        archive.writestr("meta.json", json.dumps(metadata, ensure_ascii=False, indent=2) + "\n")


if __name__ == "__main__":
    main()
