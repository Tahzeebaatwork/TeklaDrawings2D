# CLAUDE.md

Guidance for Claude Code in this repo. Read `PROGRESS.md` next for current state.

## Project

TeklaExtractor: a C# (.NET, x64) console tool for Tekla Structures 2026 (educational licence). It drives Tekla drawing macros and the Open API to turn precast wall drawings into engineer-quality shop drawings.

Version 1 goal: automate the manual engineer cleanup of **rebar placing pages (pages 2-3, page 2 is the main one)** for any wall the user selects. No hardcoded wall marks or bar numbers. All data comes from the model.

- Benchmarks: W10-78 (first), W10-26, W10-47.
- Reference (engineer Rev 2) PDFs: `D:\TEKLA CLIENT\kartik pasley final drawings\Paisley Tower_20260909063037 1\34100-Precast Shop Drawings\002 PIECE TICKETS\...\FOR FABRICATION\`. Rev 2 is the benchmark, not the OLD folder.
- Out of scope: page 1 (hardware), BBS page (on W10-78 that is page 3), AI Automate, watermark.

## Build

```
dotnet build TeklaExtractor.csproj -c Release -p:Platform=x64
```

Offline rule tests (no Tekla) live in the session scratchpad as small console projects (`plan_test`, `check_test`, `create_test`, `layout_test`); rebuild them when the pure rule files change.

## Key files (src/Drawings)

| File | Role |
|---|---|
| `PlacingPlanRules.cs` | Pure rules (no Tekla): keep/delete/review chains, edge chains, cut chains, callout tips, labels |
| `PlacingPlan.cs` | `--placing-plan` dry run; `ReadView` reads sets, marks and bars from a view |
| `PlacingRun1.cs` | `--placing-run1`: delete extra cut-view chains, set cut views to elevation scale |
| `PlacingRun2.cs` | `--placing-run2`: add cut chains, edge chains, callouts, section label |
| `PlacingRun3.cs` / `PlacingRun3Rules.cs` | `--placing-run3 [--dry]`: edge tags, side chain push, callout re-layout, captions, view layout, notes |
| `CalloutLayout.cs` | Callout arrangement and section centring |
| `PlacingAudit.cs` | `--placing-audit`; `FindPlacingPage` (stops if any drawing is open) |
| `PlacingCheck.cs` | Inventory, compare, BOM edge checks |
| `PlacingChainReport.cs` | `--placing-chains` JSON report |
| `NativeMarkTest.cs` | `--native-mark-test` (never saves) |
| `LocalDrawingMacroRunner.cs` | `--create-only`: runs PG1, PG2, table macros one at a time |
| `CreateOnlyRules.cs` | Flag conflicts and sheet checks |

Commands are dispatched early in `src/Program.cs`. Output goes to `Export/` (gitignored).

## Commands (user runs them in PowerShell from bin\x64\Release\net48)

```
TeklaExtractor.exe --placing-plan  --mark W10-78
TeklaExtractor.exe --placing-run1  --mark W10-78 --backup-done
TeklaExtractor.exe --placing-run2  --mark W10-78 --backup-done
TeklaExtractor.exe --placing-run3  --mark W10-78 --dry
TeklaExtractor.exe --placing-run3  --mark W10-78 --backup-done
TeklaExtractor.exe --create-only   --mark W10-78
... | Tee-Object -FilePath D:\Github\TeklaDrawings2D\Export\last_run.txt
```

## Safety rules (must follow)

- Never run the exe from the agent terminal. The user runs it and shares `Export\last_run.txt`.
- Never use `--clean-mark`. Never use `--only-sheet 3` on W10-78.
- Take a model backup (in `D:\TEKLA_BACKUP\`) before any run that changes or saves a drawing; runs need `--backup-done`.
- Never save a page that fails its checks. Every write step is committed and read back.
- Before telling the user to close Tekla, check the model is saved (`.db1` time vs drawing CreateDates). Unsaved model means new drawings vanish from the list.
- Do not recover from autosave; regenerate drawings instead.
- The user works in the original Paisley model folder (no copy).
- Only the four SP_ preset files in `D:\TEKLA CLIENT\METRIC_FIRM2021\attributes` may be read; do not browse that folder.
- Protect manual edits; the drawing must match the selected wall exactly.
- Do not commit unless asked.

## Tekla API notes

- `Mark.LoadAttributes` cannot load `.rm` rebar mark presets; build mark content in code.
- Dimension tag values read back empty even when they print; check visually in the PDF.
- The PG2 macro already draws bar-linked tagged chains in END 2 and A-A: keep and filter, do not redraw.
- Engineer presets: `SP_REBAR_DIMProp_RT_Tag` (dimension), `SP_RebarMark_Basic` (Position / x Number), `SP_RebarMark_Straight` (Diameter - Length / x Number).

## Working style

Short replies in Hinglish. Agree the plan before coding. Callout arrows point to rebar.
