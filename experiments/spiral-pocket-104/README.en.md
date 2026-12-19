# SPIRAL_POCKET · V1.04 development

[Русский](README.md) | **English**

**NX 2606 experiment.** This folder contains developer sources and test fixtures. There is no installable journal here. This branch leaves the updater release unchanged. Keep test output away from production machines.

## Changes

- The `QM_SPIRAL → SPIRAL_POCKET` template uses `mill_planar → PLANAR_MILL` with operation-level **Part Boundaries**. The outer loop defines the pocket and inner loops exclude islands. You can assign the MCS directly. The calculation reads the native **Floor** in MCS coordinates.
- **Generate** calls `posttp` through `PostToolPathExit`. The module replaces cutter motions while preserving NX system and level markers. Clearing the entire path in a prototype caused error 69 on the next regeneration.
- The first interactive Generate is designed to open the spiral editor for step, radius and entry settings. Choose automatic placement or enter X, Y during generation. Launch the journal on a selected operation for geometry point picking or to reopen the settings. The MILL_USER handler remains for existing V1.03 operations.

## Evidence from 2026-12-19

The **motion replacement prototype** was tested in isolated NX 2606 sessions on synthetic geometry. Stepover changed from 3 to 2.2 mm on the same operation. The counts exclude spindle and system events.

| Pocket | Motions at 3 mm | Motions at 2.2 mm | System events preserved |
| --- | ---: | ---: | ---: |
| Rectangular with island | 4965 | 6331 | 8 |
| Circular | 5253 | 7015 | 8 |

Both tests checked CLSF and `3_Axis_Fanuc` output with `S2680 M03`, `F190` and `F810`. These are test values only. **The integrated build is still unverified.** Run the following scenarios, test first opening the dialog in interactive NX and verify material removal before release. If the exit fails to load, the operation may contain a native PLANAR_MILL path even with Repost status. Do not send it to a machine.

## Test bench

Use Windows, PowerShell 7, Python, NX 2606 with NX Open Author and UGII_BASE_DIR. Start each test from the repository root in a background session through `tools/run_tests.py`. Each test gets its own copy of the stock template, profile and log in the named folder. Run one command at a time. Investigate any failure before continuing.

```powershell
python tools/run_tests.py --timeout 240 -- pwsh -NoProfile -File experiments/spiral-pocket-104/build-and-test.ps1 five104-final NX_Spiral_Pocket.cs.in five104.inc
python tools/run_tests.py --timeout 240 -- pwsh -NoProfile -File experiments/spiral-pocket-104/build-and-test.ps1 cold104-final NX_Spiral_Pocket.cs.in cold104.inc
python tools/run_tests.py --timeout 240 -- pwsh -NoProfile -File experiments/spiral-pocket-104/build-and-test.ps1 ui104-final NX_Spiral_Pocket.cs.in ui104.inc
python tools/run_tests.py --timeout 240 -- pwsh -NoProfile -File experiments/spiral-pocket-104/build-and-test.ps1 bad104-final NX_Spiral_Pocket.cs.in bad104.inc
```

The first scenario covers five pocket shapes, a rotated MCS, regeneration and saving the test part. The second opens the result of the first test in a fresh NX process. The third checks the dialog, entry modes and report. The fourth checks for no motions with missing settings or entry inside an island, then recomputes after fixing the input. Keep local build output, generated templates and postprocessed files out of the repository.
