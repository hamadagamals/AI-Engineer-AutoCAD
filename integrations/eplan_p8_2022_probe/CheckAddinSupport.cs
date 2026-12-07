using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Eplan.EplApi.Starter;

namespace EplanAddinProbe
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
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

                return RunInside(binPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("OUTER_ERR=" + ex.GetType().FullName + ": " + ex.Message);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunInside(string binPath)
        {
            Eplan.EplApi.System.EplApplication app = null;
            try
            {
                app = new Eplan.EplApi.System.EplApplication();
                app.EplanBinFolder = binPath;
                app.QuietMode = Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                app.Init("", true, false);

                Console.WriteLine("LICENSE=" + app.License);
                Console.WriteLine("VARIANT=" + app.Variant);

                var s = new Eplan.EplApi.Base.Settings();
                string baseNode = "STATION.EplanEplApiModule.Default Setting.AsmAddIn";
                Console.WriteLine("SettingExists(" + baseNode + ".AssemblyPath)=" + s.ExistSetting(baseNode + ".AssemblyPath"));
                if (s.ExistSetting(baseNode + ".AssemblyPath"))
                {
                    int n = s.GetCountOfValues(baseNode + ".AssemblyPath");
                    Console.WriteLine("RegisteredAddinCount=" + n);
                    for (int i = 0; i < n; i++)
                    {
                        Console.WriteLine("  [" + i + "] Path=" + s.GetStringSetting(baseNode + ".AssemblyPath", i)
                            + " | Name=" + s.GetStringSetting(baseNode + ".AssemblyName", i)
                            + " | Type=" + s.GetStringSetting(baseNode + ".TypeName", i)
                            + " | Load=" + s.GetBoolSetting(baseNode + ".LoadOnStart", i));
                    }
                }

                var cli = new Eplan.EplApi.ApplicationFramework.CommandLineInterpreter();
                string[] actions = new[] {
                    "XAfActionRegisterAddin", "RegisterAddin", "UnregisterAddin",
                    "XAfRegisterAddin", "RegisterScript", "UnregisterScript",
                    "ExecuteScript", "XAfActionSetting", "XSettingsImport",
                    "XAfApiAddInDialog", "ApiAddInDialog"
                };
                foreach (var act in actions)
                {
                    Console.WriteLine("Action[" + act + "]=" + cli.IsExecutable(act));
                }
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
