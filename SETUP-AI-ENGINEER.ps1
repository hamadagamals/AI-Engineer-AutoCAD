<#
.SYNOPSIS
    AI-Engineer Commercial Setup and In-App Host Integration Wizard (AutoCAD & Revit).
.DESCRIPTION
    Installs dependencies, configures selectable multi-LLM providers (Gemini, Claude, OpenAI/Codex, Local/Custom)
    using DPAPI-encrypted storage, builds and deploys AutoCAD (.bundle) and Revit (.addin) plugins,
    and optionally starts the verified local background bridge.
#>

param(
    [switch]$SkipTests,
    [switch]$SkipBridge,
    [switch]$Unattended,
    [string]$ProviderMode = "auto",
    [string]$GeminiKey = "",
    [string]$ClaudeKey = "",
    [string]$OpenAIKey = "",
    [string]$LocalBaseUrl = ""
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Step([string]$Message) {
    Write-Host "`n=== $Message ===" -ForegroundColor Cyan
}

function Success([string]$Message) {
    Write-Host "`n[SUCCESS] $Message" -ForegroundColor Green
}

function Fail([string]$Message) {
    Write-Host "`nERROR: $Message" -ForegroundColor Red
    exit 1
}

function Wait-BridgeReady([Diagnostics.Process]$Process, [int]$Port = 8765) {
    for ($attempt = 0; $attempt -lt 15; $attempt++) {
        if ($Process.HasExited) { Fail "The operator bridge exited during startup with code $($Process.ExitCode)." }
        try {
            $health = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/health" -Method Get -TimeoutSec 1
            if ($health.status -eq 'ok') { return $health }
        } catch {}
        Start-Sleep -Seconds 1
    }
    Fail "The operator bridge did not become healthy on 127.0.0.1:$Port. Review the bridge window for the exact error."
}

function Read-PlainSecret([string]$Prompt) {
    $sec = Read-Host $Prompt -AsSecureString
    if ($null -eq $sec -or $sec.Length -eq 0) { return "" }
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try {
        $rawStr = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
        if ($null -eq $rawStr) { return "" }
        return $rawStr.Trim()
    } finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

function Ensure-DpapiHelper {
    if ("AIEngineerSetupDpapi" -as [type]) { return }
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class AIEngineerSetupDpapi
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AI-Engineer.AutoCAD.DirectAiConfig.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string plain)
    {
        string trimmed = (plain ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return "";
        byte[] plainBytes = Encoding.UTF8.GetBytes(trimmed);
        DATA_BLOB inBlob = new DATA_BLOB();
        DATA_BLOB entBlob = new DATA_BLOB();
        DATA_BLOB outBlob = new DATA_BLOB();
        try
        {
            inBlob.cbData = plainBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
            Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

            entBlob.cbData = Entropy.Length;
            entBlob.pbData = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entBlob.pbData, Entropy.Length);

            if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
                throw new InvalidOperationException("DPAPI CryptProtectData failed with Win32 error " + Marshal.GetLastWin32Error());

            byte[] encBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encBytes, 0, outBlob.cbData);
            return "dpapi:" + Convert.ToBase64String(encBytes);
        }
        finally
        {
            Array.Clear(plainBytes, 0, plainBytes.Length);
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }
}
"@
}

function Save-DirectAiConfig(
    [string]$DirectProvider,
    [string]$GemKey,
    [string]$ClaKey,
    [string]$OaiKey,
    [string]$OaiBaseUrl,
    [string]$OaiApiMode
) {
    $cfgDir = Join-Path $env:APPDATA "AI-Engineer"
    New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null
    $cfgPath = Join-Path $cfgDir "direct_ai_config.json"

    $obj = [ordered]@{}
    if (Test-Path -LiteralPath $cfgPath -PathType Leaf) {
        try {
            $raw = [System.IO.File]::ReadAllText($cfgPath, (New-Object System.Text.UTF8Encoding($false)))
            $parsed = $raw | ConvertFrom-Json
            if ($null -ne $parsed) {
                foreach ($prop in $parsed.PSObject.Properties) {
                    $obj[$prop.Name] = $prop.Value
                }
            }
        } catch {}
    }

    Ensure-DpapiHelper
    if (-not [string]::IsNullOrWhiteSpace($DirectProvider)) {
        $obj["provider"] = $DirectProvider.Trim().ToLowerInvariant()
    } elseif (-not $obj.Contains("provider")) {
        $obj["provider"] = "gemini"
    }
    if (-not [string]::IsNullOrWhiteSpace($GemKey)) {
        $obj["gemini_api_key"] = [AIEngineerSetupDpapi]::Protect($GemKey)
    }
    if (-not [string]::IsNullOrWhiteSpace($ClaKey)) {
        $obj["claude_api_key"] = [AIEngineerSetupDpapi]::Protect($ClaKey)
    }
    if (-not [string]::IsNullOrWhiteSpace($OaiKey)) {
        $obj["openai_api_key"] = [AIEngineerSetupDpapi]::Protect($OaiKey)
    }
    if (-not [string]::IsNullOrWhiteSpace($OaiBaseUrl)) {
        $obj["openai_base_url"] = $OaiBaseUrl.Trim().TrimEnd('/')
    }
    if (-not [string]::IsNullOrWhiteSpace($OaiApiMode)) {
        $obj["openai_api_mode"] = $OaiApiMode.Trim().ToLowerInvariant()
    }

    $json = $obj | ConvertTo-Json -Depth 5
    $tmp = "$cfgPath." + [guid]::NewGuid().ToString('N') + ".tmp"
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    if (Test-Path -LiteralPath $cfgPath -PathType Leaf) {
        [System.IO.File]::Replace($tmp, $cfgPath, $null)
    } else {
        [System.IO.File]::Move($tmp, $cfgPath)
    }
    return $cfgPath
}

function Write-AutoCADBundlePackage(
    [string]$BundleRoot,
    [string]$Net4xDir,
    [string]$Net8Dir
) {
    if (Test-Path -LiteralPath $BundleRoot) {
        Remove-Item -LiteralPath $BundleRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    $componentsXml = New-Object System.Text.StringBuilder

    if (-not [string]::IsNullOrWhiteSpace($Net4xDir) -and (Test-Path -LiteralPath (Join-Path $Net4xDir "AIEngineer.AutoCAD.Context.dll") -PathType Leaf)) {
        $win4xDir = Join-Path $BundleRoot "Contents\Windows\net4x"
        New-Item -ItemType Directory -Path $win4xDir -Force | Out-Null
        foreach ($fname in @("AIEngineer.AutoCAD.Context.dll", "AIEngineer.AutoCAD.PanelManufacturing.dll", "settings.json")) {
            $src = Join-Path $Net4xDir $fname
            if (Test-Path -LiteralPath $src -PathType Leaf) {
                Copy-Item -LiteralPath $src -Destination (Join-Path $win4xDir $fname) -Force
            }
        }
        [void]$componentsXml.AppendLine(@"
  <Components Description="AutoCAD 2015-2024 x64 (.NET Framework 4.x) managed extension">
    <RuntimeRequirements OS="Win64" Platform="AutoCAD" SeriesMin="R20.0" SeriesMax="R24.3" />
    <ComponentEntry
      AppName="AIEngineer.AutoCAD.Context"
      ModuleName="./Contents/Windows/net4x/AIEngineer.AutoCAD.Context.dll"
      AppDescription="AI-Engineer In-App Conversational Palette"
      LoadOnAutoCADStartup="True">
      <Commands GroupName="AIENGINEER">
        <Command Global="AIENGPALETTE" Local="AIENGPALETTE" />
        <Command Global="AIENGCONTEXT" Local="AIENGCONTEXT" />
        <Command Global="AIENGDRAWINGCONTEXT" Local="AIENGDRAWINGCONTEXT" />
        <Command Global="AIENGPANEL" Local="AIENGPANEL" />
        <Command Global="PANELAI" Local="PANELAI" />
        <Command Global="AIENGPANELMFG" Local="AIENGPANELMFG" />
        <Command Global="AIENGINVENTORY" Local="AIENGINVENTORY" />
        <Command Global="AIENGDIALUX" Local="AIENGDIALUX" />
        <Command Global="AIENGROOM" Local="AIENGROOM" />
        <Command Global="AIENGSHOP" Local="AIENGSHOP" />
        <Command Global="ESHOP" Local="ESHOP" />
        <Command Global="AIENGSHOPBOX" Local="AIENGSHOPBOX" />
        <Command Global="AIENGSHOPBOQ" Local="AIENGSHOPBOQ" />
        <Command Global="AIENGSHOPSYNC" Local="AIENGSHOPSYNC" />
        <Command Global="AIENGSHOPWIRE" Local="AIENGSHOPWIRE" />
        <Command Global="AIENGSHOPDEV" Local="AIENGSHOPDEV" />
        <Command Global="AIENGSHOPBANK" Local="AIENGSHOPBANK" />
        <Command Global="AIENGTRAYFIT" Local="AIENGTRAYFIT" />
        <Command Global="AIENGDYNARCH" Local="AIENGDYNARCH" />
        <Command Global="AIENGDYNDOOR" Local="AIENGDYNDOOR" />
        <Command Global="AIENGDYNWIN" Local="AIENGDYNWIN" />
        <Command Global="AIENGDYNNOTCH" Local="AIENGDYNNOTCH" />
        <Command Global="AIENGDYNWALL" Local="AIENGDYNWALL" />
        <Command Global="AIENGDYNMOVE" Local="AIENGDYNMOVE" />
        <Command Global="AIENGDYNSPLIT" Local="AIENGDYNSPLIT" />
        <Command Global="AIENGDYNADDPT" Local="AIENGDYNADDPT" />
        <Command Global="AIENGDYNDELPT" Local="AIENGDYNDELPT" />
        <Command Global="AIENGDYNTHICK" Local="AIENGDYNTHICK" />
        <Command Global="AIENGDYNOPWIDTH" Local="AIENGDYNOPWIDTH" />
        <Command Global="AIENGDYNOPTHICK" Local="AIENGDYNOPTHICK" />
        <Command Global="AIENGDYNFLIPOP" Local="AIENGDYNFLIPOP" />
        <Command Global="AIENGDYNDELOP" Local="AIENGDYNDELOP" />
        <Command Global="AIENGDYNCURVE" Local="AIENGDYNCURVE" />
        <Command Global="AIENGDYNBAKE" Local="AIENGDYNBAKE" />
        <Command Global="AIENGDYNSYNC" Local="AIENGDYNSYNC" />
        <Command Global="AIENGARCHBOQ" Local="AIENGARCHBOQ" />
        <Command Global="AIENGMANPOWER" Local="AIENGMANPOWER" />
      </Commands>
    </ComponentEntry>
  </Components>
"@)
    }

    if (-not [string]::IsNullOrWhiteSpace($Net8Dir) -and (Test-Path -LiteralPath (Join-Path $Net8Dir "AIEngineer.AutoCAD.Context.dll") -PathType Leaf)) {
        $win8Dir = Join-Path $BundleRoot "Contents\Windows\net8"
        New-Item -ItemType Directory -Path $win8Dir -Force | Out-Null
        foreach ($fname in @("AIEngineer.AutoCAD.Context.dll", "AIEngineer.AutoCAD.PanelManufacturing.dll", "settings.json")) {
            $src = Join-Path $Net8Dir $fname
            if (Test-Path -LiteralPath $src -PathType Leaf) {
                Copy-Item -LiteralPath $src -Destination (Join-Path $win8Dir $fname) -Force
            }
        }
        [void]$componentsXml.AppendLine(@"
  <Components Description="AutoCAD 2025-2026+ x64 (.NET 8) managed extension">
    <RuntimeRequirements OS="Win64" Platform="AutoCAD" SeriesMin="R25.0" SeriesMax="R27.9" />
    <ComponentEntry
      AppName="AIEngineer.AutoCAD.Context.Net8"
      ModuleName="./Contents/Windows/net8/AIEngineer.AutoCAD.Context.dll"
      AppDescription="AI-Engineer In-App Conversational Palette (.NET 8)"
      LoadOnAutoCADStartup="True">
      <Commands GroupName="AIENGINEER">
        <Command Global="AIENGPALETTE" Local="AIENGPALETTE" />
        <Command Global="AIENGCONTEXT" Local="AIENGCONTEXT" />
        <Command Global="AIENGDRAWINGCONTEXT" Local="AIENGDRAWINGCONTEXT" />
        <Command Global="AIENGPANEL" Local="AIENGPANEL" />
        <Command Global="PANELAI" Local="PANELAI" />
        <Command Global="AIENGPANELMFG" Local="AIENGPANELMFG" />
        <Command Global="AIENGINVENTORY" Local="AIENGINVENTORY" />
        <Command Global="AIENGDIALUX" Local="AIENGDIALUX" />
        <Command Global="AIENGROOM" Local="AIENGROOM" />
        <Command Global="AIENGSHOP" Local="AIENGSHOP" />
        <Command Global="ESHOP" Local="ESHOP" />
        <Command Global="AIENGSHOPBOX" Local="AIENGSHOPBOX" />
        <Command Global="AIENGSHOPBOQ" Local="AIENGSHOPBOQ" />
        <Command Global="AIENGSHOPSYNC" Local="AIENGSHOPSYNC" />
        <Command Global="AIENGSHOPWIRE" Local="AIENGSHOPWIRE" />
        <Command Global="AIENGSHOPDEV" Local="AIENGSHOPDEV" />
        <Command Global="AIENGSHOPBANK" Local="AIENGSHOPBANK" />
        <Command Global="AIENGTRAYFIT" Local="AIENGTRAYFIT" />
        <Command Global="AIENGDYNARCH" Local="AIENGDYNARCH" />
        <Command Global="AIENGDYNDOOR" Local="AIENGDYNDOOR" />
        <Command Global="AIENGDYNWIN" Local="AIENGDYNWIN" />
        <Command Global="AIENGDYNNOTCH" Local="AIENGDYNNOTCH" />
        <Command Global="AIENGDYNWALL" Local="AIENGDYNWALL" />
        <Command Global="AIENGDYNMOVE" Local="AIENGDYNMOVE" />
        <Command Global="AIENGDYNSPLIT" Local="AIENGDYNSPLIT" />
        <Command Global="AIENGDYNADDPT" Local="AIENGDYNADDPT" />
        <Command Global="AIENGDYNDELPT" Local="AIENGDYNDELPT" />
        <Command Global="AIENGDYNTHICK" Local="AIENGDYNTHICK" />
        <Command Global="AIENGDYNOPWIDTH" Local="AIENGDYNOPWIDTH" />
        <Command Global="AIENGDYNOPTHICK" Local="AIENGDYNOPTHICK" />
        <Command Global="AIENGDYNFLIPOP" Local="AIENGDYNFLIPOP" />
        <Command Global="AIENGDYNDELOP" Local="AIENGDYNDELOP" />
        <Command Global="AIENGDYNCURVE" Local="AIENGDYNCURVE" />
        <Command Global="AIENGDYNBAKE" Local="AIENGDYNBAKE" />
        <Command Global="AIENGDYNSYNC" Local="AIENGDYNSYNC" />
        <Command Global="AIENGARCHBOQ" Local="AIENGARCHBOQ" />
        <Command Global="AIENGMANPOWER" Local="AIENGMANPOWER" />
      </Commands>
    </ComponentEntry>
  </Components>
"@)
    }

    $pkgXml = @"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage
  SchemaVersion="1.0"
  AutodeskProduct="AutoCAD"
  ProductType="Application"
  Name="AI-Engineer AutoCAD Copilot"
  Description="AI-Engineer In-App Conversational Palette and Electrical Engineering Copilot"
  AppVersion="0.18.0"
  Author="AI-Engineer"
  ProductCode="{4D746980-4694-4A15-9F8B-A4B0C9D29C50}"
  UpgradeCode="{209DDA4D-450E-47E0-AD50-C19ED63A66BB}">
  <CompanyDetails Name="AI-Engineer" />
$($componentsXml.ToString().TrimEnd())
</ApplicationPackage>
"@
    New-Item -ItemType Directory -Path $BundleRoot -Force | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $BundleRoot "PackageContents.xml"), $pkgXml, (New-Object System.Text.UTF8Encoding($false)))
}

if ($env:OS -ne 'Windows_NT') {
    Fail 'This installer must be run on Windows.'
}

try { Clear-Host } catch {}
Write-Host "========================================================================" -ForegroundColor Yellow
Write-Host "             AI-Engineer — AutoCAD & Revit Copilot Setup                " -ForegroundColor White
Write-Host "     مساعد المهندس الكهربائي و BIM الذكي داخل الأوتوكاد والريفت        " -ForegroundColor Cyan
Write-Host "========================================================================" -ForegroundColor Yellow

# 1. Check Python
Step 'فحص بيئة بايثون (Checking Python Environment)'
$pythonExe = ".\.venv\Scripts\python.exe"
if (-not (Test-Path $pythonExe)) {
    $sysPython = Get-Command python -ErrorAction SilentlyContinue
    if (-not $sysPython) { Fail 'Python 3.10+ was not found in PATH.' }
    $pythonExe = "python"
}
& $pythonExe --version
if ($LASTEXITCODE -ne 0) { Fail 'Python could not be executed.' }

# 2. Install / Verify Dependencies
Step 'تثبيت وتحديث المكتبات الهندسية (Installing Requirements)'
& $pythonExe -m pip install -r requirements.txt --quiet
if ($LASTEXITCODE -ne 0) { Fail 'Failed to install Python requirements.' }

Step 'تهيئة ملفات التشغيل الافتراضية وفحص الجاهزية (Bootstrapping Runtime Data)'
$prevErrPref = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& $pythonExe launcher.py check | Out-Null
$checkExit = $LASTEXITCODE
$ErrorActionPreference = $prevErrPref
if ($checkExit -ne 0) {
    Write-Host "ملاحظة: تعذر إتمام فحص launcher.py check (يتطلب Python 3.13.x)." -ForegroundColor Yellow
} else {
    Success "تم التحقق من سلامة ملفات التشغيل والمنتج بنجاح."
}

if (-not $SkipTests) {
    Step 'فحص الاختبارات الهندسية (Verifying AI-Engineer Core Tests)'
    $pytestBase = Join-Path $PSScriptRoot ("test-temp\pt-setup-" + [guid]::NewGuid().ToString('N'))
    try {
        & $pythonExe -m pytest tests/test_claude_provider.py tests/test_redline_review.py tests/test_spec_matcher.py tests/test_viewport_vision.py -q -p no:cacheprovider --basetemp $pytestBase
        if ($LASTEXITCODE -ne 0) { Fail 'Core verification tests failed.' }
    }
    finally {
        if (Test-Path -LiteralPath $pytestBase) {
            Remove-Item -LiteralPath $pytestBase -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# 3. Configure Multi-LLM AI Providers (DPAPI encrypted, never persisted as plaintext env vars)
Step 'إعداد مزودي الذكاء الاصطناعي (Configuring Selectable AI Providers via DPAPI)'
$selectedDirectProvider = ""
$selectedBridgeProvider = ""
$gemSecret = $GeminiKey.Trim()
$claSecret = $ClaudeKey.Trim()
$oaiSecret = $OpenAIKey.Trim()
$oaiUrl = ""
$oaiMode = ""

if ($Unattended) {
    $normMode = if ([string]::IsNullOrWhiteSpace($ProviderMode)) { "auto" } else { $ProviderMode.Trim().ToLowerInvariant() }
    switch ($normMode) {
        "gemini" { $selectedDirectProvider = "gemini"; $selectedBridgeProvider = "gemini" }
        "claude" { $selectedDirectProvider = "claude"; $selectedBridgeProvider = "claude" }
        "openai" { $selectedDirectProvider = "openai"; $selectedBridgeProvider = "openai"; $oaiUrl = "https://api.openai.com/v1"; $oaiMode = "responses" }
        "local"  {
            $selectedDirectProvider = "openai"
            $selectedBridgeProvider = "ollama"
            $oaiUrl = if ([string]::IsNullOrWhiteSpace($LocalBaseUrl)) { "http://127.0.0.1:11434/v1" } else { $LocalBaseUrl.Trim() }
            $oaiMode = "chat_completions"
        }
        default {
            if (-not [string]::IsNullOrWhiteSpace($gemSecret)) { $selectedDirectProvider = "gemini"; $selectedBridgeProvider = "gemini" }
            elseif (-not [string]::IsNullOrWhiteSpace($claSecret)) { $selectedDirectProvider = "claude"; $selectedBridgeProvider = "claude" }
            elseif (-not [string]::IsNullOrWhiteSpace($oaiSecret)) { $selectedDirectProvider = "openai"; $selectedBridgeProvider = "openai" }
        }
    }
} else {
    Write-Host "`nاختر مزود الذكاء الاصطناعي الأساسي (Choose Default AI Provider):" -ForegroundColor Yellow
    Write-Host "1) Google Gemini (Recommended - فائق السرعة واقتصادي)"
    Write-Host "2) Anthropic Claude (Claude Sonnet / Opus - قدرة برمجية وهندسية فائقة)"
    Write-Host "3) OpenAI / Codex (GPT-5 / Codex / GPT-4o)"
    Write-Host "4) Local / Custom Endpoint (Ollama / LM Studio on 127.0.0.1)"
    Write-Host "5) تخطي الإعداد الآن (Skip for now - keep existing DPAPI config)"

    $choice = Read-Host "`nأدخل اختيارك [1-5]"
    switch ($choice) {
        "1" {
            $inputKey = Read-PlainSecret "أدخل مفتاح Gemini API Key (إدخال مخفي - Enter للاحتفاظ بالحالي)"
            if (-not [string]::IsNullOrWhiteSpace($inputKey)) { $gemSecret = $inputKey }
            $selectedDirectProvider = "gemini"
            $selectedBridgeProvider = "gemini"
            if (-not [string]::IsNullOrWhiteSpace($gemSecret)) {
                $env:GEMINI_API_KEY = $gemSecret
                $env:AI_ENGINEER_GEMINI_ENABLE = "1"
            }
        }
        "2" {
            $inputKey = Read-PlainSecret "أدخل مفتاح Anthropic Claude API Key (إدخال مخفي - Enter للاحتفاظ بالحالي)"
            if (-not [string]::IsNullOrWhiteSpace($inputKey)) { $claSecret = $inputKey }
            $selectedDirectProvider = "claude"
            $selectedBridgeProvider = "claude"
            if (-not [string]::IsNullOrWhiteSpace($claSecret)) {
                $env:ANTHROPIC_API_KEY = $claSecret
                $env:AI_ENGINEER_CLAUDE_ENABLE = "1"
            }
        }
        "3" {
            $inputKey = Read-PlainSecret "أدخل مفتاح OpenAI API Key (إدخال مخفي - Enter للاحتفاظ بالحالي)"
            if (-not [string]::IsNullOrWhiteSpace($inputKey)) { $oaiSecret = $inputKey }
            $selectedDirectProvider = "openai"
            $selectedBridgeProvider = "openai"
            $oaiUrl = "https://api.openai.com/v1"
            $oaiMode = "responses"
            if (-not [string]::IsNullOrWhiteSpace($oaiSecret)) {
                $env:OPENAI_API_KEY = $oaiSecret
                $env:AI_ENGINEER_OPENAI_ENABLE = "1"
            }
        }
        "4" {
            $endpoint = Read-Host "أدخل رابط الخادم المحلي (الافتراضي: http://127.0.0.1:11434/v1)"
            if ([string]::IsNullOrWhiteSpace($endpoint)) { $endpoint = "http://127.0.0.1:11434/v1" }
            $selectedDirectProvider = "openai"
            $selectedBridgeProvider = "ollama"
            $oaiUrl = $endpoint.Trim()
            $oaiMode = "chat_completions"
            if ([string]::IsNullOrWhiteSpace($oaiSecret)) { $oaiSecret = "local-ollama" }
        }
        default {
            Write-Host "تم تخطي تغيير المزود؛ سيتم استخدام الإعدادات المشفرة الحالية." -ForegroundColor Cyan
        }
    }
}

if (-not [string]::IsNullOrWhiteSpace($selectedDirectProvider) -or
    -not [string]::IsNullOrWhiteSpace($gemSecret) -or
    -not [string]::IsNullOrWhiteSpace($claSecret) -or
    -not [string]::IsNullOrWhiteSpace($oaiSecret) -or
    -not [string]::IsNullOrWhiteSpace($oaiUrl)) {
    $savedCfg = Save-DirectAiConfig -DirectProvider $selectedDirectProvider -GemKey $gemSecret -ClaKey $claSecret -OaiKey $oaiSecret -OaiBaseUrl $oaiUrl -OaiApiMode $oaiMode
    [Environment]::SetEnvironmentVariable("AI_ENGINEER_DIRECT_PROVIDER", $selectedDirectProvider, "User")
    $env:AI_ENGINEER_DIRECT_PROVIDER = $selectedDirectProvider
    if (-not [string]::IsNullOrWhiteSpace($selectedBridgeProvider)) {
        [Environment]::SetEnvironmentVariable("AI_ENGINEER_PROVIDER", $selectedBridgeProvider, "User")
        $env:AI_ENGINEER_PROVIDER = $selectedBridgeProvider
    }
    Success "تم حفظ المفاتيح مشفرة بـ DPAPI داخل: $savedCfg"
}

# 4. Build & Deploy AutoCAD Plugin (.bundle for AutoCAD 2015-2026+)
Step 'تثبيت وبناء إضافات أوتوكاد (Building & Deploying AutoCAD Plugins)'
$workspaceRoot = Join-Path $PSScriptRoot "workspace"
$autocadBuildScript = Join-Path $PSScriptRoot "integrations\autocad_context_plugin\build.ps1"
$net4xBridgeDir = ""
$net8BridgeDir = ""
$detectedAcadYears = @()

if (Test-Path -LiteralPath "C:\Program Files\Autodesk" -PathType Container) {
    $detectedAcadYears = @(Get-ChildItem "C:\Program Files\Autodesk" -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^AutoCAD (\d{4})$' -and (Test-Path -LiteralPath (Join-Path $_.FullName "accoremgd.dll") -PathType Leaf) } |
        ForEach-Object { [PSCustomObject]@{ Year = [int]$Matches[1]; Path = $_.FullName } } |
        Sort-Object Year -Descending)
}

if ($detectedAcadYears.Count -gt 0 -and (Test-Path -LiteralPath $autocadBuildScript -PathType Leaf)) {
    $net4xTarget = $detectedAcadYears | Where-Object { $_.Year -lt 2025 } | Select-Object -First 1
    $net8Target = $detectedAcadYears | Where-Object { $_.Year -ge 2025 } | Select-Object -First 1

    if ($null -ne $net4xTarget) {
        try {
            $out4x = Join-Path $workspaceRoot ".ai-engineer\autocad\context\bridge"
            & $autocadBuildScript -WorkspaceRoot $workspaceRoot -AutoCADYear $net4xTarget.Year -AutoCADRoot $net4xTarget.Path -OutputDirectory $out4x | Out-Null
            $net4xBridgeDir = $out4x
            Success "تم بناء إضافة AutoCAD $($net4xTarget.Year) (.NET Framework) بنجاح في: $out4x"
        } catch {
            Write-Host "تحذير: تعذر بناء إضافة AutoCAD $($net4xTarget.Year): $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    if ($null -ne $net8Target) {
        try {
            $out8 = Join-Path $workspaceRoot ".ai-engineer\autocad\context\bridge-net8"
            & $autocadBuildScript -WorkspaceRoot $workspaceRoot -AutoCADYear $net8Target.Year -AutoCADRoot $net8Target.Path -OutputDirectory $out8 | Out-Null
            $net8BridgeDir = $out8
            Success "تم بناء إضافة AutoCAD $($net8Target.Year) (.NET 8) بنجاح في: $out8"
        } catch {
            Write-Host "تحذير: تعذر بناء إضافة AutoCAD $($net8Target.Year): $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
} else {
    Write-Host "ملاحظة: لم يُعثر على تثبيت AutoCAD في C:\Program Files\Autodesk؛ تم تخطي بناء DLL أوتوكاد." -ForegroundColor Yellow
}

if (-not [string]::IsNullOrWhiteSpace($net4xBridgeDir) -or -not [string]::IsNullOrWhiteSpace($net8BridgeDir)) {
    $stagingBundle = Join-Path $workspaceRoot ".ai-engineer\autocad\package\AIEngineer.bundle"
    Write-AutoCADBundlePackage -BundleRoot $stagingBundle -Net4xDir $net4xBridgeDir -Net8Dir $net8BridgeDir
    $acadPluginsDir = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins"
    New-Item -ItemType Directory -Path $acadPluginsDir -Force | Out-Null
    $targetBundle = Join-Path $acadPluginsDir "AIEngineer.bundle"
    if (Test-Path -LiteralPath $targetBundle) {
        Remove-Item -LiteralPath $targetBundle -Recurse -Force -ErrorAction SilentlyContinue
    }
    Copy-Item -LiteralPath $stagingBundle -Destination $targetBundle -Recurse -Force
    Success "تم تثبيت حزمة AutoCAD Bundle بنجاح في: $targetBundle"
}

# 5. Deploy Revit Plugin (2015-2026+)
Step 'تثبيت وبناء إضافة ريفيت (Building & Deploying Revit Plugin)'
$revitDirectBuild = Join-Path $PSScriptRoot "integrations\revit_direct_plugin\build.ps1"
$revitBuilt = $false
if (Test-Path -LiteralPath $revitDirectBuild -PathType Leaf) {
    try {
        & $revitDirectBuild -AllInstalled -Install | Out-Null
        $revitBuilt = $true
        Success "تم بناء وتفعيل إضافة Revit Direct (2015-2026+) بنجاح."
    } catch {
        Write-Host "ملاحظة: تعذر بناء إضافة Revit Direct: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# 6. Start Operator Bridge Service (authenticated loopback)
if (-not $SkipBridge) {
    Step 'تشغيل الخدمة المحلية ومحرك المحادثة (Starting Local AI-Engineer Service)'
    $port = if ($env:AI_ENGINEER_API_PORT) { $env:AI_ENGINEER_API_PORT } else { "8765" }
    if ([string]::IsNullOrWhiteSpace($env:AI_ENGINEER_API_TOKEN) -or $env:AI_ENGINEER_API_TOKEN.Length -lt 32) {
        $tokBytes = New-Object byte[] 32
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($tokBytes) } finally { $rng.Dispose() }
        $env:AI_ENGINEER_API_TOKEN = [Convert]::ToBase64String($tokBytes)
    }
    $bridgeCommand = @"
Set-Location '$($PSScriptRoot.Replace("'", "''"))';
`$host.UI.RawUI.WindowTitle = 'AI-Engineer Host Service (127.0.0.1:$port)';
Write-Host '=====================================================' -ForegroundColor Cyan;
Write-Host '   AI-Engineer Local Host Service - Keep Open        ' -ForegroundColor Green;
Write-Host '   AutoCAD Palette & Revit Bridge is listening       ' -ForegroundColor White;
Write-Host '=====================================================' -ForegroundColor Cyan;
& '$($pythonExe.Replace("'", "''"))' launcher.py operator --allow-project-root;
"@

    $bridge = Start-Process powershell -PassThru -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-Command',$bridgeCommand
    try {
        $health = Wait-BridgeReady -Process $bridge -Port ([int]$port)
        Success "خدمة الذكاء الاصطناعي تعمل الآن بنجاح على: http://127.0.0.1:$port (الإصدار: $($health.version))"
    } catch {
        Write-Host "تنبيه: تم تشغيل الخدمة، ويمكن التحقق من نافذتها المستقلة." -ForegroundColor Yellow
    }
}

Write-Host "`n========================================================================" -ForegroundColor Green
Write-Host "                         اكتمل التثبيت بنجاح!                           " -ForegroundColor White
Write-Host "========================================================================" -ForegroundColor Green
Write-Host "1) داخل أوتوكاد (المخططات والإنارة والكميات): اكتب AIENGPALETTE في شريط الأوامر." -ForegroundColor Cyan
Write-Host "2) داخل أوتوكاد (تصنيع اللوحات الصناعية 2D/3D): اكتب AIENGPANEL في شريط الأوامر." -ForegroundColor Cyan
Write-Host "3) داخل ريفيت: ستجد لوحة AI-Engineer المدمجة جاهزة للتواصل." -ForegroundColor Cyan
Write-Host "4) للتعديل أو الرسم: سيظهر التعديل بلون المراجعة (أحمر). اكتب 'تمام' للاعتماد." -ForegroundColor Yellow
Write-Host "========================================================================`n" -ForegroundColor Green
