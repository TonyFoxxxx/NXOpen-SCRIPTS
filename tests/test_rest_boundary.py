"""REST_BOUNDARY geometry regression, plus an optional NX 2606 sample-part test."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "scripts/REST_BOUNDARY.cs"
FIXTURES = ROOT / "tests/fixtures"
FIXTURE = FIXTURES / "RestBoundary.cs"


class RestBoundaryTests(unittest.TestCase):
    def test_after_operation_source(self):
        src = SCRIPT.read_text(encoding="utf-8-sig")
        self.assertIn("Setup.Show3dWorkpiece(new CAMObject[]{Op})", src)
        self.assertIn("Setup.CreateFacetBodyForShow3d(Op)", src)
        for operation in ("GetInputIpw(", "GenerateToolPath(", ".Save(", "System.IO.", "RBQA"):
            self.assertNotIn(operation, src)

    def test_geometry_without_nx(self):
        csc = Path(os.environ.get("WINDIR", "C:/Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        if not csc.is_file():
            self.skipTest("Requires the Windows .NET Framework C# compiler")
        src = SCRIPT.read_text(encoding="utf-8-sig")
        # Use the shipping geometry code unchanged. Substitute the NX coordinate types only.
        code = """using System;
using System.Globalization;
using System.Collections.Generic;
internal struct Point3d {
    public double X,Y,Z;
    public Point3d(double x,double y,double z) { X=x;Y=y;Z=z; }
}
internal struct Vector3d { public double X,Y,Z; }
public class REST_BOUNDARY {
"""
        code += next(line for line in src.splitlines() if "internal static string F(" in line) + "\n"
        code += src[src.index("    internal sealed class Options"):src.index("    internal sealed class Context")]
        code += src[src.index("    internal struct P\n"):src.index("    // Native modal dialogs.")]
        code += "}\n" + FIXTURE.read_text(encoding="utf-8")
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            check = d / "geometry.cs"
            exe = d / "geometry.exe"
            log = d / "geometry.txt"
            check.write_text(code, encoding="utf-8-sig")
            for cmd in ([str(csc), "/nologo", "/optimize+", "/define:GEOMETRY_ONLY", "/out:" + str(exe),
                         str(check), str(FIXTURES / "ManagedTestHost.cs")], [str(exe)]):
                proc = subprocess.run(cmd, cwd=d, env=dict(os.environ, RBQA=str(log)), timeout=110,
                                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
                self.assertEqual(proc.returncode, 0, proc.stdout.decode("utf-8", "replace"))
            self.assertIn("geometry tests passed", log.read_text(encoding="utf-8-sig"))
            print(log.read_text(encoding="utf-8-sig"), flush=True)

    def test_saved_stock_in_disposable_nx_part(self):
        nx = Path(os.environ.get("UGII_BASE_DIR", ""))
        runner = nx / "NXBIN/run_journal.exe"
        sample = nx / "MACH/samples/try_nx_cam/1-Create-Tool-Path"
        if not runner.is_file() or not (sample / "hsm_setup.prt").is_file():
            self.skipTest("Requires Siemens NX and the HSM CAM sample")
        src = SCRIPT.read_text(encoding="utf-8-sig")
        entry = "public static void Main(string[] args)"
        self.assertEqual(src.count(entry), 1)
        src = src.replace(entry, """public static void Main(string[] args) {
        try { RBTest.Check(); }
        catch (Exception ex) { RBTest.Log(ex.ToString()); throw; }
    }
    internal static void InteractiveMain(string[] args)""")
        src += "\n" + FIXTURE.read_text(encoding="utf-8")
        with tempfile.TemporaryDirectory(prefix="nx-rest-", ignore_cleanup_errors=True) as tmp:
            d = Path(tmp)
            for part in sample.glob("*.prt"):
                shutil.copyfile(part, d / part.name)
            journal = d / "test.cs"
            journal.write_text(src, encoding="utf-8-sig")
            log = d / "test.txt"
            env = dict(os.environ, RBROOT=str(d), RBQA=str(log), UGII_LANG="english")
            for key, folder in (("UGII_TMP_DIR", "tmp"), ("UGII_USER_PROFILE_DIR", "profile"),
                                ("USERPROFILE", "user"), ("APPDATA", "user/AppData/Roaming"),
                                ("LOCALAPPDATA", "user/AppData/Local")):
                (d / folder).mkdir(parents=True, exist_ok=True)
                env[key] = str(d / folder)
            env["TEMP"] = env["TMP"] = env["UGII_TMP_DIR"]
            env["PATH"] = os.pathsep.join((str(nx / "NXBIN"), str(nx / "UGII"), env["PATH"]))
            proc = subprocess.run([str(runner), str(journal)], cwd=d, env=env, timeout=145,
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            result = log.read_text(encoding="utf-8-sig") if log.exists() else ""
            detail = result + "\n" + proc.stdout.decode("utf-8", "replace")[-2000:]
            self.assertEqual(proc.returncode, 0, detail)
            self.assertIn("QA COMPLETE", result, detail)
            print(result, flush=True)


if __name__ == "__main__":
    unittest.main(verbosity=2)
