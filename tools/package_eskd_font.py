# package_eskd_font.py — verify or package the single-file ESKD journal
# SCRIPT_VERSION: V1.01
"""Verify the released font or make a versioned journal from a compatible local font."""
import argparse
import base64
import hashlib
from pathlib import Path
import re

SCRIPT_VERSION = "V1.01"
ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "scripts" / "NX_ESKD_Format_GOST_A.cs"
V111_SHA256 = "373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b"
FONT_DECL = re.compile(r'private const string BundledFontBase64\s*=\s*([^;]*);')


def verify_public_font(source):
    declarations = list(FONT_DECL.finditer(source))
    if len(declarations) != 1:
        raise ValueError("Expected exactly one bundled font in the public ESKD journal.")
    match = declarations[0]
    expression = match[1].strip()
    if not re.fullmatch(r'"[A-Za-z0-9+/=]+"(?:\s*\+\s*"[A-Za-z0-9+/=]+")*', expression):
        raise ValueError("Invalid C# expression for the bundled font.")
    data = base64.b64decode("".join(re.findall(r'"([^"]+)"', expression)), validate=True)
    if len(data) != 57764 or hashlib.sha256(data).hexdigest() != V111_SHA256:
        raise ValueError("The public ESKD release must contain the exact approved v111 font.")
    return match


def personal_source(source, font):
    version = re.fullmatch(r'// SCRIPT_VERSION: (V[1-9][0-9]*(?:\.[0-9]+)*)', source.splitlines()[1])
    if not version:
        raise ValueError("Expected the public ESKD script version header.")
    slot = verify_public_font(source)
    if source.count('private const string SCRIPT_VERSION = "' + version[1] + '";') != 1:
        raise ValueError("The ESKD version marker and constant must agree.")
    digest = hashlib.sha256(font).hexdigest()
    if digest == V111_SHA256:
        return version[1], source
    legacy = re.search(r'private const string LegacyFontSha256 = "([0-9a-f]{64})";', source)
    if not legacy or digest != legacy[1]:
        raise ValueError("Incompatible font: use the exact v111 or v110 TTF from your authorized installation.")
    payload = base64.b64encode(font).decode("ascii")
    nl = "\r\n" if "\r\n" in source else "\n"
    literals = ("            \"" + payload[i:i + 120] + "\"" for i in range(0, len(payload), 120))
    value = "private const string BundledFontBase64 =" + nl + (" +" + nl).join(literals) + ";"
    return version[1], source[:slot.start()] + value + source[slot.end():]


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
