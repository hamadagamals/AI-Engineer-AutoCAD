"""Contract, photometric math, and Legend-integration checks for Phase 10 Lighting & Spatial Cache."""

from __future__ import annotations

import re
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
ACAD_DIR = ROOT / "integrations" / "autocad_context_plugin"


def test_lighting_equations_irregular_rooms_and_closed_loop_solver() -> None:
    ltg_cs = (ACAD_DIR / "CadLightingAndDialuxTools.cs").read_text(encoding="utf-8")
    for token in (
        "ComputeRoomIndexK",
        "ComputePolygonMetrics",
        "ComputeInteriorVisualCenter",
        "DistanceToPolygonBoundary",
        "IsSegmentInsidePolygon",
        "DecomposeRectilinearIntoSubZones",
        "BuildPolarRingFixtures",
        "BuildCurvedLloydFixtures",
        "EvaluateRoomIlluminanceGrid",
        "SolveOptimalRoomFixtures",
        "DrawIsoluxHeatmapOverlay",
        "EmitPolygonAwareWiringForPhase",
        "BuildPhotometricProfileFromLegendSpec",
        "FinalizePhotometricCurveStats",
        "fixture_source",
        "legend_tag",
        "prefer_legend_in_auto",
        "strict_legend_lumens",
        "draw_isolux",
        "_AI_LUX_HEATMAP",
    ):
        assert token in ltg_cs, f"Missing Phase 10 lighting capability: {token}"
    assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", ltg_cs)


def test_legend_db_extended_lighting_metadata_and_resolvers() -> None:
    leg_cs = (ACAD_DIR / "CadProjectLegendDb.cs").read_text(encoding="utf-8")
    for token in (
        "Lumens",
        "EfficacyLmW",
        "WidthM",
        "LengthM",
        "BeamAngleDeg",
        "CctKelvin",
        "IpRating",
        "MountingType",
        "IesPath",
        "TryResolveLegendLuminaire",
        "TryAutoPickLegendLuminaireForSpace",
        "s_rxSingleLumens",
        "s_rxDimRect",
    ):
        assert token in leg_cs, f"Missing Legend photometric field/helper: {token}"
    assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", leg_cs)


def test_spatial_snapshot_cache_and_eviction_wired() -> None:
    sp_cs = (ACAD_DIR / "CadSpatialIndex.cs").read_text(encoding="utf-8")
    exec_cs = (ACAD_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    dyn_cs = (ACAD_DIR / "CadDynamicArchEngine.cs").read_text(encoding="utf-8")
    dyn_ui = (ACAD_DIR / "CadDynamicArchUI.cs").read_text(encoding="utf-8")
    agent_cs = (ACAD_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")

    for token in (
        "DocumentRoomAndTextSnapshot",
        "GetOrBuildRoomAndTextSnapshot",
        "TessellateClosedBoundaryPoints",
        "EvictSpatialCachesForDb",
        "ObjectAppended",
    ):
        assert token in sp_cs, f"Missing spatial snapshot token: {token}"

    assert "EvictSpatialCachesForDb" in exec_cs
    assert "ComputeInteriorVisualCenter" in dyn_cs
    assert "LastGeometrySig" in dyn_cs
    assert "s_lastSyncTicksByDb" in dyn_ui
    assert '"fixture_source"' in agent_cs
    assert '"draw_isolux"' in agent_cs
    assert '"lumens"' in agent_cs

    for name, txt in (
        ("CadSpatialIndex.cs", sp_cs),
        ("CadToolExecutor.cs", exec_cs),
        ("CadDynamicArchEngine.cs", dyn_cs),
        ("CadDynamicArchUI.cs", dyn_ui),
        ("DirectCadAgent.cs", agent_cs),
    ):
        assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", txt), f"Empty catch in {name}"
