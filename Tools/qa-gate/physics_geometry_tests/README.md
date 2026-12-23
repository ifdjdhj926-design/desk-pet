# Physics geometry tests (WS4 v22.7)

Offline regression tests for the WS4 changes in `UnityProject/Assets/_PetCore/Physics/SpringBoneRigBuilder.cs`.

## What it does

- Compiles the LIVE `_PetCore/**/*.cs` sources (no copied sources) into a throwaway .NET 9 console app using the
  already-installed Unity 6000.0.8f1 managed DLLs and `UnityProject/Library/ScriptAssemblies`. No Unity editor,
  no game build, no network.
- Invokes the private pure-math helpers of `SpringBoneRigBuilder` by reflection and asserts:
  - `ResolveConeAndAntiFlip`: the v22.6 order bug (antiFlip then cone lifted the tail back above the elevation cap;
    restElev 30 / cap 40 / cone 65 / reverse azimuth -> legacy 85.00 deg vs new 40.00 deg & 65.00 deg intersection),
    legacy single-constraint equivalence, idempotence, and randomized constraint satisfaction (1500 + 800 cases).
  - ZZZ front-bang geometry gate (centre rule + wedge rule boundaries, absolute lateral, `upTail > -0.045`).
  - `HasActiveConeLimit` + source wiring of `ConeLimitJointCount` (dynamic Snowbreak/ZZZ front-bang limits included).
  - `IsBindLockedCapsule` + source wiring of the Gakumas-only Kind==1 thigh bind-lock skip (normal radius push kept).
  - Game gates via `Build(null, new PetManifest { game = ... }, ...)`: zzz only enables the ZZZ path, gakumas only the
    Gakumas path, gfl2/wuwa/snowbreak/scsp/endfield enable neither; `Clear()` resets the new flags/counters.
  - schema descriptions for `limitAngleDeg` / `antiFlip` / `headAnchor`, and that all gfl2 manifests carry no tuning keys.
- Build artifacts + log: `temp/v227/ws4/build/` and `temp/v227/ws4/physics_geometry_tests.log`.

## Run

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tools/qa-gate/physics_geometry_tests/run_tests.ps1
```

Requires: .NET SDK 9 (installed at `C:\Program Files\dotnet`), Unity 6000.0.8f1 managed DLLs at
`C:\Program Files\Unity\Hub\Editor\6000.0.8f1\Editor\Data\Managed\UnityEngine` (override with `-p:UnityManagedDir=...`), and
`UnityProject/Library/ScriptAssemblies` from the existing Unity project Library (read-only).

Exit code 0 = all checks passed. The runner does NOT modify production files and does NOT run Unity.