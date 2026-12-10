"""Contract, conduit-fill, Arch BOQ, Manpower, and AI flexibility checks for Phase 11."""

from __future__ import annotations

import re
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
ACAD_DIR = ROOT / "integrations" / "autocad_context_plugin"


def test_phase11_build_and_bundle_registration() -> None:
    boq_cs = ACAD_DIR / "CadLiveBoqAndManpowerEngine.cs"
    assert boq_cs.is_file(), "Missing CadLiveBoqAndManpowerEngine.cs"

    build_ps1 = (ACAD_DIR / "build.ps1").read_text(encoding="utf-8")
    assert build_ps1.count("CadLiveBoqAndManpowerEngine.cs") == 2, (
        "CadLiveBoqAndManpowerEngine.cs must compile into both Context and Standalone DLLs"
    )

    setup_ps1 = (ROOT / "SETUP-AI-ENGINEER.ps1").read_text(encoding="utf-8")
    for cmd in ("AIENGSHOPWIRE", "AIENGSHOPDEV", "AIENGARCHBOQ", "AIENGMANPOWER"):
        assert setup_ps1.count(f'Global="{cmd}"') == 2, f"Missing PackageContents command {cmd} in net4x/net8"


def test_shop_drawing_two_pass_fill_devices_and_context_menu() -> None:
    shop_eng = (ACAD_DIR / "CadElectricalShopDrawingEngine.cs").read_text(encoding="utf-8")
    for token in (
        "ComputeConduitFillCheck",
        "TryAssignConductorsToExistingRoute",
        "TryAddFlexibleWhip",
        "TryDeleteShopRoute",
        "PlaceShopDeviceOnPlan",
        "CollectLiveDrawingDevicesForShopBoq",
        "ShopDeviceRecord",
        "FlexibleDropLengthM",
        "PullBoxRecommended",
        "ConduitFillPercent",
        '"empty"',
        '"assign_wires_to_route"',
        '"add_flexible_whip"',
        '"place_device"',
        '"delete_route"',
        '"check_conduit_fill"',
    ):
        assert token in shop_eng, f"Missing Shop Drawing Phase 11 feature: {token}"

    shop_ui = (ACAD_DIR / "CadElectricalShopDrawingUI.cs").read_text(encoding="utf-8")
    for token in (
        "OnDatabaseObjectErased",
        "AIENGSHOPWIRE",
        "AIENGSHOPDEV",
        "PromptShopDeviceKindMenuAtCursor",
        "_btnModeConduit",
        "_btnModeWires",
        "_btnModeCable",
        "HasShopTrackedXData",
    ):
        assert token in shop_ui, f"Missing Shop UI context-aware feature: {token}"


def test_live_arch_boq_manpower_safe_formulas_and_wiring() -> None:
    boq_cs = (ACAD_DIR / "CadLiveBoqAndManpowerEngine.cs").read_text(encoding="utf-8")
    for token in (
        "ComputeArchitecturalFinishesTakeoff",
        "TessellateDynVerticesM",
        "EvaluateSafeMathFormula",
        "BuildLiveMetricsVariables",
        "ComputeManpowerSchedule",
        "BuildArchBoqSheets",
        "BuildManpowerSheet",
        "DrawGypsumZoneInDwg",
        "TryRefreshLiveArchBoqIfActive",
        "TryRefreshLiveManpowerIfActive",
        "ExecuteProjectBoqAndManpower",
        "_AI_ARCH_BOQ_TABLE",
        "_AI_MANPOWER_TABLE",
        "_AI_GYPSUM_ZONES",
    ):
        assert token in boq_cs, f"Missing BOQ/Manpower capability: {token}"

    leg_cs = (ACAD_DIR / "CadProjectLegendDb.cs").read_text(encoding="utf-8")
    assert '"boq_manpower_config"' in leg_cs
    assert "BoqManpowerConfigToDict" in leg_cs

    dyn_cs = (ACAD_DIR / "CadDynamicArchEngine.cs").read_text(encoding="utf-8")
    assert "TryRefreshLiveArchBoqIfActive" in dyn_cs

    dyn_ui = (ACAD_DIR / "CadDynamicArchUI.cs").read_text(encoding="utf-8")
    assert "AIENGARCHBOQ" in dyn_ui
    assert "AIENGMANPOWER" in dyn_ui

    exec_cs = (ACAD_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    assert 'case "project_boq_and_manpower":' in exec_cs
    assert "EvictBoqManpowerCacheForDb" in exec_cs

    agent_cs = (ACAD_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    assert '"project_boq_and_manpower"' in agent_cs
    assert "set_productivity_norm" in agent_cs
    assert "set_custom_rule" in agent_cs

    shop_eng_txt = (ACAD_DIR / "CadElectricalShopDrawingEngine.cs").read_text(encoding="utf-8")
    shop_ui_txt = (ACAD_DIR / "CadElectricalShopDrawingUI.cs").read_text(encoding="utf-8")
    for name, txt in (
        ("CadLiveBoqAndManpowerEngine.cs", boq_cs),
        ("CadElectricalShopDrawingEngine.cs", shop_eng_txt),
        ("CadElectricalShopDrawingUI.cs", shop_ui_txt),
        ("DirectCadAgent.cs", agent_cs),
    ):
        assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", txt), f"Empty catch found in {name}"
