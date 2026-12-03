# package_eskd_font.py — build a personal, single-file ESKD journal
# SCRIPT_VERSION: V1
"""Package an authorized local font into one journal outside the public checkout."""
import argparse
import base64
import hashlib
from pathlib import Path
import re

SCRIPT_VERSION = "V1"
ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "scripts" / "NX_ESKD_Format_GOST_A.cs"
SLOT = 'private const string PersonalFontBase64 = "";'


def personal_source(source, font):
    version = re.fullmatch(r'// SCRIPT_VERSION: (V[1-9][0-9]*(?:\.[0-9]+)*)', source.splitlines()[1])
    if not version or source.count(SLOT) != 1:
        raise ValueError("Expected a public ESKD journal with an empty font slot.")
    if source.count('private const string SCRIPT_VERSION = "' + version[1] + '";') != 1:
        raise ValueError("The ESKD version marker and constant must agree.")
    digests = re.findall(r'private const string (?:LegacyFontSha256|FontSha256) = "([0-9a-f]{64})";', source)
    if len(set(digests)) != 2 or hashlib.sha256(font).hexdigest() not in digests:
        raise ValueError("Incompatible font: use the exact v111 or v110 TTF from your authorized installation.")
    payload = base64.b64encode(font).decode("ascii")
    nl = "\r\n" if "\r\n" in source else "\n"
    literals = ("            \"" + payload[i:i + 120] + "\"" for i in range(0, len(payload), 120))
    value = "private const string PersonalFontBase64 =" + nl + (" +" + nl).join(literals) + ";"
    return version[1], source.replace(SLOT, value)


def package(font_path, destination):
    directory = destination.resolve(strict=True)
    if not directory.is_dir() or directory == ROOT or ROOT in directory.parents:
        raise ValueError("Choose an existing private output directory outside this checkout.")
    version, text = personal_source(SOURCE.read_bytes().decode("utf-8"), font_path.read_bytes())
    output = directory / (SOURCE.stem + "_" + version + ".cs")
    with output.open("xb") as stream:
        stream.write(text.encode("utf-8"))
    return output


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", action="version", version="%(prog)s " + SCRIPT_VERSION)
    parser.add_argument("font", type=Path, help="authorized v111 or v110 .ttf")
    parser.add_argument("directory", type=Path, help="existing private directory; never use the public repository")
    args = parser.parse_args()
    try:
        print(package(args.font, args.directory))
    except (OSError, ValueError) as exc:
        parser.exit(1, str(exc) + "\n")
