"""Regression tests for Phase 8.2 commercial security, packaging, .NET 8, and LV math hardening."""

from __future__ import annotations

import json
import re
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
ACAD_DIR = ROOT / "integrations" / "autocad_context_plugin"
REVIT_DIR = ROOT / "integrations" / "revit_direct_plugin"


def test_setup_script_uses_dpapi_and_dynamic_bundle_without_plaintext_env_keys() -> None:
    setup = (ROOT / "SETUP-AI-ENGINEER.ps1").read_text(encoding="utf-8")
    assert "workspace - Copy" not in setup
    assert "Write-AutoCADBundlePackage" in setup
    assert "PackageContents.xml" in setup
    assert "CryptProtectData" in setup
    assert "direct_ai_config.json" in setup
    assert "Read-Host $Prompt -AsSecureString" in setup
    assert "AI_ENGINEER_DIRECT_PROVIDER" in setup

    for secret_env in ('"GEMINI_API_KEY"', '"ANTHROPIC_API_KEY"', '"OPENAI_API_KEY"'):
        assert f'SetEnvironmentVariable({secret_env}' not in setup

    bat = (ROOT / "SETUP-AI-ENGINEER.bat").read_text(encoding="utf-8")
    assert "%*" in bat


def test_autocad_plugin_has_net8_build_and_no_system_web_extensions() -> None:
    build_ps1 = (ACAD_DIR / "build.ps1").read_text(encoding="utf-8")
    assert "net8.0-windows" in build_ps1
    assert "SimpleJson.cs" in build_ps1
    assert "System.Web.Extensions.dll" not in build_ps1
    assert "System.Security.dll" not in build_ps1

    for cs in ACAD_DIR.glob("*.cs"):
        text = cs.read_text(encoding="utf-8")
        assert "using System.Web.Script.Serialization" not in text, f"Legacy System.Web JSON import in {cs.name}"
        if cs.name != "SimpleJson.cs":
            assert "System.Web.Script.Serialization" not in text, f"Legacy System.Web JSON usage in {cs.name}"
        assert "ProtectedData." not in text, f"Legacy System.Security.dll ProtectedData in {cs.name}"


def test_direct_agents_enforce_egress_https_destructive_gate_and_audit_log() -> None:
    acad_agent = (ACAD_DIR / "DirectCadAgent.cs").read_text(encoding="utf-8")
    for token in (
        "EnsureCloudEgressConsent",
        "ConfirmDestructiveOrBulkCadTool",
        "CadSafetyGuard.ValidateOpenAIBaseUrl",
        "CadAuditLog.Record",
        'toolArgs["preview_only"] = true',
    ):
        assert token in acad_agent, f"Missing AutoCAD safety guard: {token}"

    revit_agent = (REVIT_DIR / "DirectRevitAgent.cs").read_text(encoding="utf-8")
    for token in (
        "RevitSafetyGuard.ValidateOpenAIBaseUrl",
        "RevitAuditLog.Record",
        "delete_elements",
        "_cloudEgressApproved",
    ):
        assert token in revit_agent, f"Missing Revit safety guard: {token}"

    revit_app = (REVIT_DIR / "RevitDockablePaneAndApp.cs").read_text(encoding="utf-8")
    assert "DocumentClosing" in revit_app
    assert "OnDocumentClosing" in (REVIT_DIR / "RevitToolExecutor.cs").read_text(encoding="utf-8")


def test_lv_calculators_include_ik_min_and_i2t_adiabatic_checks() -> None:
    for path in (
        ACAD_DIR / "CadLvCalculationsTools.cs",
        REVIT_DIR / "RevitLvCalculationsTools.cs",
    ):
        text = path.read_text(encoding="utf-8")
        for token in (
            "load_ik_min_a",
            "magnetic_trip_threshold_a",
            "magnetic_trip_verified",
            "breaker_i2t_a2s",
            "adiabatic_basis",
            "WARN_IK_MIN",
        ):
            assert token in text, f"Missing LV safety field {token} in {path.name}"


def test_switchgear_catalog_has_provenance_and_ci_exists() -> None:
    catalog = json.loads((ROOT / "data" / "switchgear_3d_catalog.json").read_text(encoding="utf-8"))
    components = catalog["components"]
    assert len(components) >= 54
    for comp in components:
        assert comp.get("catalog_source"), f"Missing catalog_source on {comp.get('part_number')}"
        assert comp.get("verification_status"), f"Missing verification_status on {comp.get('part_number')}"
        assert comp.get("last_verified"), f"Missing last_verified on {comp.get('part_number')}"

    ci = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    assert "python -m pytest" in ci
    assert "launcher.py check" in ci


def test_no_empty_catch_blocks_in_direct_plugins() -> None:
    empty_catch = re.compile(r"catch\s*(?:\([^)]*\))?\s*\{\s*\}")
    for folder in (ACAD_DIR, REVIT_DIR):
        for cs in folder.glob("*.cs"):
            if cs.name == "SimpleJson.cs":
                continue
            text = cs.read_text(encoding="utf-8")
            if cs.name == "RevitDirectConfigAndVoice.cs":
                text = text.split("internal static class RevitDiagnosticLog")[0]
            assert not empty_catch.search(text), f"Empty catch block found in {cs.name}"
