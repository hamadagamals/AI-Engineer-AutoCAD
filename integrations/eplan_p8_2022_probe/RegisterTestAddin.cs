using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Eplan.EplApi.Starter;

namespace EplanRegisterTest
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "register";
            try
            {
                List<EplanData> versions = new List<EplanData>();
                new EplanFinder().GetInstalledEplanVersions(ref versions, true);
                string binPath = @"C:\Program Files\EPLAN\Electric P8\2022.0.3\Bin";
                if (versions.Count > 0 && !string.IsNullOrEmpty(versions[0].EplanPath))
                    binPath = Path.GetDirectoryName(versions[0].EplanPath);

                AssemblyResolver resolver = new AssemblyResolver();
                resolver.SetEplanBinPath(binPath);
                resolver.PinToEplan();

                return RunInside(binPath, mode);
            }
            catch (Exception ex)
            {
                Console.WriteLine("OUTER_ERR=" + ex.GetType().FullName + ": " + ex.Message);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunInside(string binPath, string mode)
        {
            Eplan.EplApi.System.EplApplication app = null;
            try
            {
                app = new Eplan.EplApi.System.EplApplication();
                app.EplanBinFolder = binPath;
                app.QuietMode = Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                app.Init("", true, false);

                var s = new Eplan.EplApi.Base.Settings();
                string baseNode = "STATION.EplanEplApiModule.Default Setting.AsmAddIn";
                string dllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Eplan.EplAddIn.AIEngineerTest.dll");

                if (mode == "unregister")
                {
                    s.RemoveAllIndexedSetting(baseNode + ".AssemblyPath");
                    s.RemoveAllIndexedSetting(baseNode + ".AssemblyName");
                    s.RemoveAllIndexedSetting(baseNode + ".TypeName");
                    s.RemoveAllIndexedSetting(baseNode + ".LoadOnStart");
                    Console.WriteLine("UNREGISTERED_OK=True");
                    return 0;
                }

                if (mode == "regscript")
                {
                    string scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AIEngineerTestScript.cs");
                    var cli = new Eplan.EplApi.ApplicationFramework.CommandLineInterpreter();
                    var ctx = new Eplan.EplApi.ApplicationFramework.ActionCallingContext();
                    ctx.AddParameter("ScriptFile", scriptPath);
                    bool ok = cli.Execute("RegisterScript", ctx);
                    Console.WriteLine("REGISTER_SCRIPT_OK=" + ok);
                    int sc = s.ExistSetting("STATION.EplanEplApiScriptGui.Scripts") ? s.GetCountOfValues("STATION.EplanEplApiScriptGui.Scripts") : 0;
                    Console.WriteLine("REGISTERED_SCRIPTS_COUNT=" + sc);
                    for (int i = 0; i < sc; i++)
                        Console.WriteLine("  SCRIPT[" + i + "]=" + s.GetStringSetting("STATION.EplanEplApiScriptGui.Scripts", i));
                    return 0;
                }

                if (mode == "unregscript")
                {
                    string scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AIEngineerTestScript.cs");
                    var cli = new Eplan.EplApi.ApplicationFramework.CommandLineInterpreter();
                    var ctx = new Eplan.EplApi.ApplicationFramework.ActionCallingContext();
                    ctx.AddParameter("ScriptFile", scriptPath);
                    bool ok = cli.Execute("UnregisterScript", ctx);
                    Console.WriteLine("UNREGISTER_SCRIPT_OK=" + ok);
                    return 0;
                }

                AssemblyName an = AssemblyName.GetAssemblyName(dllPath);
                s.SetStringSetting(baseNode + ".AssemblyPath", dllPath, 0);
                s.SetStringSetting(baseNode + ".AssemblyName", an.FullName, 0);
                s.SetStringSetting(baseNode + ".TypeName", "Eplan.EplAddIn.AIEngineerTest.AddInModule", 0);
                s.SetBoolSetting(baseNode + ".LoadOnStart", true, 0);

                Console.WriteLine("REGISTERED_COUNT=" + s.GetCountOfValues(baseNode + ".AssemblyPath"));
                Console.WriteLine("PATH[0]=" + s.GetStringSetting(baseNode + ".AssemblyPath", 0));
                Console.WriteLine("NAME[0]=" + s.GetStringSetting(baseNode + ".AssemblyName", 0));
                Console.WriteLine("TYPE[0]=" + s.GetStringSetting(baseNode + ".TypeName", 0));
                Console.WriteLine("LOAD[0]=" + s.GetBoolSetting(baseNode + ".LoadOnStart", 0));
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERR=" + ex.GetType().FullName + ": " + ex.Message);
                return 2;
            }
            finally
            {
                if (app != null)
                {
                    try { app.Exit(); } catch { }
                }
            }
        }
    }
}
