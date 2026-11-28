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
