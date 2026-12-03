"""Check the bundled ESKD font, release packaging and legacy metadata migration."""
import base64
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import tempfile
import threading
import unittest
import zlib

ROOT = Path(__file__).resolve().parents[1]


def bundled_bytes(source):
    declaration = re.search(r'private const string BundledFontBase64\s*=([^;]+);', source)
    if declaration is None:
        raise AssertionError("No bundled font")
    return base64.b64decode("".join(re.findall(r'"([^"]+)"', declaration[1])), validate=True)


def source_and_recipe():
    source = (ROOT / "scripts/NX_ESKD_Format_GOST_A.cs").read_text(encoding="utf-8")
    declaration = re.search(r'private const string FontMetadataRepair\s*=\s*((?:"[A-Za-z0-9+/=]+"\s*\+?\s*)+);', source)
    if declaration is None:
        raise AssertionError("Missing metadata repair recipe")
    recipe = base64.b64decode("".join(re.findall(r'"([A-Za-z0-9+/=]+)"', declaration.group(1))), validate=True)
    return source, declaration.group(0), recipe


def metadata_changes(recipe, size):
    count = struct.unpack_from(">H", recipe)[0]
    cursor, previous_end = 2, 0
    changes = []
    for _ in range(count):
        offset, length = struct.unpack_from(">HH", recipe, cursor)
        cursor += 4
        if not (length > 0 and previous_end <= offset and offset + length <= size and cursor + length <= len(recipe)):
            raise AssertionError("Invalid metadata record")
        changes.append((offset, recipe[cursor:cursor + length]))
        cursor += length
        previous_end = offset + length
    if cursor != len(recipe):
        raise AssertionError("Trailing recipe bytes")
    return changes


def production_method(source, name):
    masked = re.sub(r'@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'|//[^\n]*|/\*[\s\S]*?\*/',
                    lambda match: " " * len(match.group()), source)
    match = re.search(r"^        private static [^\n]*\b" + name + r"\(", source, re.MULTILINE)
    if match is None:
        raise AssertionError("Missing production method " + name)
    start = masked.index("{", match.start())
    depth, end = 1, start + 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[match.start():end]


class EskdFontRepairTests(unittest.TestCase):
    def test_public_journal_contains_approved_v111_without_sidecar(self):
        source, _, recipe = source_and_recipe()
        self.assertLess(len(recipe), 4096)
        changes = metadata_changes(recipe, 57764)
        self.assertGreater(len(changes), 0)
        self.assertLess(sum(len(data) for _, data in changes), 2048)
        data = bundled_bytes(source)
        self.assertEqual(len(data), 57764)
        self.assertEqual(zlib.crc32(data), 0x4dd73259)
        self.assertEqual(hashlib.sha256(data).hexdigest(), "373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b")
        self.assertIn("NX_ESKD_GOST_A_Italic_v111".encode("utf-16-be"), data)
        self.assertIn("ASCON Ltd. All Rights Reserved.".encode("utf-16-be"), data)
        for suffix in (".ttf", ".otf"):
            self.assertEqual(list((ROOT / "scripts").rglob("*" + suffix)), [])

    def test_versioned_copy_matches_what_the_public_updater_installs(self):
        spec = importlib.util.spec_from_file_location("pack_eskd", ROOT / "tools/package_eskd_font.py")
        tool = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(tool)
        source, _, _ = source_and_recipe()
        font = bundled_bytes(source)
        slot = tool.verify_public_font(source)
        for bad in ('""', '"AA=="', '"!?"'):
            with self.assertRaises(ValueError):
                tool.verify_public_font(source[:slot.start(1)] + bad + source[slot.end(1):])
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            file = directory / "test.ttf"
            file.write_bytes(font[:-1])
            with self.assertRaises(ValueError):
                tool.package(file, directory)
            self.assertCountEqual(directory.iterdir(), [file])
            file.write_bytes(font)
            with self.assertRaises(ValueError):
                tool.package(file, ROOT / "scripts")
            result = tool.package(file, directory)
            version = source.splitlines()[1].split(": ")[1]
            self.assertEqual(result.name, tool.SOURCE.stem + "_" + version + ".cs")
            self.assertEqual(result.read_bytes(), tool.SOURCE.read_bytes())
            with self.assertRaises(FileExistsError):
                tool.package(file, directory)

    def test_actual_github_catalog_clean_install_and_upgrade_from_146(self):
        spec = importlib.util.spec_from_file_location("updater", ROOT / "scripts/NX_Update_Scripts.py")
        up = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(up)
        raw_catalog = (ROOT / "manifest.json").read_bytes()
        entry = next(e for e in json.loads(raw_catalog)["scripts"] if e["id"] == "NX_ESKD_Format_GOST_A")
        journal = (ROOT / entry["path"]).read_bytes()
        for upgrade in (False, True):
            with self.subTest(upgrade=upgrade), tempfile.TemporaryDirectory() as tmp:
                folder = Path(tmp)
                installed = folder / entry["file"]
                ini = folder / entry["config"]["file"]
                custom = b"[LastUsed]\nDeveloper=keep\n"
                if upgrade:
                    old = b'// SCRIPT_VERSION: V1.46\nclass Journal {\nprivate const string SCRIPT_VERSION = "V1.46";\n}\n'
                    installed.write_bytes(up.pack_script(old, entry["file"]))
                    ini.write_bytes(custom)
                calls = []

                def github(url, limit, cancelled=None):
                    calls.append(url)
                    if url == up.DEFAULT_MANIFEST_URL:
                        return raw_catalog
                    if url == up.RAW_ROOT + entry["path"]:
                        return journal
                    if url == up.RAW_ROOT + entry["config"]["path"]:
                        return (ROOT / entry["config"]["path"]).read_bytes()
                    raise AssertionError("Unexpected request " + url)

                settings = up.load_settings(str(folder / "NX_Update_Scripts.py"))
                settings["working_folder"] = tmp
                def row():
                    return next(r for r in up.scan_github(settings, threading.Event(), fetcher=github)
                                if r.get("remote", {}).get("id") == entry["id"])
                offer = row()
                self.assertEqual(offer["operation"], "update" if upgrade else "install")
                self.assertTrue(offer["eligible"])
                self.assertEqual(calls, [up.DEFAULT_MANIFEST_URL])
                up.apply_updates([offer], github)
                payload, metadata, dirty = up.unpack_script(installed.read_bytes())
                self.assertEqual(payload, journal)
                self.assertIsNotNone(metadata)
                self.assertFalse(dirty)
                self.assertEqual(hashlib.sha256(bundled_bytes(payload.decode())).hexdigest(),
                                 "373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b")
                self.assertEqual(ini.read_bytes(), custom if upgrade else (ROOT / entry["config"]["path"]).read_bytes())
                self.assertCountEqual(folder.iterdir(), [installed, ini])
                self.assertFalse(row()["eligible"])

    def test_production_migration_and_rejection(self):
        source, declaration, recipe = source_and_recipe()
        # Deterministic non-font bytes exercise the actual C# control flow.
        # Only the expected identities are replaced; no real font is in the fixture.
        original = bytes((i * 73 + 19) & 255 for i in range(57764))
        target = bytearray(original)
        for offset, data in metadata_changes(recipe, len(original)):
            target[offset:offset + len(data)] = data
        methods = "\n".join(production_method(source, name) for name in (
            "ReadFontUInt16", "Crc32", "FontDigestMatches", "TryNormalizeFont", "ApplyFontMetadataRepair", "ReadBundledFont"))
        constants = "\n".join([
            'private const int FontByteCount = 57764;',
            'private const uint FontCrc32 = 0x%08Xu;' % zlib.crc32(target),
            'private const uint LegacyFontCrc32 = 0x%08Xu;' % zlib.crc32(original),
            'private const string FontSha256 = "%s";' % hashlib.sha256(target).hexdigest(),
            'private const string LegacyFontSha256 = "%s";' % hashlib.sha256(original).hexdigest(),
        ])
        fixture = r'''using System;
public class Checks
{
// CONSTANTS
// RECIPE
// METHODS
static void Require(bool condition, string message)
{ if (!condition) throw new Exception(message); }
static void BadRecipe(byte[] original, byte[] recipe)
{
    try { ApplyFontMetadataRepair(original, recipe); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Malformed recipe was accepted");
}
public static void Main()
{
    foreach (System.Reflection.AssemblyName reference in typeof(Checks).Assembly.GetReferencedAssemblies())
        Require(!reference.Name.StartsWith("System.Security.Cryptography", StringComparison.Ordinal),
            "Journal requires a cryptography compiler reference");
    Require(FontDigestMatches(new byte[0], "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"),
        "Empty-input SHA-256 mismatch");
    Require(FontDigestMatches(new byte[] { 97, 98, 99 }, "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"),
        "Known SHA-256 or uppercase comparison mismatch");
    byte[] original = new byte[FontByteCount];
    for (int i = 0; i < original.Length; i++) original[i] = (byte)((i * 73 + 19) & 255);
    byte[] snapshot = (byte[])original.Clone();
    byte[] fixedBytes = TryNormalizeFont(original);
    Require(fixedBytes != null && !Object.ReferenceEquals(original, fixedBytes), "Legacy migration failed");
    Require(FontDigestMatches(fixedBytes, FontSha256), "Wrong target bytes");
    Require(Object.ReferenceEquals(fixedBytes, TryNormalizeFont(fixedBytes)), "Corrected font was not reused");
    Require(FontDigestMatches(ReadBundledFont(Convert.ToBase64String(fixedBytes)), FontSha256), "Cold install from v111");
    Require(FontDigestMatches(ReadBundledFont(Convert.ToBase64String(original)), FontSha256), "Cold install from v110");
    foreach (string corrupt in new string[] { null, "", "%!", Convert.ToBase64String(new byte[FontByteCount]) })
    {
        try { ReadBundledFont(corrupt); }
        catch (InvalidOperationException) { continue; }
        throw new Exception("Damaged packaged font was accepted");
    }
    for (int i = 0; i < original.Length; i++) Require(original[i] == snapshot[i], "Original bytes changed");
    Require(TryNormalizeFont(null) == null, "Null accepted");
    Require(TryNormalizeFont(new byte[FontByteCount - 1]) == null, "Wrong length accepted");
    Require(TryNormalizeFont(new byte[FontByteCount]) == null, "Unknown bytes accepted");
    original[FontByteCount - 1] ^= 1;
    Require(TryNormalizeFont(original) == null, "Damaged source accepted");
    fixedBytes[FontByteCount - 1] ^= 1;
    Require(TryNormalizeFont(fixedBytes) == null, "Damaged target accepted");
    Require(!FontDigestMatches(snapshot, new string('0', 64)), "Wrong SHA accepted");
    BadRecipe(snapshot, null);
    BadRecipe(snapshot, new byte[0]);
    BadRecipe(snapshot, new byte[] { 0, 1 });
    BadRecipe(snapshot, new byte[] { 0, 1, 0, 0, 0, 0 });
    BadRecipe(snapshot, new byte[] { 0, 1, 255, 255, 0, 2, 1, 2 });
    BadRecipe(snapshot, new byte[] { 0, 2, 0, 1, 0, 1, 170, 0, 1, 0, 1, 187 });
    BadRecipe(snapshot, new byte[] { 0, 0, 7 });
    BadRecipe(snapshot, new byte[] { 0, 1, 0, 0, 0, 1 });
    Console.WriteLine("Runtime SHA-256, font migration, reuse, source preservation and rejection checks passed.");
}
}'''
        fixture = fixture.replace("// CONSTANTS", constants).replace("// RECIPE", declaration).replace("// METHODS", methods)
        with tempfile.TemporaryDirectory(prefix="nx-font-repair-test-") as directory:
            path = Path(directory)
            code = path / "Checks.cs"
            code.write_text(fixture, encoding="utf-8")
            if os.name == "nt":
                compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
                exe = path / "Checks.exe"
                command = [str(compiler), "/nologo", "/out:" + str(exe), str(code)]
                run = [str(exe)]
            else:
                dotnet = shutil.which("dotnet")
                if not dotnet:
                    self.skipTest(".NET SDK required for C# font repair execution")
                project = path / "Checks.csproj"
                project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                                   '<TargetFramework>net8.0</TargetFramework><LangVersion>7.3</LangVersion>'
                                   '</PropertyGroup>'
                                   '<Target Name="ExcludeCryptoReferences" BeforeTargets="CoreCompile"><ItemGroup>'
                                   '<ReferencePath Remove="@(ReferencePath)" '
                                   'Condition="$([System.String]::Copy(\'%(ReferencePath.Filename)\').StartsWith(\'System.Security.Cryptography\'))" />'
                                   '<ReferencePathWithRefAssemblies Remove="@(ReferencePathWithRefAssemblies)" '
                                   'Condition="$([System.String]::Copy(\'%(ReferencePathWithRefAssemblies.Filename)\').StartsWith(\'System.Security.Cryptography\'))" />'
                                   '</ItemGroup></Target></Project>', encoding="ascii")
                command = [dotnet, "build", str(project), "--nologo", "-v:q"]
                run = [dotnet, str(path / "bin/Debug/net8.0/Checks.dll")]
            compiled = subprocess.run(command, capture_output=True, text=True, timeout=120)
            self.assertEqual(compiled.returncode, 0, compiled.stdout + compiled.stderr)
            result = subprocess.run(run, capture_output=True, text=True, timeout=60)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
