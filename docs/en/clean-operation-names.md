# Clean operation names

[Русский](../clean-operation-names.md) | **English**

The [`NX_Clean_Operation_Names.cs`](../../scripts/NX_Clean_Operation_Names.cs) **V1.01** journal cleans the names of all CAM operations in the work part.

## Latest release

**V1.01 · 2026-12-20**

Each base name now has a single counter in Program Order. Changes in depth, missing Z values, different folders and intervening operations with other names no longer interrupt the sequence. For example, after `CHIST_15_Z-0.611`, the next `CHIST` operation at depth −4.988 becomes `CHIST_16_Z-4.988`.

An existing number before Z on the first operation sets the starting index. This preserves sequences starting at `_1`. The same rule applies to every base name.

## How the journal builds a name

1. The journal identifies a numeric Z suffix even when it precedes `_COPY` or `_INSTANCE_1`. It keeps the original sign, decimal separator, precision and trailing zeros. Supported forms include `Z-33.8046`, `Z0`, `Z+2.500` and `Z-1,25`. The journal never calculates depth or adds a missing Z.
2. It removes trailing chains of `_COPY`, `_INSTANCE`, `_INSTANT`, `_DUPLICATE`, `_КОПИЯ` and `_ЭКЗЕМПЛЯР` with their counters, including `_COPY2` and `_INSTANCE_1`. Matching ignores case. It preserves `COPY_MILL`, `MILL_COPY_FINISH`, `STEP_2_FINISH`, `D11`, `3D`, `14H7`, `R1`, `NEW` and `MIRROR`.
3. It groups base names case-insensitively. A single positive integer between the first operation’s base name and its Z suffix sets the starting index. Otherwise the sequence starts with the bare name where available, followed by `_1`, `_2` and so on. Numbers following `COPY` or `INSTANCE` never set the starting index.
4. Each subsequent operation with that base name receives the next counter before its own Z. Program Order determines the new counters. Without Z, a single `KARMAN_CHERN_DORAB_2` becomes `KARMAN_CHERN_DORAB`. The journal cannot distinguish a manually entered trailing integer from an old duplicate counter.

### Examples in tree order

| Before | After |
| --- | --- |
| `PLSK_CHIST_1_Z-0.611` | `PLSK_CHIST_1_Z-0.611` |
| `PLSK_CHIST_2_Z-3.207` | `PLSK_CHIST_2_Z-3.207` |
| `PLSK_CHIST_3_Z-4.53` | `PLSK_CHIST_3_Z-4.53` |
| `PROFILE_3D` | `PROFILE_3D` |
| `PROFILE_3D_INSTANCE_1` | `PROFILE_3D_1` |
| `PROFILE_3D_COPY_COPY_Z-2.500` | `PROFILE_3D_2_Z-2.500` |
| `ФАСКА_45ГР_Z0` | `ФАСКА_45ГР_Z0` |
| `PROFILE_3D_Z-7.2_COPY` | `PROFILE_3D_3_Z-7.2` |
| `ФАСКА_45ГР_Z+1,50_INSTANCE` | `ФАСКА_45ГР_1_Z+1,50` |
| `FACE_7_Z-2.5_COPY_1` | `FACE_7_Z-2.5` |
| `FACE_INSTANCE` | `FACE_8` |
| `PREDV_D11_Z-33.8046` | `PREDV_D11_Z-33.8046` |
| `PREDV_D11_Z-10.15_COPY` | `PREDV_D11_1_Z-10.15` |

### If V1 has already removed numbers

Run V1.01 to continue numbering across a depth change using preceding operations with the same base name. If the first operation lost its starting number, the depth alone cannot recover it. To start at `_1`, restore `_1` before Z on the first operation and run V1.01.

## Run

1. In the updater, click **«Проверить» (Check)**, select **«Очистка названий операций» (Clean operation names)** and click **«Применить выбранное» (Apply selected)**.
2. Open the intended work part with a CAM setup.
3. Run `NX_Clean_Operation_Names.cs` through **Tools → Journal → Play** or a custom button.
4. Renaming starts immediately for the entire work part. No selection is required and selection does not limit the scope.
5. The result shows the number of renamed operations and the first ten changes. **Ctrl+Z** undoes the complete run.

Numbering follows the **Program Order** tree, including nested groups, regardless of the active navigator view. Operations absent from that tree are processed afterwards in CAM collection order. Generated and ungenerated operations and instances are all included.

## Collisions and repeat runs

Uniqueness is case-insensitive across the entire work part. Names occupied by folders, tools, geometry or methods are skipped, so numbering may have gaps. For example, if a tool is named `MILL`, the first operation receives `MILL_1`.

If operations, tree order and CAM group names are unchanged, repeating the journal does not rename clean operations or create another undo mark. Deleting or rearranging operations can change their counters to reflect the new order.

## Project changes and limitations

- Only operation names are changed. Operations are not recreated. Tools, groups, geometry, methods and toolpaths are not deleted or recalculated.
- No files, logs, INI settings or attributes are created. The journal does not save the PRT automatically. Save normally to keep the result.
- Swaps use temporary object names in NX memory. Only final names remain after success. No temporary files are involved.
- A rejected or truncated name triggers rollback of the entire run and verification of the original names. If NX cannot complete undo, the result explicitly reports that failure.
- A navigator refresh failure does not undo successful renaming. Refresh the tree manually.
- This is a standalone journal. Zmin, Setup sheets, Postprocessing and the selected-operation renaming journal are unchanged.

## Validation

A separate **Designcenter 2606** batch session on a copy of a CAM template with 52 operations verified numbering across depths, suffix cleanup, repeat execution and undo. Undo restored the original names and object tags. The batch test logged messages and did not exercise the interactive dialog or production parts.

Automated checks cover 5,000 mixed names, traversal order, collisions with CAM groups, exact Z preservation, renaming failures and incomplete rollback.
