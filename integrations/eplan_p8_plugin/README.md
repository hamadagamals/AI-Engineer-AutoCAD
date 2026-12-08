# AI-Engineer Copilot for EPLAN Electric P8 2022

Full-featured AI Assistant and deterministic EPLAN DataModel / HEServices bridge for **EPLAN Electric P8 2022 (`2022.0.3.17561`)**.

## Architecture

1. **In-EPLAN Ribbon & Copilot UI (`AIEngineerEplanCopilot.cs`)**:
   - Registered inside EPLAN 2022 via `RegisterScript` (compatible with EPLAN's signing policy).
   - Adds the **`AI-Engineer`** Ribbon tab (`AI Copilot`, `Quick Audit`, `API Settings`).
   - Auto-detects the active project `.elk` path and connects to `http://127.0.0.1:8788/`.
2. **External Pinned Worker & Multi-LLM Agent (`AIEngineer.Eplan.Worker.exe`)**:
   - `.NET 4.x x64` executable pinned to EPLAN 2022 via `Eplan.EplApi.Starter`.
   - Supports **Gemini / Claude / OpenAI** via DPAPI-encrypted `%APPDATA%\AI-Engineer\direct_ai_config.json`.
   - Exposes read, trace, BOM, audit, page/project property, macro insertion, device model assignment, annotation table drawing, and report generation tools.
   - Creates automatic timestamped backups (`.elk` + `.edb`) in `%LOCALAPPDATA%\AI-Engineer\eplan_backups\` before every write operation and logs every mutation to `%APPDATA%\AI-Engineer\eplan_audit.jsonl`.

## Build & Install

```powershell
# Build AIEngineer.Eplan.Worker.exe locally
.\build_eplan_plugin.ps1

# Build, install to %LOCALAPPDATA%\AI-Engineer\eplan_p8_plugin, and register Ribbon Script in EPLAN 2022
.\INSTALL-EPLAN-COPILOT.ps1
```
