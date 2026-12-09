"""Verify assigned boundaries with Siemens NX on a disposable copy of its planar template."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class AssignedBoundariesTests(unittest.TestCase):
    def test_pattern_in_one_operation(self):
        nx = Path(os.environ.get("UGII_BASE_DIR", ""))
        runner = nx / "NXBIN/run_journal.exe"
        template = nx / "MACH/resource/template_part/metric/mill_planar.prt"
        if not runner.is_file() or not template.is_file():
            self.skipTest("An installed Siemens NX and its metric mill_planar template are required")
        src = (ROOT / "scripts/PATTERN_CURVE.cs").read_text(encoding="utf-8-sig")
        entry = "    public static void Main(string[] args)"
        self.assertEqual(src.count(entry), 1)
        src = src.replace(entry, """    public static void Main(string[] args) {
            try { AssignedFixture.Run(); }
            catch (Exception ex) { AssignedFixture.Say(ex.ToString()); throw; }
        }
        private static void InteractiveMain(string[] args)""")
        append = "uf.Cambnd.AppendBndFromCurve(op.Tag,AssignedCatalog.Kinds[r],tags.Length,tags,ref w.Plane,app);"
        self.assertEqual(src.count(append), 1)
        src = src.replace(append, append + " AssignedFixture.AfterAppend();")
        start = src.index("    internal bool PickPoint(int index)")
        end = src.index("    internal bool PickPlane()", start)
        picker = src[start:end]
        for method in ("LockUgAccess", "PointConstruct", "UnlockUgAccess"):
            picker = picker.replace("Uf.Ui." + method, "AssignedFixture." + method)
        src = src[:start] + picker + src[end:]
        src += "\n" + (ROOT / "tests/fixtures/PatternCurveOperation.cs").read_text(encoding="utf8")
        with tempfile.TemporaryDirectory(prefix="nx-pattern-operation-", ignore_cleanup_errors=True) as tmp:
            wd = Path(tmp)
            (wd / "temp").mkdir()
            (wd / "profile").mkdir()
            shutil.copyfile(template, wd / "sample.prt")
            journal = wd / "test.cs"
            journal.write_text(src, encoding="utf8")
            env = dict(os.environ, PC_QA=tmp, UGII_TMP_DIR=str(wd / "temp"),
                       UGII_USER_PROFILE_DIR=str(wd / "profile"))
            proc = subprocess.run([str(runner), str(journal)], cwd=wd, env=env,
                                  capture_output=True, timeout=170)
            result = wd / "result.txt"
            report = result.read_text(encoding="utf-8-sig") if result.is_file() else ""
            self.assertEqual(proc.returncode, 0, report + (proc.stdout + proc.stderr).decode("utf8", "replace"))
            self.assertIn("ALL CHECKS PASSED", report)


if __name__ == "__main__":
    unittest.main()
