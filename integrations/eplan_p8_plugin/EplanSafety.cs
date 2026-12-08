using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Eplan.EplApi.DataModel;

namespace AIEngineer.Eplan.Plugin
{
    /// <summary>
    /// Safety, backup, audit logging, safe DataModel property helpers, and shared DPAPI BYOK configuration.
    /// </summary>
    internal static class EplanSafety
    {
        private static readonly object AuditLock = new object();

        public static string SafeProp(Func<PropertyValue> getter)
        {
            if (getter == null) return "";
            try
            {
                return SafeProp(getter());
            }
            catch
            {
                return "";
            }
        }

        public static string SafeProp(PropertyValue pv)
        {
            if (pv == null) return "";
            try
            {
                if (pv.IsEmpty) return "";
                string raw = (pv.ToString() ?? "").Trim();
                return CleanEplanMultiLang(raw);
            }
            catch
            {
                return "";
            }
        }

        private static string CleanEplanMultiLang(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            if (!raw.Contains("@")) return raw;

            string[] segments = raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            string en = "";
            string ar = "";
            string first = "";
            foreach (string seg in segments)
            {
                int at = seg.IndexOf('@');
                if (at <= 0 || at + 1 >= seg.Length) continue;
                string lang = seg.Substring(0, at).Trim();
                string text = seg.Substring(at + 1).Trim();
                if (string.IsNullOrEmpty(text)) continue;

                if (string.IsNullOrEmpty(first)) first = text;
                if (lang.StartsWith("ar_", StringComparison.OrdinalIgnoreCase)) ar = text;
                else if (lang.StartsWith("en_", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(en)) en = text;
            }
            if (!string.IsNullOrEmpty(en)) return en;
            if (!string.IsNullOrEmpty(ar)) return ar;
            return !string.IsNullOrEmpty(first) ? first : raw;
        }

        public static string GetArgString(Dictionary<string, object> args, string key, string fallback = "")
        {
            if (args == null || !args.ContainsKey(key) || args[key] == null) return fallback;
            return Convert.ToString(args[key], CultureInfo.InvariantCulture) ?? fallback;
        }

        public static int GetArgInt(Dictionary<string, object> args, string key, int fallback = 0)
        {
            if (args == null || !args.ContainsKey(key) || args[key] == null) return fallback;
            int val;
            return int.TryParse(Convert.ToString(args[key], CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out val)
                ? val
                : fallback;
        }

        public static double GetArgDouble(Dictionary<string, object> args, string key, double fallback = 0.0)
        {
            if (args == null || !args.ContainsKey(key) || args[key] == null) return fallback;
            double val;
            return double.TryParse(Convert.ToString(args[key], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out val)
                ? val
                : fallback;
        }

        public static bool GetArgBool(Dictionary<string, object> args, string key, bool fallback = false)
        {
            if (args == null || !args.ContainsKey(key) || args[key] == null) return fallback;
            if (args[key] is bool) return (bool)args[key];
            bool b;
            return bool.TryParse(Convert.ToString(args[key], CultureInfo.InvariantCulture), out b) ? b : fallback;
        }

        /// <summary>
        /// Creates a timestamped copy of the .elk file and matching .edb directory before mutating a project.
        /// </summary>
        public static string BackupProject(string elkPath)
        {
            if (string.IsNullOrWhiteSpace(elkPath) || !File.Exists(elkPath))
                throw new FileNotFoundException("EPLAN project (.elk) not found for backup.", elkPath);

            string projName = Path.GetFileNameWithoutExtension(elkPath);
            string projDir = Path.GetDirectoryName(elkPath) ?? "";
            string edbDir = Path.Combine(projDir, projName + ".edb");

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string backupRoot = Path.Combine(localApp, "AI-Engineer", "eplan_backups");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            string destDir = Path.Combine(backupRoot, projName + "_" + stamp);
            Directory.CreateDirectory(destDir);

            File.Copy(elkPath, Path.Combine(destDir, Path.GetFileName(elkPath)), true);
            if (Directory.Exists(edbDir))
            {
                CopyDirectory(edbDir, Path.Combine(destDir, projName + ".edb"));
            }
            return destDir;
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
            }
            foreach (string sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
            }
        }

        public static void AppendAudit(string operation, string projectPath, object details, bool ok)
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string dir = Path.Combine(appData, "AI-Engineer");
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "eplan_audit.jsonl");

                var entry = new Dictionary<string, object>
                {
                    { "timestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                    { "operation", operation ?? "" },
                    { "project", projectPath ?? "" },
                    { "ok", ok },
                    { "details", details }
                };

                lock (AuditLock)
                {
                    File.AppendAllText(logPath, SimpleJson.Serialize(entry) + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Keep operational workflow resilient if audit write fails.
            }
        }

        /// <summary>
        /// Restores the latest pre-mutation backup (.elk + .edb) for a project from eplan_audit.jsonl.
        /// </summary>
        public static Dictionary<string, object> RestoreLatestBackup(string elkPath)
        {
            if (string.IsNullOrWhiteSpace(elkPath))
                return new Dictionary<string, object> { { "ok", false }, { "error", "elkPath is required." } };

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string logPath = Path.Combine(appData, "AI-Engineer", "eplan_audit.jsonl");
            if (!File.Exists(logPath))
                return new Dictionary<string, object> { { "ok", false }, { "error", "No audit history found to rollback." } };

            string targetFull = Path.GetFullPath(elkPath);
            string bestBackupDir = "";
            string bestOp = "";

            string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                try
                {
                    var row = SimpleJson.DeserializeObject(lines[i]);
                    if (row == null) continue;
                    string proj = GetArgString(row, "project", "");
                    if (string.IsNullOrEmpty(proj)) continue;
                    if (!string.Equals(Path.GetFullPath(proj), targetFull, StringComparison.OrdinalIgnoreCase)) continue;
                    string op = GetArgString(row, "operation", "");
                    if (op == "rollback_last_mutation") continue;
                    var details = row.ContainsKey("details") ? row["details"] as Dictionary<string, object> : null;
                    string bDir = GetArgString(details, "backupDir", "");
                    if (!string.IsNullOrEmpty(bDir) && Directory.Exists(bDir))
                    {
                        bestBackupDir = bDir;
                        bestOp = op;
                        break;
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(bestBackupDir))
                return new Dictionary<string, object> { { "ok", false }, { "error", "No valid backup snapshot found for this project." } };

            string projName = Path.GetFileNameWithoutExtension(targetFull);
            string projDir = Path.GetDirectoryName(targetFull) ?? "";
            string destEdb = Path.Combine(projDir, projName + ".edb");
            string srcElk = Path.Combine(bestBackupDir, Path.GetFileName(targetFull));
            string srcEdb = Path.Combine(bestBackupDir, projName + ".edb");

            if (!File.Exists(srcElk))
                return new Dictionary<string, object> { { "ok", false }, { "error", "Backup .elk missing in " + bestBackupDir } };

            string safetyPreRollback = BackupProject(targetFull);
            File.Copy(srcElk, targetFull, true);
            if (Directory.Exists(srcEdb))
            {
                if (Directory.Exists(destEdb)) Directory.Delete(destEdb, true);
                CopyDirectory(srcEdb, destEdb);
            }

            var res = new Dictionary<string, object>
            {
                { "ok", true },
                { "restoredFrom", bestBackupDir },
                { "rolledBackOperation", bestOp },
                { "preRollbackSnapshot", safetyPreRollback }
            };
            AppendAudit("rollback_last_mutation", targetFull, res, true);
            return res;
        }
    }

    /// <summary>
    /// Shared DPAPI-encrypted Multi-LLM configuration (%APPDATA%\AI-Engineer\direct_ai_config.json),
    /// compatible with the AutoCAD and Revit plugins.
    /// </summary>
    internal sealed class EplanDirectAiConfig
    {
        public const string ProviderGemini = "gemini";
        public const string ProviderClaude = "claude";
        public const string ProviderOpenAI = "openai";

        private const string DpapiPrefix = "dpapi:";
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("AI-Engineer.AutoCAD.DirectAiConfig.v1");

        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DATA_BLOB pDataIn, string szDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public string Provider = ProviderGemini;
        public string GeminiApiKey = "";
        public string GeminiModel = "gemini-2.5-flash";
        public string ClaudeApiKey = "";
        public string ClaudeModel = "claude-sonnet-4-20250514";
        public string OpenAIApiKey = "";
        public string OpenAIModel = "gpt-4.1";
        public string OpenAIBaseUrl = "https://api.openai.com/v1";

        public static string ConfigFilePath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "AI-Engineer"), "direct_ai_config.json");
            }
        }

        public string GetApiKey(string provider)
        {
            string p = (provider ?? Provider ?? ProviderGemini).Trim().ToLowerInvariant();
            if (p == ProviderClaude) return ClaudeApiKey ?? "";
            if (p == ProviderOpenAI) return OpenAIApiKey ?? "";
            return GeminiApiKey ?? "";
        }

        public string GetModel(string provider)
        {
            string p = (provider ?? Provider ?? ProviderGemini).Trim().ToLowerInvariant();
            if (p == ProviderClaude) return string.IsNullOrWhiteSpace(ClaudeModel) ? "claude-sonnet-4-20250514" : ClaudeModel;
            if (p == ProviderOpenAI) return string.IsNullOrWhiteSpace(OpenAIModel) ? "gpt-4.1" : OpenAIModel;
            return string.IsNullOrWhiteSpace(GeminiModel) ? "gemini-2.5-flash" : GeminiModel;
        }

        public static EplanDirectAiConfig Load()
        {
            var cfg = new EplanDirectAiConfig();
            try
            {
                string path = ConfigFilePath;
                if (!File.Exists(path)) return cfg;
                var map = SimpleJson.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                if (map == null) return cfg;

                cfg.Provider = EplanSafety.GetArgString(map, "provider", ProviderGemini);
                if (cfg.Provider == "local") cfg.Provider = ProviderGemini;
                cfg.GeminiApiKey = UnprotectSecret(FirstNonEmpty(map, "gemini_api_key", "geminiApiKey"));
                cfg.GeminiModel = FirstNonEmpty(map, "gemini_model", "geminiModel", cfg.GeminiModel);
                cfg.ClaudeApiKey = UnprotectSecret(FirstNonEmpty(map, "claude_api_key", "claudeApiKey"));
                cfg.ClaudeModel = FirstNonEmpty(map, "claude_model", "claudeModel", cfg.ClaudeModel);
                cfg.OpenAIApiKey = UnprotectSecret(FirstNonEmpty(map, "openai_api_key", "openAIApiKey"));
                cfg.OpenAIModel = FirstNonEmpty(map, "openai_model", "openAIModel", cfg.OpenAIModel);
                cfg.OpenAIBaseUrl = FirstNonEmpty(map, "openai_base_url", "openAIBaseUrl", cfg.OpenAIBaseUrl);
            }
            catch
            {
                // Return default config on read error.
            }
            return cfg;
        }

        private static string FirstNonEmpty(Dictionary<string, object> map, string k1, string k2, string fallback = "")
        {
            string v1 = EplanSafety.GetArgString(map, k1, "");
            if (!string.IsNullOrWhiteSpace(v1)) return v1;
            string v2 = EplanSafety.GetArgString(map, k2, "");
            if (!string.IsNullOrWhiteSpace(v2)) return v2;
            return fallback;
        }

        public void Save()
        {
            string path = ConfigFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Dictionary<string, object> existing = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(path))
                {
                    var parsed = SimpleJson.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                    if (parsed != null) existing = parsed;
                }
            }
            catch { }

            existing["provider"] = Provider ?? ProviderGemini;
            if (!string.IsNullOrWhiteSpace(GeminiApiKey)) existing["gemini_api_key"] = ProtectSecret(GeminiApiKey);
            existing["gemini_model"] = GeminiModel ?? "";
            if (!string.IsNullOrWhiteSpace(ClaudeApiKey)) existing["claude_api_key"] = ProtectSecret(ClaudeApiKey);
            existing["claude_model"] = ClaudeModel ?? "";
            if (!string.IsNullOrWhiteSpace(OpenAIApiKey)) existing["openai_api_key"] = ProtectSecret(OpenAIApiKey);
            existing["openai_model"] = OpenAIModel ?? "";
            existing["openai_base_url"] = OpenAIBaseUrl ?? "https://api.openai.com/v1";

            File.WriteAllText(path, SimpleJson.Serialize(existing), new UTF8Encoding(false));
        }

        private static string ProtectSecret(string plain)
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

                entBlob.cbData = DpapiEntropy.Length;
                entBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
                Marshal.Copy(DpapiEntropy, 0, entBlob.pbData, DpapiEntropy.Length);

                if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
                    return "";

                byte[] enc = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, enc, 0, outBlob.cbData);
                return DpapiPrefix + Convert.ToBase64String(enc);
            }
            catch { return ""; }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        private static string UnprotectSecret(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return "";
            string s = stored.Trim();
            if (!s.StartsWith(DpapiPrefix, StringComparison.Ordinal)) return s;
            try
            {
                byte[] enc = Convert.FromBase64String(s.Substring(DpapiPrefix.Length));
                DATA_BLOB inBlob = new DATA_BLOB();
                DATA_BLOB entBlob = new DATA_BLOB();
                DATA_BLOB outBlob = new DATA_BLOB();
                try
                {
                    inBlob.cbData = enc.Length;
                    inBlob.pbData = Marshal.AllocHGlobal(enc.Length);
                    Marshal.Copy(enc, 0, inBlob.pbData, enc.Length);

                    entBlob.cbData = DpapiEntropy.Length;
                    entBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
                    Marshal.Copy(DpapiEntropy, 0, entBlob.pbData, DpapiEntropy.Length);

                    if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
                        return "";

                    byte[] plain = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
                    return Encoding.UTF8.GetString(plain);
                }
                finally
                {
                    if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                    if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
                    if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                }
            }
            catch { return ""; }
        }
    }
}
