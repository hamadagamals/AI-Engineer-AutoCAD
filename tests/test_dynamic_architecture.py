"""Contract & architecture verification tests for Phase 8.3 fixes and Phase 9 Dynamic Architecture."""

from __future__ import annotations

import json
import re
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
ACAD_DIR = ROOT / "integrations" / "autocad_context_plugin"


def test_dynamic_architecture_wired_into_build_executor_agent_and_setup() -> None:
    engine_cs = ACAD_DIR / "CadDynamicArchEngine.cs"
    ui_cs = ACAD_DIR / "CadDynamicArchUI.cs"
    assert engine_cs.is_file(), "Missing CadDynamicArchEngine.cs"
    assert ui_cs.is_file(), "Missing CadDynamicArchUI.cs"

    build_ps1 = (ACAD_DIR / "build.ps1").read_text(encoding="utf-8")
    assert build_ps1.count("CadDynamicArchEngine.cs") == 2
    assert build_ps1.count("CadDynamicArchUI.cs") == 2

    executor_cs = (ACAD_DIR / "CadToolExecutor.cs").read_text(encoding="utf-8")
    assert 'case "dynamic_architecture":' in executor_cs
    assert "s_dynArchStateByDb.Remove(key)" in executor_cs
    assert "ShopDrawingCommands.OnDocumentDestroyed" in executor_cs
    assert "DynamicArchCommands.OnDocumentDestroyed" in executor_cs

    agent_cs = (ACAD_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    assert '"dynamic_architecture"' in agent_cs
    assert "6v. ON-DEMAND DYNAMIC LEGO ROOMS" in agent_cs
    assert 'n == "dynamic_architecture"' in agent_cs

    setup_ps1 = (ROOT / "SETUP-AI-ENGINEER.ps1").read_text(encoding="utf-8")
    for cmd in (
        "AIENGSHOP",
        "ESHOP",
        "AIENGSHOPBOX",
        "AIENGSHOPBOQ",
        "AIENGSHOPSYNC",
        "AIENGDYNARCH",
        "AIENGDYNDOOR",
        "AIENGDYNWIN",
        "AIENGDYNNOTCH",
        "AIENGDYNBAKE",
        "AIENGDYNSYNC",
    ):
        assert setup_ps1.count(f'Global="{cmd}"') == 2, f"Missing PackageContents command {cmd} in net4x/net8"


def test_reactor_eviction_and_disposable_resultbuffers() -> None:
    shop_ui = (ACAD_DIR / "CadElectricalShopDrawingUI.cs").read_text(encoding="utf-8")
    assert "OnDocumentDestroyed(Document doc)" in shop_ui
    assert "CadToolExecutor.EnsureDocDestroyedHook()" in shop_ui
    assert 'using (ResultBuffer rb = ent.GetXDataForApplication("AIENG_SHOP_BOX"))' in shop_ui

    shop_eng = (ACAD_DIR / "CadElectricalShopDrawingEngine.cs").read_text(encoding="utf-8")
    assert "using (ResultBuffer rb = ent.GetXDataForApplication(appName))" in shop_eng

    dyn_ui = (ACAD_DIR / "CadDynamicArchUI.cs").read_text(encoding="utf-8")
    assert "OnDocumentDestroyed(Document doc)" in dyn_ui
    assert "CadToolExecutor.EnsureDocDestroyedHook()" in dyn_ui
    assert "using (ResultBuffer" in dyn_ui
    assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", dyn_ui)

    dyn_eng = (ACAD_DIR / "CadDynamicArchEngine.cs").read_text(encoding="utf-8")
    assert not re.search(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}", dyn_eng)


def test_dynamic_architecture_engine_capabilities() -> None:
    dyn_eng = (ACAD_DIR / "CadDynamicArchEngine.cs").read_text(encoding="utf-8")
    for token in (
        "ConvertPlanToDynamicInPlace",
        "RebuildFusedDynamicArchitecture",
        "BooleanOperationType.BoolUnite",
        "BooleanOperationType.BoolSubtract",
        "AIENG_DYN_DOOR_",
        "AIENG_DYN_WIN_",
        "DefaultJambClearanceM",
        "SnapOpeningToRooms",
        "EmitDynamicChainDimensions",
        "add_notch_u",
        "set_edge_curve",
        "set_wall_thickness",
        "clone_or_mirror_rooms",
        "bake_and_freeze",
        "restore_original",
        "A-ORIG-BACKUP",
        "AIENG_ARCH_ROOM",
        "s_archPlanByDb",
    ):
        assert token in dyn_eng, f"Missing Dynamic Architecture capability: {token}"


def test_full_127_component_catalog_synced_with_provenance() -> None:
    catalog = json.loads((ROOT / "data" / "switchgear_3d_catalog.json").read_text(encoding="utf-8"))
    components = catalog["components"]
    assert len(components) >= 127, f"Expected >= 127 components, got {len(components)}"
    pns = {c["part_number"] for c in components}
    for req in ("LV510934", "LV563505", "LV429630", "METSECT5CC010", "METSECT5CC020", "METSEPM2120"):
        assert req in pns, f"Missing synced catalog part_number: {req}"
    for comp in components:
        assert comp.get("catalog_source"), f"Missing catalog_source on {comp.get('part_number')}"
        assert comp.get("verification_status"), f"Missing verification_status on {comp.get('part_number')}"
        assert comp.get("last_verified"), f"Missing last_verified on {comp.get('part_number')}"
