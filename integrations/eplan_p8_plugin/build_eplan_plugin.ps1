param(
    [string]$EplanBin = "C:\Program Files\EPLAN\Platform\2022.0.3\Bin",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$pluginDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $pluginDir "bin"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}
if (-not (Test-Path (Join-Path $EplanBin "Eplan.EplApi.DataModelu.dll"))) {
    throw "EPLAN 2022 API assemblies not found in $EplanBin"
}

$outExe = Join-Path $OutDir "AIEngineer.Eplan.Worker.exe"
$sources = @(
    "SimpleJson.cs",
    "EplanSafety.cs",
    "EplanInspector.cs",
    "EplanMutator.cs",
    "EplanEngineering.cs",
    "EplanPanelLayout.cs",
    "EplanPanel3D.cs",
    "EplanSessionManager.cs",
    "EplanVoice.cs",
    "DirectEplanAgent.cs",
    "EplanHttpBridge.cs",
    "Program.cs"
) | ForEach-Object { Join-Path $pluginDir $_ }

Write-Host "Compiling AIEngineer.Eplan.Worker.exe (x64, .NET 4.x)..." -ForegroundColor Cyan
& $csc /nologo /optimize+ /platform:x64 /target:exe /out:$outExe `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Net.Http.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Xml.dll `
    /r:"$EplanBin\Eplan.EplApi.Starteru.dll" `
    /r:"$EplanBin\Eplan.EplApi.Systemu.dll" `
    /r:"$EplanBin\Eplan.EplApi.Baseu.dll" `
    /r:"$EplanBin\Eplan.EplApi.AFu.dll" `
    /r:"$EplanBin\Eplan.EplApi.DataModelu.dll" `
    /r:"$EplanBin\Eplan.EplApi.HEServicesu.dll" `
    /r:"$EplanBin\Eplan.EplApi.MasterDatau.dll" `
    @sources

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Copy Eplan.EplApi.Starteru.dll next to the executable so AssemblyResolver runs on startup.
Copy-Item "$EplanBin\Eplan.EplApi.Starteru.dll" $OutDir -Force
Copy-Item (Join-Path $pluginDir "AIEngineerEplanCopilot.cs") $OutDir -Force

Write-Host "Build succeeded: $outExe" -ForegroundColor Green
