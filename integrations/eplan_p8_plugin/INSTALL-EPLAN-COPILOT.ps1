param(
    [switch]$Unregister
)

$ErrorActionPreference = "Stop"
$pluginDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$installDir = Join-Path $env:LOCALAPPDATA "AI-Engineer\eplan_p8_plugin"

& (Join-Path $pluginDir "build_eplan_plugin.ps1") -OutDir $installDir

$probeExe = Join-Path $installDir "EplanScriptRegistrar.exe"
$eplanBin = "C:\Program Files\EPLAN\Platform\2022.0.3\Bin"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

$regCs = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Eplan.EplApi.Starter;

internal static class Registrar
{
    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "register";
        string scriptFile = args.Length > 1 ? args[1] : "";

        List<EplanData> versions = new List<EplanData>();
        new EplanFinder().GetInstalledEplanVersions(ref versions, true);
        string binPath = @"C:\Program Files\EPLAN\Electric P8\2022.0.3\Bin";
        if (versions.Count > 0 && !string.IsNullOrEmpty(versions[0].EplanPath))
        {
            string dir = Path.GetDirectoryName(versions[0].EplanPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                binPath = dir;
        }

        AssemblyResolver resolver = new AssemblyResolver();
        resolver.SetEplanBinPath(binPath);
        resolver.PinToEplan();
        return RunInside(binPath, mode, scriptFile);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunInside(string binPath, string mode, string scriptFile)
    {
        var app = new Eplan.EplApi.System.EplApplication();
        try
        {
            app.EplanBinFolder = binPath;
            app.QuietMode = Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
            app.Init("", true, false);
            var s = new Eplan.EplApi.Base.Settings();
            var cli = new Eplan.EplApi.ApplicationFramework.CommandLineInterpreter();
            string key = "STATION.EplanEplApiScriptGui.Scripts";
            bool alreadyRegistered = false;
            int n = s.ExistSetting(key) ? s.GetCountOfValues(key) : 0;
            for (int i = 0; i < n; i++)
            {
                if (string.Equals(s.GetStringSetting(key, i), scriptFile, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyRegistered = true;
                    break;
                }
            }

            if (mode == "unregister")
            {
                var uctx = new Eplan.EplApi.ApplicationFramework.ActionCallingContext();
                uctx.AddParameter("ScriptFile", scriptFile);
                bool uok = cli.Execute("UnregisterScript", uctx);
                Console.WriteLine("UnregisterScript_OK=" + uok);
                return uok ? 0 : 2;
            }

            if (alreadyRegistered)
            {
                Console.WriteLine("RegisterScript_OK=True (already registered; script file updated on disk)");
                return 0;
            }

            var ctx = new Eplan.EplApi.ApplicationFramework.ActionCallingContext();
            ctx.AddParameter("ScriptFile", scriptFile);
            bool ok = cli.Execute("RegisterScript", ctx);
            Console.WriteLine("RegisterScript_OK=" + ok);
            return ok ? 0 : 2;
        }
        finally
        {
            try { app.Exit(); } catch {}
        }
    }
}
'@

$regCsPath = Join-Path $installDir "EplanScriptRegistrar.cs"
Set-Content -Path $regCsPath -Value $regCs -Encoding UTF8

& $csc /nologo /platform:x64 /out:$probeExe `
    /r:"$eplanBin\Eplan.EplApi.Starteru.dll" `
    /r:"$eplanBin\Eplan.EplApi.Systemu.dll" `
    /r:"$eplanBin\Eplan.EplApi.AFu.dll" `
    /r:"$eplanBin\Eplan.EplApi.Baseu.dll" `
    $regCsPath

if ($LASTEXITCODE -ne 0) { throw "Failed to compile script registrar." }

$scriptPath = Join-Path $installDir "AIEngineerEplanCopilot.cs"
$mode = if ($Unregister) { "unregister" } else { "register" }
& $probeExe $mode $scriptPath
if ($LASTEXITCODE -ne 0) { throw "EPLAN script $mode failed." }

Write-Host "Done! Open EPLAN Electric P8 2022 and look for the 'AI-Engineer' Ribbon tab." -ForegroundColor Green
