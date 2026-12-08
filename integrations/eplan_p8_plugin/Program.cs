using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Eplan.EplApi.Starter;

namespace AIEngineer.Eplan.Plugin
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            try
            {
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

                return RunPinned(binPath, args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(SimpleJson.Serialize(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", ex.GetType().FullName + ": " + ex.Message }
                }));
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunPinned(string binPath, string[] args)
        {
            string op = "";
            string elk = "";
            string argsJson = "{}";
            string argsFile = "";
            bool serverMode = true;
            int port = 8788;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--op" && i + 1 < args.Length) { op = args[++i]; serverMode = false; }
                else if (a == "--project" && i + 1 < args.Length) { elk = args[++i]; }
                else if (a == "--args" && i + 1 < args.Length) { argsJson = args[++i]; }
                else if (a == "--args-file" && i + 1 < args.Length) { argsFile = args[++i]; }
                else if (a == "--port" && i + 1 < args.Length) { int.TryParse(args[++i], out port); }
                else if (a == "--server") { serverMode = true; }
            }

            using (var session = new EplanSessionManager(binPath))
            {
                if (!serverMode)
                {
                    if (!string.IsNullOrEmpty(argsFile) && File.Exists(argsFile))
                        argsJson = File.ReadAllText(argsFile, Encoding.UTF8);

                    var parsedArgs = SimpleJson.DeserializeObject(argsJson) ?? new Dictionary<string, object>();
                    var result = session.ExecuteOperation(op, elk, parsedArgs);
                    Console.WriteLine(SimpleJson.Serialize(result));
                    return EplanSafety.GetArgBool(result, "ok", false) ? 0 : 2;
                }

                using (var bridge = new EplanHttpBridge(session, port))
                {
                    Console.CancelKeyPress += (s, e) =>
                    {
                        e.Cancel = true;
                        bridge.Dispose();
                        session.Dispose();
                    };
                    var httpThread = new System.Threading.Thread(bridge.RunBlocking)
                    {
                        IsBackground = true,
                        Name = "EplanHttpBridgeThread"
                    };
                    httpThread.Start();
                    session.RunStaLoopOnCurrentThread();
                }
                return 0;
            }
        }
    }
}
