"""Phase 12 tests: Crossing handling, parallel conduit banks, tray junctions/drops & full support hardware."""
from __future__ import annotations

import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PLUGIN_DIR = ROOT / "integrations" / "autocad_context_plugin"
SHOP_ENGINE_CS = PLUGIN_DIR / "CadElectricalShopDrawingEngine.cs"
SHOP_ADV_CS = PLUGIN_DIR / "CadShopDrawingAdvancedOps.cs"
SHOP_UI_CS = PLUGIN_DIR / "CadElectricalShopDrawingUI.cs"
BOQ_CS = PLUGIN_DIR / "CadLiveBoqAndManpowerEngine.cs"
AGENT_CS = PLUGIN_DIR / "DirectCadAgent.cs"
BUILD_PS1 = PLUGIN_DIR / "build.ps1"
SETUP_PS1 = ROOT / "SETUP-AI-ENGINEER.ps1"
ACCORE_VERIFIER_CS = ROOT / "tests" / "autocad_accore_harness" / "AcCoreRegressionVerifier.cs"
ACCORE_PS1 = ROOT / "scripts" / "run_autocad_accore_tests.ps1"


def _seg_intersect_2d(ax: float, ay: float, bx: float, by: float, cx: float, cy: float, dx: float, dy: float):
    r_x, r_y = bx - ax, by - ay
    s_x, s_y = dx - cx, dy - cy
    denom = r_x * s_y - r_y * s_x
    if abs(denom) < 1e-9:
        return None
    qmpx, qmpy = cx - ax, cy - ay
    t = (qmpx * s_y - qmpy * s_x) / denom
    u = (qmpx * r_y - qmpy * r_x) / denom
    if 0.0 <= t <= 1.0 and 0.0 <= u <= 1.0:
        return (ax + t * r_x, ay + t * r_y, t, u)
    return None


def _compute_trapeze_hardware(length_m: float, clamp_spacing_m: float, slab_h: float, mount_h: float, width_m: float):
    stations = max(1, math.ceil(length_m / max(0.40, clamp_spacing_m)))
    rod_len_each = max(0.25, slab_h - mount_h + 0.15)
    rods_pcs = stations * 2
    rods_total_m = round(rods_pcs * rod_len_each, 2)
    fischer = stations * 2
    unistrut_m = round(stations * (width_m + 0.15), 2)
    nuts_sets = stations * 4
    return {
        "stations": stations,
        "rods_pcs": rods_pcs,
        "rods_total_m": rods_total_m,
        "fischer": fischer,
        "unistrut_m": unistrut_m,
        "nuts_sets": nuts_sets,
    }


def test_phase12_shop_advanced_contracts_present():
    engine_src = SHOP_ENGINE_CS.read_text(encoding="utf-8")
    adv_src = SHOP_ADV_CS.read_text(encoding="utf-8")
    ui_src = SHOP_UI_CS.read_text(encoding="utf-8")
    boq_src = BOQ_CS.read_text(encoding="utf-8")
    agent_src = AGENT_CS.read_text(encoding="utf-8")
    build_src = BUILD_PS1.read_text(encoding="utf-8")
    setup_src = SETUP_PS1.read_text(encoding="utf-8")
    accore_src = ACCORE_VERIFIER_CS.read_text(encoding="utf-8")
    accore_ps1 = ACCORE_PS1.read_text(encoding="utf-8")

    # Engine extensions
    for tok in (
        "CrossingMode",
        "CrossingGapM",
        "SlabHeightM",
        "MountElevationM",
        "ThreadedRodSize",
        "IncludeSupportHardwareInBoq",
        "ShopTrayFittingRecord",
        "TrayFittings",
        "VisualBreakIntervalsM",
        "CrossingArcHandles",
        "CrossingsResolvedCount",
        "HangerStationsCount",
        "ThreadedRodTotalM",
        "FischerAnchorsCount",
        "UnistrutChannelTotalM",
        "NutsAndWashersSetsCount",
        "VerticalTrayRunM",
        '"resolve_crossings"',
        '"route_parallel_bank"',
        '"branch_from_bank"',
        '"add_tray_branch"',
        '"add_tray_vertical_drop"',
    ):
        assert tok in engine_src, f"Missing token {tok} in CadElectricalShopDrawingEngine.cs"

    # Advanced ops
    for fn in (
        "RouteCrossingHit",
        "FindRouteCrossings",
        "RenderSpanWithVisualBreaks",
        "ResolveRouteCrossingsAndTrayJunctions",
        "ExecuteResolveCrossingsAction",
        "ComputeParallelOffsetVertices",
        "ExecuteRouteParallelBank",
        "ExecuteBranchFromBank",
        "FormatTrayFittingLabelAr",
        "DrawTrayFittingSymbolInDwg",
        "ExecuteAddTrayBranch",
        "ExecuteAddTrayVerticalDrop",
        "ComputeRouteSupportHardware",
    ):
        assert fn in adv_src, f"Missing method/class {fn} in CadShopDrawingAdvancedOps.cs"

    # UI commands & cascading menu
    for ui_tok in (
        'CommandMethod("AIENGSHOPBANK"',
        'CommandMethod("AIENGTRAYFIT"',
        "active_cuts_existing",
        "existing_cuts_active",
        "jumper_arc",
    ):
        assert ui_tok in ui_src, f"Missing UI token {ui_tok} in CadElectricalShopDrawingUI.cs"

    # Live BOQ & Manpower extensions
    for boq_tok in (
        "elec_support_hanger_ea",
        "elec_tray_fitting_ea",
        "hanger_stations_ea",
        "threaded_rods_total_m",
        "fischer_anchors_total_ea",
        "unistrut_total_m",
        "tray_fittings_total_ea",
        "parallel_banks_count",
    ):
        assert boq_tok in boq_src, f"Missing BOQ metric/norm {boq_tok} in CadLiveBoqAndManpowerEngine.cs"

    # DirectCadAgent schema, prompts & router keywords
    for agent_tok in (
        "AIENGSHOPBANK",
        "AIENGTRAYFIT",
        "'resolve_crossings'",
        "'route_parallel_bank'",
        "'branch_from_bank'",
        "'add_tray_branch'",
        "'add_tray_vertical_drop'",
        "crossing_mode",
        "conduit_count",
        "branch_width_mm",
        "elevation_delta_m",
        "threaded_rod_size",
    ):
        assert agent_tok in agent_src, f"Missing agent schema/prompt token {agent_tok}"

    assert build_src.count("CadShopDrawingAdvancedOps.cs") >= 2
    assert setup_src.count('Global="AIENGSHOPBANK"') >= 2
    assert setup_src.count('Global="AIENGTRAYFIT"') >= 2
    assert "TEST23=OK" in accore_src and "TEST24=OK" in accore_src
    assert "TEST23" in accore_ps1 and "TEST24" in accore_ps1


def test_crossing_geometry_and_support_hardware_math():
    # Crossing at (5,0) between [0,0]->[10,0] and [5,-3]->[5,3]
    hit = _seg_intersect_2d(0.0, 0.0, 10.0, 0.0, 5.0, -3.0, 5.0, 3.0)
    assert hit is not None
    ix, iy, t, u = hit
    assert abs(ix - 5.0) < 1e-6 and abs(iy - 0.0) < 1e-6
    assert abs(t - 0.5) < 1e-6 and abs(u - 0.5) < 1e-6

    # Parallel 4-conduit bank @ 0.08m spacing over 10m with 1.5m clamps, 3.6m slab, 3.0m mount
    span_w = (4 - 1) * 0.08 + 0.025  # 0.265m between outer conduits
    hw = _compute_trapeze_hardware(10.0, 1.5, 3.6, 3.0, span_w)
    assert hw["stations"] == 7
    assert hw["rods_pcs"] == 14
    assert abs(hw["rods_total_m"] - 10.5) < 1e-6
    assert hw["fischer"] == 14
    assert hw["nuts_sets"] == 28
    assert abs(hw["unistrut_m"] - round(7 * (span_w + 0.15), 2)) < 1e-6
