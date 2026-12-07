using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Eplan.EplApi.Starter;

namespace EplanApiProbe
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                List<EplanData> versions = new List<EplanData>();
                EplanFinder finder = new EplanFinder();
                finder.GetInstalledEplanVersions(ref versions, true);
                string chosenVariantDir = @"C:\Program Files\EPLAN\Electric P8\2022.0.3\Bin";
                if (versions.Count > 0 && !string.IsNullOrEmpty(versions[0].EplanPath))
                    chosenVariantDir = Path.GetDirectoryName(versions[0].EplanPath);

                AssemblyResolver resolver = new AssemblyResolver();
                resolver.SetEplanBinPath(chosenVariantDir);
                resolver.PinToEplan();

                return RunInsidePinnedEplan(chosenVariantDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("OUTER_ERROR=" + ex.GetType().FullName + ": " + ex.Message);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunInsidePinnedEplan(string binPath)
        {
            Eplan.EplApi.System.EplApplication app = null;
            try
            {
                app = new Eplan.EplApi.System.EplApplication();
                app.EplanBinFolder = binPath;
                app.QuietMode = Eplan.EplApi.System.EplApplication.QuietModes.ShowNoDialogs;
                app.Init("", true, false);
                Console.WriteLine("API_INIT_OK=True | LICENSE=" + app.License);

                using (Eplan.EplApi.DataModel.LockingStep ls = new Eplan.EplApi.DataModel.LockingStep())
                using (Eplan.EplApi.DataModel.ProjectManager pm = new Eplan.EplApi.DataModel.ProjectManager())
                {
                    string projDir = pm.Paths.Projects;
                    string[] elk = Directory.Exists(projDir) ? Directory.GetFiles(projDir, "*.elk", SearchOption.TopDirectoryOnly) : new string[0];
                    Console.WriteLine("ELK_COUNT=" + elk.Length);
                    if (elk.Length > 0)
                    {
                        using (Eplan.EplApi.DataModel.Project p = pm.OpenProject(elk[0]))
                        {
                            Console.WriteLine("OPEN_PROJECT_OK=True | Name=" + p.ProjectName + " | PagesCount=" + p.Pages.Length);
                        }
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("API_ERR=" + ex.GetType().FullName + ": " + ex.Message);
                if (ex.InnerException != null)
                    Console.WriteLine("INNER=" + ex.InnerException.GetType().FullName + ": " + ex.InnerException.Message);
                return 2;
            }
            finally
            {
                if (app != null)
                {
                    try { app.Exit(); } catch (Exception) { }
                }
            }
        }
    }
}
