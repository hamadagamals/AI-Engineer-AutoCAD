"""Contract and pipeline tests for anti-hallucination architectural & MEP tools."""

from __future__ import annotations

from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
PLUGIN_DIR = ROOT / "integrations" / "autocad_context_plugin"


def test_arch_and_mep_tools_wired_into_build_and_executor() -> None:
    build_ps1 = (PLUGIN_DIR / "build.ps1").read_text(encoding="utf-8")
    assert "CadArchitecturalLayoutTools.cs" in build_ps1
    assert "CadMepDistributionTools.cs" in build_ps1
    assert build_ps1.count("CadArchitecturalLayoutTools.cs") == 2
    assert build_ps1.count("CadMepDistributionTools.cs") == 2

    executor = (PLUGIN_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    assert 'case "design_architectural_floorplan":' in executor
    assert 'case "design_electrical_floorplan":' in executor


def test_direct_agent_has_pipeline_schemas_routing_and_room_filter() -> None:
    agent_cs = (PLUGIN_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    assert '"design_architectural_floorplan"' in agent_cs
    assert '"design_electrical_floorplan"' in agent_cs
    assert '"room_name"' in agent_cs
    assert '"room_names"' in agent_cs
    assert "6t. ANTI-HALLUCINATION MULTI-STAGE ARCHITECTURAL & ELECTRICAL PIPELINE" in agent_cs
    assert "ATTACHED ARCHITECTURAL SKETCH IMAGE" in agent_cs


def test_palette_supports_sketch_upload() -> None:
    palette_cs = (PLUGIN_DIR / "PaletteCommands.cs").read_text(encoding="utf-8")
    assert "_attachSketchBtn" in palette_cs
    assert "ToggleOrPickSketchImage" in palette_cs
    assert "Select Architectural Sketch Image" in palette_cs


def test_lighting_engine_supports_room_filter_and_scale_inference() -> None:
    ltg_cs = (PLUGIN_DIR / "CadLightingAndDialuxTools.cs").read_text(encoding="utf-8")
    assert "ResolveLightingUnitsPerMeter" in ltg_cs
    assert "RoomMatchesNameFilter" in ltg_cs
    assert "IsExcludedArchitecturalBoundaryLayer" in ltg_cs
    assert "ResolveSpaceAppropriatePhotometry" in ltg_cs
    assert "LED_DOWNLIGHT_15W" in ltg_cs


def test_arch_engine_has_auto_layout_and_agent_has_lighting_guard() -> None:
    arch_cs = (PLUGIN_DIR / "CadArchitecturalLayoutTools.cs").read_text(encoding="utf-8")
    assert "BuildOptimalEgyptianCodeBands" in arch_cs
    assert "InsetRectilinearPolygon" in arch_cs
    assert "sketch_mode" in arch_cs
    agent_cs = (PLUGIN_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    assert "ReplyClaimsLightingExecution" in agent_cs
    assert '"auto_layout"' in agent_cs
    assert "STRICT VERBATIM TRACE MODE" in agent_cs


def test_phase8_1_dialux_security_and_cache_eviction_guards() -> None:
    import hashlib
    import json

    ltg_cs = (PLUGIN_DIR / "CadLightingAndDialuxTools.cs").read_text(encoding="utf-8")
    for token in (
        "DtdProcessing.Prohibit",
        "XmlResolver = null",
        "proc.Kill()",
        "pypdf",
        "fitz",
        "ReadStreamBounded",
        "CoalesceRecentUndoEntries",
    ):
        assert token in ltg_cs, f"Missing Phase 8.1 guard in CadLightingAndDialuxTools.cs: {token}"

    executor_cs = (PLUGIN_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    for token in (
        "s_archPlanByDb.Remove(key)",
        "s_legendAutoExtractedByDb.Remove(key)",
        "s_legendSuppressAutoExtractByDb.Remove(key)",
        "CoalesceRecentUndoEntries",
    ):
        assert token in executor_cs, f"Missing Phase 8.1 cache/undo guard in CadToolExecutor.cs: {token}"

    for fname in (
        "CadArchitecturalLayoutTools.cs",
        "CadProjectLegendDb.cs",
        "CadGuidedInventoryTools.cs",
    ):
        src = (PLUGIN_DIR / fname).read_text(encoding="utf-8")
        assert "EnsureDocDestroyedHook()" in src, f"Missing EnsureDocDestroyedHook() in {fname}"

    manifest = json.loads((ROOT / "package_manifest.json").read_text(encoding="utf-8"))
    files = manifest["files"]
    assert "SETUP-AI-ENGINEER.ps1" not in files
    for runtime_name in (
        "data/agent_state.json",
        "data/approvals.json",
        "data/developer_runs.json",
        "data/drafting_runs.json",
        "data/history.json",
        "data/mission.json",
        "data/settings.json",
    ):
        assert runtime_name not in files
    assert "data/switchgear_3d_catalog.json" in files
    assert "integrations/autocad_context_plugin/CadArchitecturalLayoutTools.cs" in files
    assert manifest["files"] or True  # keep existing manifest checks intact
    for rel, expected_sha in files.items():
        target = ROOT / rel
        assert target.is_file(), f"Manifest file missing on disk: {rel}"
        raw = target.read_bytes()
        actual_sha = hashlib.sha256(raw).hexdigest()
        lf_sha = hashlib.sha256(raw.replace(b"\r\n", b"\n")).hexdigest()
        crlf_sha = hashlib.sha256(raw.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")).hexdigest()
        assert expected_sha in (actual_sha, lf_sha, crlf_sha), (
            f"Manifest SHA-256 mismatch for {rel}"
        )


def test_sketch_extraction_upgrades_wired_end_to_end() -> None:
    arch_cs = (PLUGIN_DIR / "CadArchitecturalLayoutTools.cs").read_text(encoding="utf-8")
    for token in (
        "ExtractSketchFromCad",
        "explicitWindowsRaw",
        "TagEntityForReview",
        "skipAutoCircDoors",
        "bounds_m",
    ):
        assert token in arch_cs, f"Missing sketch upgrade in CadArchitecturalLayoutTools.cs: {token}"

    executor_cs = (PLUGIN_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    assert 'case "extract_sketch_from_cad":' in executor_cs

    agent_cs = (PLUGIN_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    for token in (
        '"extract_sketch_from_cad"',
        '"explicit_windows"',
        "auto_visual_self_audit",
    ):
        assert token in agent_cs, f"Missing sketch upgrade in DirectCadAgent.cs: {token}"

    palette_cs = (PLUGIN_DIR / "PaletteCommands.cs").read_text(encoding="utf-8")
    assert "Clipboard.ContainsImage()" in palette_cs
    assert "clipboard_sketch.png" in palette_cs

    draw_cmds = (PLUGIN_DIR / "DrawingExecutionCommands.cs").read_text(encoding="utf-8")
    assert "AIENG_PREVIEW_ORIG" in draw_cmds
