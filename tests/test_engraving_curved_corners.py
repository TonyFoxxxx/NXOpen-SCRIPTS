"""Run the production geometry engine on analytic engraving faces, without NX."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class EngravingCurvedCornerTests(unittest.TestCase):
    def test_sharp_curved_joints_and_tangential_fillets(self):
        self.run_fixture('EngravingCurvedCorners', 'engraving-curved-corner scenarios passed')

    def test_clipped_miters_and_curved_serifs(self):
        self.run_fixture('EngravingClippedCorners', '144 clipped-corner scenarios passed')

    def test_rounded_terminals_and_genuine_short_arms(self):
        self.run_fixture('EngravingRoundedEnds', '96 rounded-terminal scenarios passed')

    def test_tangent_return_is_one_directed_open_path(self):
        self.run_fixture('EngravingTangentReturns', '152 tangent-return scenarios passed')

    def test_bound_every_span_and_center_wall_supported_excursions(self):
        self.run_fixture('EngravingDeviation', '120 engraving-deviation scenarios passed')

    def test_measured_font_outline_retains_its_straight_shaft_and_open_bowl(self):
        self.run_fixture('EngravingMeasuredReturns', '74 measured-profile scenarios passed')

    def test_paired_walls_and_joined_bowls_in_different_orientations(self):
        self.run_fixture('EngravingWallProfiles', '130 measured wall profile scenarios passed')

    def run_fixture(self, fixture, expected):
        source = (ROOT / 'scripts/NX_PlanarMill_Select_Curves.cs').read_text(encoding='utf-8-sig')
        core = source.split('// BEGIN PORTABLE ENGRAVING CENTERLINE CORE\n', 1)[1].split('// END PORTABLE ENGRAVING CENTERLINE CORE', 1)[0]
        core += source.split('// BEGIN PORTABLE ENGRAVING ROUTING CORE\n', 1)[1].split('// END PORTABLE ENGRAVING ROUTING CORE', 1)[0]
        with tempfile.TemporaryDirectory(prefix='nx-engraving-centerline-') as folder:
            path = Path(folder)
            (path / 'Core.cs').write_text('using System;\nusing System.Collections.Generic;\nusing P=EngravingCenterlines.P;\nusing B=EngravingCenterlines.Bezier;\nusing R=EngravingCenterlines.Region;\n' + core, encoding='utf-8')
            shutil.copyfile(ROOT / 'tests/fixtures' / (fixture + '.cs'), path / 'Checks.cs')
            shutil.copyfile(ROOT / 'tests/fixtures/ManagedTestHost.cs', path / 'Host.cs')
            if os.name == 'nt':
                compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
                exe = path / 'Checks.exe'
                command = [str(compiler), '/nologo', '/codepage:65001', '/out:' + str(exe), str(path / 'Core.cs'), str(path / 'Checks.cs'), str(path / 'Host.cs')]
                run = [str(exe)]
            else:
                dotnet = shutil.which('dotnet')
                if not dotnet:
                    self.skipTest('.NET SDK required for centerline scenarios')
                project = path / 'Checks.csproj'
                project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                                   '<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
                                   '<LangVersion>7.3</LangVersion></PropertyGroup></Project>', encoding='ascii')
                command = [dotnet, 'build', str(project), '--nologo', '-v:q']
                run = [dotnet, str(path / 'bin/Debug/net8.0/Checks.dll')]
            result = subprocess.run(command, capture_output=True, text=True, timeout=120)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            result = subprocess.run(run, capture_output=True, text=True, timeout=180)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn(expected, result.stdout)


if __name__ == '__main__':
    unittest.main()
