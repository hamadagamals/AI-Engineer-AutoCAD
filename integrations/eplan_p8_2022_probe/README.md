# EPLAN Electric P8 2022 Integration Feasibility Probe

Diagnostic probes and test prototypes verifying how to integrate **AI-Engineer** with **EPLAN Electric P8 2022 (`2022.0.3.17561`)**.

## Verified Findings (`EPLAN Electric P8. Professional`)

1. **Compiled `.dll` Add-ins (`IEplAddIn`) require official EPLAN Developer Signing:**
   - Tested `AIEngineerEplanTestAddIn.cs` compiled for `x64` / `.NET 4.x` both unsigned (`PublicKeyToken=null`) and strong-named with a local `.snk` key.
   - EPLAN 2022 `EplanEplApiModuleGuiresu.dll` enforces: `"Only signed add-ons can be loaded."`
   - `EplanEplApiModuleu.erx` skips loading custom `IEplAddIn` DLLs that lack an official EPLAN Developer/Partner signature.

2. **Supported Architecture (Verified Working on License):**
   - **In-GUI Layer (`AIEngineerTestScript.cs`):** EPLAN C# Scripting (`RegisterScript`, `ExecuteScript`, `onMainStart`, `[DeclareAction]`, `RibbonBar`, WinForms Chat UI) compiles and registers cleanly (`EEC - Scripting Extensions(Yes)`).
   - **DataModel & Remoting Layer (`EplanApiProbeProgram.cs`):** External `.NET 4.x x64` worker pinned via `Eplan.EplApi.Starter` (`AssemblyResolver.SetEplanBinPath` + `PinToEplan`) + `Eplan.EplApi.DataModel` (`LockingStep`) + `EplanRemoteClient` connects to the active EPLAN instance (`EPLAN API Extension(Yes)`).

## Files

- `AIEngineerTestScript.cs` — EPLAN C# Script adding an `AI-Engineer` Ribbon tab/button (`AI Chat Test`) and WinForms test chat window.
- `AIEngineerEplanTestAddIn.cs` — Experimental `IEplAddIn` + `IEplAction` test DLL source (confirmed blocked without EPLAN signature).
- `CheckAddinSupport.cs` — Offline EPLAN API probe checking `STATION.EplanEplApiModule` settings and available scripting/add-in actions.
- `RegisterTestAddin.cs` — CLI utility using `Eplan.EplApi.Base.Settings` and `CommandLineInterpreter` (`RegisterScript` / `UnregisterScript` / `AsmAddIn`).
- `EplanApiProbeProgram.cs` — Offline `EplApplication` + `LockingStep` + `ProjectManager.OpenProject` verification probe.
