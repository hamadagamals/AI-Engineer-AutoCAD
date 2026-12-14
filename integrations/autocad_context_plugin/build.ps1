[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$WorkspaceRoot,
    [ValidateRange(2015, 2030)]
    [int]$AutoCADYear = 0,
    [string]$AutoCADRoot = "",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$resolvedWorkspace = [System.IO.Path]::GetFullPath($WorkspaceRoot)
if (-not [System.IO.Path]::IsPathRooted($resolvedWorkspace)) {
    throw "WorkspaceRoot must resolve to an absolute path."
}
if ([string]::IsNullOrWhiteSpace($AutoCADRoot)) {
    if ($AutoCADYear -gt 0) {
        $AutoCADRoot = "C:\Program Files\Autodesk\AutoCAD $AutoCADYear"
    } else {
        $detected = Get-ChildItem "C:\Program Files\Autodesk" -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^AutoCAD (\d{4})$' } |
            ForEach-Object { [PSCustomObject]@{ Year = [int]$Matches[1]; Path = $_.FullName } } |
            Sort-Object Year -Descending | Select-Object -First 1
        if ($null -ne $detected) {
            $AutoCADYear = $detected.Year
            $AutoCADRoot = $detected.Path
        } else {
            $AutoCADYear = 2021
            $AutoCADRoot = "C:\Program Files\Autodesk\AutoCAD 2021"
        }
    }
} elseif ($AutoCADYear -le 0) {
    if ($AutoCADRoot -match '(\d{4})') { $AutoCADYear = [int]$Matches[1] } else { $AutoCADYear = 2021 }
}
$resolvedAutoCAD = [System.IO.Path]::GetFullPath($AutoCADRoot)
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $resolvedWorkspace ".ai-engineer\autocad\context\bridge"
}
$resolvedOutput = [System.IO.Path]::GetFullPath($OutputDirectory)

$references = @("acmgd.dll", "acdbmgd.dll", "accoremgd.dll") | ForEach-Object {
    Join-Path $resolvedAutoCAD $_
}
$acWindows = Join-Path $resolvedAutoCAD "AcWindows.dll"

$isNet8 = ($AutoCADYear -ge 2025)
$compiler = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$presentationCore = ""
$windowsBase = ""

if ($isNet8) {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if ([string]::IsNullOrWhiteSpace($dotnet)) {
        throw "AutoCAD $AutoCADYear requires .NET 8 SDK (dotnet CLI) to compile net8.0-windows plugins."
    }
    foreach ($required in @($acWindows) + $references) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "Required AutoCAD $AutoCADYear bridge dependency is missing: $required"
        }
    }
} else {
    $frameworkCandidates = if ($AutoCADYear -ge 2022) { @('v4.8', 'v4.7.2', 'v4.7', 'v4.6.2', 'v4.5.2') } else { @('v4.7.2', 'v4.8', 'v4.7', 'v4.6.2', 'v4.5.2', 'v4.5') }
    $frameworkReferences = $null
    foreach ($candidate in $frameworkCandidates) {
        $candidateRoot = Join-Path ${env:ProgramFiles(x86)} "Reference Assemblies\Microsoft\Framework\.NETFramework\$candidate"
        if ((Test-Path -LiteralPath (Join-Path $candidateRoot 'PresentationCore.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $candidateRoot 'WindowsBase.dll') -PathType Leaf)) {
            $frameworkReferences = $candidateRoot
            break
        }
    }
    if ($null -eq $frameworkReferences) {
        $wpfRuntime = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\WPF"
        if ((Test-Path -LiteralPath (Join-Path $wpfRuntime 'PresentationCore.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $wpfRuntime 'WindowsBase.dll') -PathType Leaf)) {
            $frameworkReferences = $wpfRuntime
        }
    }
    if ($null -eq $frameworkReferences) {
        throw "Required .NET Framework reference assemblies for AutoCAD $AutoCADYear are missing."
    }
    $presentationCore = Join-Path $frameworkReferences "PresentationCore.dll"
    $windowsBase = Join-Path $frameworkReferences "WindowsBase.dll"
    foreach ($required in @($compiler, $presentationCore, $windowsBase, $acWindows) + $references) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "Required AutoCAD $AutoCADYear bridge dependency is missing: $required"
        }
    }
}

function Invoke-AutoCadPluginBuild(
    [string]$AssemblyName,
    [string]$OutDir,
    [string[]]$SourceFiles,
    [string[]]$Defines
) {
    if ($isNet8) {
        $tmpProjDir = Join-Path ([System.IO.Path]::GetTempPath()) ("ai_eng_acad_build_" + $AutoCADYear + "_" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $tmpProjDir -Force | Out-Null
        try {
            $compileItems = ($SourceFiles | ForEach-Object { "    <Compile Include=`"$([System.Security.SecurityElement]::Escape($_))`" />" }) -join "`n"
            $defineStr = (@("NET8_0_OR_GREATER") + $Defines) -join ";"
            $escOut = [System.Security.SecurityElement]::Escape($OutDir + "\")
            $escAcMgd = [System.Security.SecurityElement]::Escape($references[0])
            $escAcDb = [System.Security.SecurityElement]::Escape($references[1])
            $escAcCore = [System.Security.SecurityElement]::Escape($references[2])
            $escAcWin = [System.Security.SecurityElement]::Escape($acWindows)
            $csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <UseWPF>true</UseWPF>
    <PlatformTarget>x64</PlatformTarget>
    <AssemblyName>$AssemblyName</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <DefineConstants>$defineStr</DefineConstants>
    <OutputPath>$escOut</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="acmgd"><HintPath>$escAcMgd</HintPath><Private>false</Private></Reference>
    <Reference Include="acdbmgd"><HintPath>$escAcDb</HintPath><Private>false</Private></Reference>
    <Reference Include="accoremgd"><HintPath>$escAcCore</HintPath><Private>false</Private></Reference>
    <Reference Include="AcWindows"><HintPath>$escAcWin</HintPath><Private>false</Private></Reference>
  </ItemGroup>
  <ItemGroup>
$compileItems
  </ItemGroup>
</Project>
"@
            $projFile = Join-Path $tmpProjDir "$AssemblyName.csproj"
            [System.IO.File]::WriteAllText($projFile, $csproj, (New-Object System.Text.UTF8Encoding($false)))
            & $dotnet build $projFile -c Release --nologo | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet build failed for $AssemblyName (AutoCAD $AutoCADYear, exit $LASTEXITCODE)."
            }
        } finally {
            Remove-Item -LiteralPath $tmpProjDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    } else {
        $outDll = Join-Path $OutDir "$AssemblyName.dll"
        $cscArgs = @(
            "/nologo", "/utf8output", "/codepage:65001", "/target:library", "/platform:x64"
        )
        if ($Defines.Count -gt 0) {
            $cscArgs += ("/define:" + ($Defines -join ";"))
        }
        $cscArgs += @(
            "/out:$outDll",
            "/reference:$($references[0])", "/reference:$($references[1])",
            "/reference:$($references[2])", "/reference:$acWindows",
            "/reference:System.Net.Http.dll", "/reference:Microsoft.CSharp.dll",
            "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
            "/reference:System.IO.Compression.dll", "/reference:System.IO.Compression.FileSystem.dll",
            "/reference:System.Xml.dll",
            "/reference:$presentationCore", "/reference:$windowsBase"
        ) + $SourceFiles
        & $compiler @cscArgs
        if ($LASTEXITCODE -ne 0) {
            throw "$AssemblyName compilation failed with exit code $LASTEXITCODE."
        }
    }
}

New-Item -ItemType Directory -Path $resolvedOutput -Force | Out-Null
$assembly = Join-Path $resolvedOutput "AIEngineer.AutoCAD.Context.dll"

$contextSources = @(
    (Join-Path $pluginRoot "SimpleJson.cs"),
    (Join-Path $pluginRoot "ContextCommands.cs"),
    (Join-Path $pluginRoot "ConnectionReviewChannel.cs"),
    (Join-Path $pluginRoot "DrawingChangeTracker.cs"),
    (Join-Path $pluginRoot "OperatorCommandChannel.cs"),
    (Join-Path $pluginRoot "DrawingExecutionCommands.cs"),
    (Join-Path $pluginRoot "ExcelTableInterop.cs"),
    (Join-Path $pluginRoot "CadToolExecutor.cs"),
    (Join-Path $pluginRoot "CadSpatialIndex.cs"),
    (Join-Path $pluginRoot "CadMepAndTakeoffTools.cs"),
    (Join-Path $pluginRoot "CadPanelAndQaTools.cs"),
    (Join-Path $pluginRoot "CadPanelManufacturingTools.cs"),
    (Join-Path $pluginRoot "CadProjectLegendDb.cs"),
    (Join-Path $pluginRoot "CadGuidedInventoryTools.cs"),
    (Join-Path $pluginRoot "CadElectricalShopDrawingEngine.cs"),
    (Join-Path $pluginRoot "CadShopDrawingAdvancedOps.cs"),
    (Join-Path $pluginRoot "CadElectricalShopDrawingUI.cs"),
    (Join-Path $pluginRoot "CadVisualCaptureTools.cs"),
    (Join-Path $pluginRoot "CadTextAndAttributesTools.cs"),
    (Join-Path $pluginRoot "CadGeometryQaAndLayoutTools.cs"),
    (Join-Path $pluginRoot "CadArchitecturalLayoutTools.cs"),
    (Join-Path $pluginRoot "CadDynamicRoomEngine.cs"),
    (Join-Path $pluginRoot "CadDynamicArchEngine.cs"),
    (Join-Path $pluginRoot "CadDynamicArchUI.cs"),
    (Join-Path $pluginRoot "CadLiveBoqAndManpowerEngine.cs"),
    (Join-Path $pluginRoot "CadLightingAndDialuxTools.cs"),
    (Join-Path $pluginRoot "CadMepDistributionTools.cs"),
    (Join-Path $pluginRoot "CadLvCalculationsTools.cs"),
    (Join-Path $pluginRoot "CadDistributionNetworkTools.cs"),
    (Join-Path $pluginRoot "CadAutoLispAssistantEngine.cs"),
    (Join-Path $pluginRoot "VoiceAssistant.cs"),
    (Join-Path $pluginRoot "DirectCadAgent.cs"),
    (Join-Path $pluginRoot "PaletteCommands.cs")
)
Invoke-AutoCadPluginBuild -AssemblyName "AIEngineer.AutoCAD.Context" -OutDir $resolvedOutput -SourceFiles $contextSources -Defines @()

$settings = [ordered]@{
    workspace_root = $resolvedWorkspace
    autocad_year = $AutoCADYear
    autocad_root = $resolvedAutoCAD
    runtime = if ($isNet8) { "net8.0-windows" } else { "net4x" }
    maximum_entities = 512
    maximum_layers = 128
    maximum_attributes_per_entity = 32
    maximum_points_per_entity = 4096
    maximum_text_bytes = 4096
    maximum_payload_bytes = 1048576
    maximum_nesting = 8
    maximum_duration_seconds = 30
    maximum_index_entities = 200000
    maximum_index_entities_per_chunk = 64
    maximum_index_chunks = 4096
    maximum_index_duration_seconds = 120
}
$settingsPath = Join-Path $resolvedOutput "settings.json"
$settings | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding UTF8

# Also emit standalone dedicated Panel Manufacturing 2D/3D Studio DLL (`AIENGPANEL` / `PANELAI`)
$panelSources = @(
    (Join-Path $pluginRoot "SimpleJson.cs"),
    (Join-Path $pluginRoot "DrawingExecutionCommands.cs"),
    (Join-Path $pluginRoot "ExcelTableInterop.cs"),
    (Join-Path $pluginRoot "CadToolExecutor.cs"),
    (Join-Path $pluginRoot "CadSpatialIndex.cs"),
    (Join-Path $pluginRoot "CadMepAndTakeoffTools.cs"),
    (Join-Path $pluginRoot "CadPanelAndQaTools.cs"),
    (Join-Path $pluginRoot "CadPanelManufacturingTools.cs"),
    (Join-Path $pluginRoot "CadProjectLegendDb.cs"),
    (Join-Path $pluginRoot "CadGuidedInventoryTools.cs"),
    (Join-Path $pluginRoot "CadElectricalShopDrawingEngine.cs"),
    (Join-Path $pluginRoot "CadShopDrawingAdvancedOps.cs"),
    (Join-Path $pluginRoot "CadElectricalShopDrawingUI.cs"),
    (Join-Path $pluginRoot "CadVisualCaptureTools.cs"),
    (Join-Path $pluginRoot "CadTextAndAttributesTools.cs"),
    (Join-Path $pluginRoot "CadGeometryQaAndLayoutTools.cs"),
    (Join-Path $pluginRoot "CadArchitecturalLayoutTools.cs"),
    (Join-Path $pluginRoot "CadDynamicRoomEngine.cs"),
    (Join-Path $pluginRoot "CadDynamicArchEngine.cs"),
    (Join-Path $pluginRoot "CadDynamicArchUI.cs"),
    (Join-Path $pluginRoot "CadLiveBoqAndManpowerEngine.cs"),
    (Join-Path $pluginRoot "CadLightingAndDialuxTools.cs"),
    (Join-Path $pluginRoot "CadMepDistributionTools.cs"),
    (Join-Path $pluginRoot "CadLvCalculationsTools.cs"),
    (Join-Path $pluginRoot "CadDistributionNetworkTools.cs"),
    (Join-Path $pluginRoot "CadAutoLispAssistantEngine.cs"),
    (Join-Path $pluginRoot "VoiceAssistant.cs"),
    (Join-Path $pluginRoot "DirectCadAgent.cs")
)
Invoke-AutoCadPluginBuild -AssemblyName "AIEngineer.AutoCAD.PanelManufacturing" -OutDir $resolvedOutput -SourceFiles $panelSources -Defines @("PANEL_MFG_STANDALONE")

Write-Output $assembly
