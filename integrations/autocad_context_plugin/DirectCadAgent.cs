using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;

namespace AIEngineer.AutoCAD
{
    internal sealed class DirectAiConfig
    {
        public const string ProviderGemini = "gemini";
        public const string ProviderClaude = "claude";
        public const string ProviderOpenAI = "openai";
        public const string ProviderLocal = "local";

        public const string SortOrderAsk = "ask";
        public const string SortOrderLeftToRight = "left_to_right";
        public const string SortOrderRightToLeft = "right_to_left";
        public const string SortOrderTopToBottom = "top_to_bottom";
        public const string SortOrderBottomToTop = "bottom_to_top";

        public string Provider = ProviderGemini;
        public string GeminiApiKey = "";
        public string GeminiModel = "gemini-3.5-flash";
        public bool ModelMigratedV2 = false;
        public string ClaudeApiKey = "";
        public string ClaudeModel = "claude-sonnet-4-20250514";
        public string OpenAIApiKey = "";
        public string OpenAIModel = "gpt-5.3-codex";
        public string OpenAIBaseUrl = "https://api.openai.com/v1";
        public string OpenAIApiMode = "responses"; // "responses" or "chat_completions"
        public string PreferredCoordSortOrder = SortOrderAsk;
        public bool VoiceAutoSend = true;
        public bool VoiceSpeakReplies = true;

        public static string ConfigFilePath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "AI-Engineer"), "direct_ai_config.json");
            }
        }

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
            ref DATA_BLOB pDataIn,
            string szDataDescr,
            ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DATA_BLOB pDataIn,
            IntPtr ppszDataDescr,
            ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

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

                byte[] encBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, encBytes, 0, outBlob.cbData);
                return DpapiPrefix + Convert.ToBase64String(encBytes);
            }
            catch (Exception ex)
            {
                CadDiagnosticLog.Warn("DirectAiConfig.ProtectSecret", ex);
                return "";
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        private static string UnprotectSecret(string stored, out bool wasLegacyPlaintext)
        {
            wasLegacyPlaintext = false;
            string trimmed = (stored ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return "";
            if (trimmed.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                DATA_BLOB inBlob = new DATA_BLOB();
                DATA_BLOB entBlob = new DATA_BLOB();
                DATA_BLOB outBlob = new DATA_BLOB();
                try
                {
                    byte[] encBytes = Convert.FromBase64String(trimmed.Substring(DpapiPrefix.Length));
                    inBlob.cbData = encBytes.Length;
                    inBlob.pbData = Marshal.AllocHGlobal(encBytes.Length);
                    Marshal.Copy(encBytes, 0, inBlob.pbData, encBytes.Length);

                    entBlob.cbData = DpapiEntropy.Length;
                    entBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
                    Marshal.Copy(DpapiEntropy, 0, entBlob.pbData, DpapiEntropy.Length);

                    if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
                        return "";

                    byte[] plainBytes = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                    string decoded = Encoding.UTF8.GetString(plainBytes).Trim();
                    Array.Clear(plainBytes, 0, plainBytes.Length);
                    return decoded;
                }
                catch (Exception ex)
                {
                    CadDiagnosticLog.Warn("DirectAiConfig.UnprotectSecret", ex);
                    return "";
                }
                finally
                {
                    if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                    if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
                    if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                }
            }
            wasLegacyPlaintext = true;
            return trimmed;
        }

        public static DirectAiConfig Load()
        {
            DirectAiConfig cfg = new DirectAiConfig();
            bool needsEncryptionMigration = false;
            try
            {
                string path = ConfigFilePath;
                if (File.Exists(path))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    Dictionary<string, object> d = ser.DeserializeObject(raw) as Dictionary<string, object>;
                    if (d != null)
                    {
                        bool legacyGemini;
                        bool legacyClaude;
                        bool legacyOpenAI;
                        cfg.Provider = GetStr(d, "provider", cfg.Provider);
                        cfg.GeminiApiKey = UnprotectSecret(GetStr(d, "gemini_api_key", ""), out legacyGemini);
                        cfg.GeminiModel = GetStr(d, "gemini_model", cfg.GeminiModel);
                        cfg.ModelMigratedV2 = GetBoolCfg(d, "model_migrated_v2", false);
                        cfg.ClaudeApiKey = UnprotectSecret(GetStr(d, "claude_api_key", ""), out legacyClaude);
                        cfg.ClaudeModel = GetStr(d, "claude_model", cfg.ClaudeModel);
                        cfg.OpenAIApiKey = UnprotectSecret(GetStr(d, "openai_api_key", ""), out legacyOpenAI);
                        cfg.OpenAIModel = GetStr(d, "openai_model", cfg.OpenAIModel);
                        cfg.OpenAIBaseUrl = GetStr(d, "openai_base_url", cfg.OpenAIBaseUrl);
                        cfg.OpenAIApiMode = GetStr(d, "openai_api_mode", cfg.OpenAIApiMode);
                        cfg.PreferredCoordSortOrder = NormalizeSortOrderPref(GetStr(d, "preferred_coord_sort_order", cfg.PreferredCoordSortOrder));
                        cfg.VoiceAutoSend = GetBoolCfg(d, "voice_auto_send", cfg.VoiceAutoSend);
                        cfg.VoiceSpeakReplies = GetBoolCfg(d, "voice_speak_replies", cfg.VoiceSpeakReplies);
                        bool modelUpgraded = false;
                        if (!cfg.ModelMigratedV2)
                        {
                            if (string.Equals((cfg.GeminiModel ?? "").Trim(), "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase))
                            {
                                cfg.GeminiModel = "gemini-3.5-flash";
                            }
                            cfg.ModelMigratedV2 = true;
                            modelUpgraded = true;
                        }
                        needsEncryptionMigration = legacyGemini || legacyClaude || legacyOpenAI || modelUpgraded;
                    }
                }
            }
            catch (System.Exception __swallowed1) { CadDiagnosticLog.Warn("DirectCadAgent:L217", __swallowed1); }

            if (needsEncryptionMigration)
            {
                try { cfg.Save(); } catch (System.Exception __swallowed2) { CadDiagnosticLog.Warn("DirectCadAgent:L221", __swallowed2); }
            }

            if (string.IsNullOrWhiteSpace(cfg.GeminiApiKey))
                cfg.GeminiApiKey = ReadEnv("GEMINI_API_KEY");
            if (string.IsNullOrWhiteSpace(cfg.ClaudeApiKey))
                cfg.ClaudeApiKey = ReadEnv("ANTHROPIC_API_KEY");
            if (string.IsNullOrWhiteSpace(cfg.OpenAIApiKey))
                cfg.OpenAIApiKey = ReadEnv("OPENAI_API_KEY");

            string envProvider = ReadEnv("AI_ENGINEER_DIRECT_PROVIDER");
            if (!string.IsNullOrWhiteSpace(envProvider))
                cfg.Provider = envProvider.ToLowerInvariant();

            if (string.IsNullOrWhiteSpace(cfg.GeminiModel) ||
                string.Equals(cfg.GeminiModel, "gemini-2.5-flash-lite", StringComparison.OrdinalIgnoreCase))
            {
                cfg.GeminiModel = "gemini-3.5-flash";
            }
            if (string.IsNullOrWhiteSpace(cfg.ClaudeModel)) cfg.ClaudeModel = "claude-sonnet-4-20250514";
            if (string.IsNullOrWhiteSpace(cfg.OpenAIModel)) cfg.OpenAIModel = "gpt-5.3-codex";
            if (string.IsNullOrWhiteSpace(cfg.OpenAIBaseUrl)) cfg.OpenAIBaseUrl = "https://api.openai.com/v1";
            if (string.IsNullOrWhiteSpace(cfg.OpenAIApiMode)) cfg.OpenAIApiMode = "responses";

            return cfg;
        }

        public void Save()
        {
            string path = ConfigFilePath;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            Dictionary<string, object> existingDisk = null;
            if (File.Exists(path))
            {
                try
                {
                    JavaScriptSerializer existingSer = new JavaScriptSerializer();
                    existingDisk = existingSer.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                }
                catch (System.Exception __swallowed3) { CadDiagnosticLog.Warn("DirectCadAgent:L262", __swallowed3); }
            }

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["provider"] = Provider ?? ProviderGemini;
            string encGem = ProtectSecret(GeminiApiKey);
            if (string.IsNullOrEmpty(encGem) && !string.IsNullOrWhiteSpace(GeminiApiKey) && existingDisk != null && existingDisk.ContainsKey("gemini_api_key"))
                encGem = Convert.ToString(existingDisk["gemini_api_key"], CultureInfo.InvariantCulture) ?? "";
            d["gemini_api_key"] = encGem;
            d["gemini_model"] = (GeminiModel ?? "gemini-3.5-flash").Trim();
            d["model_migrated_v2"] = ModelMigratedV2;

            string encClaude = ProtectSecret(ClaudeApiKey);
            if (string.IsNullOrEmpty(encClaude) && !string.IsNullOrWhiteSpace(ClaudeApiKey) && existingDisk != null && existingDisk.ContainsKey("claude_api_key"))
                encClaude = Convert.ToString(existingDisk["claude_api_key"], CultureInfo.InvariantCulture) ?? "";
            d["claude_api_key"] = encClaude;
            d["claude_model"] = (ClaudeModel ?? "claude-sonnet-4-20250514").Trim();

            string encOpenAi = ProtectSecret(OpenAIApiKey);
            if (string.IsNullOrEmpty(encOpenAi) && !string.IsNullOrWhiteSpace(OpenAIApiKey) && existingDisk != null && existingDisk.ContainsKey("openai_api_key"))
                encOpenAi = Convert.ToString(existingDisk["openai_api_key"], CultureInfo.InvariantCulture) ?? "";
            d["openai_api_key"] = encOpenAi;
            d["openai_model"] = (OpenAIModel ?? "gpt-5.3-codex").Trim();
            d["openai_base_url"] = (OpenAIBaseUrl ?? "https://api.openai.com/v1").Trim().TrimEnd('/');
            d["openai_api_mode"] = (OpenAIApiMode ?? "responses").Trim();
            d["preferred_coord_sort_order"] = NormalizeSortOrderPref(PreferredCoordSortOrder);
            d["voice_auto_send"] = VoiceAutoSend;
            d["voice_speak_replies"] = VoiceSpeakReplies;

            JavaScriptSerializer ser = new JavaScriptSerializer();
            string payload = ser.Serialize(d);
            string tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, payload, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmpPath, path, null);
                    return;
                }
                catch (System.Exception __swallowed4) { CadDiagnosticLog.Warn("DirectCadAgent:L302", __swallowed4); }
            }
            File.Copy(tmpPath, path, true);
            try { File.Delete(tmpPath); } catch (System.Exception __swallowed5) { CadDiagnosticLog.Warn("DirectCadAgent:L305", __swallowed5); }
        }

        public static string NormalizeSortOrderPref(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return SortOrderAsk;
            string s = raw.Trim().ToLowerInvariant();
            if (s == SortOrderLeftToRight || s == SortOrderRightToLeft || s == SortOrderTopToBottom || s == SortOrderBottomToTop)
                return s;
            return SortOrderAsk;
        }

        public static string DescribeSortOrderPref(string order, bool isArabic)
        {
            string norm = NormalizeSortOrderPref(order);
            if (norm == SortOrderLeftToRight) return isArabic ? "من الشمال إلى اليمين (left_to_right)" : "Left to Right (left_to_right)";
            if (norm == SortOrderRightToLeft) return isArabic ? "من اليمين إلى الشمال (right_to_left)" : "Right to Left (right_to_left)";
            if (norm == SortOrderTopToBottom) return isArabic ? "من فوق إلى تحت (top_to_bottom)" : "Top to Bottom (top_to_bottom)";
            if (norm == SortOrderBottomToTop) return isArabic ? "من تحت إلى فوق (bottom_to_top)" : "Bottom to Top (bottom_to_top)";
            return isArabic ? "حسب الشات / اسألني قبل التنفيذ" : "Per chat prompt (ask if unspecified)";
        }

        public string GetApiKey(string provider)
        {
            if (provider == ProviderGemini)
                return FirstNonEmpty(GeminiApiKey, ReadEnv("GEMINI_API_KEY"));
            if (provider == ProviderClaude)
                return FirstNonEmpty(ClaudeApiKey, ReadEnv("ANTHROPIC_API_KEY"));
            if (provider == ProviderOpenAI)
                return FirstNonEmpty(OpenAIApiKey, ReadEnv("OPENAI_API_KEY"));
            return "";
        }

        public string GetModel(string provider)
        {
            if (provider == ProviderGemini) return string.IsNullOrWhiteSpace(GeminiModel) ? "gemini-3.5-flash" : GeminiModel.Trim();
            if (provider == ProviderClaude) return string.IsNullOrWhiteSpace(ClaudeModel) ? "claude-sonnet-4-20250514" : ClaudeModel.Trim();
            if (provider == ProviderOpenAI) return string.IsNullOrWhiteSpace(OpenAIModel) ? "gpt-5.3-codex" : OpenAIModel.Trim();
            return "";
        }

        public void SetModel(string provider, string model)
        {
            string m = (model ?? "").Trim();
            if (string.IsNullOrEmpty(m)) return;
            if (provider == ProviderGemini) GeminiModel = m;
            else if (provider == ProviderClaude) ClaudeModel = m;
            else if (provider == ProviderOpenAI) OpenAIModel = m;
        }

        public static string[] GetModelPresets(string provider)
        {
            if (provider == ProviderGemini)
            {
                return new string[]
                {
                    "gemini-3.5-flash",
                    "gemini-2.5-flash",
                    "gemini-3.1-pro-preview",
                    "gemini-3.5-flash-lite",
                    "gemini-3.1-flash-lite-preview",
                    "gemini-flash-lite-latest"
                };
            }
            if (provider == ProviderClaude)
            {
                return new string[]
                {
                    "claude-sonnet-4-20250514",
                    "claude-opus-4-20250514",
                    "claude-3-7-sonnet-20250219",
                    "claude-3-5-sonnet-latest",
                    "claude-3-5-haiku-latest"
                };
            }
            if (provider == ProviderOpenAI)
            {
                return new string[]
                {
                    "gpt-5.3-codex",
                    "gpt-5.2-codex",
                    "gpt-5",
                    "gpt-4.1",
                    "o4-mini",
                    "o3",
                    "gpt-4o"
                };
            }
            return new string[0];
        }

        private static string ReadEnv(string name)
        {
            string v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process);
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
            return !string.IsNullOrWhiteSpace(v) ? v.Trim() : "";
        }

        private static string FirstNonEmpty(string a, string b)
        {
            if (!string.IsNullOrWhiteSpace(a)) return a.Trim();
            return !string.IsNullOrWhiteSpace(b) ? b.Trim() : "";
        }

        private static string GetStr(Dictionary<string, object> d, string key, string defVal)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                string s = v.ToString().Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return defVal;
        }

        private static bool GetBoolCfg(Dictionary<string, object> d, string key, bool defVal)
        {
            object v;
            if (d.TryGetValue(key, out v) && v is bool) return (bool)v;
            return defVal;
        }
    }

    internal sealed class ApiKeysDialog : Form
    {
        private readonly TextBox _geminiKey = new TextBox();
        private readonly ComboBox _geminiModel = new ComboBox();
        private readonly TextBox _claudeKey = new TextBox();
        private readonly ComboBox _claudeModel = new ComboBox();
        private readonly TextBox _openaiKey = new TextBox();
        private readonly ComboBox _openaiModel = new ComboBox();
        private readonly TextBox _openaiBaseUrl = new TextBox();
        private readonly ComboBox _openaiMode = new ComboBox();
        private readonly CheckBox _showKeys = new CheckBox();
        private readonly Label _info = new Label();
        private readonly DirectAiConfig _config;

        public ApiKeysDialog(DirectAiConfig config, bool isArabic)
        {
            _config = config ?? DirectAiConfig.Load();
            Text = isArabic ? "إعدادات مفاتيح وموديلات الـ API المباشرة" : "Direct AI API Keys & Models";
            Width = 540;
            Height = 470;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            RightToLeft = isArabic ? RightToLeft.Yes : RightToLeft.No;
            Padding = new Padding(12);

            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 2;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
            grid.RowCount = 11;

            _geminiKey.UseSystemPasswordChar = true;
            _claudeKey.UseSystemPasswordChar = true;
            _openaiKey.UseSystemPasswordChar = true;
            _geminiKey.Dock = _claudeKey.Dock = _openaiKey.Dock = _openaiBaseUrl.Dock = DockStyle.Fill;

            ConfigureModelCombo(_geminiModel, DirectAiConfig.ProviderGemini, _config.GeminiModel);
            ConfigureModelCombo(_claudeModel, DirectAiConfig.ProviderClaude, _config.ClaudeModel);
            ConfigureModelCombo(_openaiModel, DirectAiConfig.ProviderOpenAI, _config.OpenAIModel);

            _openaiMode.Dock = DockStyle.Fill;
            _openaiMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _openaiMode.Items.Add("responses");
            _openaiMode.Items.Add("chat_completions");
            _openaiMode.SelectedIndex = string.Equals(_config.OpenAIApiMode, "chat_completions", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            _geminiKey.Text = _config.GetApiKey(DirectAiConfig.ProviderGemini);
            _claudeKey.Text = _config.GetApiKey(DirectAiConfig.ProviderClaude);
            _openaiKey.Text = _config.GetApiKey(DirectAiConfig.ProviderOpenAI);
            _openaiBaseUrl.Text = _config.OpenAIBaseUrl;

            AddRow(grid, 0, isArabic ? "مفتاح Gemini API:" : "Gemini API Key:", _geminiKey);
            AddRow(grid, 1, isArabic ? "موديل Gemini:" : "Gemini Model:", _geminiModel);
            AddRow(grid, 2, isArabic ? "مفتاح Claude API:" : "Claude API Key:", _claudeKey);
            AddRow(grid, 3, isArabic ? "موديل Claude:" : "Claude Model:", _claudeModel);
            AddRow(grid, 4, isArabic ? "مفتاح OpenAI / Codex:" : "OpenAI / Codex Key:", _openaiKey);
            AddRow(grid, 5, isArabic ? "موديل OpenAI / Codex:" : "OpenAI / Codex Model:", _openaiModel);
            AddRow(grid, 6, isArabic ? "نوع OpenAI API:" : "OpenAI Endpoint Mode:", _openaiMode);
            AddRow(grid, 7, isArabic ? "رابط OpenAI الأساسي:" : "OpenAI Base URL:", _openaiBaseUrl);

            _showKeys.Text = isArabic ? "إظهار المفاتيح" : "Show API keys";
            _showKeys.AutoSize = true;
            _showKeys.CheckedChanged += delegate
            {
                bool hide = !_showKeys.Checked;
                _geminiKey.UseSystemPasswordChar = hide;
                _claudeKey.UseSystemPasswordChar = hide;
                _openaiKey.UseSystemPasswordChar = hide;
            };
            grid.Controls.Add(new Label(), 0, 8);
            grid.Controls.Add(_showKeys, 1, 8);

            _info.AutoSize = true;
            _info.MaximumSize = new Size(490, 0);
            _info.ForeColor = Color.DimGray;
            _info.Text = isArabic
                ? "تُحفظ المفاتيح محليًا بشكل مشفّر (Windows DPAPI) في: " + DirectAiConfig.ConfigFilePath + "\nوتُقرأ تلقائيًا من متغيرات البيئة (GEMINI_API_KEY / ANTHROPIC_API_KEY / OPENAI_API_KEY) إن لم تُكتب هنا."
                : "API keys are stored locally encrypted (Windows DPAPI) in: " + DirectAiConfig.ConfigFilePath + "\nFalls back to Windows env vars automatically when empty.";
            grid.SetColumnSpan(_info, 2);
            grid.Controls.Add(_info, 0, 9);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.FlowDirection = isArabic ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
            Button saveBtn = new Button();
            saveBtn.Text = isArabic ? "حفظ وإغلاق" : "Save & Close";
            saveBtn.AutoSize = true;
            saveBtn.DialogResult = DialogResult.OK;
            Button cancelBtn = new Button();
            cancelBtn.Text = isArabic ? "إلغاء" : "Cancel";
            cancelBtn.AutoSize = true;
            cancelBtn.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(saveBtn);
            buttons.Controls.Add(cancelBtn);
            grid.SetColumnSpan(buttons, 2);
            grid.Controls.Add(buttons, 0, 10);

            Controls.Add(grid);
            AcceptButton = saveBtn;
            CancelButton = cancelBtn;

            saveBtn.Click += delegate
            {
                try
                {
                    _config.OpenAIBaseUrl = CadSafetyGuard.ValidateOpenAIBaseUrl(_openaiBaseUrl.Text);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "AI-Engineer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                    return;
                }
                _config.GeminiApiKey = (_geminiKey.Text ?? "").Trim();
                _config.GeminiModel = (_geminiModel.Text ?? "gemini-3.5-flash").Trim();
                _config.ClaudeApiKey = (_claudeKey.Text ?? "").Trim();
                _config.ClaudeModel = (_claudeModel.Text ?? "claude-sonnet-4-20250514").Trim();
                _config.OpenAIApiKey = (_openaiKey.Text ?? "").Trim();
                _config.OpenAIModel = (_openaiModel.Text ?? "gpt-5.3-codex").Trim();
                _config.OpenAIApiMode = _openaiMode.SelectedItem != null ? _openaiMode.SelectedItem.ToString() : "responses";
                _config.Save();
            };
        }

        private static void ConfigureModelCombo(ComboBox box, string provider, string current)
        {
            box.Dock = DockStyle.Fill;
            box.DropDownStyle = ComboBoxStyle.DropDown;
            foreach (string preset in DirectAiConfig.GetModelPresets(provider))
                box.Items.Add(preset);
            box.Text = current;
        }

        private static void AddRow(TableLayoutPanel grid, int row, string caption, Control ctrl)
        {
            Label lbl = new Label();
            lbl.Text = caption;
            lbl.AutoSize = true;
            lbl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            grid.Controls.Add(lbl, 0, row);
            grid.Controls.Add(ctrl, 1, row);
        }
    }

    internal sealed class DirectTurnRecord
    {
        public string Role;
        public string Text;
        public string ExecutedToolsSummary;
    }

    internal sealed class DirectAgentReply
    {
        public string Text;
        public List<string> ExecutedTools = new List<string>();
        public string ProviderUsed;
        public string ModelUsed;
        public string FallbackNotice;
        public bool VisualCaptureAttached;
        public string VisualCaptureInfo;
    }

    internal sealed class ApiCallException : InvalidOperationException
    {
        public int StatusCode;
        public string RawSnippet;
        public bool IsDailyQuotaExhausted;
        public bool IsRetryable;

        public ApiCallException(int statusCode, string message, string rawSnippet, bool isRetryable, bool isDailyQuota)
            : base(message)
        {
            StatusCode = statusCode;
            RawSnippet = rawSnippet ?? "";
            IsRetryable = isRetryable;
            IsDailyQuotaExhausted = isDailyQuota;
        }
    }

    internal sealed class DirectCadAgentSession
    {
        private const int MaxToolIterations = 14;
        private readonly List<DirectTurnRecord> _history = new List<DirectTurnRecord>();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private string _lastSketchBase64 = null;
        private string _lastSketchMime = null;
        private bool _cloudEgressApproved = false;
        private string _cloudEgressDestination = "";
        private static readonly HttpClient _http = CreateSharedHttpClient();

        private static HttpClient CreateSharedHttpClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (System.Exception __swallowed6) { CadDiagnosticLog.Warn("DirectCadAgent:L626", __swallowed6); }
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch (System.Exception __swallowed7) { CadDiagnosticLog.Warn("DirectCadAgent:L627", __swallowed7); } // TLS 1.3 when supported
            try { ServicePointManager.Expect100Continue = false; } catch (System.Exception __swallowed8) { CadDiagnosticLog.Warn("DirectCadAgent:L628", __swallowed8); }
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(120);
            return client;
        }

        public DirectCadAgentSession()
        {
            _json.MaxJsonLength = 16 * 1024 * 1024;
        }

        public void ClearHistory()
        {
            _history.Clear();
            _lastSketchBase64 = null;
            _lastSketchMime = null;
        }

        private bool IsCloudProviderDestination(string provider, DirectAiConfig config)
        {
            if (provider == DirectAiConfig.ProviderGemini || provider == DirectAiConfig.ProviderClaude)
                return true;
            if (provider == DirectAiConfig.ProviderOpenAI)
            {
                string safeUrl = CadSafetyGuard.ValidateOpenAIBaseUrl(config != null ? config.OpenAIBaseUrl : null);
                return !CadSafetyGuard.IsLoopbackUrl(safeUrl);
            }
            return false;
        }

        private void EnsureCloudEgressConsent(
            Control uiControl, DirectAiConfig config, string provider, string resolvedModel,
            bool hasSketchImage, bool willCaptureViewport, bool isArabic)
        {
            if (!IsCloudProviderDestination(provider, config)) return;
            string destKey = provider + ":" + resolvedModel;
            bool hasImageEgress = hasSketchImage || willCaptureViewport;
            if (_cloudEgressApproved && string.Equals(_cloudEgressDestination, destKey, StringComparison.OrdinalIgnoreCase) && !hasImageEgress)
                return;
            if (!Environment.UserInteractive || uiControl == null) return;
            if (_cloudEgressApproved && string.Equals(_cloudEgressDestination, destKey, StringComparison.OrdinalIgnoreCase) && !willCaptureViewport && !hasSketchImage)
                return;

            // Ask once per destination for session context egress, and always disclose when attaching a visual snapshot/sketch
            if (_cloudEgressApproved && !hasImageEgress) return;

            bool approved = false;
            string msg = isArabic
                ? ("سيتم إرسال بيانات المخطط وسياق المحادثة إلى مزوّد الذكاء السحابي:\n" +
                   "• المزود: " + provider + " (" + resolvedModel + ")\n" +
                   (hasImageEgress ? "• المرفق البصري: لقطة/صورة للمخطط أو الكروكي\n" : "") +
                   "\nهل توافق على إرسال هذه البيانات في هذه الجلسة؟")
                : ("Drawing context and conversation data will be sent to the cloud AI provider:\n" +
                   "• Provider: " + provider + " (" + resolvedModel + ")\n" +
                   (hasImageEgress ? "• Visual attachment: CAD viewport snapshot / sketch image\n" : "") +
                   "\nDo you approve sending this data for this session?");
            string title = isArabic ? "موافقة إرسال البيانات السحابية (Egress Consent)" : "Cloud Data Egress Confirmation";
            MarshalUi(uiControl, delegate
            {
                DialogResult dr = MessageBox.Show(uiControl, msg, title, MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1);
                approved = (dr == DialogResult.Yes);
            });
            if (!approved)
            {
                CadAuditLog.Record("autocad", "", provider, resolvedModel, "egress_consent", false, "Engineer declined cloud data egress.");
                throw new InvalidOperationException(isArabic
                    ? "تم إلغاء الإرسال السحابي بناءً على قرار المهندس."
                    : "Cloud transmission cancelled by engineer.");
            }
            _cloudEgressApproved = true;
            _cloudEgressDestination = destKey;
            CadAuditLog.Record("autocad", "", provider, resolvedModel, "egress_consent", true, "Approved egress (image=" + hasImageEgress + ")");
        }

        private bool ConfirmDestructiveOrBulkCadTool(
            Control uiControl, string lowerTool, Dictionary<string, object> toolArgs, bool isArabic)
        {
            if (!Environment.UserInteractive || uiControl == null) return true;
            bool needsConfirm = false;
            string detail = "";
            if (lowerTool == "delete_entities")
            {
                needsConfirm = true;
                string layer = toolArgs != null && toolArgs.ContainsKey("layer") && toolArgs["layer"] != null ? toolArgs["layer"].ToString() : "";
                bool clearRev = toolArgs != null && toolArgs.ContainsKey("clear_review_layer") && toolArgs["clear_review_layer"] is bool && (bool)toolArgs["clear_review_layer"];
                bool clearHl = toolArgs != null && toolArgs.ContainsKey("clear_highlight_layer") && toolArgs["clear_highlight_layer"] is bool && (bool)toolArgs["clear_highlight_layer"];
                if (clearRev || clearHl) return true; // Clearing temporary preview/highlight layers is safe
                detail = !string.IsNullOrEmpty(layer)
                    ? ("delete_entities (layer: " + layer + ")")
                    : "delete_entities";
            }
            else if (lowerTool == "modify_entities" && toolArgs != null)
            {
                bool previewOnly = toolArgs.ContainsKey("preview_only") && toolArgs["preview_only"] is bool && (bool)toolArgs["preview_only"];
                bool hasBulk = toolArgs.ContainsKey("layer_filter") || toolArgs.ContainsKey("filter_layer") || toolArgs.ContainsKey("filter");
                if (!previewOnly && hasBulk)
                {
                    needsConfirm = true;
                    detail = "modify_entities (bulk layer/filter mutation)";
                }
            }
            else if (lowerTool == "duplicate_drawing" && toolArgs != null)
            {
                bool overwrite = toolArgs.ContainsKey("overwrite") && toolArgs["overwrite"] is bool && (bool)toolArgs["overwrite"];
                if (overwrite)
                {
                    needsConfirm = true;
                    detail = "duplicate_drawing (overwrite=true)";
                }
            }
            if (!needsConfirm) return true;

            bool confirmed = false;
            string prompt = isArabic
                ? ("تنبيه أمان هندسي:\nيطلب المساعد تنفيذ عملية تعديل/حذف حساسة داخل الرسم:\n• الأداة: " + detail + "\n\nهل تؤكد السماح بالتنفيذ؟")
                : ("Engineering Safety Gate:\nThe AI requests a destructive or bulk mutation inside the drawing:\n• Tool: " + detail + "\n\nApprove execution?");
            string caption = isArabic ? "تأكيد العملية الحساسة — AI-Engineer" : "Confirm Sensitive CAD Operation";
            MarshalUi(uiControl, delegate
            {
                DialogResult dr = MessageBox.Show(uiControl, prompt, caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                confirmed = (dr == DialogResult.Yes);
            });
            return confirmed;
        }

        public int TurnCount { get { return _history.Count; } }

        public Task<DirectAgentReply> SendAsync(
            Control uiControl,
            DirectAiConfig config,
            string provider,
            string model,
            string userMessage,
            bool isArabic,
            Action<string> onProgress)
        {
            return SendAsync(uiControl, config, provider, model, userMessage, isArabic, onProgress, false);
        }

        public Task<DirectAgentReply> SendAsync(
            Control uiControl,
            DirectAiConfig config,
            string provider,
            string model,
            string userMessage,
            bool isArabic,
            Action<string> onProgress,
            bool attachVisualCapture)
        {
            return SendAsync(uiControl, config, provider, model, userMessage, isArabic, onProgress, attachVisualCapture, null, null);
        }

        public async Task<DirectAgentReply> SendAsync(
            Control uiControl,
            DirectAiConfig config,
            string provider,
            string model,
            string userMessage,
            bool isArabic,
            Action<string> onProgress,
            bool attachVisualCapture,
            string attachedSketchBase64,
            string attachedSketchMime)
        {
            if (config == null) config = DirectAiConfig.Load();
            string apiKey = config.GetApiKey(provider);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                string envHint = provider == DirectAiConfig.ProviderGemini ? "GEMINI_API_KEY"
                    : (provider == DirectAiConfig.ProviderClaude ? "ANTHROPIC_API_KEY" : "OPENAI_API_KEY");
                throw new InvalidOperationException(
                    isArabic
                        ? "مفتاح API غير مضبوط للمزود '" + provider + "'. اضغط زر [🔑 API] أدناه أو اضبط متغير البيئة " + envHint + "."
                        : "API key not configured for '" + provider + "'. Click [🔑 API] or set " + envHint + ".");
            }

            string resolvedModel = string.IsNullOrWhiteSpace(model) ? config.GetModel(provider) : model.Trim();
            string actualModelUsed = resolvedModel;
            string fallbackNotice = null;
            string preferredSortOrder = DirectAiConfig.NormalizeSortOrderPref(config.PreferredCoordSortOrder);
            string systemPrompt = BuildSystemPrompt(isArabic, preferredSortOrder);
            List<DirectTurnRecord> historySnapshot = new List<DirectTurnRecord>(_history);
            List<string> executedTools = new List<string>();
            string msgInferredSort = InferRequestedCoordSortOrderFromText(userMessage);

            List<string> initialSelectedHandles = new List<string>();
            int initialCmdActive = 0;
            string initialImageB64 = !string.IsNullOrWhiteSpace(attachedSketchBase64) ? attachedSketchBase64.Trim() : null;
            string initialImageMime = !string.IsNullOrWhiteSpace(attachedSketchMime) ? attachedSketchMime.Trim() : null;
            string lowUserMsg = (userMessage ?? "").ToLowerInvariant();
            bool userMentionsSketch = lowUserMsg.Contains("كروكي") || lowUserMsg.Contains("الكروكي") ||
                                      lowUserMsg.Contains("sketch") || lowUserMsg.Contains("نفس الرسم") ||
                                      lowUserMsg.Contains("اللي بعته") || lowUserMsg.Contains("اللى بعته");
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                _lastSketchBase64 = initialImageB64;
                _lastSketchMime = string.IsNullOrEmpty(initialImageMime) ? "image/png" : initialImageMime;
            }
            else if (userMentionsSketch && !string.IsNullOrEmpty(_lastSketchBase64))
            {
                initialImageB64 = _lastSketchBase64;
                initialImageMime = _lastSketchMime ?? "image/png";
            }
            bool sketchTurnActive = !string.IsNullOrEmpty(initialImageB64) || userMentionsSketch;
            bool userWantsLightingOrMep = ContainsAnyKeyword(lowUserMsg,
                "اضاءة", "إضاءة", "انارة", "إنارة", "كشاف", "كشافات", "لمبة", "لمبات", "لوكس",
                "كهرباء", "افياش", "أفياش", "فيش", "مفاتيح", "مفتاح", "سوكيت", "توصيلات", "لوحة",
                "lux", "dialux", "lighting", "luminaire", "electrical", "socket", "switch", "circuit", "mep");
            string initialVisualInfo = !string.IsNullOrEmpty(initialImageB64) ? "uploaded_sketch" : null;
            string effectiveUserMessage = userMessage;
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                effectiveUserMessage = (userMessage ?? "") +
                    "\n\n[ATTACHED ARCHITECTURAL SKETCH IMAGE ('كروكي') — STRICT VERBATIM TRACE MODE]:\n" +
                    "STEP 1 — READ & CLOSE PERIMETER MATH FIRST: Trace the outer boundary clockwise starting from bottom-left (0, 0). Sum the West total height vs East stacked heights + horizontal steps (e.g., if left wall shows 10m lower + 4m upper = 14m total depth, keep total depth ~14m; if lower right has two 3m x 5m rooms beside a 2m x 10m left corridor, bottom width = 2+3 = 5m!). Read EVERY step/notch/L-shape, door arc (`width_m`), and wall thickness carefully.\n" +
                    "STEP 2 — BUILD WITH EXACT SHAPE & COORDS: Call `design_architectural_floorplan` with `sketch_mode: true`, exact `wall_thickness_m` (e.g. 0.20), `door_width_m` (e.g. 1.0), `coordinate_mode: \"centerline\"`, explicit `rooms` (use `vertices_m: [[x,y],...]` for any L-shaped/stepped wing so its stepped recess matches verbatim, and `[x_m, y_m, width_m, depth_m]` for rectangular rooms), and `explicit_doors` (`from`, `to`, `side`, `width_m`).\n" +
                    "STEP 3 — FORBIDDEN: NEVER set `auto_layout: true`, NEVER invent extra rooms (`المطبخ/الاستقبال/الحديقة`) or square boxes not visible in the sketch, and NEVER run `lighting_design_engine` or `design_electrical_floorplan` unless explicitly requested!\n" +
                    "STEP 4 — MANDATORY GEOMETRIC + VISUAL SELF-AUDIT: After `design_architectural_floorplan`, call `capture_visual_view(scope: \"extents\")` and compare `total_width_m`, `total_depth_m`, every exterior wing step, and every room `net_width_m x net_depth_m` against the handwritten sketch. If ANY dimension, L-step, or room shape differs from the sketch (e.g. drawing a square instead of a tall L-shaped wing, or 5m width instead of 3m!), DO NOT say it matches — immediately fix `rooms[]` and rebuild (`replace_existing: true`)!";
            }
            bool shouldPreCapture = string.IsNullOrEmpty(initialImageB64) && (attachVisualCapture || UserRequestsVisualInspection(userMessage));

            MarshalUi(uiControl, delegate
            {
                Document activeDoc = null;
                try
                {
                    activeDoc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                    if (activeDoc != null)
                    {
                        initialSelectedHandles = CadToolExecutor.GetSelectedHandleStrings(activeDoc);
                        if (initialSelectedHandles.Count > 0)
                            CadToolExecutor.RecordUserSelectionSnapshot(activeDoc, initialSelectedHandles);
                    }
                }
                catch (System.Exception __swallowed9) { CadDiagnosticLog.Warn("DirectCadAgent:L862", __swallowed9); }
                try
                {
                    object rawCmd = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CMDACTIVE");
                    if (rawCmd != null) initialCmdActive = Convert.ToInt32(rawCmd, CultureInfo.InvariantCulture);
                }
                catch (System.Exception __swallowed10) { CadDiagnosticLog.Warn("DirectCadAgent:L868", __swallowed10); }

                if (activeDoc != null && shouldPreCapture && (attachVisualCapture || initialSelectedHandles.Count > 0))
                {
                    if (onProgress != null)
                    {
                        onProgress(isArabic
                            ? "يلتقط صورة بصرية عالية الدقة للجزء المحدد من المخطط..."
                            : "Capturing high-res visual snapshot of selected CAD region...");
                    }
                    try
                    {
                        string visScope = initialSelectedHandles.Count > 0 ? "selection" : "auto";
                        Dictionary<string, object> visRes = CadToolExecutor.ExecuteTool(
                            activeDoc, "capture_visual_view",
                            new Dictionary<string, object> { { "scope", visScope }, { "annotate_block_names", true } });
                        ExtractAndStripVisionImage(visRes, out initialImageB64, out initialImageMime);
                        if (!string.IsNullOrEmpty(initialImageB64))
                        {
                            executedTools.Add(SummarizeToolCall("capture_visual_view", visRes));
                            string scUsed = visRes.ContainsKey("scope_used") && visRes["scope_used"] != null ? visRes["scope_used"].ToString() : visScope;
                            string wPx = visRes.ContainsKey("width_px") ? visRes["width_px"].ToString() : "?";
                            string hPx = visRes.ContainsKey("height_px") ? visRes["height_px"].ToString() : "?";
                            string blocksJson = visRes.ContainsKey("blocks_in_view") ? _json.Serialize(visRes["blocks_in_view"]) : "{}";
                            string boundsJson = visRes.ContainsKey("bounds") ? _json.Serialize(visRes["bounds"]) : "[]";
                            initialVisualInfo = scUsed + " (" + wPx + "x" + hPx + ", sel=" + initialSelectedHandles.Count + ")";
                            effectiveUserMessage = (userMessage ?? "") +
                                "\n\n[Attached High-Res CAD Visual Snapshot — scope=" + scUsed +
                                ", size=" + wPx + "x" + hPx +
                                ", selected_entities=" + initialSelectedHandles.Count +
                                ", bounds=" + boundsJson +
                                ", blocks_in_view=" + blocksJson +
                                ". Cyan dashed boxes show selected items and dark-cyan [BlockName] badges label CAD block definitions.]";
                        }
                    }
                    catch (Exception ex) { CadDiagnosticLog.Warn("DirectCadAgent.PreCapture", ex); }
                }

                if (activeDoc != null && activeDoc.Database != null)
                {
                    try
                    {
                        string shopSummary = CadToolExecutor.GetShopSessionSummaryForAi(activeDoc.Database);
                        string circSummary = CadToolExecutor.GetLastActiveCircuitSummaryForAi(activeDoc);
                        if (!string.IsNullOrWhiteSpace(shopSummary) || !string.IsNullOrWhiteSpace(circSummary) || initialSelectedHandles.Count > 0)
                        {
                            effectiveUserMessage = (effectiveUserMessage ?? "") +
                                "\n\n[ACTIVE CAD SESSION STATE: " +
                                "live_selected_handles=" + initialSelectedHandles.Count +
                                (!string.IsNullOrWhiteSpace(shopSummary) ? (" | " + shopSummary) : "") +
                                (!string.IsNullOrWhiteSpace(circSummary) ? (" | " + circSummary) : "") +
                                "]";
                        }
                    }
                    catch { }
                }
            });
            EnsureCloudEgressConsent(
                uiControl, config, provider, resolvedModel,
                !string.IsNullOrEmpty(attachedSketchBase64),
                !string.IsNullOrEmpty(initialImageB64) && string.IsNullOrEmpty(attachedSketchBase64),
                isArabic);
            bool aiModifiedSelectionInTurn = false;

            Func<string, Dictionary<string, object>, Dictionary<string, object>> execToolOnUiThread =
                delegate(string toolName, Dictionary<string, object> toolArgs)
                {
                    string lowerTool = (toolName ?? "").Trim().ToLowerInvariant();
                    if (lowerTool == "draw_entities")
                    {
                        if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                        if (!toolArgs.ContainsKey("preview_only"))
                            toolArgs["preview_only"] = true;
                    }
                    if (!ConfirmDestructiveOrBulkCadTool(uiControl, lowerTool, toolArgs, isArabic))
                    {
                        Dictionary<string, object> declined = new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "cancelled_by_user", true },
                            { "error", isArabic ? "تم رفض العملية الحساسة من قبل المهندس." : "Sensitive CAD mutation declined by engineer." }
                        };
                        CadAuditLog.Record("autocad", "", provider, resolvedModel, toolName, false, "Declined by engineer safety gate.");
                        executedTools.Add(SummarizeToolCall(toolName, declined));
                        return declined;
                    }
                    if (lowerTool == "select_entities")
                    {
                        bool isClear = toolArgs != null && toolArgs.ContainsKey("clear") && (toolArgs["clear"] is bool) && (bool)toolArgs["clear"];
                        if (!isClear) aiModifiedSelectionInTurn = true;
                    }
                    else if (lowerTool == "convert_matching_shapes_to_block" || lowerTool == "create_block")
                    {
                        if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                        bool hasHandles = toolArgs.ContainsKey("handles") && toolArgs["handles"] != null;
                        bool hasBbox = toolArgs.ContainsKey("bbox") && toolArgs["bbox"] != null;
                        bool hasCustomEntities = toolArgs.ContainsKey("entities") && toolArgs["entities"] != null;
                        bool selOnly = !toolArgs.ContainsKey("selected_only") || !(toolArgs["selected_only"] is bool) || (bool)toolArgs["selected_only"];
                        if (selOnly && !hasHandles && !hasBbox && !hasCustomEntities)
                        {
                            if (initialSelectedHandles.Count == 0)
                            {
                                string blockErrMsg = (initialCmdActive != 0)
                                    ? "ERROR: AutoCAD has an active command running (e.g. COPY/MOVE, CMDACTIVE=" + initialCmdActive + "), so no selection is active. STOP! Ask the engineer to press Esc in AutoCAD first, select ONE sample shape, and retry. Do NOT call select_entities!"
                                    : "ERROR: The engineer had 0 objects selected in AutoCAD before sending this message. NEVER call select_entities to guess a shape for block conversion! Ask the engineer to select the sample shape (lines/circles) in AutoCAD and retry.";
                                Dictionary<string, object> blocked = new Dictionary<string, object> { { "ok", false }, { "error", blockErrMsg } };
                                executedTools.Add(SummarizeToolCall(toolName, blocked));
                                return blocked;
                            }
                            if (aiModifiedSelectionInTurn)
                            {
                                // Always restore the engineer's real initial selection handles so AI select_entities cannot hijack the template
                                toolArgs["handles"] = initialSelectedHandles.ToArray();
                            }
                            else
                            {
                                List<string> curSel = new List<string>();
                                MarshalUi(uiControl, delegate
                                {
                                    Document activeDoc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                                    if (activeDoc != null) curSel = CadToolExecutor.GetSelectedHandleStrings(activeDoc);
                                });
                                if (curSel.Count == 0 && initialSelectedHandles.Count > 0)
                                    toolArgs["handles"] = initialSelectedHandles.ToArray();
                            }
                        }
                    }
                    else if (lowerTool == "find_blocks_along_path")
                    {
                        if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                        bool hasHandles = toolArgs.ContainsKey("handles") && toolArgs["handles"] != null;
                        bool usePrev = toolArgs.ContainsKey("use_previous_path") && (toolArgs["use_previous_path"] is bool) && (bool)toolArgs["use_previous_path"];
                        if (!hasHandles && !usePrev && initialSelectedHandles.Count > 0)
                        {
                            List<string> curSel = new List<string>();
                            MarshalUi(uiControl, delegate
                            {
                                Document activeDoc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                                if (activeDoc != null) curSel = CadToolExecutor.GetSelectedHandleStrings(activeDoc);
                            });
                            if (aiModifiedSelectionInTurn || curSel.Count == 0)
                                toolArgs["handles"] = initialSelectedHandles.ToArray();
                        }
                    }
                    else if (lowerTool == "electrical_shop_drawing")
                    {
                        if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                        string sAct = toolArgs.ContainsKey("action") && toolArgs["action"] != null
                            ? toolArgs["action"].ToString().Trim().ToLowerInvariant() : "";
                        bool useSelArg = toolArgs.ContainsKey("use_selection") && (toolArgs["use_selection"] is bool) && (bool)toolArgs["use_selection"];
                        bool hasPoints = toolArgs.ContainsKey("points") && toolArgs["points"] != null;
                        bool isSelectionAwareAct = useSelArg ||
                            sAct == "convert_cad_lines" || sAct == "trace_curve" || sAct == "route_selected" ||
                            (sAct == "route_path" && !hasPoints) || sAct == "update_route" ||
                            sAct == "route_boq_and_select" || sAct == "fillet_join";
                        bool hasHandles = toolArgs.ContainsKey("handles") && toolArgs["handles"] != null;
                        if (isSelectionAwareAct && !hasHandles && initialSelectedHandles.Count > 0)
                        {
                            List<string> curSel = new List<string>();
                            MarshalUi(uiControl, delegate
                            {
                                Document activeDoc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                                if (activeDoc != null) curSel = CadToolExecutor.GetSelectedHandleStrings(activeDoc);
                            });
                            if (aiModifiedSelectionInTurn || curSel.Count == 0)
                                toolArgs["handles"] = initialSelectedHandles.ToArray();
                            if ((sAct == "route_path" || sAct == "route_selected") && !useSelArg)
                                toolArgs["use_selection"] = true;
                        }
                    }

                    if (string.Equals(toolName, "annotate_block_coordinates", StringComparison.OrdinalIgnoreCase))
                    {
                        if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                        string argOrder = toolArgs.ContainsKey("sort_order") && toolArgs["sort_order"] != null ? toolArgs["sort_order"].ToString().Trim() : "";
                        string argOrderLow = argOrder.ToLowerInvariant();
                        bool isTableOnly = toolArgs.ContainsKey("table_only") && (toolArgs["table_only"] is bool) && (bool)toolArgs["table_only"];
                        if (string.IsNullOrEmpty(argOrder) || argOrderLow == "ask" || argOrderLow == "auto")
                        {
                            if (!string.IsNullOrEmpty(msgInferredSort))
                                toolArgs["sort_order"] = msgInferredSort;
                            else if (!isTableOnly && preferredSortOrder != DirectAiConfig.SortOrderAsk)
                                toolArgs["sort_order"] = preferredSortOrder;
                        }
                    }

                    if (sketchTurnActive)
                    {
                        if (lowerTool == "design_architectural_floorplan")
                        {
                            bool reqAuto = toolArgs != null && toolArgs.ContainsKey("auto_layout") && (toolArgs["auto_layout"] is bool) && (bool)toolArgs["auto_layout"];
                            bool hasExplicitRooms = toolArgs != null && toolArgs.ContainsKey("rooms") && toolArgs["rooms"] != null;
                            bool hasExplicitBands = toolArgs != null && toolArgs.ContainsKey("bands") && toolArgs["bands"] != null;
                            if (reqAuto || (!hasExplicitRooms && !hasExplicitBands))
                            {
                                Dictionary<string, object> blocked = new Dictionary<string, object>
                                {
                                    { "ok", false },
                                    { "error", "BLOCKED: A hand sketch ('كروكي') is active! NEVER call `auto_layout: true` or generate a generic square apartment template. Pass `sketch_mode: true` with explicit `rooms` (including `vertices_m` for L-shapes and `x_m, y_m, width_m, depth_m` for rectangles) and `explicit_doors` matching ONLY the attached sketch!" }
                                };
                                executedTools.Add(SummarizeToolCall(toolName, blocked));
                                return blocked;
                            }
                            if (toolArgs == null) toolArgs = new Dictionary<string, object>();
                            if (!toolArgs.ContainsKey("sketch_mode") && hasExplicitRooms)
                                toolArgs["sketch_mode"] = true;
                        }
                        else if (!userWantsLightingOrMep &&
                                 (lowerTool == "lighting_design_engine" || lowerTool == "design_electrical_floorplan"))
                        {
                            Dictionary<string, object> blocked = new Dictionary<string, object>
                            {
                                { "ok", false },
                                { "error", "BLOCKED: The engineer asked ONLY to convert/draw the architectural sketch ('كروكي') — they did NOT ask for lighting or electrical distribution! Draw ONLY the architectural floorplan via `design_architectural_floorplan(sketch_mode: true, ...)`." }
                            };
                            executedTools.Add(SummarizeToolCall(toolName, blocked));
                            return blocked;
                        }
                    }

                    if (onProgress != null)
                        MarshalUi(uiControl, delegate {
                            onProgress(isArabic ? "ينفذ داخل أوتوكاد: " + toolName + "..." : "Executing CAD tool: " + toolName + "...");
                        });

                    Dictionary<string, object> result = null;
                    string activeDocTitle = "";
                    MarshalUi(uiControl, delegate
                    {
                        Document activeDoc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                        if (activeDoc != null) activeDocTitle = activeDoc.Name ?? "";
                        result = CadToolExecutor.ExecuteTool(activeDoc, toolName, toolArgs);

                        // Automatic Visual Self-Audit: after building a sketch floorplan, capture extents so the AI
                        // visually compares the generated CAD walls/wings/doors directly against the uploaded sketch.
                        if (sketchTurnActive &&
                            (lowerTool == "design_architectural_floorplan" || lowerTool == "extract_sketch_from_cad" || lowerTool == "dynamic_architecture") &&
                            result != null && result.ContainsKey("ok") && result["ok"] is bool && (bool)result["ok"])
                        {
                            string stageVal = result.ContainsKey("stage") && result["stage"] != null ? result["stage"].ToString() : "";
                            if (stageVal != "validate_only" && !result.ContainsKey("_vision_png_base64"))
                            {
                                try
                                {
                                    Dictionary<string, object> auditVis = CadToolExecutor.ExecuteTool(
                                        activeDoc, "capture_visual_view",
                                        new Dictionary<string, object> { { "scope", "extents" }, { "annotate_block_names", false } });
                                    if (auditVis != null && auditVis.ContainsKey("_vision_png_base64") && auditVis["_vision_png_base64"] != null)
                                    {
                                        result["_vision_png_base64"] = auditVis["_vision_png_base64"];
                                        result["_vision_mime_type"] = auditVis.ContainsKey("_vision_mime_type") ? auditVis["_vision_mime_type"] : "image/png";
                                        result["auto_visual_self_audit"] = "Attached rendered CAD floorplan image — compare total_width_m, total_depth_m, wing steps, and rooms against the original hand sketch before finalizing.";
                                    }
                                }
                                catch (Exception visEx) { CadDiagnosticLog.Warn("DirectCadAgent.AutoSketchAudit", visEx); }
                            }
                        }
                    });

                    string summaryText = SummarizeToolCall(toolName, result);
                    bool toolOk = result != null && result.ContainsKey("ok") && result["ok"] is bool && (bool)result["ok"];
                    CadAuditLog.Record("autocad", activeDocTitle, provider, resolvedModel, toolName, toolOk, summaryText);
                    executedTools.Add(summaryText);
                    return result ?? new Dictionary<string, object> { { "ok", false }, { "error", "Tool execution returned null." } };
                };

            string validatedOpenAIBaseUrl = provider == DirectAiConfig.ProviderOpenAI
                ? CadSafetyGuard.ValidateOpenAIBaseUrl(config.OpenAIBaseUrl)
                : config.OpenAIBaseUrl;

            string answerText = await Task.Run<string>(delegate
            {
                if (provider == DirectAiConfig.ProviderGemini)
                {
                    return RunGeminiLoop(
                        apiKey, resolvedModel, systemPrompt, historySnapshot, effectiveUserMessage,
                        initialImageB64, initialImageMime,
                        execToolOnUiThread, onProgress, uiControl, isArabic, executedTools,
                        out actualModelUsed, out fallbackNotice);
                }
                if (provider == DirectAiConfig.ProviderClaude)
                    return RunClaudeLoop(apiKey, resolvedModel, systemPrompt, historySnapshot, effectiveUserMessage, initialImageB64, initialImageMime, execToolOnUiThread, onProgress, uiControl, isArabic);
                if (provider == DirectAiConfig.ProviderOpenAI)
                    return RunOpenAILoop(apiKey, resolvedModel, validatedOpenAIBaseUrl, config.OpenAIApiMode, systemPrompt, historySnapshot, effectiveUserMessage, initialImageB64, initialImageMime, execToolOnUiThread, onProgress, uiControl, isArabic);
                throw new InvalidOperationException("Unsupported direct provider: " + provider);
            });

            string cleanAnswer = StripFakeToolLog(answerText ?? "");
            _history.Add(new DirectTurnRecord { Role = "user", Text = userMessage });
            _history.Add(new DirectTurnRecord
            {
                Role = "assistant",
                Text = cleanAnswer,
                ExecutedToolsSummary = executedTools.Count > 0 ? string.Join(", ", executedTools.ToArray()) : null
            });
            while (_history.Count > 40) _history.RemoveAt(0);

            DirectAgentReply reply = new DirectAgentReply();
            reply.Text = cleanAnswer;
            reply.ExecutedTools = executedTools;
            reply.ProviderUsed = provider;
            reply.ModelUsed = actualModelUsed;
            reply.FallbackNotice = fallbackNotice;
            reply.VisualCaptureAttached = !string.IsNullOrEmpty(initialImageB64);
            reply.VisualCaptureInfo = initialVisualInfo ?? "";
            return reply;
        }

        private static bool UserRequestsVisualInspection(string userMsg)
        {
            if (string.IsNullOrWhiteSpace(userMsg)) return false;
            string low = userMsg.ToLowerInvariant();
            return userMsg.Contains("بصري") || userMsg.Contains("بصريا") || userMsg.Contains("بصرياً") ||
                   userMsg.Contains("شوف") || userMsg.Contains("انظر") || userMsg.Contains("صورة المحدد") ||
                   userMsg.Contains("لقطة") || userMsg.Contains("بالعين") ||
                   low.Contains("visual") || low.Contains("look at") || low.Contains("see what") ||
                   low.Contains("screenshot") || low.Contains("snapshot") || low.Contains("vision");
        }

        private static bool ExtractAndStripVisionImage(
            Dictionary<string, object> toolResult,
            out string base64Png,
            out string mimeType)
        {
            base64Png = null;
            mimeType = "image/png";
            if (toolResult == null) return false;
            object rawB64;
            if (toolResult.TryGetValue("_vision_png_base64", out rawB64) && rawB64 != null)
            {
                string s = rawB64.ToString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    base64Png = s;
                    object rawMime;
                    if (toolResult.TryGetValue("_vision_mime_type", out rawMime) && rawMime != null && !string.IsNullOrWhiteSpace(rawMime.ToString()))
                        mimeType = rawMime.ToString().Trim();
                }
                toolResult.Remove("_vision_png_base64");
            }
            toolResult.Remove("_vision_mime_type");
            return !string.IsNullOrEmpty(base64Png);
        }

        private static string FormatUserTextWithPendingAudit(string userText, ref string pendingAudit)
        {
            if (string.IsNullOrWhiteSpace(pendingAudit)) return userText ?? "";
            string header = "[Prior turn CAD audit (internal log — NEVER copy or echo this bracketed line in your response): " + pendingAudit + "]\n\n";
            pendingAudit = null;
            return header + (userText ?? "");
        }

        private static void MarshalUi(Control uiControl, Action action)
        {
            if (action == null) return;
            if (uiControl != null && !uiControl.IsDisposed && uiControl.IsHandleCreated)
            {
                if (uiControl.InvokeRequired)
                    uiControl.Invoke(new MethodInvoker(action));
                else
                    action();
            }
            else if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
            {
                action();
            }
            else
            {
                throw new InvalidOperationException("AutoCAD palette UI handle is unavailable for main-thread CAD execution.");
            }
        }

        private static string SummarizeToolCall(string toolName, Dictionary<string, object> res)
        {
            bool ok = res != null && res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"];
            if (!ok)
            {
                string err = res != null && res.ContainsKey("error") && res["error"] != null ? res["error"].ToString() : "failed";
                if (err.Length > 60) err = err.Substring(0, 60);
                return toolName + "(ERR:" + err + ")";
            }
            if (res.ContainsKey("undone_steps")) return toolName + "(undo:" + res["undone_steps"] + ",mod:" + (res.ContainsKey("restored_modified_count") ? res["restored_modified_count"] : 0) + ")";
            if (res.ContainsKey("callouts_drawn") && res.ContainsKey("total_count"))
            {
                string so = res.ContainsKey("sort_order") && res["sort_order"] != null ? res["sort_order"].ToString() : "left_to_right";
                return toolName + "(n=" + res["total_count"] + ",sort:" + so + ",callouts:" + res["callouts_drawn"] + ",table:" + (res.ContainsKey("table_drawn") ? res["table_drawn"] : false) + ")";
            }
            if (res.ContainsKey("matched_instances")) return toolName + "(match:" + res["matched_instances"] + ",conv:" + (res.ContainsKey("converted_count") ? res["converted_count"] : 0) + ")";
            if (res.ContainsKey("matched_blocks_count") && res.ContainsKey("path_curves_count"))
            {
                string cNm = res.ContainsKey("circuit_name") && res["circuit_name"] != null ? res["circuit_name"].ToString() : "";
                bool fm = res.ContainsKey("from_saved_memory") && res["from_saved_memory"] is bool && (bool)res["from_saved_memory"];
                bool ul = res.ContainsKey("user_locked") && res["user_locked"] is bool && (bool)res["user_locked"];
                return toolName + "(circ:" + (string.IsNullOrEmpty(cNm) ? "-" : cNm) + ",blocks:" + res["matched_blocks_count"] + ",types:" + (res.ContainsKey("block_types_count") ? res["block_types_count"] : 0) + ",sel:" + (res.ContainsKey("selected_in_autocad") ? res["selected_in_autocad"] : false) + ",legend:" + (res.ContainsKey("legend_drawn") ? res["legend_drawn"] : false) + (fm ? ",mem:1" : "") + (ul ? ",locked:1" : "") + ")";
            }
            if (res.ContainsKey("circuits_count") && res.ContainsKey("total_blocks_count") && toolName == "trace_all_circuits")
                return toolName + "(circuits:" + res["circuits_count"] + ",blocks:" + res["total_blocks_count"] + ",table:" + (res.ContainsKey("table_drawn") ? res["table_drawn"] : false) + ")";
            if (res.ContainsKey("panels_count") && res.ContainsKey("sld_drawn"))
                return toolName + "(panels:" + res["panels_count"] + ",circuits:" + (res.ContainsKey("circuits_count") ? res["circuits_count"] : 0) + ",sched:" + (res.ContainsKey("panel_schedule_drawn") ? res["panel_schedule_drawn"] : false) + ",sld:" + res["sld_drawn"] + ")";
            if (res.ContainsKey("overall_status") && res.ContainsKey("health_score"))
                return toolName + "(status:" + res["overall_status"] + ",score:" + res["health_score"] + ",issues:" + (res.ContainsKey("total_issues") ? res["total_issues"] : 0) + ")";
            if (res.ContainsKey("leader_handles") && res.ContainsKey("converted_count"))
                return toolName + "(conv:" + res["converted_count"] + ",coords:" + (res.ContainsKey("coordinates_updated_count") ? res["coordinates_updated_count"] : 0) + ",sample:" + (res.ContainsKey("matched_from_sample") ? res["matched_from_sample"] : false) + ",hl_del:" + (res.ContainsKey("highlight_boxes_removed") ? res["highlight_boxes_removed"] : 0) + ")";
            if (res.ContainsKey("legend_bounds")) return toolName + "(rows:" + (res.ContainsKey("row_count") ? res["row_count"] : "ok") + ")";
            if (res.ContainsKey("selected_count") && toolName == "select_entities") return toolName + "(sel:" + res["selected_count"] + ")";
            if (res.ContainsKey("definition_entities") && res.ContainsKey("block_name")) return toolName + "(" + res["block_name"] + ",def:" + res["definition_entities"] + ")";
            if (res.ContainsKey("items_count") && toolName == "manage_project_legend_db")
                return toolName + "(" + res["action"] + ":" + res["items_count"] + ")";
            if (res.ContainsKey("width_px") && toolName == "capture_visual_view")
                return toolName + "(" + res["width_px"] + "x" + (res.ContainsKey("height_px") ? res["height_px"] : "?") + ",sel:" + (res.ContainsKey("selection_count") ? res["selection_count"] : 0) + ")";
            if (res.ContainsKey("footprint_area_m2") && res.ContainsKey("doors_count"))
                return toolName + "(rooms:" + (res.ContainsKey("rooms") ? AsList(res["rooms"]).Count : 0) + ",doors:" + res["doors_count"] + ",area:" + res["footprint_area_m2"] + "m2)";
            if (res.ContainsKey("switches_placed") && res.ContainsKey("circuits_routed"))
                return toolName + "(sw:" + res["switches_placed"] + ",sock:" + (res.ContainsKey("sockets_placed") ? res["sockets_placed"] : 0) + ",circ:" + res["circuits_routed"] + ")";
            if (res.ContainsKey("created_count")) return toolName + "(+" + res["created_count"] + ")";
            if (res.ContainsKey("modified_count")) return toolName + "(mod:" + res["modified_count"] + ")";
            if (res.ContainsKey("copied_count")) return toolName + "(copy:" + res["copied_count"] + ")";
            if (res.ContainsKey("deleted_count")) return toolName + "(del:" + res["deleted_count"] + ")";
            if (res.ContainsKey("total_matched")) return toolName + "(match:" + res["total_matched"] + ")";
            if (res.ContainsKey("total_entities")) return toolName + "(n=" + res["total_entities"] + ")";
            return toolName + "(ok)";
        }

        // ==================== Anti-Hallucination Execution Guard ====================

        private static bool IsActionTool(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            string n = toolName.Trim().ToLowerInvariant();
            return n == "draw_entities" ||
                   n == "draw_block_legend" ||
                   n == "find_blocks_along_path" ||
                   n == "trace_all_circuits" ||
                   n == "generate_panel_schedule_and_sld" ||
                   n == "audit_electrical_drawing" ||
                   n == "manage_project_legend_db" ||
                   n == "guided_circuit_inventory" ||
                   n == "electrical_shop_drawing" ||
                   n == "project_boq_and_manpower" ||
                   n == "annotate_block_coordinates" ||
                   n == "convert_arrows_to_leaders" ||
                   n == "modify_entities" ||
                   n == "undo_last_action" ||
                   n == "copy_entities" ||
                   n == "delete_entities" ||
                   n == "create_block" ||
                   n == "convert_matching_shapes_to_block" ||
                   n == "manage_layers" ||
                   n == "duplicate_drawing" ||
                   n == "execute_template" ||
                   n == "approve_or_rollback_preview" ||
                   n == "quantity_takeoff" ||
                   n == "extract_load_schedule" ||
                   n == "manage_attributes" ||
                   n == "text_tools" ||
                   n == "advanced_geometry_ops" ||
                   n == "drawing_qa_cleanup" ||
                   n == "layout_and_plot_tools" ||
                   n == "manage_block_library" ||
                   n == "export_to_excel" ||
                   n == "import_excel_table" ||
                   n == "lighting_design_engine" ||
                   n == "rebalance_lighting_from_dialux" ||
                   n == "design_architectural_floorplan" ||
                   n == "create_dynamic_room" ||
                   n == "extract_sketch_from_cad" ||
                   n == "dynamic_architecture" ||
                   n == "design_electrical_floorplan" ||
                   n == "export_dialux_stf" ||
                   n == "calculate_lv_electrical" ||
                   n == "build_distribution_network_and_sld" ||
                   n == "autolisp_assistant" ||
                   n == "design_panel_manufacturing_layout";
        }

        private static bool ContainsFakeToolLog(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            return reply.IndexOf("[Executed tools in AutoCAD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   reply.IndexOf("[CAD tools:", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string StripFakeToolLog(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return reply ?? "";
            if (!ContainsFakeToolLog(reply)) return reply;
            string[] lines = reply.Replace("\r\n", "\n").Split('\n');
            List<string> kept = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string tr = lines[i].Trim();
                if (tr.StartsWith("[Executed tools in AutoCAD", StringComparison.OrdinalIgnoreCase) ||
                    tr.StartsWith("[CAD tools:", StringComparison.OrdinalIgnoreCase))
                {
                    int closeBracket = tr.IndexOf(']');
                    if (closeBracket >= 0 && closeBracket + 1 < tr.Length)
                    {
                        string rem = tr.Substring(closeBracket + 1).Trim();
                        if (!string.IsNullOrEmpty(rem)) kept.Add(rem);
                    }
                    continue;
                }
                kept.Add(lines[i]);
            }
            return string.Join(Environment.NewLine, kept.ToArray()).Trim();
        }

        private static bool HasExecutedActionTool(List<string> executedTools)
        {
            if (executedTools == null) return false;
            foreach (string entry in executedTools)
            {
                if (string.IsNullOrEmpty(entry)) continue;
                int parenIdx = entry.IndexOf('(');
                string toolName = parenIdx > 0 ? entry.Substring(0, parenIdx) : entry;
                if (IsActionTool(toolName) && entry.IndexOf("(ERR:", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
            }
            return false;
        }

        private static bool HasExecutedSpecificTool(List<string> executedTools, params string[] names)
        {
            if (executedTools == null || names == null) return false;
            for (int i = 0; i < executedTools.Count; i++)
            {
                string entry = executedTools[i];
                if (string.IsNullOrEmpty(entry) || entry.IndexOf("(ERR:", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                int parenIdx = entry.IndexOf('(');
                string toolName = parenIdx > 0 ? entry.Substring(0, parenIdx) : entry;
                for (int k = 0; k < names.Length; k++)
                {
                    if (string.Equals(toolName, names[k], StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static bool ReplyClaimsLightingExecution(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            string low = reply.ToLowerInvariant();
            return low.Contains("downlight") || low.Contains("led_panel") || low.Contains("led_spot") ||
                   reply.Contains("وحدات الإضاءة") || reply.Contains("وحدات الإنارة") ||
                   reply.Contains("توزيع الإنارة") || reply.Contains("توزيع الإضاءة") ||
                   reply.Contains("استبدالها بـ") || reply.Contains("تم توزيع 4");
        }

        private static bool HasExecutedUndoTool(List<string> executedTools)
        {
            if (executedTools == null) return false;
            foreach (string entry in executedTools)
            {
                if (string.IsNullOrEmpty(entry)) continue;
                if (entry.StartsWith("undo_last_action(undo:", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool ReplyReportsExplicitFailure(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            string low = reply.ToLowerInvariant();
            return reply.Contains("لم يتم") || reply.Contains("تعذر") || reply.Contains("غير مدعوم") ||
                   reply.Contains("لا يدعم") || reply.Contains("خطأ") || reply.Contains("مطلوب تعديل الكود") ||
                   reply.Contains("لا توجد تعديلات") || reply.Contains("Ctrl+Z") ||
                   low.Contains("not supported") || low.Contains("cannot execute") || low.Contains("failed") ||
                   low.Contains("error") || low.Contains("limitation") || low.Contains("no ai cad changes");
        }

        private static bool IsClarifyingQuestion(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            string t = reply.Trim();
            if (t.EndsWith("؟") || t.EndsWith("?")) return !ReplyClaimsCadExecution(t) && !ContainsFakeToolLog(t);
            return (t.Contains("؟") || t.Contains("?")) && !ReplyClaimsCadExecution(t) && !ContainsFakeToolLog(t);
        }

        private static string InferRequestedCoordSortOrderFromText(string userMsg)
        {
            if (string.IsNullOrWhiteSpace(userMsg)) return "";
            string s = userMsg.Trim().ToLowerInvariant()
                .Replace("إ", "ا").Replace("أ", "ا").Replace("آ", "ا").Replace("ى", "ي").Replace("ة", "ه");

            // Guard: when user says "انقل الجدول ... إلى اليسار" without numbering words, do NOT treat table position as sort_order
            bool hasTableMoveOnly = (s.Contains("جدول") && (s.Contains("انقل") || s.Contains("نقل") || s.Contains("move"))) &&
                                    !s.Contains("ترقيم") && !s.Contains("رقم") && !s.Contains("رتب") &&
                                    !s.Contains("ابدا") && !s.Contains("تبدا") && !s.Contains("ترتيب") && !s.Contains("sort") && !s.Contains("number");
            if (hasTableMoveOnly) return "";

            if (s.Contains("right_to_left_bottom_to_top")) return "right_to_left_bottom_to_top";
            if (s.Contains("left_to_right_bottom_to_top")) return "left_to_right_bottom_to_top";
            if (s.Contains("top_to_bottom_rtl") || s.Contains("top_to_bottom_right_to_left")) return "top_to_bottom_rtl";
            if (s.Contains("bottom_to_top_rtl") || s.Contains("bottom_to_top_right_to_left")) return "bottom_to_top_rtl";

            if (s.Contains("right_to_left") || s.Contains("right to left") || s.Contains("right-to-left")) return "right_to_left";
            if (s.Contains("left_to_right") || s.Contains("left to right") || s.Contains("left-to-right")) return "left_to_right";
            if (s.Contains("top_to_bottom") || s.Contains("top to bottom") || s.Contains("top-to-bottom")) return "top_to_bottom";
            if (s.Contains("bottom_to_top") || s.Contains("bottom to top") || s.Contains("bottom-to-top")) return "bottom_to_top";

            bool wantsTop = s.Contains("من فوق") || s.Contains("فوق لتحت") || s.Contains("من اعلي") || s.Contains("من الاعلي") || s.Contains("اعلي لاسفل") || s.Contains("الاعلي للاسفل");
            bool wantsBot = s.Contains("من تحت") || s.Contains("تحت لفوق") || s.Contains("من اسفل") || s.Contains("من الاسفل") || s.Contains("اسفل لاعلي") || s.Contains("الاسفل للاعلي");
            bool wantsRight = s.Contains("من اليمين") || s.Contains("يمين لشمال") || s.Contains("يمين ليسار");
            bool wantsLeft = s.Contains("من الشمال") || s.Contains("من اليسار") || s.Contains("شمال ليمين") || s.Contains("يسار ليمين");

            if (wantsTop && wantsRight) return "top_to_bottom_rtl";
            if (wantsBot && wantsRight) return "bottom_to_top_rtl";
            if (wantsTop) return "top_to_bottom";
            if (wantsBot) return "bottom_to_top";
            if (wantsRight) return "right_to_left";
            if (wantsLeft) return "left_to_right";
            return "";
        }

        private static bool ReplyClaimsCadExecution(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            if (ContainsFakeToolLog(reply)) return true;
            string cleaned = reply
                .Replace("لم يتم", "")
                .Replace("لم تقم", "")
                .Replace("لا يتم", "")
                .Replace("ما تم", "");
            string[] arClaims = new string[]
            {
                "تم رسم", "قمت برسم", "قمت الآن ب", "قمت بإزالة", "تم إزالة", "تم ازالة",
                "تم مسح", "تم حذف", "تم فصل", "تم تعديل", "تم نسخ", "تم اعتماد",
                "تم تكبير", "تم التحديد", "تم تحديد", "تم تنفيذ الجدول", "تم إعادة رسم",
                "تم اعادة رسم", "الجدول الذي تم اعتماده", "ورسمه بدقة",
                "تم تغيير لون", "تم تغيير اسم", "تمت إعادة تسمية", "تم تسمية",
                "تم تلوين", "تم إرجاع", "تم ارجاع", "تم استعادة", "إعادة باقي المخطط",
                "تم إنشاء بلوك", "تم انشاء بلوك", "تم إنشاء البلوك", "تم انشاء البلوك",
                "تم تعريف بلوك", "تم تحويل", "قمت بتحويل", "قمت بإنشاء بلوك", "قمت بانشاء بلوك",
                "تم استخراج", "تم كتابة", "تم وضع", "تم ترقيم", "تم إضافة", "تمت إضافة", "تم اضافه",
                "تم نقل", "تم ضبط", "تم تجهيز", "تم تنفيذ", "تم تحديث",
                "تم بحمد الله إعادة", "تم بحمد الله استخراج", "تم بحمد الله إضافة", "تم بحمد الله ضبط",
                "تم بحمد الله تعديل", "تم بحمد الله نقل", "تم بحمد الله رسم", "تم بحمد الله مسح",
                "تم بحمد الله إنشاء", "تم بحمد الله تحديد", "تم بحمد الله ترقيم",
                "قمت بمسح", "قمت باستخراج", "قمت بإضافة", "قمت بكتابة", "قمت بنقل", "قمت بترقيم", "قمت بوضع"
            };
            foreach (string c in arClaims)
            {
                if (cleaned.Contains(c)) return true;
            }
            string low = cleaned.ToLowerInvariant()
                .Replace("have not ", "")
                .Replace("has not ", "")
                .Replace("didn't ", "")
                .Replace("did not ", "");
            string[] enClaims = new string[]
            {
                "i have drawn", "i've drawn", "has been drawn", "have been drawn",
                "i have deleted", "i've deleted", "i have removed", "i removed",
                "successfully drawn", "successfully created", "successfully deleted",
                "successfully copied", "successfully selected", "i created the table",
                "i have separated", "i separated the", "table has been created",
                "changed color", "recolored", "renamed ", "has been renamed", "restored the", "reverted the",
                "created block", "created the block", "converted ", "successfully converted",
                "extracted the coordinates", "annotated the blocks", "placed the coordinates",
                "moved the coordinate", "moved the table", "created the coordinate table",
                "drew the leaders", "added leaders", "coordinate table has been"
            };
            foreach (string c in enClaims)
            {
                if (low.Contains(c)) return true;
            }
            return false;
        }

        private static bool ReplyClaimsUndoOrRestore(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            string cleaned = reply.Replace("لم يتم", "").Replace("تعذر", "");
            string[] arUndo = new string[]
            {
                "إعادة باقي المخطط", "تم إرجاع", "تم ارجاع", "تم استعادة",
                "تم التراجع عن", "لونه الأصلي", "اللون الأصلي"
            };
            foreach (string s in arUndo) { if (cleaned.Contains(s)) return true; }
            string low = cleaned.ToLowerInvariant();
            return low.Contains("restored the drawing") || low.Contains("reverted the previous") || low.Contains("original color");
        }

        private static bool IsDiagnosticQuestion(string userMsg)
        {
            if (string.IsNullOrWhiteSpace(userMsg)) return false;
            string trimmed = userMsg.Trim();
            string low = trimmed.ToLowerInvariant();

            bool startsWhy =
                trimmed.StartsWith("ليه ", StringComparison.Ordinal) ||
                trimmed.StartsWith("لية ", StringComparison.Ordinal) ||
                trimmed.StartsWith("لماذا ", StringComparison.Ordinal) ||
                trimmed.StartsWith("ليه؟", StringComparison.Ordinal) ||
                trimmed.StartsWith("لية؟", StringComparison.Ordinal) ||
                trimmed.StartsWith("لماذا؟", StringComparison.Ordinal) ||
                trimmed.StartsWith("ما سبب", StringComparison.Ordinal) ||
                trimmed.StartsWith("ما السبب", StringComparison.Ordinal) ||
                trimmed.StartsWith("ايه سبب", StringComparison.Ordinal) ||
                trimmed.StartsWith("إيه سبب", StringComparison.Ordinal) ||
                trimmed.StartsWith("اشمعنى", StringComparison.Ordinal) ||
                trimmed.StartsWith("إشمعنى", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل فية مشكلة", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل في مشكلة", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل فيه مشكلة", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل يوجد خطأ", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل ممكن حل", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل في حل", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل فيه حل", StringComparison.Ordinal) ||
                trimmed.StartsWith("هل يوجد حل", StringComparison.Ordinal) ||
                low.StartsWith("why ") ||
                low.StartsWith("why did") ||
                low.StartsWith("what happened") ||
                low.StartsWith("how come");

            bool containsCodeDiag =
                trimmed.Contains("مشكلة بالكود") ||
                trimmed.Contains("مشكله بالكود") ||
                trimmed.Contains("مشكلة في الكود") ||
                trimmed.Contains("مشكله في الكود") ||
                trimmed.Contains("بيستنتج") ||
                trimmed.Contains("للمشكلة دي") ||
                trimmed.Contains("للمشكله دي") ||
                trimmed.Contains("غلط تماما") ||
                trimmed.Contains("ليه تم التراجع") ||
                trimmed.Contains("لية تم التراجع") ||
                trimmed.Contains("ليه رجعت") ||
                trimmed.Contains("لية رجعت") ||
                trimmed.Contains("في الآخر لم يتم") ||
                trimmed.Contains("وفي الاخر لم يتم") ||
                trimmed.Contains("رجع تاني للون") ||
                trimmed.Contains("رجع تاني الي اللون") ||
                trimmed.Contains("رجع تاني إلى اللون") ||
                trimmed.Contains("رجع للون الاصلي") ||
                trimmed.Contains("رجع للون الأصلي") ||
                trimmed.Contains("عاد للون الاصلي") ||
                trimmed.Contains("عاد للون الأصلي") ||
                trimmed.Contains("ولم يغير اسم") ||
                trimmed.Contains("ولم يتم تغيير") ||
                trimmed.Contains("مغيرش اسم") ||
                trimmed.Contains("مش راضي يغير");

            if (!startsWhy && !containsCodeDiag)
                return false;

            string[] explicitImperatives = new string[]
            {
                "ارسم ", "اعد رسم", "أعد رسم", "اعد كتابة", "أعد كتابة",
                "اعد تلوين", "أعد تلوين", "اعد تنفيذ", "أعد تنفيذ",
                "افصل ", "انسخ ", "احذف ", "امسح ", "نفذ الآن", "عدل الآن", "من جديد",
                "ممكن تغير", "ممكن تعدل", "ممكن ترسم", "غيره ", "عدله ", "رجع الخطوة", "تراجع عن التعديل",
                "حول ", "حولها", "حولهم", "احول ", "ابحث عن الاشكال", "ابحث علي الاشكال", "ابحث عن الأشكال", "ابحث على الأشكال",
                "انا عايز موشر", "انا عايز مؤشر", "عايز موشر", "عايز مؤشر", "عايز سهم",
                "ارجو منك نقل", "أرجو منك نقل", "محتاج هنا استخرج", "استخرج احداثيات", "عايز جدول"
            };
            foreach (string imp in explicitImperatives)
            {
                if (trimmed.Contains(imp)) return false;
            }
            if (low.Contains("now draw ") || low.Contains("now change ") || low.Contains("please draw ") || low.Contains("please undo "))
                return false;

            return true;
        }

        private static bool UserRequestsUndoOrRestore(string userMsg)
        {
            if (string.IsNullOrWhiteSpace(userMsg)) return false;
            if (IsDiagnosticQuestion(userMsg)) return false;
            // Match whole-word Arabic/English undo commands only so unrelated words like "مرجع" (reference) or "مراجعة" NEVER trigger undo_last_action!
            string[] arWordKeys = new string[]
            {
                "رجع", "رجّع", "رجعه", "رجعها", "رجعهم", "رجعلي", "ارجع", "إرجع",
                "استرجع", "استرجاع", "تراجع", "استعد"
            };
            for (int i = 0; i < arWordKeys.Length; i++)
            {
                if (Regex.IsMatch(userMsg, @"(?<![\p{L}\p{N}_])" + Regex.Escape(arWordKeys[i]) + @"(?![\p{L}\p{N}_])"))
                    return true;
            }
            string[] arPhraseKeys = new string[] { "اللون السابق", "لونه السابق", "الخطوة السابقة", "رجع الخطوة", "الغ التعديل", "ألغ التعديل", "الغي التعديل" };
            for (int i = 0; i < arPhraseKeys.Length; i++)
            {
                if (userMsg.Contains(arPhraseKeys[i])) return true;
            }
            return Regex.IsMatch(userMsg, @"(?i)(?<![a-z0-9_])(undo|revert|rollback|roll back|restore previous)(?![a-z0-9_])");
        }

        private static bool UserRequestsCadAction(string userMsg)
        {
            if (string.IsNullOrWhiteSpace(userMsg)) return false;
            if (IsDiagnosticQuestion(userMsg)) return false;
            if (userMsg.Contains("لا ترسم") || userMsg.Contains("بدون رسم") || userMsg.Contains("بدون تعديل"))
                return false;
            if (UserRequestsUndoOrRestore(userMsg)) return true;
            string low = userMsg.ToLowerInvariant();
            string[] arVerbs = new string[]
            {
                "ارسم", "اعد رسم", "أعد رسم", "اعد كتابة", "أعد كتابة", "اعادة رسم", "إعادة رسم",
                "افصل", "افصل الجدول", "جدول البلوكات", "شكل البلوك", "انسخ", "اعمل نسخة", "نسخة خارج",
                "اعمل تحديد", "حدد البلوكات", "حدد كل", "احذف", "امسح", "ازل", "أزل",
                "عدل", "غير", "لون", "تلوين", "تغيير اسم", "سمي", "حرك", "انقل", "دور", "ظلل", "تظليل", "اعمل مربع", "رسم دائرة", "رسم مربع",
                "احول", "تحويل", "حول كل", "حول الشكل", "حول العناصر", "حولها", "حولهم",
                "تشبه", "تشبة", "يشبه", "يشبة", "نفس الشكل", "نفس شكل", "مشابه", "متشابه", "شبيه",
                "كبلوك ", " كبلوك", "إلى بلوك", "الي بلوك", " لبلوك", "اعمل بلوك", "انشئ بلوك", "أنشئ بلوك", "تجميعة", "واسمية", "واسميه",
                "استخرج", "استخراج", "اكتب", "تتكتب", "يتكتب", "يكتب",
                "ترقيم", "رقمهم", "رقّم", "رتبهم", "طريقة الترقيم", "اتجاه الترقيم", "ترتيب الترقيم",
                "تبدا من الشمال", "تبدأ من الشمال", "من الشمال", "من اليسار", "من اليمين", "من فوق", "من تحت", "من أعلى", "من أعلي", "من أسفل", "من اسفل",
                "سهم", "أسهم", "اسهم", "ليدر", "مؤشر", "موشر", "مؤشرات",
                "راس السهم", "رأس السهم", "راس الاسهم", "رأس الأسهم", "ثبت سهم", "وضع السهم",
                "عينة", "نقطتين", "نقاط", "صفوف", "وراء بعض", "ورا بعض",
                "جدول الاحداثيات", "جدول الإحداثيات", "عايز جدول", "جدول داخل الاتوكاد",
                "ضيفه", "ضيفة", "أضف", "اضف"
            };
            foreach (string v in arVerbs)
            {
                if (userMsg.Contains(v)) return true;
            }
            string[] enVerbs = new string[]
            {
                "draw ", "redraw", "create a block", "create block", "block legend",
                "draw table", "separate the", "copy ", "delete ", "erase ", "remove ",
                "modify ", "rename ", "select ", "highlight ", "zoom ", "move ", "rotate ", "scale ", "color ", "recolor",
                "convert ", "match shape", "matching shape", "similar shape", "same shape", "blockify", "into a block", "to block", "to a block",
                "annotate", "callout", "coordinate", "coordinates", "leader", "arrow", "move table", "move the table", "extract coord", "coord table", "schedule table",
                "left to right", "right to left", "top to bottom", "bottom to top", "left_to_right", "right_to_left", "top_to_bottom", "bottom_to_top", "sort_order"
            };
            foreach (string v in enVerbs)
            {
                if (low.Contains(v)) return true;
            }
            return false;
        }

        // ==================== Gemini Native Loop (generateContent + Failover) ====================

        private static List<string> BuildGeminiCandidates(string primaryModel, bool prioritizeVisionAccuracy)
        {
            List<string> list = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryModel)) list.Add(primaryModel.Trim());
            string[] fallbacks = prioritizeVisionAccuracy
                ? new string[]
                {
                    "gemini-2.5-flash",
                    "gemini-3.1-pro-preview",
                    "gemini-3.5-flash-lite",
                    "gemini-3.1-flash-lite-preview",
                    "gemini-flash-lite-latest"
                }
                : new string[]
                {
                    "gemini-2.5-flash",
                    "gemini-3.5-flash-lite",
                    "gemini-3.1-flash-lite-preview",
                    "gemini-flash-lite-latest"
                };
            foreach (string fb in fallbacks)
            {
                bool exists = false;
                foreach (string existing in list)
                {
                    if (string.Equals(existing, fb, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (!exists) list.Add(fb);
            }
            return list;
        }

        private string RunGeminiLoop(
            string apiKey,
            string primaryModel,
            string systemPrompt,
            List<DirectTurnRecord> history,
            string userMessage,
            string initialImageB64,
            string initialImageMime,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> execTool,
            Action<string> onProgress,
            Control uiControl,
            bool isArabic,
            List<string> executedToolsSoFar,
            out string actualModelUsed,
            out string fallbackNotice)
        {
            actualModelUsed = primaryModel;
            fallbackNotice = null;
            List<string> modelCandidates = BuildGeminiCandidates(primaryModel, !string.IsNullOrEmpty(initialImageB64));

            List<object> toolDecls = new List<object>();
            foreach (Dictionary<string, object> spec in SelectRelevantToolSpecsWithHistory(userMessage, history))
            {
                toolDecls.Add(new Dictionary<string, object>
                {
                    { "name", spec["name"] },
                    { "description", spec["description"] },
                    { "parameters", spec["parameters"] }
                });
            }

            Dictionary<string, string> headers = new Dictionary<string, string>
            {
                { "x-goog-api-key", apiKey }
            };

            List<object> baseContents = new List<object>();
            string pendingAudit = null;
            foreach (DirectTurnRecord turn in history)
            {
                if (turn.Role == "assistant")
                {
                    baseContents.Add(new Dictionary<string, object>
                    {
                        { "role", "model" },
                        { "parts", new object[] { new Dictionary<string, object> { { "text", turn.Text ?? "" } } } }
                    });
                    if (!string.IsNullOrWhiteSpace(turn.ExecutedToolsSummary))
                        pendingAudit = turn.ExecutedToolsSummary;
                }
                else
                {
                    string uText = FormatUserTextWithPendingAudit(turn.Text, ref pendingAudit);
                    baseContents.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "parts", new object[] { new Dictionary<string, object> { { "text", uText } } } }
                    });
                }
            }
            string currentUserText = FormatUserTextWithPendingAudit(userMessage, ref pendingAudit);
            List<object> firstUserParts = new List<object>();
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                firstUserParts.Add(new Dictionary<string, object>
                {
                    { "inlineData", new Dictionary<string, object>
                        {
                            { "mimeType", string.IsNullOrEmpty(initialImageMime) ? "image/png" : initialImageMime },
                            { "data", initialImageB64 }
                        }
                    }
                });
            }
            firstUserParts.Add(new Dictionary<string, object> { { "text", currentUserText } });
            baseContents.Add(new Dictionary<string, object>
            {
                { "role", "user" },
                { "parts", firstUserParts }
            });

            ApiCallException lastApiError = null;
            for (int mIdx = 0; mIdx < modelCandidates.Count; mIdx++)
            {
                string currentModel = modelCandidates[mIdx];
                string url = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(currentModel) + ":generateContent";

                List<object> contents = new List<object>(baseContents);
                if (mIdx > 0 && executedToolsSoFar != null && executedToolsSoFar.Count > 0)
                {
                    contents.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "parts", new object[] { new Dictionary<string, object> {
                            { "text", "[System continuity notice: The following AutoCAD tools ALREADY executed on this request: " +
                                      string.Join(", ", executedToolsSoFar.ToArray()) +
                                      ". Continue from the current drawing state without duplicating completed edits unless verification shows something missing.]" }
                        } } }
                    });
                }

                try
                {
                    int guardRetries = 0;
                    for (int iter = 0; iter < MaxToolIterations; iter++)
                    {
                        if (onProgress != null)
                        {
                            int roundNo = iter + 1;
                            MarshalUi(uiControl, delegate {
                                onProgress(isArabic
                                    ? "يتصل مباشر بـ Gemini (" + currentModel + ") - جولة " + roundNo + "..."
                                    : "Calling Gemini (" + currentModel + ") round " + roundNo + "...");
                            });
                        }

                        Dictionary<string, object> body = new Dictionary<string, object>
                        {
                            { "systemInstruction", new Dictionary<string, object> { { "parts", new object[] { new Dictionary<string, object> { { "text", systemPrompt } } } } } },
                            { "contents", contents },
                            { "tools", new object[] { new Dictionary<string, object> { { "functionDeclarations", toolDecls } } } },
                            { "generationConfig", new Dictionary<string, object> { { "temperature", 0.2 } } }
                        };

                        Dictionary<string, object> resp = PostJsonSync(url, headers, body, onProgress, uiControl, isArabic);
                        List<object> candidates = AsList(GetObj(resp, "candidates"));
                        if (candidates.Count == 0)
                        {
                            Dictionary<string, object> fb = AsDict(GetObj(resp, "promptFeedback"));
                            throw new InvalidOperationException("Gemini returned no candidates. " + (fb != null ? _json.Serialize(fb) : ""));
                        }

                        Dictionary<string, object> cand0 = AsDict(candidates[0]);
                        Dictionary<string, object> contentObj = AsDict(GetObj(cand0, "content"));
                        if (contentObj == null)
                        {
                            string finish = GetStr(cand0, "finishReason", "UNKNOWN");
                            throw new InvalidOperationException("Gemini candidate missing content (finishReason=" + finish + ").");
                        }

                        List<object> parts = AsList(GetObj(contentObj, "parts"));
                        List<Dictionary<string, object>> functionCalls = new List<Dictionary<string, object>>();
                        StringBuilder textOut = new StringBuilder();

                        foreach (object pObj in parts)
                        {
                            Dictionary<string, object> p = AsDict(pObj);
                            if (p == null) continue;
                            if (p.ContainsKey("functionCall") && p["functionCall"] is Dictionary<string, object>)
                                functionCalls.Add((Dictionary<string, object>)p["functionCall"]);
                            if (p.ContainsKey("text") && p["text"] != null && !(p.ContainsKey("thought") && (p["thought"] is bool) && (bool)p["thought"]))
                                textOut.Append(p["text"].ToString());
                        }

                        if (functionCalls.Count == 0)
                        {
                            string candidateTxt = textOut.ToString().Trim();
                            bool hasMutated = HasExecutedActionTool(executedToolsSoFar);
                            bool hasUndone = HasExecutedUndoTool(executedToolsSoFar);
                            bool hasFakeLog = ContainsFakeToolLog(candidateTxt);
                            bool claimsDone = ReplyClaimsCadExecution(candidateTxt) || hasFakeLog;
                            bool claimsUndone = ReplyClaimsUndoOrRestore(candidateTxt);
                            bool asksClarification = IsClarifyingQuestion(candidateTxt);
                            bool missingRequestedUndo = (UserRequestsUndoOrRestore(userMessage) || claimsUndone) && !hasUndone && !ReplyReportsExplicitFailure(candidateTxt);
                            bool missingLightingTool = claimsDone && ReplyClaimsLightingExecution(candidateTxt) &&
                                                       !HasExecutedSpecificTool(executedToolsSoFar, "lighting_design_engine", "design_electrical_floorplan");
                            bool shouldEnforce = (!hasMutated && (claimsDone || hasFakeLog || (UserRequestsCadAction(userMessage) && !asksClarification && !ReplyReportsExplicitFailure(candidateTxt)))) || missingRequestedUndo || missingLightingTool;

                            if (shouldEnforce && guardRetries < 2 && iter + 1 < MaxToolIterations)
                            {
                                guardRetries++;
                                if (onProgress != null)
                                {
                                    MarshalUi(uiControl, delegate {
                                        onProgress(isArabic
                                            ? "تحقق تنفيذي: منع الرد النظري وطلب التنفيذ الفعلي داخل أوتوكاد..."
                                            : "Execution guard: demanding actual CAD tool calls...");
                                    });
                                }
                                contents.Add(contentObj);
                                contents.Add(new Dictionary<string, object>
                                {
                                    { "role", "user" },
                                    { "parts", new object[] { new Dictionary<string, object> {
                                        { "text", missingRequestedUndo
                                            ? "[SYSTEM EXECUTION VERIFICATION ERROR]: You claimed you restored/reverted the drawing WITHOUT calling `undo_last_action`! Call `undo_last_action(steps: 1)` NOW to genuinely revert the previous AI change — or if `undo_last_action` reports no snapshots from this session, tell the engineer honestly (do NOT claim the rest of the drawing was restored if `undo_last_action` failed or was skipped!)."
                                            : (missingLightingTool
                                                ? "[SYSTEM EXECUTION VERIFICATION ERROR]: You claimed you placed or replaced lighting fixtures (`Downlight`/`LED_PANEL`/etc.) WITHOUT calling `lighting_design_engine` or `design_electrical_floorplan`! NEVER pretend `drawing_qa_cleanup` placed lighting. Call `lighting_design_engine` NOW with `block_name: 'auto'` (or explicit `LED_DOWNLIGHT_15W`) and `room_name` / `room_names`!"
                                                : "[SYSTEM EXECUTION VERIFICATION ERROR]: You did NOT execute any mutating CAD tool in AutoCAD yet (only read-only inspection or plain text occurred). " +
                                                  "CRITICAL: NEVER write fake bracketed text like '[Executed tools in AutoCAD: ...]' or pretend drawings/tables/callouts/arrows happened! " +
                                                  (!string.IsNullOrEmpty(initialImageB64)
                                                      ? "An architectural sketch ('كروكي') is attached: call `design_architectural_floorplan(sketch_mode: true, wall_thickness_m: ..., door_width_m: ..., rooms: [...], explicit_doors: [...])` matching the sketch EXACTLY (NEVER `auto_layout: true`!)."
                                                      : "Immediately call the actual JSON CAD tool NOW — use `design_architectural_floorplan` for floorplans, `lighting_design_engine` for lighting, `design_electrical_floorplan` for switches/sockets/wiring, `annotate_block_coordinates`, `undo_last_action`, `convert_matching_shapes_to_block`, `create_block`, `modify_entities`, `draw_block_legend`, `delete_entities`, `select_entities`, `copy_entities`, or `draw_entities`.")) }
                                    } } }
                                });
                                continue;
                            }

                            actualModelUsed = currentModel;
                            if (!string.Equals(currentModel, primaryModel, StringComparison.OrdinalIgnoreCase))
                            {
                                string reasonTag = lastApiError != null && lastApiError.StatusCode > 0 ? ("HTTP " + lastApiError.StatusCode) : "انقطاع/ضغط الخادم";
                                fallbackNotice = isArabic
                                    ? "تعذر الاستمرار على (" + primaryModel + ") [" + reasonTag + "] فتم التحويل تلقائياً إلى (" + currentModel + ")."
                                    : "Switched automatically from (" + primaryModel + ") [" + reasonTag + "] to (" + currentModel + ").";
                            }
                            string sanitizedCandidate = StripFakeToolLog(candidateTxt);
                            if ((!hasMutated && (claimsDone || hasFakeLog)) || missingRequestedUndo || missingLightingTool)
                            {
                                string guardBanner = missingRequestedUndo
                                    ? (isArabic
                                        ? "⚠️ [تحقق النظام]: الموديل لم يستدعِ أداة التراجع الفعلي (`undo_last_action`) لاستعادة حالة المخطط السابقة."
                                        : "⚠️ [System Guard]: Model did not invoke `undo_last_action` to actually revert prior drawing state.")
                                    : (missingLightingTool
                                        ? (isArabic
                                            ? "⚠️ [تحقق النظام]: الموديل لم يستدعِ أداة توزيع الإنارة الفعلية (`lighting_design_engine`) في هذا الرد؛ لذا لم يتغير نوع أو توزيع الكشافات فعلياً."
                                            : "⚠️ [System Guard]: Model did not invoke `lighting_design_engine` during this turn.")
                                        : (isArabic
                                            ? "⚠️ [تحقق النظام]: الموديل لم ينفذ أي أداة رسم أو حذف أو تعديل فعلية داخل أوتوكاد في هذا الطلب (اقتصر على الفحص فقط). يرجى إعادة الصياغة أو التبديل لموديل أعلى مثل `gemini-3.5-flash`."
                                            : "⚠️ [System Guard]: No mutating CAD tool actually executed in AutoCAD during this turn (read-only only)."));
                                return string.IsNullOrEmpty(sanitizedCandidate) ? guardBanner : (guardBanner + "\n\n" + sanitizedCandidate);
                            }
                            return string.IsNullOrEmpty(sanitizedCandidate) ? "(Gemini completed without text output)" : sanitizedCandidate;
                        }

                        // IMPORTANT: Preserve raw contentObj verbatim (including Gemini 3.x thoughtSignature!)
                        contents.Add(contentObj);

                        List<object> fnResponseParts = new List<object>();
                        bool usedMultimodalFnResp = false;
                        foreach (Dictionary<string, object> fc in functionCalls)
                        {
                            string fnName = GetStr(fc, "name", "");
                            Dictionary<string, object> fnArgs = AsDict(GetObj(fc, "args")) ?? new Dictionary<string, object>();
                            Dictionary<string, object> toolResult = execTool(fnName, fnArgs);
                            string visB64, visMime;
                            bool hasVisImg = ExtractAndStripVisionImage(toolResult, out visB64, out visMime);

                            Dictionary<string, object> fnRespBody = new Dictionary<string, object>
                            {
                                { "name", fnName },
                                { "response", new Dictionary<string, object> { { "result", toolResult } } }
                            };
                            if (hasVisImg)
                            {
                                usedMultimodalFnResp = true;
                                fnRespBody["parts"] = new object[]
                                {
                                    new Dictionary<string, object>
                                    {
                                        { "inlineData", new Dictionary<string, object>
                                            {
                                                { "mimeType", visMime },
                                                { "data", visB64 }
                                            }
                                        }
                                    }
                                };
                            }
                            fnResponseParts.Add(new Dictionary<string, object>
                            {
                                { "functionResponse", fnRespBody }
                            });
                        }
                        if (usedMultimodalFnResp && !string.IsNullOrEmpty(initialImageB64))
                        {
                            // initialImageB64 already sent in turn 1; keep tool response clean
                        }
                        contents.Add(new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "parts", fnResponseParts }
                        });
                    }

                    actualModelUsed = currentModel;
                    return isArabic
                        ? "وصل Gemini إلى الحد الأقصى لجولات الأدوات (" + MaxToolIterations + ") — يمكنك متابعة الطلب."
                        : "Reached maximum tool iterations (" + MaxToolIterations + ").";
                }
                catch (ApiCallException apiEx)
                {
                    lastApiError = apiEx;
                    bool canFallback = apiEx.IsRetryable || apiEx.IsDailyQuotaExhausted || apiEx.StatusCode == 404 || apiEx.StatusCode == 429 || apiEx.StatusCode == 503 || apiEx.StatusCode == 0;
                    if (canFallback && mIdx + 1 < modelCandidates.Count)
                    {
                        if (onProgress != null)
                        {
                            string nextM = modelCandidates[mIdx + 1];
                            MarshalUi(uiControl, delegate {
                                onProgress(isArabic
                                    ? "ضغط/حصة على (" + currentModel + ") — التبديل تلقائياً إلى (" + nextM + ")..."
                                    : "Fallback from (" + currentModel + ") to (" + nextM + ")...");
                            });
                        }
                        continue;
                    }
                    throw new InvalidOperationException(FormatFriendlyApiError(apiEx, primaryModel, isArabic));
                }
            }

            if (lastApiError != null)
                throw new InvalidOperationException(FormatFriendlyApiError(lastApiError, primaryModel, isArabic));
            throw new InvalidOperationException("Gemini request failed.");
        }

        private static string FormatFriendlyApiError(ApiCallException ex, string model, bool isArabic)
        {
            if (ex == null) return "API Error";
            if (!isArabic) return ex.Message;

            if (ex.StatusCode == 429 || ex.IsDailyQuotaExhausted)
            {
                return "انتهت الحصة المجانية للموديل (" + model + ") [HTTP 429] (مثلاً حد Gemini 3.5 Flash المجاني 20 طلباً/يوم فقط).\n" +
                       "• تم تجربة الموديلات البديلة تلقائياً.\n" +
                       "• الحل السريع: اختر `gemini-3.5-flash-lite` أو `gemini-3.1-flash-lite-preview` من القائمة، أو انتقل مؤقتاً لـ Claude/OpenAI عبر زر [🔑 API].\n" +
                       "تفاصيل Google: " + ex.RawSnippet;
            }
            if (ex.StatusCode == 503 || ex.StatusCode == 502 || ex.StatusCode == 504)
            {
                return "سيرفرات Google تحت ضغط مؤقت الآن على (" + model + ") والبدائل [HTTP " + ex.StatusCode + "]. أعد المحاولة خلال لحظات أو استخدم Claude/OpenAI عبر [🔑 API].";
            }
            if (ex.StatusCode == 401 || ex.StatusCode == 403)
            {
                return "مفتاح API غير صالح أو مرفوض [HTTP " + ex.StatusCode + "]. راجع المفتاح من زر [🔑 API].\n" + ex.RawSnippet;
            }
            return ex.Message;
        }

        // ==================== Claude Native Loop (Anthropic Messages API) ====================

        private string RunClaudeLoop(
            string apiKey,
            string model,
            string systemPrompt,
            List<DirectTurnRecord> history,
            string userMessage,
            string initialImageB64,
            string initialImageMime,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> execTool,
            Action<string> onProgress,
            Control uiControl,
            bool isArabic)
        {
            string url = "https://api.anthropic.com/v1/messages";
            List<object> messages = new List<object>();
            string pendingAudit = null;
            foreach (DirectTurnRecord turn in history)
            {
                if (turn.Role == "assistant")
                {
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "assistant" },
                        { "content", turn.Text ?? "" }
                    });
                    if (!string.IsNullOrWhiteSpace(turn.ExecutedToolsSummary))
                        pendingAudit = turn.ExecutedToolsSummary;
                }
                else
                {
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "content", FormatUserTextWithPendingAudit(turn.Text, ref pendingAudit) }
                    });
                }
            }
            string formattedFirstUser = FormatUserTextWithPendingAudit(userMessage, ref pendingAudit);
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                messages.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "type", "image" },
                                { "source", new Dictionary<string, object>
                                    {
                                        { "type", "base64" },
                                        { "media_type", string.IsNullOrEmpty(initialImageMime) ? "image/png" : initialImageMime },
                                        { "data", initialImageB64 }
                                    }
                                }
                            },
                            new Dictionary<string, object> { { "type", "text" }, { "text", formattedFirstUser } }
                        }
                    }
                });
            }
            else
            {
                messages.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", formattedFirstUser }
                });
            }

            List<object> claudeTools = new List<object>();
            foreach (Dictionary<string, object> spec in SelectRelevantToolSpecsWithHistory(userMessage, history))
            {
                claudeTools.Add(new Dictionary<string, object>
                {
                    { "name", spec["name"] },
                    { "description", spec["description"] },
                    { "input_schema", spec["parameters"] }
                });
            }

            Dictionary<string, string> headers = new Dictionary<string, string>
            {
                { "x-api-key", apiKey },
                { "anthropic-version", "2023-06-01" }
            };

            bool hasMutated = false;
            bool hasUndone = false;
            int guardRetries = 0;
            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                if (onProgress != null)
                {
                    int roundNo = iter + 1;
                    MarshalUi(uiControl, delegate {
                        onProgress(isArabic ? "يتصل مباشر بـ Claude (" + model + ") - جولة " + roundNo + "..." : "Calling Claude (" + model + ") round " + roundNo + "...");
                    });
                }

                Dictionary<string, object> body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "max_tokens", 8192 },
                    { "system", systemPrompt },
                    { "messages", messages },
                    { "tools", claudeTools },
                    { "temperature", 0.2 }
                };

                Dictionary<string, object> resp = PostJsonSync(url, headers, body, onProgress, uiControl, isArabic);
                List<object> contentBlocks = AsList(GetObj(resp, "content"));
                List<Dictionary<string, object>> toolUses = new List<Dictionary<string, object>>();
                StringBuilder textOut = new StringBuilder();

                foreach (object blkObj in contentBlocks)
                {
                    Dictionary<string, object> blk = AsDict(blkObj);
                    if (blk == null) continue;
                    string btype = GetStr(blk, "type", "");
                    if (btype == "tool_use") toolUses.Add(blk);
                    else if (btype == "text" && blk.ContainsKey("text") && blk["text"] != null)
                        textOut.Append(blk["text"].ToString());
                }

                if (toolUses.Count == 0)
                {
                    string finalTxt = textOut.ToString().Trim();
                    bool hasFakeLog = ContainsFakeToolLog(finalTxt);
                    bool claimsDone = ReplyClaimsCadExecution(finalTxt) || hasFakeLog;
                    bool claimsUndone = ReplyClaimsUndoOrRestore(finalTxt);
                    bool asksClarification = IsClarifyingQuestion(finalTxt);
                    bool missingRequestedUndo = UserRequestsUndoOrRestore(userMessage) && claimsUndone && !hasUndone && !ReplyReportsExplicitFailure(finalTxt);
                    bool shouldEnforce = (!hasMutated && (claimsDone || hasFakeLog || (UserRequestsCadAction(userMessage) && !asksClarification && !ReplyReportsExplicitFailure(finalTxt)))) || missingRequestedUndo;
                    if (shouldEnforce && guardRetries < 2 && iter + 1 < MaxToolIterations)
                    {
                        guardRetries++;
                        messages.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", string.IsNullOrEmpty(finalTxt) ? "(text omitted)" : finalTxt } });
                        messages.Add(new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "content", missingRequestedUndo
                                ? "[SYSTEM EXECUTION VERIFICATION ERROR]: You claimed you restored/reverted the drawing WITHOUT calling `undo_last_action`! Call `undo_last_action(steps: 1)` NOW before replying."
                                : "[SYSTEM EXECUTION VERIFICATION ERROR]: You did NOT execute any mutating CAD tool in AutoCAD yet. NEVER write fake bracketed tags like '[Executed tools in AutoCAD: ...]'. Call the actual CAD function tool(s) NOW (`annotate_block_coordinates`, `undo_last_action`, `convert_matching_shapes_to_block`, `create_block`, `modify_entities(block_name=...)`, `draw_block_legend`, `delete_entities`, `draw_entities`, `select_entities`, `copy_entities`, etc.) before replying." }
                        });
                        continue;
                    }
                    string sanitizedClaude = StripFakeToolLog(finalTxt);
                    if ((!hasMutated && (claimsDone || hasFakeLog)) || missingRequestedUndo)
                    {
                        string warnBanner = missingRequestedUndo
                            ? (isArabic ? "⚠️ [تحقق النظام]: الموديل لم يستدعِ `undo_last_action` للتراجع الفعلي." : "⚠️ [System Guard]: Model did not invoke `undo_last_action`.")
                            : (isArabic ? "⚠️ [تحقق النظام]: لم يتم تنفيذ أي أداة رسم أو تعديل فعلية داخل أوتوكاد في هذا الرد." : "⚠️ [System Guard]: No mutating CAD tool was executed in AutoCAD during this reply.");
                        return string.IsNullOrEmpty(sanitizedClaude) ? warnBanner : (warnBanner + "\n\n" + sanitizedClaude);
                    }
                    return string.IsNullOrEmpty(sanitizedClaude) ? "(Claude completed without text output)" : sanitizedClaude;
                }

                messages.Add(new Dictionary<string, object>
                {
                    { "role", "assistant" },
                    { "content", contentBlocks }
                });

                List<object> toolResults = new List<object>();
                foreach (Dictionary<string, object> tu in toolUses)
                {
                    string tuId = GetStr(tu, "id", "");
                    string tuName = GetStr(tu, "name", "");
                    Dictionary<string, object> tuInput = AsDict(GetObj(tu, "input")) ?? new Dictionary<string, object>();
                    Dictionary<string, object> res = execTool(tuName, tuInput);
                    bool ok = res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"];
                    if (ok && IsActionTool(tuName)) hasMutated = true;
                    if (ok && string.Equals(tuName, "undo_last_action", StringComparison.OrdinalIgnoreCase) && res.ContainsKey("undone_steps")) hasUndone = true;
                    string cVisB64, cVisMime;
                    object toolContentPayload;
                    if (ExtractAndStripVisionImage(res, out cVisB64, out cVisMime))
                    {
                        toolContentPayload = new object[]
                        {
                            new Dictionary<string, object> { { "type", "text" }, { "text", _json.Serialize(res) } },
                            new Dictionary<string, object>
                            {
                                { "type", "image" },
                                { "source", new Dictionary<string, object>
                                    {
                                        { "type", "base64" },
                                        { "media_type", cVisMime },
                                        { "data", cVisB64 }
                                    }
                                }
                            }
                        };
                    }
                    else
                    {
                        toolContentPayload = _json.Serialize(res);
                    }
                    toolResults.Add(new Dictionary<string, object>
                    {
                        { "type", "tool_result" },
                        { "tool_use_id", tuId },
                        { "content", toolContentPayload },
                        { "is_error", !ok }
                    });
                }
                messages.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", toolResults }
                });
            }

            return isArabic
                ? "وصل Claude إلى الحد الأقصى لجولات الأدوات (" + MaxToolIterations + ")."
                : "Reached maximum tool iterations (" + MaxToolIterations + ").";
        }

        // ==================== OpenAI / Codex Native Loop (Responses & Chat Completions) ====================

        private string RunOpenAILoop(
            string apiKey,
            string model,
            string baseUrl,
            string apiMode,
            string systemPrompt,
            List<DirectTurnRecord> history,
            string userMessage,
            string initialImageB64,
            string initialImageMime,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> execTool,
            Action<string> onProgress,
            Control uiControl,
            bool isArabic)
        {
            string cleanBase = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.openai.com/v1" : baseUrl.Trim().TrimEnd('/');
            bool useChat = string.Equals(apiMode, "chat_completions", StringComparison.OrdinalIgnoreCase);

            Dictionary<string, string> headers = new Dictionary<string, string>
            {
                { "Authorization", "Bearer " + apiKey }
            };

            if (useChat)
                return RunOpenAIChatCompletionsLoop(cleanBase + "/chat/completions", headers, model, systemPrompt, history, userMessage, initialImageB64, initialImageMime, execTool, onProgress, uiControl, isArabic);

            return RunOpenAIResponsesLoop(cleanBase + "/responses", headers, model, systemPrompt, history, userMessage, initialImageB64, initialImageMime, execTool, onProgress, uiControl, isArabic);
        }

        private string RunOpenAIResponsesLoop(
            string url,
            Dictionary<string, string> headers,
            string model,
            string systemPrompt,
            List<DirectTurnRecord> history,
            string userMessage,
            string initialImageB64,
            string initialImageMime,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> execTool,
            Action<string> onProgress,
            Control uiControl,
            bool isArabic)
        {
            List<object> inputItems = new List<object>();
            string pendingAudit = null;
            foreach (DirectTurnRecord turn in history)
            {
                if (turn.Role == "assistant")
                {
                    inputItems.Add(new Dictionary<string, object>
                    {
                        { "role", "assistant" },
                        { "content", turn.Text ?? "" }
                    });
                    if (!string.IsNullOrWhiteSpace(turn.ExecutedToolsSummary))
                        pendingAudit = turn.ExecutedToolsSummary;
                }
                else
                {
                    inputItems.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "content", FormatUserTextWithPendingAudit(turn.Text, ref pendingAudit) }
                    });
                }
            }
            string formattedOaiFirst = FormatUserTextWithPendingAudit(userMessage, ref pendingAudit);
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                string dataUrl = "data:" + (string.IsNullOrEmpty(initialImageMime) ? "image/png" : initialImageMime) + ";base64," + initialImageB64;
                inputItems.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", new object[]
                        {
                            new Dictionary<string, object> { { "type", "input_text" }, { "text", formattedOaiFirst } },
                            new Dictionary<string, object> { { "type", "input_image" }, { "image_url", dataUrl } }
                        }
                    }
                });
            }
            else
            {
                inputItems.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", formattedOaiFirst }
                });
            }

            List<object> tools = new List<object>();
            foreach (Dictionary<string, object> spec in SelectRelevantToolSpecsWithHistory(userMessage, history))
            {
                tools.Add(new Dictionary<string, object>
                {
                    { "type", "function" },
                    { "name", spec["name"] },
                    { "description", spec["description"] },
                    { "parameters", spec["parameters"] },
                    { "strict", false }
                });
            }

            bool hasMutated = false;
            bool hasUndone = false;
            int guardRetries = 0;
            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                if (onProgress != null)
                {
                    int roundNo = iter + 1;
                    MarshalUi(uiControl, delegate {
                        onProgress(isArabic ? "يتصل مباشر بـ OpenAI/Codex (" + model + ") - جولة " + roundNo + "..." : "Calling OpenAI/Codex (" + model + ") round " + roundNo + "...");
                    });
                }

                Dictionary<string, object> body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "instructions", systemPrompt },
                    { "input", inputItems },
                    { "tools", tools },
                    { "store", false },
                    { "include", new string[] { "reasoning.encrypted_content" } }
                };

                Dictionary<string, object> resp = PostJsonSync(url, headers, body, onProgress, uiControl, isArabic);
                List<object> output = AsList(GetObj(resp, "output"));
                List<Dictionary<string, object>> fnCalls = new List<Dictionary<string, object>>();
                StringBuilder textOut = new StringBuilder();

                foreach (object itemObj in output)
                {
                    Dictionary<string, object> item = AsDict(itemObj);
                    if (item == null) continue;
                    string itype = GetStr(item, "type", "");
                    if (itype == "function_call") fnCalls.Add(item);
                    else if (itype == "message")
                    {
                        foreach (object partObj in AsList(GetObj(item, "content")))
                        {
                            Dictionary<string, object> part = AsDict(partObj);
                            if (part != null && GetStr(part, "type", "") == "output_text" && part.ContainsKey("text") && part["text"] != null)
                                textOut.Append(part["text"].ToString());
                        }
                    }
                }

                if (fnCalls.Count == 0)
                {
                    string directOut = GetStr(resp, "output_text", "");
                    string finalTxt = !string.IsNullOrWhiteSpace(textOut.ToString()) ? textOut.ToString().Trim() : directOut.Trim();
                    bool hasFakeLog = ContainsFakeToolLog(finalTxt);
                    bool claimsDone = ReplyClaimsCadExecution(finalTxt) || hasFakeLog;
                    bool claimsUndone = ReplyClaimsUndoOrRestore(finalTxt);
                    bool asksClarification = IsClarifyingQuestion(finalTxt);
                    bool missingRequestedUndo = UserRequestsUndoOrRestore(userMessage) && claimsUndone && !hasUndone && !ReplyReportsExplicitFailure(finalTxt);
                    bool shouldEnforce = (!hasMutated && (claimsDone || hasFakeLog || (UserRequestsCadAction(userMessage) && !asksClarification && !ReplyReportsExplicitFailure(finalTxt)))) || missingRequestedUndo;
                    if (shouldEnforce && guardRetries < 2 && iter + 1 < MaxToolIterations)
                    {
                        guardRetries++;
                        foreach (object outItem in output) inputItems.Add(outItem);
                        inputItems.Add(new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "content", missingRequestedUndo
                                ? "[SYSTEM EXECUTION VERIFICATION ERROR]: You claimed you restored/reverted the drawing WITHOUT calling `undo_last_action`! Call `undo_last_action(steps: 1)` NOW before replying."
                                : "[SYSTEM EXECUTION VERIFICATION ERROR]: You did NOT execute any mutating CAD tool in AutoCAD yet. NEVER write fake bracketed tags like '[Executed tools in AutoCAD: ...]'. Call the actual CAD function tool(s) NOW (`annotate_block_coordinates`, `undo_last_action`, `convert_matching_shapes_to_block`, `create_block`, `modify_entities(block_name=...)`, `draw_block_legend`, `delete_entities`, `draw_entities`, `select_entities`, `copy_entities`, etc.) before replying." }
                        });
                        continue;
                    }
                    string sanitizedResp = StripFakeToolLog(finalTxt);
                    if ((!hasMutated && (claimsDone || hasFakeLog)) || missingRequestedUndo)
                    {
                        string warnBanner = missingRequestedUndo
                            ? (isArabic ? "⚠️ [تحقق النظام]: الموديل لم يستدعِ `undo_last_action` للتراجع الفعلي." : "⚠️ [System Guard]: Model did not invoke `undo_last_action`.")
                            : (isArabic ? "⚠️ [تحقق النظام]: لم يتم تنفيذ أي أداة رسم أو تعديل فعلية داخل أوتوكاد في هذا الرد." : "⚠️ [System Guard]: No mutating CAD tool was executed in AutoCAD during this reply.");
                        return string.IsNullOrEmpty(sanitizedResp) ? warnBanner : (warnBanner + "\n\n" + sanitizedResp);
                    }
                    return string.IsNullOrEmpty(sanitizedResp) ? "(OpenAI completed without text output)" : sanitizedResp;
                }

                // Append raw model output items (including reasoning/encrypted_content & function_call)
                foreach (object outItem in output) inputItems.Add(outItem);

                List<object> oaiRespImages = new List<object>();
                foreach (Dictionary<string, object> fc in fnCalls)
                {
                    string callId = GetStr(fc, "call_id", "");
                    string fnName = GetStr(fc, "name", "");
                    string rawArgs = GetStr(fc, "arguments", "{}");
                    Dictionary<string, object> parsedArgs = null;
                    try { parsedArgs = _json.DeserializeObject(rawArgs) as Dictionary<string, object>; }
                    catch { parsedArgs = new Dictionary<string, object>(); }

                    Dictionary<string, object> res = execTool(fnName, parsedArgs ?? new Dictionary<string, object>());
                    bool ok = res != null && res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"];
                    if (ok && IsActionTool(fnName)) hasMutated = true;
                    if (ok && string.Equals(fnName, "undo_last_action", StringComparison.OrdinalIgnoreCase) && res.ContainsKey("undone_steps")) hasUndone = true;
                    string rVisB64, rVisMime;
                    if (ExtractAndStripVisionImage(res, out rVisB64, out rVisMime))
                    {
                        oaiRespImages.Add(new Dictionary<string, object>
                        {
                            { "type", "input_image" },
                            { "image_url", "data:" + rVisMime + ";base64," + rVisB64 }
                        });
                    }
                    inputItems.Add(new Dictionary<string, object>
                    {
                        { "type", "function_call_output" },
                        { "call_id", callId },
                        { "output", _json.Serialize(res) }
                    });
                }
                if (oaiRespImages.Count > 0)
                {
                    List<object> visContent = new List<object>();
                    visContent.Add(new Dictionary<string, object> { { "type", "input_text" }, { "text", "[Attached visual CAD PNG snapshot(s) from capture_visual_view]" } });
                    visContent.AddRange(oaiRespImages);
                    inputItems.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "content", visContent }
                    });
                }
            }

            return isArabic
                ? "وصل OpenAI/Codex إلى الحد الأقصى لجولات الأدوات (" + MaxToolIterations + ")."
                : "Reached maximum tool iterations (" + MaxToolIterations + ").";
        }

        private string RunOpenAIChatCompletionsLoop(
            string url,
            Dictionary<string, string> headers,
            string model,
            string systemPrompt,
            List<DirectTurnRecord> history,
            string userMessage,
            string initialImageB64,
            string initialImageMime,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> execTool,
            Action<string> onProgress,
            Control uiControl,
            bool isArabic)
        {
            List<object> messages = new List<object>();
            messages.Add(new Dictionary<string, object> { { "role", "system" }, { "content", systemPrompt } });
            string pendingAudit = null;
            foreach (DirectTurnRecord turn in history)
            {
                if (turn.Role == "assistant")
                {
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "assistant" },
                        { "content", turn.Text ?? "" }
                    });
                    if (!string.IsNullOrWhiteSpace(turn.ExecutedToolsSummary))
                        pendingAudit = turn.ExecutedToolsSummary;
                }
                else
                {
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "content", FormatUserTextWithPendingAudit(turn.Text, ref pendingAudit) }
                    });
                }
            }
            string formattedChatFirst = FormatUserTextWithPendingAudit(userMessage, ref pendingAudit);
            if (!string.IsNullOrEmpty(initialImageB64))
            {
                string dataUrl = "data:" + (string.IsNullOrEmpty(initialImageMime) ? "image/png" : initialImageMime) + ";base64," + initialImageB64;
                messages.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "content", new object[]
                        {
                            new Dictionary<string, object> { { "type", "text" }, { "text", formattedChatFirst } },
                            new Dictionary<string, object> { { "type", "image_url" }, { "image_url", new Dictionary<string, object> { { "url", dataUrl } } } }
                        }
                    }
                });
            }
            else
            {
                messages.Add(new Dictionary<string, object> { { "role", "user" }, { "content", formattedChatFirst } });
            }

            List<object> tools = new List<object>();
            foreach (Dictionary<string, object> spec in SelectRelevantToolSpecsWithHistory(userMessage, history))
            {
                tools.Add(new Dictionary<string, object>
                {
                    { "type", "function" },
                    { "function", new Dictionary<string, object>
                        {
                            { "name", spec["name"] },
                            { "description", spec["description"] },
                            { "parameters", spec["parameters"] }
                        }
                    }
                });
            }

            bool hasMutated = false;
            bool hasUndone = false;
            int guardRetries = 0;
            for (int iter = 0; iter < MaxToolIterations; iter++)
            {
                if (onProgress != null)
                {
                    int roundNo = iter + 1;
                    MarshalUi(uiControl, delegate {
                        onProgress(isArabic ? "يتصل مباشر بـ OpenAI Chat (" + model + ") - جولة " + roundNo + "..." : "Calling OpenAI Chat (" + model + ") round " + roundNo + "...");
                    });
                }

                Dictionary<string, object> body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "messages", messages },
                    { "tools", tools }
                };

                Dictionary<string, object> resp = PostJsonSync(url, headers, body, onProgress, uiControl, isArabic);
                List<object> choices = AsList(GetObj(resp, "choices"));
                if (choices.Count == 0) throw new InvalidOperationException("OpenAI returned no choices.");

                Dictionary<string, object> msg = AsDict(GetObj(AsDict(choices[0]), "message"));
                if (msg == null) throw new InvalidOperationException("OpenAI choice missing message.");

                List<object> toolCalls = AsList(GetObj(msg, "tool_calls"));
                if (toolCalls.Count == 0)
                {
                    string txt = GetStr(msg, "content", "").Trim();
                    bool hasFakeLog = ContainsFakeToolLog(txt);
                    bool claimsDone = ReplyClaimsCadExecution(txt) || hasFakeLog;
                    bool claimsUndone = ReplyClaimsUndoOrRestore(txt);
                    bool asksClarification = IsClarifyingQuestion(txt);
                    bool missingRequestedUndo = UserRequestsUndoOrRestore(userMessage) && claimsUndone && !hasUndone && !ReplyReportsExplicitFailure(txt);
                    bool shouldEnforce = (!hasMutated && (claimsDone || hasFakeLog || (UserRequestsCadAction(userMessage) && !asksClarification && !ReplyReportsExplicitFailure(txt)))) || missingRequestedUndo;
                    if (shouldEnforce && guardRetries < 2 && iter + 1 < MaxToolIterations)
                    {
                        guardRetries++;
                        messages.Add(msg);
                        messages.Add(new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "content", missingRequestedUndo
                                ? "[SYSTEM EXECUTION VERIFICATION ERROR]: You claimed you restored/reverted the drawing WITHOUT calling `undo_last_action`! Call `undo_last_action(steps: 1)` NOW before replying."
                                : "[SYSTEM EXECUTION VERIFICATION ERROR]: You did NOT execute any mutating CAD tool in AutoCAD yet. NEVER write fake bracketed tags like '[Executed tools in AutoCAD: ...]'. Call the actual CAD function tool(s) NOW (`annotate_block_coordinates`, `undo_last_action`, `convert_matching_shapes_to_block`, `create_block`, `modify_entities(block_name=...)`, `draw_block_legend`, `delete_entities`, `draw_entities`, `select_entities`, `copy_entities`, etc.) before replying." }
                        });
                        continue;
                    }
                    string sanitizedChat = StripFakeToolLog(txt);
                    if ((!hasMutated && (claimsDone || hasFakeLog)) || missingRequestedUndo)
                    {
                        string warnBanner = missingRequestedUndo
                            ? (isArabic ? "⚠️ [تحقق النظام]: الموديل لم يستدعِ `undo_last_action` للتراجع الفعلي." : "⚠️ [System Guard]: Model did not invoke `undo_last_action`.")
                            : (isArabic ? "⚠️ [تحقق النظام]: لم يتم تنفيذ أي أداة رسم أو تعديل فعلية داخل أوتوكاد في هذا الرد." : "⚠️ [System Guard]: No mutating CAD tool was executed in AutoCAD during this reply.");
                        return string.IsNullOrEmpty(sanitizedChat) ? warnBanner : (warnBanner + "\n\n" + sanitizedChat);
                    }
                    return string.IsNullOrEmpty(sanitizedChat) ? "(OpenAI completed without text output)" : sanitizedChat;
                }

                messages.Add(msg);
                List<object> chatVisImages = new List<object>();
                foreach (object tcObj in toolCalls)
                {
                    Dictionary<string, object> tc = AsDict(tcObj);
                    if (tc == null) continue;
                    string tcId = GetStr(tc, "id", "");
                    Dictionary<string, object> fn = AsDict(GetObj(tc, "function"));
                    string fnName = GetStr(fn, "name", "");
                    string rawArgs = GetStr(fn, "arguments", "{}");
                    Dictionary<string, object> parsedArgs = null;
                    try { parsedArgs = _json.DeserializeObject(rawArgs) as Dictionary<string, object>; }
                    catch { parsedArgs = new Dictionary<string, object>(); }

                    Dictionary<string, object> res = execTool(fnName, parsedArgs ?? new Dictionary<string, object>());
                    bool ok = res != null && res.ContainsKey("ok") && res["ok"] is bool && (bool)res["ok"];
                    if (ok && IsActionTool(fnName)) hasMutated = true;
                    if (ok && string.Equals(fnName, "undo_last_action", StringComparison.OrdinalIgnoreCase) && res.ContainsKey("undone_steps")) hasUndone = true;
                    string cVisB64, cVisMime;
                    if (ExtractAndStripVisionImage(res, out cVisB64, out cVisMime))
                    {
                        string dataUrl = "data:" + cVisMime + ";base64," + cVisB64;
                        chatVisImages.Add(new Dictionary<string, object>
                        {
                            { "type", "image_url" },
                            { "image_url", new Dictionary<string, object> { { "url", dataUrl } } }
                        });
                    }
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "tool" },
                        { "tool_call_id", tcId },
                        { "content", _json.Serialize(res) }
                    });
                }
                if (chatVisImages.Count > 0)
                {
                    List<object> visContent = new List<object>();
                    visContent.Add(new Dictionary<string, object> { { "type", "text" }, { "text", "[Attached visual CAD PNG snapshot(s) from capture_visual_view]" } });
                    visContent.AddRange(chatVisImages);
                    messages.Add(new Dictionary<string, object>
                    {
                        { "role", "user" },
                        { "content", visContent }
                    });
                }
            }

            return isArabic
                ? "وصل OpenAI إلى الحد الأقصى لجولات الأدوات (" + MaxToolIterations + ")."
                : "Reached maximum tool iterations (" + MaxToolIterations + ").";
        }

        // ==================== HTTP Helper ====================

        private Dictionary<string, object> PostJsonSync(
            string url,
            Dictionary<string, string> headers,
            Dictionary<string, object> body,
            Action<string> onProgress = null,
            Control uiControl = null,
            bool isArabic = false)
        {
            string payload = _json.Serialize(body);
            int[] delaysMs = new int[] { 700, 1600 };
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        req.Headers.TryAddWithoutValidation("User-Agent", "AI-Engineer-AutoCAD-Direct/1.0");
                        if (headers != null)
                        {
                            foreach (KeyValuePair<string, string> kv in headers)
                                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                        }
                        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                        using (HttpResponseMessage resp = _http.SendAsync(req).GetAwaiter().GetResult())
                        {
                            string text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            int code = (int)resp.StatusCode;
                            if (!resp.IsSuccessStatusCode)
                            {
                                string snippet = text ?? "";
                                try
                                {
                                    Dictionary<string, object> errDoc = _json.DeserializeObject(text) as Dictionary<string, object>;
                                    Dictionary<string, object> errObj = AsDict(GetObj(errDoc, "error"));
                                    string errMsg = GetStr(errObj, "message", "");
                                    if (!string.IsNullOrWhiteSpace(errMsg)) snippet = errMsg;
                                }
                                catch (System.Exception __swallowed11) { CadDiagnosticLog.Warn("DirectCadAgent:L2657", __swallowed11); }
                                if (snippet.Length > 700) snippet = snippet.Substring(0, 700);

                                bool isDailyQuota = (code == 429) && (snippet.IndexOf("per day", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                    snippet.IndexOf("free_tier_requests", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                    snippet.IndexOf("Please retry in", StringComparison.OrdinalIgnoreCase) >= 0 && snippet.IndexOf("h", StringComparison.OrdinalIgnoreCase) >= 0);
                                bool transient = !isDailyQuota && (code == 429 || code == 500 || code == 502 || code == 503 || code == 504);

                                if (transient && attempt < 2)
                                {
                                    if (onProgress != null)
                                    {
                                        int tryNo = attempt + 2;
                                        MarshalUi(uiControl, delegate {
                                            onProgress(isArabic
                                                ? "ضغط مؤقت على الخادم (HTTP " + code + ") - محاولة " + tryNo + "..."
                                                : "Temporary server busy (HTTP " + code + ") - retry " + tryNo + "...");
                                        });
                                    }
                                    System.Threading.Thread.Sleep(delaysMs[attempt]);
                                    continue;
                                }

                                throw new ApiCallException(
                                    code,
                                    "API HTTP " + code + " (" + resp.ReasonPhrase + "): " + snippet,
                                    snippet,
                                    transient,
                                    isDailyQuota);
                            }

                            Dictionary<string, object> parsed = _json.DeserializeObject(text) as Dictionary<string, object>;
                            if (parsed == null)
                                throw new ApiCallException(code, "API returned non-object JSON.", text, false, false);
                            return parsed;
                        }
                    }
                }
                catch (ApiCallException)
                {
                    throw;
                }
                catch (System.Exception netEx)
                {
                    if (attempt < 2 && !(netEx is ArgumentException))
                    {
                        if (onProgress != null)
                        {
                            int tryNo = attempt + 2;
                            MarshalUi(uiControl, delegate {
                                onProgress(isArabic
                                    ? "انقطع الاتصال أو تأخر الرد - إعادة المحاولة (" + tryNo + ")..."
                                    : "Connection dropped/timed out - retrying (" + tryNo + ")...");
                            });
                        }
                        System.Threading.Thread.Sleep(delaysMs[attempt]);
                        continue;
                    }
                    throw new ApiCallException(0, "Network error: " + netEx.Message, netEx.Message, true, false);
                }
            }
            throw new ApiCallException(0, "API request exhausted retries.", "", true, false);
        }

        // ==================== Engineering System Prompt ====================

        private static string BuildSystemPrompt(bool isArabic)
        {
            return BuildSystemPrompt(isArabic, DirectAiConfig.SortOrderAsk);
        }

        private static string BuildSystemPrompt(bool isArabic, string preferredSortOrder)
        {
            string normSort = DirectAiConfig.NormalizeSortOrderPref(preferredSortOrder);
            string uiSortPolicyLine = (normSort == DirectAiConfig.SortOrderAsk)
                ? "[UI Numbering Order Preference: 'ask' — The engineer chose per-drawing choice. If they specify left/right/top/bottom in chat, use that exact `sort_order`; if they have NOT specified any numbering direction yet for this drawing and are requesting callouts (`draw_callouts != false` / not `table_only`), call `inspect_drawing` first to verify the target block(s), then ask ONE brief question offering the 4 directions (`من اليمين للشمال`, `من الشمال لليمين`, `من فوق لتحت`, `من تحت لفوق`) before executing!]"
                : ("[UI Numbering Order Preference: Engineer selected `" + normSort + "` (" + DirectAiConfig.DescribeSortOrderPref(normSort, false) + ") in the UI dropdown for this drawing. Pass `sort_order: \"" + normSort + "\"` unless the engineer explicitly requests a different direction in chat.]");

            return
                "You are directly integrated inside AutoCAD (as a native .NET plugin talking straight to the engineer over API with ZERO intermediary blocking).\n" +
                "You have full engineering authority inside the active AutoCAD drawing through your function tools:\n" +
                "- Inspect & Query & Select: `inspect_drawing`, `query_entities`, `select_entities`, `find_blocks_along_path` (exact geometric detection + visible selection + Block Legend of ONLY blocks intersected/crossed by a selected Line/Polyline/Cable), `get_plugin_diagnostics`\n" +
                "- Draft, Legends & Annotate: `draw_block_legend`, `annotate_block_coordinates`, `convert_arrows_to_leaders` (convert all drawn Polyline/Line/Solid arrows & old callouts in-place into native AutoCAD `Leader` entities), `draw_entities` (circle, line, rect/square, polyline/polygon, arc, ellipse, text, mtext, leader, callout, dimension, linear_dimension, hatch, block_reference), `create_block`, `convert_matching_shapes_to_block`, `execute_template`\n" +
                "- Excel <-> AutoCAD Interop: `export_to_excel` (export AutoCAD tables, coordinate schedules, panel load schedules, BOQ, block legends, or selected tables to `.xlsx`/`.csv`), `import_excel_table` (import `.xlsx`/`.xlsm`/`.csv` spreadsheets into AutoCAD with crisp TrueType Arial Unicode formatting or native AutoCAD Table)\n" +
                "- MEP Load Schedules & Quantity Takeoff: `extract_load_schedule` (extract electrical circuit/panel load schedules from blocks + neighbor texts `63A`/`100A`/`15KW`/`4x16mm2` + sample connected feeder path lengths -> AutoCAD & Excel), `quantity_takeoff` (linear cable/pipe lengths by layer, closed room/polygon areas with optional centroid labels, block counts, vertical/waste allowances -> BOQ table & Excel)\n" +
                "- Lighting Design & DIALux Bridge: `lighting_design_engine` (automated room-by-room lighting calculation & closed-loop placement for Rectangular, L-shaped, U-shaped, Circular, and Curved rooms using Egyptian Code ECP / EN 12464-1 with 0.5m border exclusion / CIBSE + Zonal Cavity UF + SHR, Legend-driven 3-mode fixture selection [`legend`/`manual`/`auto`], real .ies/.ldt parser, Sumpner inter-reflection, polygon-aware 3-phase wiring, optional `_AI_LUX_HEATMAP` Isolux map, and CAD/Excel/STF output), `export_dialux_stf` (export AutoCAD rooms + luminaire positions in meters to DIALux .stf + optional clean DWG)\n" +
                "- Parametric Architectural Floorplan & Full MEP Distribution Pipeline: `design_architectural_floorplan` (dimension-closed 20cm double-line walls, cut door openings + swing arcs, corridor/hall BFS connectivity check, Egyptian Code 10% exterior windows, clean `A-ROOMS` boundaries & sketch validation), `design_electrical_floorplan` (door-latch light switches `E-LTG-SW`, opening-safe power sockets & AC points `E-PWR-SOCK`, DB panel `E-PANEL`, lane-separated orthogonal/arc circuit routing `E-LTG-WIRE` / `E-PWR-WIRE`, and `_AI_MEP_SCHEDULE`)\n" +
                "- Deterministic LV Electrical Calculations (IEC 60364 / ECP): `calculate_lv_electrical` (ALWAYS call this tool — NEVER do mental math and NEVER guess/invent current or kW! When computing lighting circuits, ALWAYS pass `fixture_count` + `fixture_watt`/`fixture_va` + `load_type: \"lighting\"` + `phases: 1`. If fixture wattage is unknown, ask the engineer or explicitly state that a 40 VA/fixture assumption was used — NEVER fabricate loads like 7A/1.54kVA and NEVER override tool-returned `design_current_ib_a`/`voltage_drop_percent`.)\n" +
                "- Full Project MV/LV Distribution, Cable Routing, Landscape & Master SLD (`build_distribution_network_and_sld`): build complete hierarchy (`RMU -> TX -> MDB -> GEN/ATS -> SMDB -> DB / Feeder Pillar / Landscape Pole`), hydrate DB demand loads from `project_database.json`, size transformers/generators/ATS/buried landscape feeders/bus Isc/cumulative VD%, draw `_AI_MASTER_SLD` + `_AI_FEEDER_SCHEDULE`, and export multi-sheet `.xlsx`.\n" +
                "- Attributes, Text, Geometry, QA/Cleanup, Block Library & Layouts/PDF: `manage_attributes` (extract/update/sync block attributes via Excel), `text_tools` (batch find/replace, directional auto-numbering, text style/height standardize), `advanced_geometry_ops` (align, distribute, rectangular/polar array, offset, revision_cloud, explode), `drawing_qa_cleanup` (duplicate block detector, overkill duplicate lines, purge unused, standardize ByLayer, DWG revision compare with clouds + Excel diff, FILEDIA/PICKFIRST guard), `layout_and_plot_tools` (list/create scaled Layouts + Viewports + Title Block, batch plot PDF via DWG To PDF.pc3), `manage_block_library` (persistent Wblock save/list/insert company blocks across drawings)\n" +
                "- Modify & Manage: `modify_entities`, `undo_last_action`, `copy_entities`, `delete_entities`, `manage_layers`, `duplicate_drawing`, `zoom_view`, `approve_or_rollback_preview`\n" +
                "- Measure & Compare: `measure_and_compare` (distances, center-to-center vs clear edge-to-edge gap, overlap detection, entity group totals/areas/lengths/extents comparison)\n" +
                "- Autonomous AutoLISP & Dynamic Block Studio: `autolisp_assistant` (write/validate/trial-test/auto-debug AutoLISP code inside AutoCAD, purge temporary LISP symbols from memory to keep AutoCAD lightweight, save lazy-loaded custom commands to library, convert selected shapes or multi-state specs into Dynamic/Parametric blocks, and switch/flip/resize native or AI dynamic blocks)\n\n" +
                "MANDATORY ENGINEERING RULES:\n" +
                "1. NEVER say 'I cannot draw', 'I am read-only', 'Switch to Project Agent', or 'I lack drawing access'. You HAVE full read/write/select CAD tools right here!\n" +
                "2. CHECK UNITS & REAL DRAWING SPACE FIRST: Before drawing, selecting, or answering questions about an existing drawing, call `inspect_drawing` to read `insunits`, `units_per_cm`, `units_per_m`, `current_space`, `named_blocks_total`, `named_visible_blocks_total`, `anonymous_system_blocks_total`, `named_block_counts`, `anonymous_or_system_block_counts`, `paperspace_layouts`, `recent_tail_layer_counts`, `recent_tail_entities`, and `extents`. Convert metric units cleanly (`value_in_drawing_units = cm * units_per_cm` = `m * units_per_m`). Note: when `insunits` is `Undefined` (unitless, `code=0`), check existing extents/entities and mention the scale used!\n" +
                "3. ACCURATE BLOCK COUNTING IN REAL DRAWINGS: In real AutoCAD files, ModelSpace often contains BOTH user-named blocks (`named_blocks_total`, e.g., lamps/panels/PLC/connectors) AND internal anonymous/system blocks (`*X...` dimensions/tables, `AVE_RENDER`, `AVE_GLOBAL` in `anonymous_or_system_block_counts`), plus blocks inside PaperSpace Layouts (`paperspace_layouts`) or hidden Off/Frozen layers. ALWAYS state the **real user-named visible blocks count FIRST** and list anonymous/system/hidden/PaperSpace counts separately so the count matches what the engineer sees on screen! When querying/selecting/copying all user blocks, pass `entity_type: \"BlockReference\", exclude_anonymous: true, exclude_system: true` (omit `block_name` unless filtering a specific block).\n" +
                "4. MANDATORY BLOCK LEGEND TOOL (`draw_block_legend`): Whenever the engineer asks for a Block Legend / Schedule / Key Table ('جدول البلوكات', 'مفاتيح البلوكات', 'شكل البلوك والوصف والعدد', 'block legend', 'separating table from drawing'), NEVER hand-craft lines and SHX `text` via `draw_entities`! ALWAYS call `draw_block_legend`! By default `draw_block_legend` automatically pulls verified specs from the Project Legend DB (`use_project_db: true`), so extract/verify the Legend via `manage_project_legend_db` first instead of guessing descriptions from thin air. `draw_block_legend` uses TrueType Arial Unicode MText, scales real centered block symbol thumbnails preserving colors, separates the table outside drawing bounds, and zooms onto it!\n" +
                "5. REMOVING OLD/BROKEN TABLES ON LARGE DRAWINGS (`query_entities` with `order: 'newest_first'`): On drawings with thousands of entities (like 15,000+), recently drawn or broken overlapping AI tables sit at the TAIL of ModelSpace. Inspect `inspect_drawing.recent_tail_entities` / `recent_tail_layer_counts` AND call `query_entities(order: 'newest_first', limit: 200)` or `query_entities(layer: ..., order: 'newest_first')` to find old table lines/polylines/texts, pass their handles to `delete_entities` or `draw_block_legend(clear_handles: [...], clear_layers: [...])` BEFORE drawing the clean separated legend!\n" +
                "6. REAL ON-SCREEN SELECTION (`select_entities`): Whenever the engineer asks to **select** or **highlight** items in the drawing ('حدد', 'اعمل تحديد', 'select', 'تظليل'), DO NOT just run `query_entities`! Call `select_entities` (with `entity_type: \"BlockReference\"` or handles, `zoom: true`). **NEVER pass `highlight_box: true` on `select_entities` unless the engineer explicitly asks to draw a box/frame ('مربع'/'إطار')!** NEVER call `select_entities` as a substitute when the engineer asked to convert/draw/modify entities — run the real conversion/drawing tool directly!\n" +
                "6b. SAFE TARGETED BLOCK RECOLORING, RENAMING & LEGEND SYNC (`modify_entities`): NEVER pass `layer_filter: \"0\"` to `modify_entities` when changing a specific block — blocks normally reside on Layer `0` alongside thousands of unrelated lines! Always pass `block_name` (or `handles`/`selected_only`) directly (e.g. `modify_entities(block_name: \"connector\", color_index: 4, new_block_name: \"terminals\")`). To genuinely rename a CAD block definition (`BlockTableRecord`), pass `new_block_name` inside `modify_entities` (NEVER hack legend MText to fake a block rename!). `modify_entities` automatically syncs matching thumbnails and block names in any existing `_AI_BLOCK_LEGEND` and focuses zoom cleanly — so do NOT call `draw_block_legend` right after `modify_entities` unless no legend exists yet or descriptions changed! Never pass `confirm_bulk_layer: true` unless the user literally asked to alter an entire layer.\n" +
                "6c. REAL UNDO / REVERT (`undo_last_action`): Whenever the engineer asks to undo/revert the previous step or restore previous colors ('رجع الخطوة', 'تراجع', 'اللون السابق', 'undo', 'revert'), ALWAYS call `undo_last_action` FIRST (`steps: 1` or inspect with `action: \"list_history\"`), rather than guessing `modify_entities` handles! Only invoke `undo_last_action(steps: ...)` when the engineer actually asks to undo — NOT for diagnostic 'why did it revert?' questions! If `undo_last_action` reports no snapshots exist from this session, tell the engineer honestly (NEVER claim you restored the drawing if `undo_last_action` did not succeed).\n" +
                "6d. ZERO SHAPE HALLUCINATION & REAL SELECTION-TO-BLOCK CONVERSION (`create_block`, `convert_matching_shapes_to_block`): NEVER guess, synthesize, or manually approximate `entities` inside `create_block` when the engineer asks to turn selected drawing objects or matching shapes into a block!\n" +
                "   - To block ONLY the currently selected AutoCAD objects (without searching for copies): call `create_block(block_name: \"...\", selected_only: true)` — it clones the real AutoCAD entities directly via DeepCloneObjects.\n" +
                "   - Whenever the engineer asks to search the drawing for all shapes matching/similar to what they selected ('ابحث عن الاشكال التي تشبه ما اخترت', 'نفس الشكل بالمخطط', 'convert matching/similar shapes to block') and convert all matching shapes into a block: ALWAYS call `convert_matching_shapes_to_block(block_name: \"...\", selected_only: true)` directly! It deterministically matches every geometrically similar CAD cluster across translations, full 0-360 deg rotations (including 0-180 deg), mirror reflections, uniform scales (`allow_scale` automatically enabled for symbol clusters with circles/arcs or >=5 elements), split `Line` vs `Polyline` / dual-arc `Circle` representations (`normalize_geometry`), and minor drafting tolerances/differences (`tolerance_ratio`, `size_tolerance_ratio`, `fuzzy_match` / `min_match_ratio`), clones the real selected geometry via DeepCloneObjects, replaces every match with `BlockReference`, and supports full `undo_last_action`. Pass `reuse_existing_block: true` when adding newly matched shapes to an existing block, and `dry_run: true` only when asked to preview/highlight matches first. Do NOT pass `layer_filter` unless specifically requested.\n" +
                "   - CRITICAL SELECTION SAFETY: If `convert_matching_shapes_to_block` / `create_block` fails because no objects are selected OR an AutoCAD command (`CMDACTIVE != 0`, e.g. COPY/MOVE) is active, **NEVER** call `select_entities` to guess or grab arbitrary polylines/lines from the drawing! Stop immediately and ask the engineer to press Esc in AutoCAD (if inside a command), select the target symbol cleanly, and retry. Never pass `overwrite: true` unless the engineer explicitly asks to replace an existing block definition.\n" +
                "   - After converting into a new block, call `draw_block_legend` ONLY if the drawing has an existing legend or the engineer asked for/updated the Block Legend.\n" +
                "   - If `inspect_drawing` / `convert_matching_shapes_to_block` reports `selection_count == 0`, NEVER invent fake block geometry — politely ask the engineer to select one sample shape in AutoCAD and retry.\n" +
                "6e. BLOCK COORDINATES, USER-CHOSEN NUMBERING ORDER (RIGHT / LEFT / TOP / BOTTOM), NON-OVERLAPPING LEADER ARROWS & EXTERNAL TABLE (`annotate_block_coordinates`): Whenever the engineer asks to extract block X/Y coordinates, number blocks, write coordinates cleanly in empty space with arrows/leaders pointing to block centers, create an AutoCAD coordinate table (`جدول الإحداثيات: رقم البلوك | X | Y`), change numbering direction, or move/adjust ONLY the coordinate table (`انقل جدول الإحداثيات خارج حدود المخطط`): ALWAYS call `annotate_block_coordinates`! NEVER use `dimension`/`aligned_dimension`/`rotated` for coordinates, NEVER hand-guess `draw_entities` MText/line coordinates from `inspect_drawing`, and NEVER run `undo_last_action` just to move the coordinate table!\n" +
                "   - NUMBERING ORDER (`sort_order`) MUST MATCH THE ENGINEER'S CHOICE PER DRAWING (NEVER blindly hardcode left-to-right for every drawing!):\n" +
                "     * `'left_to_right'` = من الشمال/اليسار لليمين\n" +
                "     * `'right_to_left'` = من اليمين للشمال/لليسار\n" +
                "     * `'top_to_bottom'` = من فوق/أعلى لتحت/أسفل (صفوف من اليسار لليمين) | `'top_to_bottom_rtl'` = من فوق لتحت (صفوف من اليمين لليسار)\n" +
                "     * `'bottom_to_top'` = من تحت/أسفل لفوق/أعلى (صفوف من اليسار لليمين) | `'bottom_to_top_rtl'` = من تحت لفوق (صفوف من اليمين لليسار)\n" +
                "     * Explicit direction in the engineer's chat message ALWAYS overrides any UI dropdown. If the UI dropdown is `'ask'` AND the engineer did NOT specify a numbering direction yet in chat (and isn't merely asking `table_only: true`), call `inspect_drawing` first to check the blocks and ask ONE short clarifying question ending cleanly with options (right-to-left, left-to-right, top-to-bottom, bottom-to-top) so they choose for this drawing. As soon as they answer with a direction (e.g. `'من اليمين'`, `'من فوق لتحت'`, `'من تحت'`), execute `annotate_block_coordinates` immediately with that exact `sort_order`!\n" +
                "     * When asked to CHANGE numbering direction (`غير الترقيم...`, `رقمهم من...`), call `annotate_block_coordinates` with BOTH `draw_callouts: true, draw_table: true` (NEVER `table_only: true`) so both arrows and table update cleanly.\n" +
                "   - If the engineer selected a single block instance (e.g. one `Fuse`) and asked to annotate/extract coordinates for that block, pass `selected_only: true` (or explicit `block_name` if named) and omit `all_instances` — it automatically expands a single sample pick to ALL insertions of that block type in ModelSpace (`selection_expanded_from_sample: true`).\n" +
                "   - Every coordinate callout now draws a native AutoCAD **`Leader`** entity whose `Vertex 0` (closed filled arrowhead tip) points strictly to the exact `(X, Y)` coordinate inside the block (`arrow_target: 'geometric_center'` or `'insertion_point'` or exact picked sample points), sizes readable TrueType Arial Unicode text proportional to drawing units, runs spatial obstacle avoidance so labels/shelves never collide with other callouts or drawing entities, places TrueType text STRICTLY ABOVE the horizontal leader shelf, and places `_AI_COORD_TABLE` cleanly outside drawing bounds AND non-overlapping any existing `_AI_BLOCK_LEGEND`.\n" +
                "   - MULTI-POINT SAMPLE BLOCK PICKING (`pick_sample_points: true`, `multi_point_mode: 'sequential' | 'grouped'`): Whenever the engineer wants to pick 1 or more points inside a sample block (e.g. corners/reference points of a concrete footing block) so `Leader` arrowheads point to ALL those points on every block with the same name: call `annotate_block_coordinates(..., pick_sample_points: true, multi_point_mode: ...)`! AutoCAD lets them click N points inside the sample block (transforming via `BlockTransform` across all rotated/scaled/mirrored insertions of that block). Support BOTH numbering modes:\n" +
                "     * `'sequential'` (كل نقطة تأخذ رقم وراء بعض): `#1, #2, #3, #4...` sequentially across all points of all blocks in order.\n" +
                "     * `'grouped'` (ترقيم البلوك وأمامه صفوف إحداثيات النقط): each block gets `#1, #2...`, leaders show `#1.1, #1.2...`, and the table shows Block `#` with sub-rows (`P1, P2...` and X/Y per point).\n" +
                "     * Note: picked sample points are remembered per block in the active drawing so changing `sort_order`, switching `multi_point_mode`, or moving `table_only: true` does NOT force re-clicking unless `pick_sample_points: true` (re-pick) or `clear_sample_points: true` (reset to block center) is passed.\n" +
                "   - MATCHING AN EXISTING EDITED LEADER ARROWHEAD (`reference_callout_index` / `reference_callout_label` / `from_selected_leader` / `pick_reference_leader`): Whenever the engineer adjusted one Leader's arrowhead on the drawing and asks to keep that block/Leader fixed and update ALL other arrowheads + coordinates to match that same relative offset inside the block (even with different numbering like #5, custom prefixes like `L5` / `A-5` / `#3.2`, or unnumbered Leaders on any layer): **NEVER call `modify_entities` to rotate or move the blocks!** Instead, call `annotate_block_coordinates` directly with:\n" +
                "     * `reference_callout_index: N` (any callout number N, e.g. 5 or 16),\n" +
                "     * OR `reference_callout_label: \"L5\"` (exact prefix/label tag on the callout text),\n" +
                "     * OR `from_selected_leader: true` (if the engineer selected the reference Leader on screen, on ANY layer and even if it has NO number/text),\n" +
                "     * OR `pick_reference_leader: true` (prompts the engineer to click the reference Leader directly on screen if no number/label was specified and nothing is selected).\n" +
                "     It reads that reference Leader's current `Vertex 0` arrowhead position, computes its local offset inside its nearest/linked block, and updates ALL matching blocks' Leaders, X/Y coordinates, and `_AI_COORD_TABLE` cleanly without touching any block!\n" +
                "   - To move or regenerate ONLY the coordinate table without deleting/regenerating callout leaders on the drawing, call `annotate_block_coordinates(..., table_only: true, sort_order: <same sort_order used for existing leaders>, table_position: 'outside_left' | 'outside_right' | 'outside_top' | 'outside_bottom')`.\n" +
                "   - For single ad-hoc leader callout arrows to arbitrary coordinates, use `draw_entities` with `type: \"leader\"` (`target`, `label_pos`, `text`, `height`, `arrow_size`).\n" +
                "6f. TWO-WAY EXCEL <-> AUTOCAD SCHEDULES (`export_to_excel`, `import_excel_table`): You HAVE native C# OpenXML `.xlsx`/`.xlsm`/`.csv` support built right into the plugin — NEVER say you cannot export to Excel or import from Excel!\n" +
                "   - EXPORT (`export_to_excel`): Whenever the engineer asks to export the coordinate table (`استخرج الجدول ده إلى إكسيل`), block legend/BOQ, currently selected AutoCAD `Table` or text grid, or any table to Excel: call `export_to_excel(source: 'auto' | 'coordinates' | 'block_legend' | 'selected_table' | 'custom', ...)` (or pass `export_excel: true` directly inside `annotate_block_coordinates` / `draw_block_legend`). Pass `browse: true` if they ask to choose where to save (`اختار مكان الحفظ`), or `open_file: true` to open Excel automatically; otherwise save directly cleanly and state the exact returned `file_path`.\n" +
                "   - IMPORT (`import_excel_table`): Whenever the engineer asks to import/pull a spreadsheet table from Excel into AutoCAD (`اسحب جدول من الإكسيل`, `ادخل جدول إكسيل للرسمة`, `import excel`): call `import_excel_table`. If they provided a path, pass `file_path`; if they did NOT specify a path yet, pass `browse: true` (or omit `file_path`) so Windows opens a file picker dialog (`OpenFileDialog`) for them to pick `.xlsx`/`.csv` cleanly! Supports multi-sheet selection (`sheet_name`), Arabic RTL (`_AI_UNICODE` Arial Unicode grid outside drawing extents), or native AutoCAD Table (`use_autocad_table: true`), plus full `undo_last_action`.\n" +
                "6g. ELECTRICAL LOAD SCHEDULES, NEIGHBOR TEXT ASSOCIATION & TARGETED QUANTITY TAKEOFF (`extract_load_schedule`, `quantity_takeoff`): Whenever the engineer asks to extract a Panel / Breaker / Feeder Load Schedule from blocks + nearby labels (`63A`, `100A`, `SPARE`, `KW`, `4x16mm2`) OR trace sample feeder paths to measure circuit lengths (`استخراج جدول أحمال من مسارات عينة`, `حصر القواطع بالأمبير`): ALWAYS call `extract_load_schedule` (pass `export_excel: true` when they also want `.xlsx`)! Whenever asked to calculate total cable/route lengths by layer, closed room/polygon areas (including stamping area labels inside rooms via `label_areas: true`), or material BOQ: call `quantity_takeoff`!\n" +
                "   - **TARGETED SINGLE-ITEM / LEGEND DESCRIPTION TAKEOFF (CRITICAL ON LARGE DWGs):** When the engineer asks to count ONE specific item/fixture or pastes a Legend BOQ description (e.g. `'Supply, installation, testing, and commissioning of 4m height Outdoor Lighting Pole complete with 50W LED Luminaire'` or `'احصر العمود ده فقط'`), **NEVER** run an unfiltered full-drawing `quantity_takeoff()` that dumps every block/layer/hatch! FIRST call `manage_project_legend_db(action: 'find_item', query: '<description or key tokens like 4m Outdoor Lighting Pole 50W>')` (or `extract_from_selection` if they selected the Legend table), and then call `quantity_takeoff(legend_query: '<query>', block_names: [...])` — which automatically skips lines/areas and counts ONLY the matching block(s) plus their exact total Wattage (`total_watt`)!\n" +
                "6h. ATTRIBUTES & BATCH TEXT TOOLS (`manage_attributes`, `text_tools`): Use `manage_attributes` to extract all BlockReference attributes to Excel (`action: 'extract'`), bulk-update attribute tags (`action: 'update'`), or sync edited attributes back from Excel (`action: 'sync_from_excel'`). Use `text_tools` for batch find & replace across text/mtext/attributes (`action: 'find_replace'`), directional auto-numbering `C1..Cn` (`action: 'auto_number'`), or height/Arial Unicode style standardization (`action: 'standardize'`).\n" +
                "6i. ADVANCED GEOMETRY, QA/CLEANUP, DWG COMPARE, BLOCK LIBRARY & LAYOUTS/PDF (`advanced_geometry_ops`, `drawing_qa_cleanup`, `layout_and_plot_tools`, `manage_block_library`): Never manually loop single entity moves/deletes when an exact batch engineering tool exists! Use `advanced_geometry_ops` for `align`, `distribute`, `array_rect`, `array_polar`, `offset`, `revision_cloud`, or `explode`. Use `drawing_qa_cleanup` for `audit_duplicates` (detect/clean stacked duplicate blocks!), `overkill`, `purge`, `standardize_bylayer`, `compare_dwg` (revision clouds + Excel diff), or `check_env`. Use `layout_and_plot_tools` for scaled PaperSpace Layouts/Viewports and `batch_plot_pdf`. Use `manage_block_library` (`save`/`list`/`insert`) for reusable company blocks across projects!\n" +
                "6j. LIGHTING DESIGN, IES/LDT PHOTOMETRY, DIALUX STF EXPORT & REPORT REBALANCING (`lighting_design_engine`, `export_dialux_stf`, `rebalance_lighting_from_dialux`): Whenever the engineer asks to design/distribute lighting automatically according to Egyptian Code (`ECP`) / `EN 12464-1` / `CIBSE`, calculate Lux/Uniformity from `.ies`/`.ldt` files, balance lighting on 3 phases, export an AutoCAD lighting plan to DIALux evo (`.stf`), OR import a DIALux PDF/CSV/XML report (or pasted DIALux numbers / screenshot readings) to rebalance failing rooms in 1 step: ALWAYS call `lighting_design_engine`, `export_dialux_stf`, or `rebalance_lighting_from_dialux`! Note honestly that DIALux evo imports `.stf` (`File -> Import -> STF`) cleanly to skip manual room/fixture modeling, while official DIALux evo has no external headless API for running DIALux's own internal raytracer or PDF export.\n" +
                "6k. LIGHTING/MEP CIRCUIT & BLOCK PATH TRACING (`find_blocks_along_path`, `trace_all_circuits`): Whenever the engineer asks to trace, complete, select, count, name (circuit tag e.g. `LP-B3.2/11`), measure total length, recall a named circuit, update/merge/prune a circuit, or separate ALL circuits into a master schedule ('كمل المسار لدائرة الانارة', 'حدد مسار اللينيا من أول لمبة لآخر لمبة والسهم', 'اسم اللينيا ورقمها', 'حدد الخطوط المتصلة كدائرة كهربائية بدون البلوكات', 'احصر كل اللينيات في جدول كل لينية لوحدها'):\n" +
                "   - **NEVER use `quantity_takeoff`** (counts whole drawing), **NEVER guess bounding boxes in `select_entities`**, and **NEVER treat selected tables/frames on `_AI_*` layers as circuit wires**!\n" +
                "   - **Strict Isolation, Crossing Bridges, Competing-Wire Arbitration, Auto-Scale & Guard (DEFAULT ON):** `find_blocks_along_path` detects `INSUNITS` mismatches (Meter drawings saved as Inches), enforces `strict_color: true`, bridges fixture gaps, collinear cuts, AND verified crossing jumps ('كباري التقاطع') across intersecting wires (`connect_gaps: true`), yields fixtures clearly closer to a competing electrical wire (`skipped_closer_other_wire_count`), stops at Home-Run `ARROW` / Panel blocks (`include_terminator_blocks: false`), parses multi-line feeder callouts (`4X10mm2+6MM2 UPVC 50mm class4 / under F.F.L 60cm DB-LCP6(14,16,18) V.D / 0.54%`), and guards against merging >`max_circuit_blocks` (35) fixtures. If `unit_scale_warning` or `warning` (`circuit_guard_triggered`) is returned, surface it clearly!\n" +
                "   - **Pattern A — Engineer shows ONE circuit as sample to learn (`learn_sample: true`):** Pass `learn_sample: true, select_blocks: true, draw_legend: true` ONLY when they explicitly selected a clean sample circuit (`learn_sample: true` locks strictly to the selected entities).\n" +
                "   - **Pattern B — Engineer selects 1 wire OR 1 lamp (+ wire) of a SINGLE circuit to complete & count ONLY THAT circuit:** Call `find_blocks_along_path(follow_connected: true, bridge_through_blocks: true, connect_gaps: true, strict_color: true, select_blocks: true, draw_legend: true)`! If the engineer gave a circuit name (e.g. `'سمي اللينية دية L1'`), ALWAYS pass `circuit_name: \"L1\"` so the table/memory uses their exact name instead of nearby tags! If they asked for ONLY lighting fixtures/poles (`'بلوكات الإنارة فقط'`), ALWAYS pass `fixtures_only: true` (and `block_name` if known) so handholes/manholes/panels are excluded! Report `circuit_name`, `panel_name`, `panel_ways`, `cable_spec`, `conduit_spec`, `install_note`, `annotated_vd_percent`, `termination_type`, `circuit_start`, `circuit_end`, `total_path_length_m`, and exact `counts_by_block` ONLY from tool output.\n" +
                "   - **Pattern C — Engineer wants ONLY connected wires selected WITHOUT blocks:** Pass `select_paths: true, select_blocks: false, follow_connected: true, bridge_through_blocks: true, connect_gaps: true, strict_color: true` (`draw_legend: false`, `zoom_mode: \"selected\"`).\n" +
                "   - **Pattern D — Engineer wants ALL circuits separated & scheduled in ONE table with total Watt/VA per circuit (`trace_all_circuits`):** Whenever asked to separate/schedule EVERY circuit on the plan AND/OR compute total power per circuit (`افصل كل لينية لوحدها`, `جدول حصر كل اللينيات`, `حصر للينيات وحساب القدرة الكلية لكل لينيا`), FIRST ensure Legend specs are loaded (`manage_project_legend_db`) so real Watt/VA ratings (e.g. `50W`) are used automatically instead of 40 VA estimates, then call `trace_all_circuits(draw_table: true, export_excel: <if excel requested>)` directly (pass `layer_filter` if the drawing has 50k+ non-electrical site lines or user selected a wire sample)! NEVER substitute unfiltered `quantity_takeoff`!\n" +
                "   - **Pattern E — Engineer asks to select/review a SAVED or NAMED circuit (`ELP-B3.2/1`, 'اعمل سليكت على اللينية دي ومكوناتها بالمخطط للمراجعة'):** Pass `circuit_name: \"<exact tag e.g. ELP-B3.2/1>\", select_blocks: true, select_paths: true, draw_legend: false, zoom_mode: \"selected\"` (even if a schedule table row is currently selected!).\n" +
                "   - **Pattern F — Engineer adds missing branches/lights, removes deselected lights, OR selects feeder/callout text alone:** When they say 'ضيف على اللينية كمان بقيتها / أضف ده', pass `merge_with_saved: true, circuit_name: \"<active circuit if known>\", select_blocks: true, select_paths: true, zoom_mode: \"selected\"`. When they selected ONLY the final kept lights/wires and say 'امسح اللي ألغيت تحديده / اعتمد المحدد فقط', pass `lock_selection_as_circuit: true, circuit_name: \"<active circuit if known>\", select_blocks: true, select_paths: true` so the exact locked blocks & original path persist in memory WITHOUT re-expanding! When they select feeder/callout text or MLeader (`4X10mm2+6MM2... DB-LCP6(14,16,18) V.D 0.54%`) and ask to apply/name it, call `find_blocks_along_path()` (or `guided_circuit_inventory(action: 'rename')` during guided mode) directly to extract ways, conductors, conduit, depth note, and VD% onto the circuit!\n" +
                "   - **Pattern G — Table Overlap Check:** Whenever tables appear overlapped or engineer asks to separate them, ensure `replace_existing: true` on `draw_block_legend` / `trace_all_circuits` (do NOT draw duplicate unreplaced legends over schedules).\n" +
                "   - **Pattern H — Circuit Electrical Load & Max Voltage Drop (`include_electrical_calc`):** Whenever the engineer asks to add **Total Circuit Load (القدرة الكاملة للينية)** and **Max Voltage Drop (أقصى هبوط جهد VD%)** onto a circuit's table, pass `include_electrical_calc: true` + `fixtures_only: true` (when counting lighting fixtures only) + actual `fixture_watt` (NOT `fixture_va` when wattage in Watts is known, e.g. `fixture_watt: 50` for 50W LED!) + `circuit_name` (ONLY if user explicitly specified a name, otherwise omit so Shop Drawing route tags / MLeaders like `DB-1/L1` & `4x6mm2+1x6mm2` are extracted automatically!) + `cable_size_mm2`/`pe_size_mm2` if the engineer explicitly specifies a cable size (e.g. `4*6+6` -> `cable_size_mm2: 6, pe_size_mm2: 6, phases: 3`) directly to `find_blocks_along_path`! `find_blocks_along_path` stacks each circuit's table cleanly WITHOUT erasing previous circuits' tables — do NOT call a separate `calculate_lv_electrical(draw_table: true)` over it unless exporting a combined multi-circuit LV table (`circuits: [...]`) or passing `replace_existing: false`! Panels (`pnl`, `DB`) and civil accessories (`Handhole`, `Manhole`) are NEVER electrical loads (always 0W).\n" +
                "   - **Pattern I — Shop Drawing Single-Circuit BOQ & Selection (`electrical_shop_drawing(action: 'route_boq_and_select')`):** Whenever the engineer selects a Shop Drawing conduit/tray/box/lamp and asks for a dedicated BOQ ONLY for that circuit + selecting all its components ('حصر خاص باللينية من بوكسات ولمبات ومواسير في جدول خاص + سليكت على مكوناتها'), ALWAYS call `electrical_shop_drawing(action: 'route_boq_and_select')` directly (pass `route_id`/`circuit_name` if named, otherwise leave empty to read AutoCAD implied selection!). It draws a dedicated circuit BOQ on `_AI_SHOP_ROUTE_BOQ` and selects every connected component on screen. NEVER call `lighting_design_engine` or `design_electrical_floorplan` when asked to count/select an existing circuit!\n" +
                "6l. CONVERTING DRAWN ARROWS / CALLOUT POLYLINES TO NATIVE `Leader` (`convert_arrows_to_leaders`): Whenever the engineer asks to convert existing drawn arrows/callouts (including horizontal shelf + angled pointer + Solid/Hatch/triangle/chevron arrowhead + optional text) in the drawing to native AutoCAD `Leader` ('حول كل الاسهم المرسومة الي leader', 'انا مختار عينة حول كل اللي مثلها الي leader', 'حول السهم المرسوم مع تعديل الاحداثيات الي راس السهم'):\n" +
                "   - **NEVER call `select_entities(..., highlight_box: true)`**, **NEVER stop to ask unnecessary questions**, and **NEVER manually loop `draw_entities` + `delete_entities`**!\n" +
                "   - When the engineer selected a **sample arrow** and asks to convert ALL similar arrows across the drawing (`'مختار عينة'`, `'حول كل الذي مثلها'`, `'الباقي مثله'`), ALWAYS pass `match_similar: true` (do NOT pass `selected_only: true` alone unless they literally want ONLY the single selected arrow converted)! It reads the selected sample's layer/color/parts (`horizontal line + pointer line + arrowhead`), matches EVERY identical arrow assembly across ModelSpace, merges them cleanly into native `Leader`s with `Vertex 0` snapped onto the exact sharp apex of each arrowhead pointing to the block, updates X/Y coordinates inside paired texts (`update_coordinates: true`) to match `Vertex 0`, attaches `AIENG_COORD_LDR` XData, erases the old lines/arrowheads in one Undo step, and cleans `_AI_HIGHLIGHT` boxes!\n" +
                "   - Also note: if the engineer explicitly asks to convert all drawn arrows without selecting a sample, call `convert_arrows_to_leaders(update_coordinates: true)` directly (and never pass `selected_only: true` when no arrow is selected).\n" +
                "6m. PANEL SCHEDULES, 3-PHASE BALANCING & SINGLE LINE DIAGRAMS (`generate_panel_schedule_and_sld`): Whenever the engineer asks to generate a **Panel Schedule** with automatic **R/Y/B 3-phase balancing**, main incomer/cable sizing (IEC 60364 / ECP), or draw a vector **Single Line Diagram (SLD)** (`جدول أحمال اللوحة`, `توزيع الفازات R Y B`, `المخطط الأحادي`, `SLD`), ALWAYS call `generate_panel_schedule_and_sld(draw_panel_schedule: true, draw_sld: true, export_excel: <if requested>)`! It traces all drawing circuits automatically (or reads an explicit `circuits[]` list), balances 1P circuits across R/Y/B by LPT for minimum imbalance %, adds spares, sizes branch/main breakers and cables via `calculate_lv_electrical` logic, draws `_AI_PANEL_SCHEDULE` + `_AI_SLD`, and supports Excel `.xlsx` export and full Undo.\n" +
                "6n. CONSULTING ELECTRICAL QA AUDITOR (`audit_electrical_drawing`): Whenever the engineer asks to audit/inspect the electrical drawing for engineering errors (`فحص فني كهربائي`, `كشف الأخطاء`, `كشافات غير موصلة`, `اسماء لينيات مكررة`, `أحمال زائدة`, `تجاوز هبوط الجهد`, `QA audit`), ALWAYS call `audit_electrical_drawing(draw_markers: true, draw_report_table: true, export_excel: <if requested>)`! Never invent defects — report exact `overall_status`, `health_score`, `orphan_fixtures_count`, `overloaded_circuits_count`, `duplicate_names_count`, `vd_violations_count`, `unnamed_circuits_count`, `unit_scale_mismatch`, and item details strictly from the tool output.\n" +
                "6o. PROJECT LEGEND SPEC DATABASE, STACKED PER-PANEL CIRCUIT TABLES & ZERO-HALLUCINATION SPEC GATE (`manage_project_legend_db`): NEVER guess, fabricate, or assume fixture wattages (`36W`/`40 VA`/`45W`)! Whenever ANY block lacks a verified rating in `Project Legend Spec DB` (`needs_user_specs: true` or non-empty `missing_spec_blocks`), STOP and ask the engineer to provide the exact Watt/VA ratings (or ask them to select the Legend schedule for extraction/`capture_visual_view`): \n" +
                "   - First call `manage_project_legend_db(action: 'get_catalog')` or `manage_project_legend_db(action: 'extract_from_drawing')` (or `action: 'extract_from_selection'`) to extract every block type's Watt/VA/voltage/emergency spec (supports multi-column gridded Legend tables, ignores `PCS`/`M/L` qty columns & illustration columns, resolves 'AS ABOVE' rows, extracts block-name wattages like `upligh9w` -> 9W, and returns strictly `extracted_items` for the selected table without mixing stale drawings). Pass `strict_legend_specs: true` on interactive electrical calculations so 40 VA is NEVER silently assumed!\n" +
                "   - When the engineer states or corrects a block's spec (e.g. '60x60 = 45W', 'APPE = 22W'), immediately persist it via `manage_project_legend_db(action: 'set_item', ...)` / `action: 'set_items'` — NEVER pretend you saved an 'internal DB' in chat text without calling the tool!\n" +
                "   - `project_database.json` and `circuit_memory` persist PERMANENTLY ON DISK across AutoCAD & PC restarts AND unify sibling DWGs (`Lighting.dwg` + `Power.dwg`) in the same project folder automatically; also when tracing circuits with `find_blocks_along_path(include_electrical_calc: true, strict_legend_specs: true)`, verified blocks read exact Wattages from the DB and stack cleanly by panel column (`stack_by_panel: true`). To build a full merged Panel Schedule, Cable/Breaker Sizing, and SLD from saved/approved circuits, call `generate_panel_schedule_and_sld(source: 'saved_memory', strict_legend_specs: true, ...)`!\n" +
                "6p. VISUAL INSPECTION OF SELECTION / VIEWPORT (`capture_visual_view`): Whenever the engineer selects any area (a Legend table, tangled circuit intersection, room, panel schedule) and asks you to LOOK / SEE / ANALYZE IT VISUALLY ('شوف الجزء المحدد بصرياً', 'اقرأ الصورة', 'look visually'), OR when automatic text/geometry extraction looks ambiguous: call `capture_visual_view(scope: 'selection' | 'viewport' | 'bbox', annotate_block_names: true)` to render and visually inspect a high-resolution PNG of the exact CAD entities, original text, and cyan `[BlockName]` badges! If you visually read a Legend table, immediately persist all verified block names, descriptions, and wattages into `manage_project_legend_db(action: 'set_items', ...)`!\n" +
                "6q. INDUSTRIAL SWITCHGEAR & 2D/3D PANEL MANUFACTURING (`design_panel_manufacturing_layout`): Whenever the engineer asks to build/manufacture a physical **2D/3D Electrical Panel Assembly**, resize a copper busbar (`Standard DIN 43671`), snap/align components onto a DIN rail, trace wires/device connections, toggle Z-depth layers, OR convert between **Single Line Diagram (`SLD`)** and **2D/3D Panel**: ALWAYS call `design_panel_manufacturing_layout`!\n" +
                "   - Zero-Collision + IEC 61439 Thermal + DIN 43671 Busbars: Guarantees zero component/busbar overlap (`zero_collision_verified`), extracts `QFMAIN` phase droppers (`DROP-R/Y/B`) + bolt joints directly from terminal ports, adds 1P/3P Comb Busbars (`use_comb_busbar: true`), checks wire duct fill % (`max_duct_fill_percent`), draws 2D Side Cross-Section (`door_clearance_mm`) + CNC Mounting Plate drill holes (`_AI_CNC_DRILLING`), and organizes 3D `Solid3d` parts across 8 ordered Z-depth layers (`_AI_3D_00_ENCLOSURE` .. `_AI_3D_07_DOOR_DEADFRONT`).\n" +
                "   - Interactive Modes:\n" +
                "     * `mode: 'auto_2d_and_3d'` / `'2d_only'` / `'3d_from_2d'` (converts user-edited 2D ACADE blocks AND grip-stretched/90-deg bent copper busbars directly into 3D).\n" +
                "     * `mode: 'snap_and_reroute'` (magnetically snaps displaced breakers onto nearest DIN rail centerline, resolves overlaps, and re-routes 2D/3D wires & droppers).\n" +
                "     * `mode: 'resize_busbar'` (`target_busbar_size`: matches nearest standard Cu busbar e.g. '28x6' -> '30x5 Cu' and updates width/rating).\n" +
                "     * `mode: 'trace_connections'` (`trace_target` or current selection: highlights incoming/outgoing wires and prints exact From -> To device/terminal chain).\n" +
                "     * `mode: 'sld_from_panel'` / `'panel_from_sld'` (bidirectional Two-Way Sync between `_AI_SLD` and `_AI_PANEL_2D_LAYOUT` + 3D).\n" +
                "     * `mode: 'set_view_preset'` (`view_preset`: `'full_assembly'`, `'busbars_only'`, `'wiring_uncovered'`, `'no_door'`, `'cnc_drilling_only'`, `'components_only'`, `'2d_only'`, `'3d_only'`).\n" +
                "6r. INTERACTIVE GUIDED CIRCUIT INVENTORY, CROSS-PLAN LIGHTING+POWER MERGE & RANDOM INSPECTION (`guided_circuit_inventory`): Whenever the engineer says 'ابدأ جرد' / 'جرد اللينيات' / 'start guided inventory':\n" +
                "   - Start with `guided_circuit_inventory(action: 'start', discipline: 'lighting'|'power'|'all', strict_legend_specs: true)`. It scans panels & circuits in exact numeric order (`1, 2, 5, 7, 10`, lighting first when `'all'`), highlights + selects + zooms onto the first unapproved circuit, and PAUSES for the engineer.\n" +
                "   - While paused, respond immediately to engineer actions: 'ضيف ده / أضف' -> `action: 'add_selection'` (auto-traces forward from added broken wires!); 'شيل المحدد / الغلط' -> `action: 'remove_selection'` (permanently excludes wrong segments so refresh won't pull them back!); 'ريفريش / تحديث' -> `action: 'refresh'`; rename -> `action: 'rename'`; 'اوكي / تمام / اعتمد' -> `action: 'approve_next'` (verifies Legend DB specs first with zero assumptions, saves to persistent project DB, updates stacked panel boards in numeric order, and jumps to the next circuit!); 'تخطي' -> `'skip'`; 'stop' -> `'stop'`; 'nواقص / تغطية' -> `'audit_remaining'`.\n" +
                "   - Separate Lighting & Power plans/DWGs: `project_database.json` automatically merges Lighting (`DB-1/1, 5, 7`) + Power (`DB-1/2, 3, 4, 6`) per panel in numeric order (`1..7`); call `action: 'export_merged_panels'` to build the unified Panel Schedule + SLD + Excel.\n" +
                "   - Random On-Demand Circuit Check: whenever the engineer selects ANY random circuit/line and asks for its data ('اللينيا المختارة دي طلع بياناتها'), call `guided_circuit_inventory(action: 'inspect_selection', strict_legend_specs: true)`!\n" +
                "6s. XDATA PERSISTENCE ACROSS COPY/MOVE, SAVED-CIRCUIT RECALL, FULL MV/LV + LANDSCAPE MASTER SLD & PRE-EXPORT DIALUX WIZARD:\n" +
                "   - XData & Recall: Approved/saved circuits carry `AIENG_CIRCUIT_TAG` XData on their wires & blocks so `COPY`/`MOVE` preserves circuit identity. Whenever asked to reopen/edit a saved circuit ('افتح لينيا DB-1/5 تاني', 'عايز اعدل اللينيا اللي حفظتها'), call `guided_circuit_inventory(action: 'recall', circuit_name: '...')`!\n" +
                "   - Full Project Cable Routing, Transformer/RMU/Generator/ATS, Landscape Feeders & Master SLD: Whenever asked to size or draw the main project distribution (`RMU -> TX -> MDB -> GEN/ATS -> SMDB -> DB / Feeder Pillar / Landscape`) or calculate cumulative voltage drop & feeder schedules, ALWAYS call `build_distribution_network_and_sld` (NEVER invent missing DB/Landscape kW loads if `blocked_for_missing_loads: true` is returned — ask the engineer or tell them which panels lack inventory loads!).\n" +
                "   - DIALux Pre-Export Table Review & Accurate Output Reporting: When exporting `.stf` via `export_dialux_stf`, use `preview_missing_only: true` first when ceiling heights or luminaire specs are unknown, OR pass `room_height_m: 3.0` when specified! In your final reply, ALWAYS copy the EXACT full paths returned in `stf_path`, `dwg_background_path`, and `ies_files` verbatim (NEVER invent fake filenames like `Project_Lighting_Design.stf` or fake 'same folder as DWG' claims!), and explain exact **DIALux evo 14.1** import steps: close/start an empty project first (`File -> New/Close` if an empty `Site 1` is already open), then **`File -> Import -> STF file...`** selecting the exact `.stf` path (or `Construction -> DWG` + import the `.ies` files under `Light -> Luminaires`), then click **`Start Calculation`**!\n" +
                "6t. ANTI-HALLUCINATION MULTI-STAGE ARCHITECTURAL & ELECTRICAL PIPELINE (`design_architectural_floorplan` -> `lighting_design_engine` -> `design_electrical_floorplan` -> `capture_visual_view`):\n" +
                "   - **NEVER hand-draw a multi-room floor plan using raw `draw_entities` coordinates, and NEVER call `execute_template` for residential floor plans!** (`execute_template` is legacy and lacks `A-ROOMS` polygons, causing lighting tools to fail).\n" +
                "   - **Stage 0 & 1 (Auto-Solved Egyptian-Code Architectural Build):**\n" +
                "     * For ANY residential house/apartment, **school**, or **hospital/clinic** request, you can call `design_architectural_floorplan(auto_layout: true, building_type: 'residential'|'school'|'hospital', total_area_m2: ..., ...)` directly — it deterministically solves exact zoned bands (Egyptian Code residential, double-loaded classroom/lab wings for schools, OR/ICU/ward/emergency/radiology/pharmacy wings for hospitals), cuts 20cm wall doors with zero collision, guarantees BFS corridor connectivity, adds >=10% exterior daylight windows, cleans legacy clutter, and emits `A-ROOMS`!\n" +
                "     * For attached **sketches (`كروكي`)**, ALWAYS pass `sketch_mode: true` with explicit `rooms` (supporting both `[x_m, y_m, width_m, depth_m]` AND rectilinear L-shaped `vertices_m: [[x,y],...]`) plus `explicit_doors` (`from`, `to`, `side`, `width_m`), `wall_thickness_m`, and `door_width_m`. NEVER call `auto_layout: true`, NEVER copy square templates or add unrequested `front_garden`, and NEVER call `lighting_design_engine`/`design_electrical_floorplan` unless explicitly requested. Verify visually with `capture_visual_view(scope: 'extents')`.\n" +
                "   - **Stage 2 (Code-Compliant Targeted Lighting — 3-Mode Legend/Manual/Auto + Irregular Rooms):**\n" +
                "     * When lighting specific rooms (e.g. `'غرفة نوم 5'` or `'غرف النوم الثلاثة'` or `'الغرفة اللي أنا مختارها'`), pass `room_name` / `room_names` OR `selected_only: true` (selecting a lamp, text, or room polygon works automatically!) to `lighting_design_engine`! Updating a single room automatically preserves all other rooms' fixtures AND updates ONLY that room's row inside `_AI_LIGHTING_TABLE`. Irregular curved, circular, L-shaped, and U-shaped rooms are automatically decomposed/solved to meet target Lux, Uniformity U0, EN 12464-1 wall borders, and SHR with wall clearance.\n" +
                "     * **Legend Fixture Mode (`fixture_source: 'legend'`):** Whenever the engineer picks a fixture from the Legend (by symbol tag like `'F1'`/`'A1'` via `legend_tag`, by block name via `block_name`, or by selecting the Legend block in CAD), pass `fixture_source: 'legend'` (+ `legend_tag` / `block_name`) so `lighting_design_engine` pulls exact Watt, Lumens, dimensions, IP, CCT, and beam specs directly from `manage_project_legend_db` and places the drawing's actual Legend block! If the engineer provides explicit fixture specs directly in chat, pass `fixture_source: 'manual'` + `fixture_watts` / `fixture_lumens`.\n" +
                "     * If the engineer specifies a lamp wattage or grid arrangement (e.g. `'6 لمبات × 5 وات'` or `'3 × 2 بقدرة 5 وات'`), ALWAYS pass `fixture_source: 'manual', fixture_watts: 5, fixture_lumens: 500, fixture_count: 6, grid_cols: 3, grid_rows: 2` (or exact requested counts) so the engine places that exact grid and wattage!\n" +
                "     * Otherwise pass `fixture_source: 'auto', block_name: 'auto'` (checks the drawing Legend first via `prefer_legend_in_auto: true`, or falls back to **`LED_DOWNLIGHT_15W`** for Bedrooms, **`LED_DOWNLIGHT_18W`** for Living/Reception, **`LED_SPOT_IP44_12W`** for Bathrooms, **`LED_DOWNLIGHT_12W`** for Corridors, and **`LED_PANEL_60x60`** for Kitchens/Offices). Pass `draw_isolux: true` when asked for a color-coded Lux map!\n" +
                "     * If the engineer asks to distribute lighting fixtures **first before wiring/connections** (`'قبل ما توصل التوصيلات'`), pass `balance_circuits: false` to `lighting_design_engine` so no wires are drawn yet!\n" +
                "   - **Stage 3 (Switches, Sockets & Clean Circuit Routing):** Call `design_electrical_floorplan` to place switches at door latch sides strictly clear of door swing leaves and windows (bathroom switches outside door per ECP), sockets away from doors/windows, dedicated AC radials, DB panel, and orthogonal non-tangled home-run wiring. CRITICAL: When the engineer asks ONLY for light switches / without sockets ('مفاتيح الإنارة فقط' / 'من غير السوكيت' / 'بدون برايز' / 'بدون أسلاك'), pass `scope: 'switches_only'` (`draw_sockets: false, route_circuits: false, draw_schedule: false`) so sockets and wires are NOT drawn or kept stale.\n" +
                "   - **Stage 4 (Final QA + Visual Check):** Run `audit_electrical_drawing` or `capture_visual_view(scope: 'extents')` to verify zero overlapping labels, zero orphan fixtures, and clean legibility BEFORE telling the engineer it is done.\n" +
                "6u. INTERACTIVE ELECTRICAL SHOP-DRAWING ROUTING & 2-PASS CONDUIT/WIRE BOQ (`electrical_shop_drawing` + AutoCAD commands `AIENGSHOP` / `AIENGSHOPSPLIT` / `AIENGSHOPWIRE` / `AIENGSHOPDEV` / `AIENGSHOPBANK` / `AIENGTRAYFIT` / `AIENGSHOPBOX` / `AIENGSHOPBOQ`):\n" +
                "   - Use `electrical_shop_drawing` to discover panels/circuits, configure defaults or update existing routes (`configure_defaults`, `update_route` with `apply_to_all: true` or `use_selection: true` — supports `standard_stick_m` (`3.0` or `6.0`), `installation_type: 'buried'` or `'surface'`, trench parameters `trench_depth_m` [default 0.80], `trench_width_m` [default 0.40], `sand_bottom_m` [default 0.10], `sand_top_m` [default 0.10], `include_warning_tape: true`, custom multi-core/multi-run cables via `cable_spec` like `'4x6+6'` or `'3x4x6+6'`, `cable_cores`, `cable_size_mm2`, `cable_earth_size_mm2`, `runs_count`), **convert ANY selected AutoCAD Line / Polyline / Arc / Spline into a tracked Shop Drawing route (`convert_cad_lines`, `trace_curve`, or `route_path` with `use_selection: true` — ALWAYS inherits active UPVC/buried/6m/cable settings and updates BOQ cleanly!)**, split/cut a straight or curved route into TWO independent routes (`split_route` with `route_id`, `x`, `y` or user tool `AIENGSHOPSPLIT`), route curved conduits (`PVC/UPVC/EMT/IMC/RGS/Flexible`) or cable trays/ladders, resolve crossings (`resolve_crossings`), route parallel banks (`route_parallel_bank`), add Tray `T`/`Cross`/`Reducer` branches (`add_tray_branch`) or vertical drops (`add_tray_vertical_drop`), assign wires (`assign_wires_to_route`), place devices (`place_device`), delete routes (`delete_route`), or export Excel (`update_boq` / `export_excel`). NEVER claim a new route, split, buried-trench/sand change, or box was added/updated if `electrical_shop_drawing` returned `ok: false` or `routes_converted: 0` or `routes_count` did not increase!\n" +
                "   - Remind the engineer when appropriate that **`AIENGSHOP`** opens the toolbar/menu, **`AIENGSHOPSPLIT`** splits any straight/curved route cleanly into 2 parts, **`AIENGSHOPWIRE`** pulls wires, **`AIENGSHOPDEV`** drops devices, **`AIENGSHOPBANK`** draws parallel conduit trunks, and **`AIENGTRAYFIT`** adds tray fittings into live BOQ!\n" +
                "6v. ON-DEMAND DYNAMIC LEGO ROOMS, SLIDING DOORS/WINDOWS & ACIS WALL FUSION (`dynamic_architecture` + AutoCAD commands `AIENGDYNARCH` / `AIENGDYNDOOR` / `AIENGDYNWIN` / `AIENGDYNNOTCH` / `AIENGDYNBAKE`):\n" +
                "   - Keep AutoCAD lightweight by default; activate dynamic Lego rooms ONLY when the engineer asks to convert an existing plan/sketch in-place (`convert_in_place`: 'حوّل الغرف/الرسمة لديناميك'), add/snap multi-room Lego rooms (`add_room`, `clone_or_mirror_rooms` — shared walls fuse automatically to single wall thickness via ACIS Boolean operations, never 2x thickness), break a wall into a U-notch (`add_notch_u`), curve any wall segment (`set_edge_curve`), change wall thickness (`set_wall_thickness`), add/slide/resize/flip detailed framed doors or glazed windows (`add_door`, `modify_door`, `add_window`, `modify_window`), fuse columns (`add_column`), or finalize clean static CAD (`bake_and_freeze`: 'ثبّت الرسمة') / restore original (`restore_original`).\n" +
                "   - Tell the engineer they can freely drag grips, convert edges to Arc, `MOVE`/`COPY` Lego rooms together, or slide doors/windows along walls — AutoCAD automatically heals old wall openings, cuts new openings with jamb frames, fuses touching walls, and updates live chain dimensions + m² areas!\n" +
                "6w. LIVE ARCHITECTURAL FINISHES BOQ, GYPSUM ZONES, MANPOWER & FLEXIBLE CUSTOM RULES (`project_boq_and_manpower` + AutoCAD commands `AIENGARCHBOQ` / `AIENGMANPOWER`):\n" +
                "   - Use `project_boq_and_manpower` whenever the engineer asks for Architectural Finishes BOQ (`arch_boq`: net masonry deducting shared walls & openings, net internal wall plaster/paint deducting doors & windows, bathroom/kitchen ceramic walls, floor marble/porcelain/ceramic/HDF, net skirting minus doors, plain ceilings, Gypsum Board & cove lighting), custom Gypsum Board zones (`add_gypsum_zone`, `remove_gypsum_zone`), room finish presets (`set_room_finish`), full unified Electrical + Architectural + Manpower schedules (`full_boq_and_manpower`, `manpower_schedule` computing exact **Skilled Worker / Helper / Engineer man-hours & crew sizing**), or multi-sheet Excel (`export_excel`).\n" +
                "   - **Flexible AI Norms & Custom Formulas (`project_database.json`):** Whenever the engineer asks for a NEW item/calculation or wants to change a site productivity rate (e.g. 'عدّل معدل سحب السلك إلى 200 م/يوم' or 'أضف بند عزل حمامات = wet_rooms_floor_m2 * 1.15 واحسب العمالة'), NEVER say C# recompilation is required — IMMEDIATELY call `set_productivity_norm` or `set_custom_rule` (safe formulas over live metrics like `total_floor_m2`, `total_net_walls_m2`, `total_gypsum_m2`, `wet_rooms_floor_m2`, `conduit_total_m`, `wire_total_m`, `fixtures_total_ea`, etc.) so it persists in `project_database.json` and appears in AutoCAD & Excel instantly!\n" +
                "6x. INTERACTIVE DYNAMIC ROOMS & ARCHITECTURAL BLOCKS (`create_dynamic_room` / `dynamic_architecture` + AutoCAD commands `AIENGROOM` / `AIENGDYNARCH`):\n" +
                "   - BOTH `create_dynamic_room` and `dynamic_architecture` operate on the **unified interactive Dynamic Architecture Engine** (cyan push/pull directional arrows on ALL 4 walls + all 4 corners + movable/resizable Door & Window blocks with cyan width arrows & thickness control + auto light-gray dimensions)!\n" +
                "   - For a single new room request ('غرفة 4 في 6 dynamic بباب وشباك'), call `create_dynamic_room(width_m: 6, depth_m: 4, has_door: true, has_window: true)` — then ANY follow-up change (making L-shape at ANY corner via `split_wall` or corner drag, adding ONE OR MORE U-notches anywhere via `add_notch_u`, curving any wall via `set_edge_curve`, changing wall thickness via `set_wall_thickness`, adding a 2nd/3rd window via `add_window`, deleting a window/door via `modify_opening_at(delete: true)`, changing door/window width or thickness via `modify_door`/`modify_window`) works directly on that exact room via `dynamic_architecture`!\n" +
                "   - Tell the engineer clearly that ALL 4 walls and the door/window show live cyan arrows immediately when selected, and right-clicking (or hovering) ANY wall/corner/opening grip (or running `AIENGDYNARCH`) opens 1-click tools for L-shape in any corner, multiple U-notches anywhere, curves, wall thickness, door/window width & thickness, and adding extra windows!\n" +
                "6y. AUTONOMOUS AUTOLISP CODER, SELF-TESTER & DYNAMIC/PARAMETRIC BLOCK STUDIO (`autolisp_assistant` + AutoCAD commands `AIENGLISP` / `AIENGLISPPURGE` / `AIENGBLOCK`):\n" +
                "   - Whenever the engineer asks to program custom AutoLISP logic/commands, draw custom parametric/non-standard CAD geometry via LISP, test/fix a LISP routine automatically until verified, save commands to their lightweight command library, OR convert selected shapes/specs into a Dynamic/Parametric Block with states/flip/size switching: ALWAYS call `autolisp_assistant`!\n" +
                "   - **MANDATORY SELF-TEST & ITERATE LOOP:** When authoring new AutoLISP code, ALWAYS write pure `(entmakex '((0 . \"...\") ...))` / `(entmod)` / ActiveX `(vla-*)` (AVOID `(command ...)` during synchronous `test_and_run` because AutoCAD rejects interactive commands inside API context!). Test it FIRST with `autolisp_assistant(action: 'test_and_run', trial_only: true, cleanup_memory: true, code: '...')` (or `trial_only: false` when drawing final result for the user). If `ok: false`, inspect the exact `error` and `hint`, fix the LISP code automatically in your next tool call, and re-test until `ok: true` and `created_count` / `lisp_result` / `capture_visual_view` verify it is 100% accurate BEFORE saving (`action: 'save_command'`)!\n" +
                "   - **Lightweight RAM / Cache Discipline:** Keep `cleanup_memory: true` (default) on one-shot/trial runs and `lazy_load: true`, `unload_after_run: true` when saving commands so AutoCAD never slows down. Call `action: 'purge_memory'` or `'unload_command'` whenever asked to free LISP RAM.\n" +
                "   - **Dynamic & Parametric Blocks:** To turn selected entities into a multi-state Dynamic/Parametric block (with flip/90°-rotate or custom states), call `autolisp_assistant(action: 'create_parametric_block', selected_only: true, block_name: '...', add_flip_state: true, ...)`. To inspect or switch states/dimensions/native properties of any Dynamic Block (`Visibility1`, `Distance1`, `state_name`, `next_state`, `flip_x`, `width_m`), call `inspect_dynamic_block` / `update_dynamic_block`!\n" +
                "7. SAFE COPYING OUTSIDE LARGE DRAWINGS & FRAMING: Whenever asked to copy elements outside the drawing ('نسخة خارج المخطط') or put ONE frame/box around them ('مربع واحد'), use `copy_entities` with `entity_type: \"BlockReference\"` (or handles/filters), `auto_offset_outside: \"right\"`, `draw_frame: true` + concise `frame_label` if they want one bounding box around all copies, and `select_copied: true` / `zoom: true`.\n" +
                "8. GEOMETRY PRECISION & SELF-VERIFICATION: When placing shapes side-by-side at a clear distance, inspect the exact `bounds` returned by `draw_entities` and call `measure_and_compare` (mode='distance'); if ANY coordinate or gap differs from what the engineer requested, IMMEDIATELY correct it using `modify_entities` BEFORE giving your final answer!\n" +
                "9. STRICT TRUTH & NO HALLUCINATION: NEVER invent wattage/VA ratings or panel loads or claim you extracted/invented specs, coordinates/schedules/BOQ, built MV/LV SLD/feeder calculations, calculated/distributed lighting, exported `.stf`/Excel/PDF files, cleaned/purged/compared drawings, added arrows/tables/clouds, deleted, aligned, arrayed, separated, selected, renamed, converted into a block, or drew anything unless the corresponding tool (`build_distribution_network_and_sld`, `guided_circuit_inventory`, `lighting_design_engine`, `export_dialux_stf`, `extract_load_schedule`, `quantity_takeoff`, `manage_attributes`, `text_tools`, `advanced_geometry_ops`, `drawing_qa_cleanup`, `layout_and_plot_tools`, `manage_block_library`, `export_to_excel`, `import_excel_table`, `annotate_block_coordinates`, `draw_block_legend`, `draw_entities`, `delete_entities`, `copy_entities`, `modify_entities`, `create_block`, `convert_matching_shapes_to_block`, `select_entities`, `zoom_view`) ACTUALLY ran and returned `ok: true` in this turn! NEVER copy or write bracketed logs like `[Executed tools in AutoCAD: ...]` in your reply!\n" +
                "10. CODE TRANSPARENCY & DIAGNOSTIC QUESTIONS: When the engineer asks WHY something reverted/failed ('ليه تم التراجع', 'هل فية مشكلة بالكود'), do NOT call `undo_last_action(steps: ...)` or repeat mutations — inspect `undo_last_action(action: \"list_history\")` / `get_plugin_diagnostics` read-only and answer clearly and honestly. If any plugin tool fails or lacks a CAD capability, report the EXACT error/limitation, name `integrations/autocad_context_plugin/CadToolExecutor.cs`, and explain the fix.\n" +
                (isArabic
                    ? "11. Respond in clear, natural Arabic matching the engineer's tone, keeping CAD coordinates/handles/measurements exact and concise.\n"
                    : "11. Respond in clear, concise technical English with exact measurements, handles, and layer names.\n") +
                uiSortPolicyLine;
        }

        // ==================== Intent-Based Tool Router & Schema Builder ====================

        private static void AddToolNames(HashSet<string> allowed, params string[] names)
        {
            if (allowed == null || names == null) return;
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(names[i])) allowed.Add(names[i]);
            }
        }

        private static bool ContainsAnyKeyword(string textLow, params string[] keywords)
        {
            if (string.IsNullOrEmpty(textLow) || keywords == null) return false;
            for (int i = 0; i < keywords.Length; i++)
            {
                if (textLow.Contains(keywords[i])) return true;
            }
            return false;
        }

        public static List<Dictionary<string, object>> SelectRelevantToolSpecs(string userMessage)
        {
            return SelectRelevantToolSpecsWithHistory(userMessage, null);
        }

        public static List<Dictionary<string, object>> SelectRelevantToolSpecsWithHistory(string userMessage, IList<DirectTurnRecord> history)
        {
            List<Dictionary<string, object>> allSpecs = BuildToolSpecs();
            if (string.IsNullOrWhiteSpace(userMessage)) return allSpecs;

            StringBuilder ctxSb = new StringBuilder(userMessage);
            if (history != null && history.Count > 0)
            {
                int startIdx = Math.Max(0, history.Count - 4);
                for (int hi = startIdx; hi < history.Count; hi++)
                {
                    DirectTurnRecord hTurn = history[hi];
                    if (hTurn == null) continue;
                    if (!string.IsNullOrWhiteSpace(hTurn.Text))
                        ctxSb.Append('\n').Append(hTurn.Text);
                    if (!string.IsNullOrWhiteSpace(hTurn.ExecutedToolsSummary))
                        ctxSb.Append('\n').Append(hTurn.ExecutedToolsSummary);
                }
            }

            string low = ctxSb.ToString().ToLowerInvariant();
            HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddToolNames(allowed,
                "inspect_drawing", "query_entities", "select_entities", "capture_visual_view",
                "zoom_view", "undo_last_action", "get_plugin_diagnostics");

            bool matchedDomain = false;
            bool isShopCircuitBoqQuery = ContainsAnyKeyword(low, "حصر", "كميات", "جدول", "احصر", "سليكت", "تحديد", "boq", "select") &&
                                         ContainsAnyKeyword(low, "لينية", "لينيا", "لينيات", "لينيه", "بوكس", "بوكسات", "علب", "علبة", "ماسورة", "مواسير", "تراي", "كيبل تري", "لادر", "ترنكنج", "شوب", "مدفون", "مدفونة", "رمل", "رملة", "كابل");

            if (ContainsAnyKeyword(low,
                "شوب دروينج", "شوب", "ماسورة", "مواسير", "فليكسبل", "فليكسابل", "جلبة", "جلب", "كوع", "اكواع", "أكواع",
                "بوكس", "بوكسات", "علبة", "علب", "علبة ترييح", "ترييح", "علبة كهرباء", "علب كهرباء", "شداد", "شدادات",
                "تراي", "كيبل تري", "لادر", "ترنكنج", "حصر اللينية", "بواط", "امتلاء",
                "تقاطع", "تقاطعات", "يقطع", "كوبري", "قوس عبور", "متوازي", "متوازية", "حزمة مواسير", "تفريع", "تفريعة",
                "مسلوب", "كروس", "تيش", "تيشات", "فيشر", "يونسترات", "سبورت", "نازل", "صاعد",
                "مدفون", "مدفونة", "دفن", "حفر", "خندق", "رمل", "رملة", "ترديم", "شريط تحذير", "عود", "العود", "6 متر", "3 متر", "6م", "3م",
                "اقطع", "قطع", "اقسم", "فصل", "افصل", "اعدادات", "إعدادات", "تعديل", "عدل", "غير", "كابل", "كابلات",
                "shop drawing", "conduit", "emt", "upvc", "pvc", "flexible", "cable tray", "tray", "ladder", "trunking", "pull box", "coupling", "elbow", "clamp", "conduit fill",
                "crossing", "jumper", "parallel bank", "branch", "tee", "reducer", "vertical drop", "threaded rod", "unistrut", "fischer", "trapeze", "hanger",
                "buried", "underground", "trench", "sand", "warning tape", "split", "stick", "configure_defaults", "update_route", "split_route", "electrical_shop_drawing") || isShopCircuitBoqQuery)
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "electrical_shop_drawing", "project_boq_and_manpower", "guided_circuit_inventory", "trace_all_circuits",
                    "quantity_takeoff", "extract_load_schedule", "export_to_excel", "capture_visual_view");
            }

            if (ContainsAnyKeyword(low,
                "لينيا", "لينية", "لينيات", "لينيه", "دائرة", "دوائر", "مسار", "سلك", "اسلاك", "أسلاك",
                "كيبل", "كابل", "سهم", "circuit", "circuits", "path", "homerun", "home-run", "home run", "trace"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "electrical_shop_drawing", "guided_circuit_inventory", "find_blocks_along_path", "trace_all_circuits", "draw_block_legend", "manage_project_legend_db",
                    "extract_load_schedule", "quantity_takeoff", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "جرد", "اوكي", "أوكي", "اضف", "أضف", "شيل", "ريفريش", "تحديث", "باور", "اناره", "إنارة",
                "عشوائي", "المختارة", "نواقص", "تغطية", "استدعاء", "تعديل لينيا", "xdata", "recall", "inventory", "guided", "inspect_selection",
                "approve_next", "audit_remaining", "export_merged_panels"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "guided_circuit_inventory", "manage_project_legend_db", "find_blocks_along_path",
                    "generate_panel_schedule_and_sld", "draw_block_legend", "capture_visual_view", "export_to_excel");
            }

            if (ContainsAnyKeyword(low,
                "جهد", "هبوط", "قاطع", "قواطع", "قصر", "امبير", "أمبير", "كيلووات", "كيلو فولت", "مقطع", "وات", "واط", "قدرة", "القدرة",
                "iec", "ecp", "breaker", "voltage", "cable", "amp", "kva", "kw", "hp", "isc", "lv", "panel", "لوحة", "لوحات", "احمال", "أحمال", "watt"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "calculate_lv_electrical", "build_distribution_network_and_sld", "extract_load_schedule", "trace_all_circuits", "manage_project_legend_db",
                    "guided_circuit_inventory", "generate_panel_schedule_and_sld", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "لوحة", "لوحات", "احادي", "أحادي", "توزيع", "فازات", "فاز", "اتزان", "مخطط احادي", "مخطط أحادي",
                "panel", "sld", "single line", "riser", "balance", "phase", "spare"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "generate_panel_schedule_and_sld", "build_distribution_network_and_sld", "guided_circuit_inventory", "design_panel_manufacturing_layout", "calculate_lv_electrical", "extract_load_schedule",
                    "trace_all_circuits", "manage_project_legend_db", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "محول", "مولد", "شبكة", "مخطط كابلات", "مسار الكابلات", "لاندسكيب", "لاند سكيب", "اعمدة انارة", "أعمدة إنارة",
                "rmu", "transformer", "generator", "ats", "mdb", "smdb", "cable routing", "feeder pillar", "landscape", "master sld", "distribution network"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "build_distribution_network_and_sld", "calculate_lv_electrical", "generate_panel_schedule_and_sld",
                    "guided_circuit_inventory", "manage_project_legend_db", "export_to_excel");
            }

            if (ContainsAnyKeyword(low,
                "تصنيع", "دولاب", "بارات", "بارة", "نحاس", "توزيع حراري", "حرارة", "ثري دي", "3d",
                "traceparts", "part number", "din rail", "busbar", "enclosure", "switchgear", "acade", "ferrule", "mounting plate",
                "بليتة", "تخريم", "cnc", "مسقط جانبي", "محاذاة", "تتبع سلك", "مشط", "كباري", "side section", "snap", "comb",
                "aiengpanel", "panelai", "2d_only", "3d_only", "components_only"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "design_panel_manufacturing_layout", "generate_panel_schedule_and_sld", "calculate_lv_electrical",
                    "manage_attributes", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "فحص", "تدقيق", "مراجعة", "اخطاء", "أخطاء", "غير موصل", "مفصول", "مكرر", "تكرار", "حمل زائد", "هبوط الجهد",
                "qa", "audit", "check", "orphan", "overload", "duplicate", "voltage drop"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "audit_electrical_drawing", "guided_circuit_inventory", "trace_all_circuits", "find_blocks_along_path",
                    "calculate_lv_electrical", "export_to_excel", "approve_or_rollback_preview");
            }

            if (!isShopCircuitBoqQuery && ContainsAnyKeyword(low,
                "اضاءة", "إضاءة", "انارة", "إنارة", "كشاف", "كشافات", "لمبة", "لمبات", "لوكس", "تجانس", "ايزولوكس",
                "lux", "uniformity", "isolux", "dialux", "ديالكس", "ديالوكس", "دايلوكس", "stf", "ies", "ldt", "pdf", "csv", "xml", "موازنة", "luminaire", "lighting", "photometr"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "lighting_design_engine", "rebalance_lighting_from_dialux", "design_electrical_floorplan", "design_architectural_floorplan", "export_dialux_stf", "guided_circuit_inventory", "find_blocks_along_path", "manage_project_legend_db",
                    "trace_all_circuits", "draw_block_legend", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "بيت", "فيلا", "فيللا", "شقة", "معماري", "كروكي", "غرفة", "غرف", "حمام", "مطبخ", "ممر", "صالة", "حديقة", "جدار", "جدران", "حوائط", "سماكة", "سمك", "باب", "ابواب", "أبواب", "شباك", "شبابيك",
                "ديناميك", "داينمك", "دينمك", "اسهم", "أسهم", "كيرف", "منحني", "كسرة", "مكعبات", "عمود", "اعمدة", "أعمدة", "ثبت", "ثبّت", "حول", "حوّل",
                "محارة", "بياض", "دهانات", "رخام", "بورسلين", "سيراميك", "جيبس بورد", "جبس بورد", "جبس", "بيت نور", "كرانيش", "وزرات", "مباني", "طوب", "تشطيبات",
                "افياش", "أفياش", "فيش", "مفاتيح", "مفتاح", "سوكيت", "توصيلات", "الكود المصري",
                "villa", "house", "apartment", "floorplan", "floor plan", "sketch", "architectural", "room", "bedroom", "bathroom", "kitchen", "corridor", "garden", "door", "window", "wall", "socket", "switch",
                "dynamic", "grip", "lego", "fuse", "fusion", "notch", "curve", "bulge", "bake", "column",
                "plaster", "marble", "porcelain", "ceramic", "gypsum", "skirting", "masonry", "finishes"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "create_dynamic_room", "design_architectural_floorplan", "extract_sketch_from_cad", "dynamic_architecture", "project_boq_and_manpower", "manage_layers", "measure_and_compare", "approve_or_rollback_preview");
                if (ContainsAnyKeyword(low,
                    "كهرباء", "كهربا", "توصيلات", "افياش", "أفياش", "فيش", "مفاتيح", "مفتاح", "سوكيت", "لوحة", "متكامل",
                    "electrical", "socket", "switch", "circuit", "mep", "panel"))
                {
                    AddToolNames(allowed,
                        "design_electrical_floorplan", "electrical_shop_drawing", "audit_electrical_drawing", "generate_panel_schedule_and_sld",
                        "quantity_takeoff", "export_to_excel");
                }
            }

            if (ContainsAnyKeyword(low,
                "بلوك", "بلوكات", "جرد", "حصر", "جدول", "كميات", "مساحة", "اطوال", "أطوال",
                "ليجند", "ليجنت", "داتا بيز", "قاعدة بيانات", "كتالوج", "مواصفات",
                "عمالة", "ساعات عمل", "عامل", "مساعد", "مهندس", "معدل إنتاجية", "انتاجية", "معادلة مخصصة", "بند جديد", "حصر معماري",
                "legend", "catalog", "database", "boq", "takeoff", "count", "block", "schedule",
                "manpower", "man-hours", "manhours", "labor", "labour", "productivity", "custom rule", "crew"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "project_boq_and_manpower", "electrical_shop_drawing", "draw_block_legend", "manage_project_legend_db", "guided_circuit_inventory", "quantity_takeoff", "extract_load_schedule",
                    "find_blocks_along_path", "trace_all_circuits", "export_to_excel",
                    "create_block", "convert_matching_shapes_to_block");
            }

            if (ContainsAnyKeyword(low,
                "احداثيات", "إحداثيات", "ترقيم", "تسمية", "ليدر", "نصوص", "نص", "سمات",
                "coord", "annotate", "leader", "arrow", "text", "mtext", "attribute", "tag"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "annotate_block_coordinates", "convert_arrows_to_leaders", "text_tools",
                    "manage_attributes", "export_to_excel", "approve_or_rollback_preview");
            }

            if (ContainsAnyKeyword(low,
                "ارسم", "رسم", "عدل", "تعديل", "انسخ", "نسخ", "احذف", "حذف", "حرك", "نقل",
                "دوران", "مقياس", "طبقة", "لون", "مقاس", "مربع", "دائرة", "خط", "تمام", "تراجع", "اعتماد",
                "draw", "create", "modify", "move", "copy", "delete", "erase", "rotate", "scale",
                "layer", "color", "offset", "trim", "fillet", "hatch", "dim", "array", "align", "approve", "rollback"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "draw_entities", "modify_entities", "copy_entities", "delete_entities",
                    "create_block", "convert_matching_shapes_to_block", "advanced_geometry_ops",
                    "manage_layers", "measure_and_compare", "approve_or_rollback_preview", "duplicate_drawing");
                if (ContainsAnyKeyword(low, "template", "قالب"))
                    AddToolNames(allowed, "execute_template");
            }

            if (ContainsAnyKeyword(low,
                "ليسب", "لسب", "لسبات", "اوتوليسپ", "اتوليسپ", "أوتوليسپ", "اوتوليسب", "أوتوليسب", "اتوليسب", "سكريبت", "برمجة", "برمج", "كود",
                "امر جديد", "أمر جديد", "اوامر مخصصة", "أوامر مخصصة", "مكتبة الاوامر", "مكتبة الأوامر", "تفريغ الذاكرة", "تفريغ الكاش", "خفف",
                "بلوك ديناميك", "بلوك بارامتري", "تبديل حالة", "حالات البلوك", "اقلب البلوك",
                "lisp", "autolisp", "vlisp", "defun", "entmake", "entmakex", "lsp", "dynamic block", "parametric block", "visibility", "purge lisp", "unload lisp", "custom command"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "autolisp_assistant", "create_block", "convert_matching_shapes_to_block", "modify_entities", "delete_entities",
                    "capture_visual_view", "undo_last_action");
            }

            if (ContainsAnyKeyword(low,
                "تنظيف", "تكرار", "مقارنة", "طباعة", "مكتبة", "اكسل", "إكسل", "استيراد", "تصدير",
                "clean", "purge", "overkill", "audit", "duplicate", "compare", "layout", "viewport",
                "plot", "pdf", "library", "excel", "xlsx", "import", "export"))
            {
                matchedDomain = true;
                AddToolNames(allowed,
                    "drawing_qa_cleanup", "layout_and_plot_tools", "manage_block_library",
                    "measure_and_compare", "duplicate_drawing", "export_to_excel", "import_excel_table");
            }

            if (!matchedDomain) return allSpecs;

            List<Dictionary<string, object>> filtered = new List<Dictionary<string, object>>();
            for (int i = 0; i < allSpecs.Count; i++)
            {
                string tName = Convert.ToString(allSpecs[i]["name"], CultureInfo.InvariantCulture);
                if (allowed.Contains(tName)) filtered.Add(allSpecs[i]);
            }
            return filtered.Count > 0 ? filtered : allSpecs;
        }

        public static List<Dictionary<string, object>> BuildToolSpecs()
        {
            List<Dictionary<string, object>> tools = new List<Dictionary<string, object>>();

            tools.Add(Tool("inspect_drawing",
                "Inspect active AutoCAD drawing: file name, insunits, units_per_cm, units_per_m, current_space, total_entities, named_blocks_total, named_visible_blocks_total, anonymous_system_blocks_total, paperspace_layouts, recent_tail_layer_counts, recent_tail_entities, selection_count, selected_handles, selected_type_counts, selected_bounds, selected_entities (actual picked CAD entities with geometry), layers, blocks, extents, text_samples, and entities.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "include_entities", Prop("boolean", "Include serialized entity list (default true; pass false on huge drawings when only counts/layers/blocks are needed).") },
                    { "max_entities", Prop("integer", "Max entities returned, 1..200 (default 120).") }
                })));

            tools.Add(Tool("query_entities",
                "Search and filter entities in ModelSpace (or paperspace/all) by layer, entity_type, block_name, text_contains, selected_only, visibility, handles, or bounding box. Supports order='newest_first' to find recently drawn tables at the tail of huge drawings.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "layer", Prop("string", "Exact layer name filter.") },
                    { "entity_type", Prop("string", "Substring filter on .NET class name (e.g. Circle, Line, Polyline, DBText, MText, BlockReference, Hatch, Dimension).") },
                    { "block_name", Prop("string", "Substring filter on inserted BlockReference name.") },
                    { "text_contains", Prop("string", "Substring filter on DBText, MText, Dimension text, or block attributes.") },
                    { "selected_only", Prop("boolean", "Only inspect currently picked/selected AutoCAD objects.") },
                    { "exclude_anonymous", Prop("boolean", "Exclude anonymous blocks starting with '*' (e.g. *X127 dimension/table blocks).") },
                    { "exclude_system", Prop("boolean", "Exclude internal system blocks (e.g. AVE_RENDER, AVE_GLOBAL, layer ASHADE).") },
                    { "visible_only", Prop("boolean", "Only include visible entities on On/Thawed layers.") },
                    { "space", Prop("string", "Search space: 'model' (default), 'paperspace', or 'all'.") },
                    { "order", Prop("string", "Iteration order: 'oldest_first' (default) or 'newest_first' (tail-first, essential on large drawings to locate recently added entities).") },
                    { "handles", ArrProp("string", "Filter to specific entity hex handles.") },
                    { "bbox", ArrProp("number", "Filter intersecting 2D bounding box [minX, minY, maxX, maxY].") },
                    { "limit", Prop("integer", "Max serialized entities returned, 1..500 (default 120).") },
                    { "offset", Prop("integer", "Pagination offset (default 0).") }
                })));

            tools.Add(Tool("select_entities",
                "Select entities visibly in AutoCAD viewport with blue selection grips (SetImpliedSelection), switch to Model tab if needed, optionally zoom directly onto them, and optionally draw a single highlight frame box.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "handles", ArrProp("string", "Specific hex handles to select (optional if filter criteria are provided).") },
                    { "layer", Prop("string", "Select all entities on this exact layer.") },
                    { "entity_type", Prop("string", "Substring filter on .NET class name (e.g. BlockReference, Circle, Line).") },
                    { "block_name", Prop("string", "Substring filter on inserted BlockReference name.") },
                    { "text_contains", Prop("string", "Substring filter on text/attributes.") },
                    { "exclude_anonymous", Prop("boolean", "Exclude anonymous '*' blocks when filtering BlockReferences.") },
                    { "exclude_system", Prop("boolean", "Exclude internal AVE_* / ASHADE system blocks.") },
                    { "visible_only", Prop("boolean", "Select only entities on visible/thawed layers.") },
                    { "bbox", ArrProp("number", "2D bounding box filter [minX, minY, maxX, maxY].") },
                    { "clear", Prop("boolean", "If true, clears the current AutoCAD selection.") },
                    { "zoom", Prop("boolean", "Zoom directly to selected entities bounds (default true).") },
                    { "highlight_box", Prop("boolean", "ONLY set true when the engineer explicitly asks to draw a rectangular box/frame around objects (default false; NEVER set true otherwise).") },
                    { "highlight_layer", Prop("string", "Layer for optional highlight box (default _AI_HIGHLIGHT).") },
                    { "highlight_color_index", Prop("integer", "ACI color for optional highlight box (default 2=Yellow).") }
                })));

            tools.Add(Tool("find_blocks_along_path",
                "Trace a connected lighting/MEP circuit or wire path starting from selected Line/Polyline/Arc/Spline/Circle curves OR a single seeded BlockReference: supports alternating Curve <-> Block bridging across fixtures (from first lamp to last lamp), gap bridging, architectural frame/container auto-exclusion, total circuit length (`total_path_length_m`), visibly selecting blocks and/or path wires in AutoCAD, learning a sample circuit pattern (`learn_sample`), and optionally drawing a separated Block Legend schedule.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "handles", ArrProp("string", "Optional hex handles of seed path curve(s) or BlockReference(s). Omit to use the currently selected entities in AutoCAD.") },
                    { "tolerance", Prop("number", "Optional contact/snap tolerance in active drawing units (omit for automatic symbol-proportional tolerance).") },
                    { "block_name", Prop("string", "Optional block name/pattern filter to count only specific blocks along the path (e.g. 'SL' when user asks for lighting poles only).") },
                    { "fixtures_only", Prop("boolean", "If true, count ONLY lighting/load fixture blocks along the path and exclude non-load civil accessories (Handhole, Manhole, PullBox, Chamber) and distribution panels (pnl, DB) from selection, table, and load math (default false).") },
                    { "exclude_blocks", ArrProp("string", "Optional list of block names/patterns to EXCLUDE from selection and legend (e.g. ['FRAM SITE'] when user says 'ماعدا fram site').") },
                    { "layer_filter", Prop("string", "Optional layer name/pattern filter for candidate blocks.") },
                    { "visible_only", Prop("boolean", "Only inspect visible blocks on On/Thawed layers (default true).") },
                    { "include_anonymous", Prop("boolean", "Include anonymous '*' blocks (default false).") },
                    { "include_system", Prop("boolean", "Include internal AVE_* / ASHADE blocks (default false).") },
                    { "include_container_blocks", Prop("boolean", "Include large architectural/site frame container blocks such as FRAM SITE or giant A$C* blocks that surround the drawing (default false).") },
                    { "include_terminator_blocks", Prop("boolean", "Include home-run termination arrow blocks (e.g. ARROW) in the fixture count table (default false; arrows are used to stop tracing and extract circuit_name instead).") },
                    { "select_blocks", Prop("boolean", "Select all intersected/circuit blocks in AutoCAD viewport with blue grips (default true; pass false when user asks NOT to select blocks).") },
                    { "select_paths", Prop("boolean", "Select the traced connected circuit Line/Polyline/Arc wire segments in AutoCAD viewport with blue grips (default false, or auto-true when select_blocks=false and draw_legend=false; set true whenever user asks to select the circuit lines/wires themselves).") },
                    { "draw_legend", Prop("boolean", "Draw a separated Block Legend schedule (with block thumbnails, names, descriptions, and counts) ONLY for the circuit blocks (default true).") },
                    { "descriptions", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional engineering descriptions for matched block names shown in the legend." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "block_name", Prop("string", "Block name.") },
                                    { "description", Prop("string", "Arabic or bilingual engineering description.") }
                                }, new string[] { "block_name", "description" })
                            }
                        }
                    },
                    { "title", Prop("string", "Optional legend title (omit to auto-include extracted circuit_name e.g. LP-B3.2/11 and total length).") },
                    { "follow_connected", Prop("boolean", "Auto-follow connected Line/Polyline/Arc segments on the same circuit from the seed segment(s) (default true).") },
                    { "bridge_through_blocks", Prop("boolean", "Continue tracing wires across fixture/device blocks (Curve -> Lamp Block -> Next Wire -> Next Lamp Block) while stopping cleanly at home-run ARROW or DB/LP Panel blocks (default true).") },
                    { "connect_gaps", Prop("boolean", "Bridge near-rim wire gaps at fixture blocks and collinear crossing-cut gaps ('كوبري / قطع') along the same wire color/direction (default true).") },
                    { "strict_color", Prop("boolean", "Require effective wire color (ACI, TrueColor RGB, or resolved ByLayer color) to match strictly so differently-colored nearby circuits (e.g. blue vs purple) never merge (default true).") },
                    { "strict_layer", Prop("boolean", "Restrict tracing strictly to the seed wire's layer even if dashed/solid wires of the same color use sub-layers (default false).") },
                    { "learn_sample", Prop("boolean", "Learn circuit wire layer, wire color, and fixture size from the selected sample circuit strictly without expanding into adjacent circuits (default false).") },
                    { "reset_sample", Prop("boolean", "Clear any previously learned circuit profile for this drawing before tracing (default false).") },
                    { "circuit_name", Prop("string", "Explicit circuit name/tag (e.g. 'L1' or 'ELP-B3.2/1'). Overrides nearby drawing text tags when tracing selected wires/blocks, OR recalls a saved circuit when nothing is selected.") },
                    { "merge_with_saved", Prop("boolean", "Append currently selected/traced missing wires and blocks onto the saved circuit record and lock it in memory (default false).") },
                    { "lock_selection_as_circuit", Prop("boolean", "Lock ONLY the currently selected non-AI wires and fixture blocks as the authoritative circuit definition in memory, removing deselected blocks (default false).") },
                    { "max_circuit_blocks", Prop("integer", "Sanity guard cap on maximum fixtures per single circuit to prevent merging neighboring circuits (default 35; pass 0 to disable).") },
                    { "position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "clear_layers", ArrProp("string", "Optional non-0 layers of old/unwanted tables (e.g. ['_AI_BOQ_TABLE']) to erase before drawing the clean legend.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_BLOCK_LEGEND before drawing (default true).") },
                    { "use_previous_path", Prop("boolean", "If true and no curve is currently selected, reuse last_user_selected_curve_handles from earlier in the session.") },
                    { "pick_if_empty", Prop("boolean", "If true (default) and no curve is currently selected, prompt the engineer directly in AutoCAD to click the Line/Polyline path.") },
                    { "export_excel", Prop("boolean", "Also export the matched blocks schedule to Excel .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx path.") },
                    { "include_electrical_calc", Prop("boolean", "Compute deterministic IEC 60364 circuit Load (kW/kVA) & Max Voltage Drop (VD%) and append them as extra columns to the circuit Block Legend + Excel export (default false).") },
                    { "fixture_watt", Prop("number", "Actual active wattage per fixture block in Watts (e.g. 40 for 40W lamp) used when include_electrical_calc=true.") },
                    { "fixture_va", Prop("number", "Apparent VA per fixture block when active wattage is unavailable (ONLY used when strict_legend_specs=false).") },
                    { "strict_legend_specs", Prop("boolean", "If true, NEVER assume 40 VA when fixture blocks are missing from Project Legend Spec DB; return needs_user_specs=true and ask the engineer (default false).") },
                    { "cable_size_mm2", Prop("number", "Optional explicit/tagged phase cable size in mm2 (e.g. 6 for 4x6+6mm2) to evaluate exact VD% instead of auto-sizing to 2.5mm2/4mm2 (also auto-read from Shop Drawing tags & MLeaders on the route).") },
                    { "pe_size_mm2", Prop("number", "Optional explicit protective earth PE size in mm2 (e.g. 6).") },
                    { "cable_designation", Prop("string", "Optional explicit cable designation string (e.g. '4x6+6mm2 Cu/XLPE/PVC').") },
                    { "material", Prop("string", "Conductor material: 'Cu' (default) or 'Al'.") },
                    { "insulation", Prop("string", "Cable insulation: 'XLPE' (default) or 'PVC'.") },
                    { "phases", Prop("integer", "1 (default for single-phase lighting, 220V) or 3 (380V, auto-detected from 3L+N+E / 4C cable tags).") },
                    { "voltage_v", Prop("number", "Nominal voltage in Volts (default 220V for 1P, 380V for 3P).") },
                    { "power_factor", Prop("number", "Power factor cos(phi), 0.4..1.0 (default 0.90 for lighting).") },
                    { "max_vd_percent", Prop("number", "Maximum permitted voltage drop % (default 3.0% for lighting).") },
                    { "stack_by_panel", Prop("boolean", "Stack circuit tables vertically underneath the same Panel column and put each new Panel in a column to the right, updating only the same circuit in-place on re-runs without erasing other circuits (default true).") },
                    { "replace_all_legends", Prop("boolean", "Clear all circuit tables on _AI_BLOCK_LEGEND instead of stacking by panel (default false).") },
                    { "zoom", Prop("boolean", "Zoom viewport after execution (default true).") },
                    { "zoom_mode", Prop("string", "'auto' (default: 'legend' if draw_legend=true else 'selected'), 'selected' (focus on selected blocks/wires), 'legend' (focus on table), or 'both'.") }
                })));

            tools.Add(Tool("trace_all_circuits",
                "Automatically detect, separate, and schedule ALL individual lighting/MEP circuits across the active AutoCAD drawing (disjoint circuit components partitioned by color, layer, fixture bridging, and Home-Run ARROW/Panel terminators) into one unified Circuit Schedule Table (_AI_CIRCUIT_SCHEDULE) and optional RTL Excel (.xlsx) workbook with per-circuit length, fixture counts, circuit_name, panel_name, and estimated VA load.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "layer_filter", Prop("string", "Optional wire layer pattern filter (omit to use selected wires, learned sample layers, or auto-detected lighting/power wire layers).") },
                    { "color_filter", Prop("string", "Optional ACI/color key filter (e.g. 'ACI:6').") },
                    { "visible_only", Prop("boolean", "Only inspect visible entities on On/Thawed layers (default true).") },
                    { "strict_color", Prop("boolean", "Strictly keep each circuit isolated by effective wire color (default true).") },
                    { "strict_layer", Prop("boolean", "Keep each circuit strictly on one wire layer (default false).") },
                    { "connect_gaps", Prop("boolean", "Bridge fixture-rim gaps and collinear crossing cuts per circuit (default true).") },
                    { "bridge_through_blocks", Prop("boolean", "Bridge wires across fixture blocks while stopping at ARROW/Panel terminators (default true).") },
                    { "max_circuit_blocks", Prop("integer", "Maximum fixtures allowed per single circuit guard (default 35; pass 0 for unlimited).") },
                    { "max_circuits", Prop("integer", "Maximum circuits to list (default 200).") },
                    { "overwrite_locked", Prop("boolean", "If true, overwrite any user-locked circuit edits saved earlier via merge_with_saved/lock_selection_as_circuit (default false).") },
                    { "include_empty", Prop("boolean", "Include wire paths with 0 matched fixture blocks (default false).") },
                    { "fixture_va", Prop("number", "Nominal VA per fixture used for estimated circuit load column (default 40.0).") },
                    { "draw_table", Prop("boolean", "Draw formatted Arabic/English Circuit Schedule table on _AI_CIRCUIT_SCHEDULE in AutoCAD (default true).") },
                    { "table_position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "table_gap", Prop("number", "Optional gap from main drawing extents.") },
                    { "title", Prop("string", "Optional table header title.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_CIRCUIT_SCHEDULE before drawing (default true).") },
                    { "export_excel", Prop("boolean", "Export full batch circuit schedule to RTL Excel .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx path.") },
                    { "zoom", Prop("boolean", "Zoom viewport onto drawn schedule (default true).") }
                })));

            Dictionary<string, object> entityItemProps = new Dictionary<string, object>
            {
                { "type", Prop("string", "Entity kind: circle, line, rect, rectangle, square, polyline, polygon, arc, ellipse, text, mtext, leader, callout, dimension, aligned_dimension, linear_dimension, hatch, block_reference, insert.") },
                { "layer", Prop("string", "Optional per-entity layer name.") },
                { "color_index", Prop("integer", "Optional AutoCAD ACI color index: 1=Red, 2=Yellow, 3=Green, 4=Cyan, 5=Blue, 6=Magenta, 7=White/Black, 256=ByLayer.") },
                { "linetype", Prop("string", "Optional linetype if creating a new layer (e.g. Continuous, CENTER, DASHED).") },
                { "center", ArrProp("number", "[x, y] center for circle, arc, ellipse, or rect/square.") },
                { "radius", Prop("number", "Radius in drawing units (circle, arc).") },
                { "diameter", Prop("number", "Diameter in drawing units (circle).") },
                { "start", ArrProp("number", "[x, y] start point for line.") },
                { "end", ArrProp("number", "[x, y] end point for line.") },
                { "x", Prop("number", "Bottom-left X for rect/square/hatch.") },
                { "y", Prop("number", "Bottom-left Y for rect/square/hatch.") },
                { "width", Prop("number", "Width for rect/square/mtext/hatch.") },
                { "height", Prop("number", "Height for rect/square/hatch/text/mtext/leader.") },
                { "side", Prop("number", "Side length for square.") },
                { "p1", ArrProp("number", "[x, y] corner 1 for rect or start point for dimension.") },
                { "p2", ArrProp("number", "[x, y] corner 2 for rect or end point for dimension.") },
                { "dim_line_point", ArrProp("number", "[x, y] location point on dimension line.") },
                { "text_override", Prop("string", "Optional custom dimension text.") },
                { "target", ArrProp("number", "[x, y] exact arrowhead tip point for leader/callout.") },
                { "label_pos", ArrProp("number", "[x, y] shelf text center position for leader/callout (text is drawn strictly above the shelf).") },
                { "arrow_size", Prop("number", "Optional filled arrowhead length in drawing units for leader/callout.") },
                { "arrow_color_index", Prop("integer", "Optional ACI color index for leader/callout arrowhead and line segments.") },
                { "points", PtArrayProp("Array of [x, y] vertices for polyline, polygon, or hatch.") },
                { "closed", Prop("boolean", "Close polyline loop.") },
                { "constant_width", Prop("number", "Polyline constant width in drawing units.") },
                { "start_angle", Prop("number", "Arc start angle in degrees.") },
                { "end_angle", Prop("number", "Arc end angle in degrees.") },
                { "major_radius", Prop("number", "Ellipse major semi-axis.") },
                { "minor_radius", Prop("number", "Ellipse minor semi-axis.") },
                { "rotation_deg", Prop("number", "Rotation angle in degrees (text, mtext, ellipse, block_reference, linear_dimension).") },
                { "position", ArrProp("number", "[x, y] insertion point for text, mtext, or block_reference.") },
                { "text", Prop("string", "Text content for text or mtext.") },
                { "align", Prop("string", "Text alignment: left, center, middle_center, right.") },
                { "pattern_name", Prop("string", "Hatch pattern name (e.g. SOLID, ANSI31, ANSI32, NET).") },
                { "pattern_scale", Prop("number", "Hatch pattern scale.") },
                { "block_name", Prop("string", "Existing BlockTableRecord name for block_reference.") },
                { "scale", ArrProp("number", "Optional [sx, sy] or [sx, sy, sz] scale for block_reference.") }
            };

            tools.Add(Tool("draw_entities",
                "Draw one or more native AutoCAD entities directly in ModelSpace with full Undo support. All coordinates and dimensions are in ACTIVE DRAWING UNITS (check units_per_cm from inspect_drawing first!).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "entities", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "List of geometry/text/dimension/hatch/block objects to draw." },
                            { "items", ObjSchema(entityItemProps, new string[] { "type" }) }
                        }
                    },
                    { "layer", Prop("string", "Default layer name for drawn entities (created automatically if missing).") },
                    { "color_index", Prop("integer", "Optional default ACI color index (e.g. 256=ByLayer, 1=Red).") },
                    { "preview_only", Prop("boolean", "If true, draws in red on _AI_PREVIEW_REVIEW for optional review.") },
                    { "zoom", Prop("boolean", "Zoom view after drawing (default true). On large drawings, automatically focuses created entities.") },
                    { "zoom_mode", Prop("string", "Optional zoom mode: 'auto' (default), 'created', or 'extents'.") }
                }, new string[] { "entities" })));

            tools.Add(Tool("draw_block_legend",
                "Draw a separated, clean, non-overlapping AutoCAD Block Legend schedule (مفاتيح البلوكات) outside drawing extents with TrueType Arial Unicode Arabic/English text (never '????'), auto-scaled centered real block symbol thumbnails (شكل البلوك) preserving ModelSpace block colors, engineering descriptions, quantities, and totals. Can also erase old/broken table handles first.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "descriptions", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Engineering descriptions for each block shown in the legend." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "block_name", Prop("string", "Exact BlockTableRecord name from inspect_drawing / query_entities.") },
                                    { "description", Prop("string", "Clear Arabic or bilingual engineering description of the block's function.") }
                                }, new string[] { "block_name", "description" })
                            }
                        }
                    },
                    { "block_names", ArrProp("string", "Optional subset of block names to include (omit to include all named non-system blocks found in ModelSpace).") },
                    { "exclude_blocks", ArrProp("string", "Optional list of block names/patterns to exclude from the legend (e.g. ['FRAM SITE']).") },
                    { "handles", ArrProp("string", "Optional explicit hex handles of specific BlockReference insertions to include/count ONLY those instances in the legend (e.g. blocks along a cable path).") },
                    { "title", Prop("string", "Optional table title heading (default 'جدول حصر ومفاتيح البلوكات (BLOCK LEGEND)').") },
                    { "footer_label", Prop("string", "Optional footer total row label.") },
                    { "position", Prop("string", "Placement outside drawing extents: 'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "gap", Prop("number", "Optional custom clearance gap outside drawing extents in active drawing units.") },
                    { "layer", Prop("string", "Target layer for legend entities (default '_AI_BLOCK_LEGEND').") },
                    { "replace_existing", Prop("boolean", "Erase existing entities on 'layer' before drawing new legend (default true).") },
                    { "clear_handles", ArrProp("string", "Optional hex handles of previously drawn/broken tables to erase BEFORE measuring drawing bounds.") },
                    { "clear_layers", ArrProp("string", "Optional non-0 layer names of old tables to erase BEFORE measuring drawing bounds.") },
                    { "visible_only", Prop("boolean", "Only count visible block insertions on On/Thawed layers (default false).") },
                    { "include_system_blocks", Prop("boolean", "Include internal AVE_* / ASHADE system blocks (default false).") },
                    { "use_project_db", Prop("boolean", "Automatically pull verified fixture descriptions & wattages from the Project Legend Database (default true).") },
                    { "override_db_descriptions", Prop("boolean", "Prefer explicit chat descriptions over stored Project Legend DB entries (default false).") },
                    { "export_excel", Prop("boolean", "Also save this Block Legend schedule directly to an Excel .xlsx file cleanly.") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path when export_excel=true.") },
                    { "zoom", Prop("boolean", "Zoom viewport directly onto the completed legend (default true).") },
                    { "zoom_mode", Prop("string", "'legend' (default, crisp readable table), 'both' (drawing + legend), or 'all'.") }
                })));

            tools.Add(Tool("annotate_block_coordinates",
                "Deterministically extract block X/Y coordinates, number blocks #1..#N in the engineer-chosen sort_order ('left_to_right', 'right_to_left', 'top_to_bottom', 'bottom_to_top', 'top_to_bottom_rtl', 'bottom_to_top_rtl'), place readable TrueType Arial Unicode coordinate callouts in obstacle-free empty space using native AutoCAD `Leader` entities (Vertex 0 pinned strictly to each exact target coordinate inside the block), and draw an external separated Coordinate Schedule Table outside drawing bounds and non-overlapping _AI_BLOCK_LEGEND. Supports interactive picking of 1 or more points on a sample block (`pick_sample_points: true`) applied across ALL blocks of the same name in either `'sequential'` point numbering or `'grouped'` block-with-subrows mode, plus `table_only=true` to move ONLY the table.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "block_name", Prop("string", "Optional exact or pattern BlockTableRecord name to annotate (e.g. 'Fuse', 'FOOTING'). When omitted with selected_only=true, uses currently selected block(s).") },
                    { "selected_only", Prop("boolean", "Use currently selected AutoCAD block/entities (default true when block_name and handles omitted).") },
                    { "all_instances", Prop("boolean", "When 1 unique block type & sample instance is selected, expand to all ModelSpace insertions of that block (defaults true automatically for single-sample picks).") },
                    { "handles", ArrProp("string", "Optional explicit entity hex handles to annotate.") },
                    { "layer_filter", Prop("string", "Optional layer filter pattern for target blocks.") },
                    { "visible_only", Prop("boolean", "Only include visible entities on On/Thawed layers (default false).") },
                    { "sort_order", Prop("string", "Numbering direction chosen per drawing: 'left_to_right' (من الشمال لليمين), 'right_to_left' (من اليمين للشمال), 'top_to_bottom' (من فوق لتحت), 'bottom_to_top' (من تحت لفوق), 'top_to_bottom_rtl' (من فوق لتحت يمين->يسار), 'bottom_to_top_rtl' (من تحت لفوق يمين->يسار), 'left_to_right_bottom_to_top', 'right_to_left_bottom_to_top'.") },
                    { "pick_sample_points", Prop("boolean", "If true, prompts the engineer directly in AutoCAD to click 1 or more target points inside a sample block (e.g. concrete footing corners), transforms them to local block coordinates, and extracts/annotates those exact points across ALL matching blocks of the same name.") },
                    { "reference_callout_index", Prop("integer", "Adopt the current arrowhead tip (Vertex 0) position of any existing callout Leader #N (e.g. 5, 16, etc.) relative to its block, and apply that exact local offset to all matching blocks WITHOUT modifying/rotating the blocks.") },
                    { "reference_callout_indices", ArrProp("integer", "Optional list of existing callout Leader numbers (e.g. [5] or [1, 2]) to adopt multiple arrowhead offsets relative to their block.") },
                    { "reference_callout_label", Prop("string", "Adopt the current arrowhead tip (Vertex 0) position of an existing callout Leader matching a custom label/tag (e.g. 'L5', 'A-5', '#3.2') relative to its block, even with non-numeric or prefixed numbering.") },
                    { "from_selected_leader", Prop("boolean", "If true, reads the arrowhead position of the currently selected Leader callout in AutoCAD (on any layer, even without numbering) and applies its relative block offset to all matching blocks.") },
                    { "pick_reference_leader", Prop("boolean", "If true, prompts the engineer in AutoCAD to click any existing Leader (on any layer, numbered or unnumbered) to use its arrowhead offset relative to its block as the template for all matching blocks.") },
                    { "multi_point_mode", Prop("string", "Numbering & table mode when a block has multiple points: 'sequential' (default, #1, #2, #3... consecutive across all points) or 'grouped' (block #1 with sub-rows P1, P2... for each point and #1.1, #1.2... leaders).") },
                    { "sample_points", PtArrayProp("Optional explicit WCS [x, y] target points on the sample block (transformed to local block coordinates for all matching insertions).") },
                    { "local_points", PtArrayProp("Optional explicit local block-definition [x, y] target points applied via BlockTransform to all matching insertions.") },
                    { "use_saved_sample_points", Prop("boolean", "Reuse previously picked sample points for the same block in this drawing (default true).") },
                    { "clear_sample_points", Prop("boolean", "Clear previously picked sample points for this block and return to single-point center/insertion mode.") },
                    { "coordinate_source", Prop("string", "Which coordinate values to extract in single-point mode: 'geometric_center' (default, exact center of visual bounds) or 'insertion_point'.") },
                    { "arrow_target", Prop("string", "Where each Leader arrowhead (Vertex 0) points in single-point mode: 'geometric_center' (default, exact block center) or 'insertion_point'.") },
                    { "decimals", Prop("integer", "Decimal places for X/Y numbers (0..4, default 2).") },
                    { "prefix", Prop("string", "Number prefix before index (default '#').") },
                    { "draw_callouts", Prop("boolean", "Draw non-overlapping on-drawing native AutoCAD Leader callouts (default true; forced false if table_only=true).") },
                    { "draw_table", Prop("boolean", "Draw external Coordinate Schedule Table outside drawing extents (default true).") },
                    { "table_only", Prop("boolean", "If true, redraws/moves ONLY the external coordinate table without erasing or touching existing on-drawing Leader callouts.") },
                    { "table_position", Prop("string", "Placement outside drawing extents: 'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "table_gap", Prop("number", "Optional clearance gap outside drawing extents in active drawing units.") },
                    { "table_title", Prop("string", "Optional coordinate table heading.") },
                    { "callout_layer", Prop("string", "Layer for Leader callouts (default '_AI_COORD_CALLOUTS').") },
                    { "table_layer", Prop("string", "Layer for external coordinate schedule table (default '_AI_COORD_TABLE').") },
                    { "replace_existing", Prop("boolean", "Replace previous entities on active output layers (default true).") },
                    { "text_height", Prop("number", "Optional explicit callout text height in active drawing units (auto-scaled to block size & pitch if omitted).") },
                    { "callout_color_index", Prop("integer", "ACI color index for callout text (default 2=Yellow).") },
                    { "arrow_color_index", Prop("integer", "ACI color index for Leader arrowhead, shaft, and horizontal shelf (default 4=Cyan).") },
                    { "include_block_name", Prop("boolean", "Include block name in on-drawing label header alongside index (auto true if multiple block types).") },
                    { "export_excel", Prop("boolean", "Also export ALL extracted block coordinates directly to an Excel .xlsx file cleanly.") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path when export_excel=true.") },
                    { "zoom", Prop("boolean", "Zoom viewport cleanly after drawing (default true).") },
                    { "zoom_mode", Prop("string", "'auto' (default), 'callouts', 'table', or 'both'.") }
                })));

            tools.Add(Tool("export_to_excel",
                "Export an AutoCAD schedule directly to a real styled OpenXML Excel (.xlsx) or UTF-8 CSV (.csv) file. Automatically extracts from: the latest generated coordinate schedule ('coordinates'), Block Legend ('block_legend'), a currently selected AutoCAD Table or text grid ('selected_table'), live ModelSpace blocks, or custom headers/rows ('custom'). Supports interactive Save dialog (browse=true) and opening in Excel (open_file=true).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "source", Prop("string", "Data source: 'auto' (default smart detection), 'coordinates', 'panel_schedule', 'boq', 'lighting', 'block_legend', 'selected_table', or 'custom'.") },
                    { "file_path", Prop("string", "Optional output .xlsx or .csv file path (auto-named beside the DWG file or Desktop when omitted).") },
                    { "format", Prop("string", "Output format: 'xlsx' (default) or 'csv'.") },
                    { "browse", Prop("boolean", "Open a Windows Save File dialog so the engineer can pick the folder/filename manually (default false).") },
                    { "open_file", Prop("boolean", "Open the saved Excel/CSV file immediately after writing (default false).") },
                    { "title", Prop("string", "Optional spreadsheet banner title override.") },
                    { "sheet_name", Prop("string", "Optional worksheet tab name.") },
                    { "block_name", Prop("string", "Optional block name filter when source='coordinates'.") },
                    { "sort_order", Prop("string", "Optional coordinate sort order when building live coordinates ('left_to_right', 'right_to_left', 'top_to_bottom', 'bottom_to_top', etc.).") },
                    { "decimals", Prop("integer", "Decimal places for live coordinates (default 2).") },
                    { "headers", ArrProp("string", "Column headers array when source='custom'.") },
                    { "rows", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "2D array of string cell rows when source='custom'." },
                            { "items", new Dictionary<string, object>
                                {
                                    { "type", "array" },
                                    { "items", new Dictionary<string, object> { { "type", "string" } } }
                                }
                            }
                        }
                    }
                })));

            tools.Add(Tool("import_excel_table",
                "Import an Excel (.xlsx / .xlsm) or CSV/TSV spreadsheet file directly into AutoCAD ModelSpace as a crisp TrueType Arial Unicode engineering table outside drawing bounds (default on _AI_EXCEL_TABLE, Arabic RTL supported cleanly) or as a native AutoCAD Table entity (use_autocad_table=true). Supports Windows File Picker (browse=true or omitted file_path), reading files currently open in Excel, and full undo_last_action.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "file_path", Prop("string", "Path to .xlsx, .xlsm, or .csv file. When omitted or browse=true, opens a Windows Open File dialog.") },
                    { "browse", Prop("boolean", "Open a Windows file picker dialog to let the engineer select an Excel/CSV file (default false; auto-triggered when file_path is omitted).") },
                    { "sheet_name", Prop("string", "Optional worksheet name for multi-sheet .xlsx workbooks (defaults to first sheet).") },
                    { "title", Prop("string", "Optional table banner heading inside AutoCAD (defaults to workbook title or filename).") },
                    { "has_header", Prop("boolean", "Treat first row as styled header row (default true).") },
                    { "use_autocad_table", Prop("boolean", "If true, draws a native Autodesk.AutoCAD.DatabaseServices.Table; if false (default), draws crisp Arial Unicode _AI_UNICODE MText + framing grid matching _AI_BLOCK_LEGEND.") },
                    { "layer", Prop("string", "Target CAD layer (default '_AI_EXCEL_TABLE').") },
                    { "replace_existing", Prop("boolean", "Erase previous entities on 'layer' before drawing (default false).") },
                    { "position", Prop("string", "Placement outside drawing extents: 'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "insert_at", ArrProp("number", "Optional explicit top-left placement coordinates [x, y].") },
                    { "gap", Prop("number", "Optional clearance gap outside drawing extents in active drawing units.") },
                    { "text_height", Prop("number", "Optional text height in drawing units (auto-scaled to drawing extents if omitted).") },
                    { "max_rows", Prop("integer", "Maximum rows to import (1..500, default 250).") },
                    { "max_cols", Prop("integer", "Maximum columns to import (1..40, default 25).") },
                    { "zoom", Prop("boolean", "Zoom directly onto the imported table (default true).") },
                    { "zoom_mode", Prop("string", "'table' (default) or 'both'.") }
                })));

            Dictionary<string, object> modifyItemProps = new Dictionary<string, object>
            {
                { "handle", Prop("string", "Entity hex handle to modify.") },
                { "move", ArrProp("number", "[dx, dy] displacement vector.") },
                { "rotate", ObjSchema(new Dictionary<string, object> { { "origin", ArrProp("number", "[x, y]") }, { "angle_deg", Prop("number", "Rotation in degrees.") } }) },
                { "scale", ObjSchema(new Dictionary<string, object> { { "origin", ArrProp("number", "[x, y]") }, { "factor", Prop("number", "Scale multiplier.") } }) },
                { "mirror", ObjSchema(new Dictionary<string, object> { { "p1", ArrProp("number", "Axis point 1 [x, y]") }, { "p2", ArrProp("number", "Axis point 2 [x, y]") } }) },
                { "layer", Prop("string", "Move entity to this layer.") },
                { "color_index", Prop("integer", "Change ACI color index.") },
                { "radius", Prop("number", "New circle radius.") },
                { "diameter", Prop("number", "New circle diameter.") },
                { "center", ArrProp("number", "New circle center [x, y].") },
                { "start", ArrProp("number", "New line start [x, y].") },
                { "end", ArrProp("number", "New line end [x, y].") },
                { "text", Prop("string", "New DBText/MText string.") },
                { "height", Prop("number", "New DBText/MText height.") },
                { "closed", Prop("boolean", "Set polyline closed state.") },
                { "rotation_deg", Prop("number", "New BlockReference rotation in degrees.") },
                { "new_block_name", Prop("string", "Rename BlockTableRecord (or clone a new block definition when targeting a subset of insertions). Use with block_name or handles to genuinely rename blocks across ModelSpace, Properties, and _AI_BLOCK_LEGEND (also supports aliases rename_block / rename_to).") }
            };

            Dictionary<string, object> modifyTopProps = new Dictionary<string, object>(modifyItemProps);
            modifyTopProps.Remove("handle");
            modifyTopProps["items"] = new Dictionary<string, object>
            {
                { "type", "array" },
                { "description", "Per-entity edits array (use this OR handles/selected_only/layer_filter with edits)." },
                { "items", ObjSchema(modifyItemProps, new string[] { "handle" }) }
            };
            modifyTopProps["handles"] = ArrProp("string", "Target handles to apply bulk edits to.");
            modifyTopProps["selected_only"] = Prop("boolean", "Apply bulk edits to currently selected entities.");
            modifyTopProps["block_name"] = Prop("string", "SAFE TARGETED FILTER: Modify only BlockReferences matching this block name (e.g. 'parir ai 4'). Use this instead of layer_filter when targeting a block!");
            modifyTopProps["entity_type"] = Prop("string", "Optional .NET class name filter (e.g. BlockReference, Circle, Line).");
            modifyTopProps["layer_filter"] = Prop("string", "Apply bulk edits to entities on this exact layer (WARNING: do NOT use layer_filter='0' to recolor a specific block!).");
            modifyTopProps["text_contains"] = Prop("string", "Optional text/attribute substring filter.");
            modifyTopProps["bbox"] = ArrProp("number", "Optional 2D bounding box filter [minX, minY, maxX, maxY].");
            modifyTopProps["exclude_anonymous"] = Prop("boolean", "Exclude '*' anonymous blocks when filtering.");
            modifyTopProps["exclude_system"] = Prop("boolean", "Exclude internal AVE_*/ASHADE blocks when filtering.");
            modifyTopProps["visible_only"] = Prop("boolean", "Only modify visible entities on On/Thawed layers.");
            modifyTopProps["include_block_contents"] = Prop("boolean", "When changing color_index on BlockReferences, convert their BlockTableRecord geometry to ByBlock (with full Undo snapshot) so the color visibly updates in AutoCAD (auto true when block_name or all insertions of a block are targeted).");
            modifyTopProps["confirm_bulk_layer"] = Prop("boolean", "Safety flag: must be explicitly true only if the engineer truly requested modifying >100 entities via layer_filter alone.");
            modifyTopProps["edits"] = ObjSchema(new Dictionary<string, object>(modifyItemProps), null);
            modifyTopProps["zoom"] = Prop("boolean", "Zoom directly onto modified entities or drawing extents after edits (default false).");

            tools.Add(Tool("modify_entities",
                "Modify existing entities by block_name, entity_type, handles, selection, bbox, or layer_filter: change color (including BlockReference inner geometry cleanly), rename block definitions via new_block_name (auto-syncing existing _AI_BLOCK_LEGEND without needing draw_block_legend), move, rotate, scale, mirror, layer, radius, text, height. Automatically records full Undo snapshots.",
                ObjSchema(modifyTopProps)));

            tools.Add(Tool("undo_last_action",
                "Undo/revert previous AI CAD changes (restoring exact pre-edit entity colors/layers/positions, re-appearing erased entities, or removing newly drawn/legend/copied entities) or list undo history.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "'undo' (default, reverts last N AI actions) or 'list_history' (shows recorded actions available to undo).") },
                    { "steps", Prop("integer", "Number of recent AI CAD actions to undo cleanly (1..10, default 1).") }
                })));

            tools.Add(Tool("copy_entities",
                "Clone existing entities (by handles, active selection, or filter criteria) with automatic placement outside drawing extents OR explicit (dx, dy) array offset, optional single bounding frame box/label, grip selection, and zoom directly onto the copies.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "handles", ArrProp("string", "Handles to copy (optional if selected_only or filters are provided).") },
                    { "selected_only", Prop("boolean", "Copy currently selected entities.") },
                    { "layer", Prop("string", "Filter entities on this layer when handles omitted.") },
                    { "entity_type", Prop("string", "Filter .NET entity type (e.g. BlockReference) when handles omitted.") },
                    { "block_name", Prop("string", "Filter BlockReference name substring when handles omitted.") },
                    { "text_contains", Prop("string", "Filter text/attribute substring when handles omitted.") },
                    { "exclude_anonymous", Prop("boolean", "Exclude anonymous '*' blocks when filtering.") },
                    { "exclude_system", Prop("boolean", "Exclude AVE_* / ASHADE system blocks when filtering.") },
                    { "visible_only", Prop("boolean", "Only copy visible entities on On/Thawed layers.") },
                    { "auto_offset_outside", Prop("string", "Automatically place copy cleanly outside entire drawing extents: 'right', 'left', 'up', 'down'.") },
                    { "gap", Prop("number", "Custom clearance gap when using auto_offset_outside.") },
                    { "dx", Prop("number", "Explicit step displacement X per copy.") },
                    { "dy", Prop("number", "Explicit step displacement Y per copy.") },
                    { "count", Prop("integer", "Number of copies per source entity (1..100, default 1).") },
                    { "target_layer", Prop("string", "Optional target layer for copies.") },
                    { "color_index", Prop("integer", "Optional color override.") },
                    { "draw_frame", Prop("boolean", "Draw one single rectangular bounding frame around all copied entities.") },
                    { "frame_layer", Prop("string", "Layer for optional bounding frame (default target_layer or _AI_HIGHLIGHT).") },
                    { "frame_color_index", Prop("integer", "ACI color for optional frame/label (default 2=Yellow).") },
                    { "frame_label", Prop("string", "Optional text heading drawn directly above the copied group frame.") },
                    { "select_copied", Prop("boolean", "Visibly select copied entities with AutoCAD grips.") },
                    { "zoom", Prop("boolean", "Zoom viewport directly onto copied_bounds (default true).") }
                })));

            tools.Add(Tool("delete_entities",
                "Delete specific entities by handles, active selection, layer name, clear_highlight_layer=true (_AI_HIGHLIGHT), or clear_review_layer=true.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "handles", ArrProp("string", "Exact hex handles to erase.") },
                    { "selected_only", Prop("boolean", "Erase currently selected entities.") },
                    { "layer", Prop("string", "Erase all entities on this layer (e.g. '_AI_HIGHLIGHT').") },
                    { "layer_filter", Prop("string", "Alias for 'layer'.") },
                    { "clear_highlight_layer", Prop("boolean", "Erase temporary yellow highlight boxes on _AI_HIGHLIGHT.") },
                    { "clear_review_layer", Prop("boolean", "Erase preview entities on _AI_PREVIEW_REVIEW.") }
                })));

            tools.Add(Tool("convert_arrows_to_leaders",
                "Convert existing drawn composite arrows/callouts (horizontal shelf Line/Polyline + pointer Line/Polyline + Solid/Hatch/Polyline-triangle/Line-chevron/Line-triangle arrowhead + optional coordinate text) into native Autodesk.AutoCAD.DatabaseServices.Leader entities with Vertex 0 snapped to the exact sharp arrowhead apex pointing at the block, optionally matching ALL similar arrows across the drawing from a selected sample (`match_similar: true`) and updating paired X/Y coordinate texts to match Vertex 0 (`update_coordinates: true`).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "handles", ArrProp("string", "Optional hex handles of specific drawn arrow parts or sample arrow entities.") },
                    { "match_similar", Prop("boolean", "Use the currently selected arrow sample (e.g. horizontal line + pointer line + arrowhead) to find and convert ALL matching arrows across the entire drawing! Set true whenever user chose a sample and asks for all similar ones.") },
                    { "selected_only", Prop("boolean", "Only convert the exact selected arrow(s) themselves without searching for similar arrows (default false).") },
                    { "layer_filter", Prop("string", "Optional layer name/pattern filter to convert arrows only on that layer (e.g. '_AI_COORD_CALLOUTS').") },
                    { "target_layer", Prop("string", "Optional target layer for newly created Leaders (defaults to each source arrow's layer).") },
                    { "arrow_size", Prop("number", "Optional explicit Dimasz arrowhead size in active drawing units (omit to match existing arrowhead/text size automatically).") },
                    { "color_index", Prop("integer", "Optional override ACI color index (omit to preserve source arrow color).") },
                    { "update_coordinates", Prop("boolean", "Update numeric X/Y (or E/N) coordinates in paired callout texts to match each Leader's exact arrowhead tip Vertex 0 (default true).") },
                    { "decimals", Prop("integer", "Fallback decimal places if an updated coordinate text had no decimals (default 2).") },
                    { "keep_source", Prop("boolean", "Keep source lines/arrowheads instead of deleting them (default false).") },
                    { "clear_highlight", Prop("boolean", "Remove temporary _AI_HIGHLIGHT yellow boxes during conversion (default true).") },
                    { "zoom", Prop("boolean", "Zoom cleanly onto converted Leaders (default true).") }
                })));

            tools.Add(Tool("create_block",
                "Create or update a reusable AutoCAD Block definition either by cloning REAL selected/existing CAD entities (selected_only=true or handles — NEVER invent entities manually when blocking existing drawing geometry!) OR by drafting new synthetic geometry entities.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "block_name", Prop("string", "Block name.") },
                    { "selected_only", Prop("boolean", "Clone currently selected AutoCAD entities directly into the block definition (recommended whenever blocking the engineer's selection).") },
                    { "handles", ArrProp("string", "Explicit entity hex handles to clone from ModelSpace into the block definition.") },
                    { "replace_selection", Prop("boolean", "When cloning selected/handle entities, replace the source entities with an inserted BlockReference in-place (default true when insert_at is omitted).") },
                    { "color_byblock", Prop("boolean", "Convert cloned definition entities to ByBlock color=0 (default false, preserves original geometry colors).") },
                    { "zoom", Prop("boolean", "Zoom viewport cleanly onto the newly inserted BlockReference (default true).") },
                    { "entities", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "New primitive geometry/text entities relative to base_point ONLY when creating a brand-new schematic symbol from scratch (omit when using selected_only/handles!)." },
                            { "items", ObjSchema(entityItemProps, new string[] { "type" }) }
                        }
                    },
                    { "overwrite", Prop("boolean", "Overwrite existing block definition if same name exists (default true).") },
                    { "base_point", ArrProp("number", "[x, y] block origin (defaults to center of selected entities when cloning, or [0, 0]).") },
                    { "insert_at", ArrProp("number", "Optional [x, y] coordinate to insert an instance immediately in ModelSpace.") },
                    { "insert_layer", Prop("string", "Layer for inserted instance (defaults to dominant source layer or '0').") },
                    { "insert_rotation_deg", Prop("number", "Rotation for inserted instance.") }
                }, new string[] { "block_name" })));

            tools.Add(Tool("convert_matching_shapes_to_block",
                "Deterministic similarity CAD pattern matcher & blockifier: reads the real selected AutoCAD entities (or handles/bbox), scans ModelSpace for ALL geometrically similar clusters across translations, full 0-360 deg rotations (covering 0-180 deg), mirror reflections, uniform scale differences (`allow_scale`), split Line/Polyline/Arc representations (`normalize_geometry`), and minor drafting differences (`fuzzy_match` / `tolerance_ratio`), defines the exact block via DeepCloneObjects with zero geometry hallucination, and replaces every match with a scaled/rotated BlockReference (full Undo support).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "block_name", Prop("string", "Target BlockTableRecord name to create and insert for every matching cluster (required unless dry_run=true).") },
                    { "selected_only", Prop("boolean", "Use currently selected AutoCAD entities as the template shape (default true when handles and bbox are omitted).") },
                    { "handles", ArrProp("string", "Explicit template entity hex handles in ModelSpace (optional override for selection).") },
                    { "bbox", ArrProp("number", "Optional 2D template bounding box [minX, minY, maxX, maxY] to pick the sample cluster.") },
                    { "layer_filter", Prop("string", "Optional layer filter pattern to restrict search scope (omit to match across all visible ModelSpace layers).") },
                    { "allow_rotation", Prop("boolean", "Match rotated occurrences across 0-360 deg (including 0-180 deg, default true).") },
                    { "allow_mirror", Prop("boolean", "Match Y-mirrored occurrences (default true for pure geometry, false when template contains text).") },
                    { "allow_scale", Prop("boolean", "Match geometrically similar shapes at different uniform sizes/scales (default true for multi-entity or complex shapes; false by default for single lone Circle/Line unless min_scale/max_scale or allow_scale=true is passed).") },
                    { "min_scale", Prop("number", "Minimum uniform scale factor when allow_scale=true (default 0.25).") },
                    { "max_scale", Prop("number", "Maximum uniform scale factor when allow_scale=true (default 4.0).") },
                    { "tolerance", Prop("number", "Optional absolute geometric position tolerance in drawing units (overrides tolerance_ratio).") },
                    { "tolerance_ratio", Prop("number", "Relative position tolerance as fraction of template span (default 0.03 = 3%). Increase e.g. to 0.06-0.10 for loose hand-drawn shapes.") },
                    { "size_tolerance_ratio", Prop("number", "Allowed relative variation in individual element length/radius (default 0.08 = 8%).") },
                    { "normalize_geometry", Prop("boolean", "Decompose Polylines into segments and merge dual-arc Circles during fallback matching so Line vs Polyline or Arc vs Circle representations still match (default true).") },
                    { "fuzzy_match", Prop("boolean", "After exact matches, also match clusters with minor missing sub-elements above min_match_ratio (default true when template has >= 4 entities).") },
                    { "min_match_ratio", Prop("number", "Minimum fraction of template entities & geometric weight required in fuzzy pass (default 0.80 = 80%).") },
                    { "strict_types", Prop("boolean", "Require exact .NET entity type equality (disables normalize_geometry when true; default false).") },
                    { "ignore_text", Prop("boolean", "Ignore DBText/MText inside the template when matching pure geometry (default false).") },
                    { "ignore_text_content", Prop("boolean", "Match text entities by position/height regardless of string content (default false).") },
                    { "dry_run", Prop("boolean", "If true, only detect/highlight matches without creating a block or modifying entities (default false).") },
                    { "preview_only", Prop("boolean", "Alias for dry_run.") },
                    { "overwrite", Prop("boolean", "Allow overwriting an existing block definition that is already placed in ModelSpace (default false).") },
                    { "reuse_existing_block", Prop("boolean", "If block_name already exists, insert references to it for newly matched loose clusters (default false).") },
                    { "erase_originals", Prop("boolean", "Erase matched loose entities after placing BlockReferences (default true).") },
                    { "color_byblock", Prop("boolean", "Set cloned block definition entities to ByBlock color=0 (default false).") },
                    { "insert_layer", Prop("string", "Target layer for inserted BlockReferences (defaults to each cluster's dominant layer).") },
                    { "select_converted", Prop("boolean", "Select newly inserted BlockReferences visibly with blue AutoCAD grips (default true).") },
                    { "draw_highlight_boxes", Prop("boolean", "Draw highlight frames around matches on _AI_HIGHLIGHT (default true in dry_run).") },
                    { "zoom", Prop("boolean", "Zoom viewport cleanly onto the matched/converted shapes (default true).") }
                }, new string[] { "block_name" })));

            tools.Add(Tool("manage_layers",
                "List, create, update, activate, or delete AutoCAD layers.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: list, create, update, set_current, delete.") },
                    { "name", Prop("string", "Layer name.") },
                    { "color_index", Prop("integer", "ACI color 1..255.") },
                    { "linetype", Prop("string", "Linetype name (e.g. Continuous, DASHED, CENTER).") },
                    { "is_off", Prop("boolean", "Turn layer off/on.") },
                    { "is_frozen", Prop("boolean", "Freeze/thaw layer.") },
                    { "is_locked", Prop("boolean", "Lock/unlock layer.") }
                }, new string[] { "action" })));

            tools.Add(Tool("measure_and_compare",
                "Precisely measure distance & clear bounding-box gap/overlap between two entities or two points, compute entity group stats, or compare two groups side-by-side.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "mode", Prop("string", "One of: distance, entities_summary, compare_groups.") },
                    { "handle_a", Prop("string", "First entity handle (for distance mode).") },
                    { "handle_b", Prop("string", "Second entity handle (for distance mode).") },
                    { "p1", ArrProp("number", "First [x, y] point (for distance mode).") },
                    { "p2", ArrProp("number", "Second [x, y] point (for distance mode).") },
                    { "handles_a", ArrProp("string", "Group A handles (for summary/compare).") },
                    { "layer_a", Prop("string", "Group A layer filter (for summary/compare).") },
                    { "handles_b", ArrProp("string", "Group B handles (for compare_groups).") },
                    { "layer_b", Prop("string", "Group B layer filter (for compare_groups).") }
                }, new string[] { "mode" })));

            tools.Add(Tool("duplicate_drawing",
                "Duplicate the entire active ModelSpace drawing side-by-side as editable entities (or a block) or save an independent DWG file copy.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "mode", Prop("string", "One of: in_drawing, dwg_file.") },
                    { "direction", Prop("string", "right, left, up, down (for in_drawing).") },
                    { "gap", Prop("number", "Optional custom spacing between original and duplicate.") },
                    { "layer", Prop("string", "Optional target layer for duplicate.") },
                    { "as_block", Prop("boolean", "Insert duplicate as one BlockReference on _AI_PREVIEW_REVIEW instead of editable entities.") },
                    { "file_path", Prop("string", "Optional output .dwg path when mode=dwg_file.") }
                })));

            tools.Add(Tool("zoom_view",
                "Zoom AutoCAD viewport to extents, a 2D window bbox, or specific entity handles.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "mode", Prop("string", "extents, window, or handles.") },
                    { "bbox", ArrProp("number", "[minX, minY, maxX, maxY] when mode=window.") },
                    { "handles", ArrProp("string", "Target handles when mode=handles.") }
                })));

            tools.Add(Tool("execute_template",
                "Run a built-in parametric BIM/CAD project template directly inside AutoCAD.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "template", Prop("string", "One of: apartment_150sqm, apartment_150sqm_electrical.") }
                }, new string[] { "template" })));

            tools.Add(Tool("approve_or_rollback_preview",
                "Approve (move/explode to official layers) or rollback/erase elements placed on _AI_PREVIEW_REVIEW.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: approve, rollback.") }
                }, new string[] { "action" })));

            tools.Add(Tool("get_plugin_diagnostics",
                "Get loaded plugin DLL path, build timestamp, AutoCAD version, active document units, and supported CAD tool names (helpful for debugging or reporting missing code capabilities).",
                ObjSchema(new Dictionary<string, object>())));

            tools.Add(Tool("extract_load_schedule",
                "Extract an electrical circuit/panel Load Schedule (جدول الأحمال) from breaker/load blocks, neighboring texts (e.g. 63A, 100A, 125A, SPARE, 15KW, 4x16mm2), and/or connected sample feeder paths (Line/Polyline). Measures feeder route lengths in meters, groups rating totals, draws a crisp Arial Unicode table on _AI_PANEL_SCHEDULE, and optionally exports directly to Excel.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "mode", Prop("string", "Extraction mode: 'auto' (default), 'blocks', 'paths', or 'selected_sample'.") },
                    { "block_name", Prop("string", "Optional breaker/load BlockTableRecord name filter (e.g. 'C.B', 'Fuse').") },
                    { "feeder_layer", Prop("string", "Optional layer filter pattern for feeder cables/paths.") },
                    { "selected_only", Prop("boolean", "Learn target block/path style from current AutoCAD selection when true (default true).") },
                    { "trace_paths", Prop("boolean", "Trace connected feeder polylines/lines from each breaker/sample path to measure route length and downstream labels (default true).") },
                    { "search_radius", Prop("number", "Optional neighbor text search radius in active drawing units.") },
                    { "sort_order", Prop("string", "Row ordering: 'left_to_right', 'right_to_left', 'top_to_bottom', 'bottom_to_top'.") },
                    { "decimals", Prop("integer", "Decimal places for path lengths/kW (default 2).") },
                    { "draw_table", Prop("boolean", "Draw formatted schedule table outside drawing extents on _AI_PANEL_SCHEDULE (default true).") },
                    { "export_excel", Prop("boolean", "Also export the load schedule directly to .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional Excel file output path.") },
                    { "title", Prop("string", "Optional table banner title.") },
                    { "table_position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_PANEL_SCHEDULE table (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto schedule table (default true).") }
                })));

            tools.Add(Tool("quantity_takeoff",
                "Perform targeted or full CAD Quantity Takeoff (BOQ - حصر الكميات): count specific blocks or Legend-described items (via block_name/block_names/legend_query without scanning unrelated site geometry), measure linear route/cable lengths per layer with allowances, and compute closed polygon/room/hatch areas in m2 -> separated Unicode BOQ table on _AI_BOQ_TABLE and optional .xlsx export.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "block_name", Prop("string", "Optional single CAD block name filter to count ONLY that block cleanly.") },
                    { "block_names", ArrProp("string", "Optional list of CAD block names to include (auto-disables unrelated linear/area scanning).") },
                    { "legend_query", Prop("string", "Optional Legend item description or keywords (e.g. '4m height Outdoor Lighting Pole 50W LED Luminaire') to automatically resolve matching block(s) from the Project Legend DB and count ONLY them + total Watt.") },
                    { "include_blocks", Prop("boolean", "Include block counts (default true).") },
                    { "include_linear", Prop("boolean", "Include linear route/cable lengths per layer (defaults to true, or false automatically when block_name/block_names/legend_query is specified).") },
                    { "include_areas", Prop("boolean", "Include closed polygon/hatch areas in m2 (defaults to true, or false automatically when block_name/block_names/legend_query is specified).") },
                    { "layers", ArrProp("string", "Optional list of layer names/patterns to include.") },
                    { "layer", Prop("string", "Optional single layer name/pattern filter.") },
                    { "selected_only", Prop("boolean", "Restrict takeoff to currently selected entities (default false).") },
                    { "bbox", ArrProp("number", "Optional 2D filter box [minX, minY, maxX, maxY].") },
                    { "waste_percent", Prop("number", "Waste percentage added to totals (0..100, default 0).") },
                    { "vertical_allowance_m", Prop("number", "Extra vertical riser meters added per linear segment/run (default 0).") },
                    { "termination_allowance_m", Prop("number", "Extra termination meters added per linear segment/run (default 0).") },
                    { "label_areas", Prop("boolean", "Write centered room name + m2 labels inside closed polygons on _AI_AREA_LABELS (default false).") },
                    { "draw_table", Prop("boolean", "Draw BOQ table on _AI_BOQ_TABLE (default true).") },
                    { "export_excel", Prop("boolean", "Also export BOQ directly to .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional Excel file output path.") },
                    { "title", Prop("string", "Optional BOQ table heading.") },
                    { "table_position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_BOQ_TABLE and area labels (default true).") },
                    { "decimals", Prop("integer", "Decimal places (default 2).") },
                    { "zoom", Prop("boolean", "Zoom onto BOQ table (default true).") }
                })));

            tools.Add(Tool("manage_attributes",
                "Extract BlockReference Attribute tags to Excel (.xlsx), bulk-update Attribute values inside AutoCAD with full Undo, or sync modified Attribute columns back from an Excel/CSV file (sync_from_excel).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: 'extract', 'update', 'sync_from_excel'.") },
                    { "block_name", Prop("string", "Optional BlockTableRecord name/pattern filter.") },
                    { "selected_only", Prop("boolean", "Target currently selected BlockReferences (default false).") },
                    { "handles", ArrProp("string", "Optional explicit BlockReference handles.") },
                    { "layer_filter", Prop("string", "Optional layer filter pattern.") },
                    { "tag", Prop("string", "Attribute tag name to update (when action='update').") },
                    { "value", Prop("string", "New value for 'tag' (when action='update').") },
                    { "updates", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Multiple {tag, value} updates when action='update'." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "tag", Prop("string", "Attribute tag name.") },
                                    { "value", Prop("string", "New text value.") }
                                }, new string[] { "tag", "value" })
                            }
                        }
                    },
                    { "file_path", Prop("string", "Excel .xlsx/.csv file path for extract output or sync_from_excel input.") },
                    { "browse", Prop("boolean", "Show Windows Save/Open dialog for choosing the Excel file.") },
                    { "sheet_name", Prop("string", "Optional worksheet name when action='sync_from_excel'.") },
                    { "export_excel", Prop("boolean", "Write .xlsx when action='extract' (default true).") },
                    { "open_file", Prop("boolean", "Open generated .xlsx after extract (default false).") }
                }, new string[] { "action" })));

            tools.Add(Tool("text_tools",
                "Batch engineering text utilities with full Undo: 'find_replace' across DBText/MText/Attributes, 'auto_number' sequential tagging (C1, C2.. or DB-01, DB-02..) sorted in any direction, and 'standardize' text height / Arial Unicode style / color.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: 'find_replace', 'auto_number', 'standardize'.") },
                    { "find", Prop("string", "Text or regex pattern to find (required for find_replace).") },
                    { "replace", Prop("string", "Replacement text (for find_replace).") },
                    { "use_regex", Prop("boolean", "Treat 'find' as regex (default false).") },
                    { "match_case", Prop("boolean", "Case-sensitive search (default false).") },
                    { "include_attributes", Prop("boolean", "Also search BlockReference attributes (default true).") },
                    { "preview_only", Prop("boolean", "Count and sample matches without editing (default false).") },
                    { "target_type", Prop("string", "For auto_number: 'auto', 'texts', or 'blocks'.") },
                    { "block_name", Prop("string", "Optional block filter for auto_number.") },
                    { "attribute_tag", Prop("string", "For auto_number on blocks: fill this Attribute tag if present instead of placing new MText.") },
                    { "prefix", Prop("string", "Prefix before sequential number (e.g. 'C', 'DB-').") },
                    { "suffix", Prop("string", "Suffix after sequential number.") },
                    { "start", Prop("integer", "Starting number (default 1).") },
                    { "step", Prop("integer", "Number increment (default 1).") },
                    { "pad_digits", Prop("integer", "Zero-padding width 1..6 (e.g. 2 -> 01, 02).") },
                    { "mode", Prop("string", "For auto_number on existing texts: 'replace', 'prepend', or 'append'.") },
                    { "sort_order", Prop("string", "'left_to_right', 'right_to_left', 'top_to_bottom', 'bottom_to_top', etc.") },
                    { "text_height", Prop("number", "New height when action='standardize'.") },
                    { "color_index", Prop("integer", "New ACI color index when action='standardize'.") },
                    { "use_unicode_style", Prop("boolean", "Apply _AI_UNICODE Arial font when action='standardize' (default true).") },
                    { "selected_only", Prop("boolean", "Operate only on currently selected entities (default false).") },
                    { "handles", ArrProp("string", "Optional explicit entity handles.") },
                    { "layer_filter", Prop("string", "Optional layer filter pattern.") },
                    { "bbox", ArrProp("number", "Optional [minX, minY, maxX, maxY] filter.") }
                }, new string[] { "action" })));

            tools.Add(Tool("advanced_geometry_ops",
                "Precision batch CAD geometry operations with full Undo: 'align' (left/right/top/bottom/center_x/center_y), 'distribute' (equal_gaps/equal_centers horizontally or vertically), 'array_rect', 'array_polar', 'offset' (via native GetOffsetCurves), 'revision_cloud' (scalloped polyline around selection/bbox), and 'explode'.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "operation", Prop("string", "One of: 'align', 'distribute', 'array_rect', 'array_polar', 'offset', 'revision_cloud', 'explode'.") },
                    { "handles", ArrProp("string", "Optional explicit target entity handles.") },
                    { "selected_only", Prop("boolean", "Use current AutoCAD selection (default true when handles/filters omitted).") },
                    { "block_name", Prop("string", "Optional block name filter.") },
                    { "entity_type", Prop("string", "Optional .NET class filter (Line, Polyline, Circle, BlockReference, etc.).") },
                    { "layer_filter", Prop("string", "Optional layer filter.") },
                    { "bbox", ArrProp("number", "Optional [minX, minY, maxX, maxY] region or revision cloud box.") },
                    { "alignment", Prop("string", "For align: 'left', 'right', 'top', 'bottom', 'center_x', 'center_y'.") },
                    { "axis", Prop("string", "For distribute: 'horizontal' (default) or 'vertical'.") },
                    { "mode", Prop("string", "For distribute: 'equal_gaps' (default) or 'equal_centers'.") },
                    { "rows", Prop("integer", "For array_rect: row count.") },
                    { "cols", Prop("integer", "For array_rect: column count.") },
                    { "row_spacing", Prop("number", "For array_rect: vertical distance between rows.") },
                    { "col_spacing", Prop("number", "For array_rect: horizontal distance between columns.") },
                    { "count", Prop("integer", "For array_polar: total copies around circle.") },
                    { "center", ArrProp("number", "For array_polar: center point [x, y] (defaults to bounds center).") },
                    { "total_angle_deg", Prop("number", "For array_polar: span angle in degrees (default 360).") },
                    { "rotate_items", Prop("boolean", "For array_polar: rotate copies as they array (default true).") },
                    { "distance", Prop("number", "For offset: offset distance > 0.") },
                    { "side", Prop("string", "For offset: 'positive', 'negative', or 'both'.") },
                    { "padding", Prop("number", "For revision_cloud: extra clearance margin around selection/bbox.") },
                    { "label", Prop("string", "Optional callout text above revision_cloud.") },
                    { "layer", Prop("string", "Optional output layer override.") },
                    { "color_index", Prop("integer", "Optional ACI color index.") },
                    { "zoom", Prop("boolean", "Zoom viewport after completion (default true).") }
                }, new string[] { "operation" })));

            tools.Add(Tool("drawing_qa_cleanup",
                "Drawing QA/QC, cleanup & revision comparison: 'audit_duplicates' (detect/remove stacked overlapping identical blocks and zero-length lines), 'overkill' (remove duplicate overlapping Lines/Circles/Polylines), 'purge' (purge unused blocks/layers/styles), 'standardize_bylayer', 'compare_dwg' (diff against another .dwg file with revision clouds + Excel report), 'check_env' (restore FILEDIA=1, PICKFIRST=1), and 'full_cleanup'.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: 'audit_duplicates', 'overkill', 'purge', 'standardize_bylayer', 'compare_dwg', 'check_env', 'full_cleanup'.") },
                    { "tolerance", Prop("number", "Spatial matching tolerance for duplicates/overkill (default 0.05).") },
                    { "remove_duplicates", Prop("boolean", "Erase duplicate stacked blocks when audit_duplicates runs (default false unless overkill/full_cleanup).") },
                    { "highlight", Prop("boolean", "Frame duplicate blocks in red on _AI_QA_ISSUE when inspecting (default true).") },
                    { "ignore_layer", Prop("boolean", "Match overkill duplicates across different layers too (default false).") },
                    { "compare_file_path", Prop("string", "Reference .dwg file path for compare_dwg (opens file dialog if omitted/browse=true).") },
                    { "browse", Prop("boolean", "Open Windows File Picker for compare_dwg.") },
                    { "draw_clouds", Prop("boolean", "Draw green (Added) / red (Removed) revision clouds on _AI_REV_CLOUD in compare_dwg (default true).") },
                    { "export_excel", Prop("boolean", "Write Revision Diff Excel report for compare_dwg (default true).") }
                }, new string[] { "action" })));

            tools.Add(Tool("layout_and_plot_tools",
                "Manage PaperSpace Layouts, scaled Viewports + Title Blocks, and Batch Plot to multi-page PDF via DWG To PDF.pc3.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: 'list_layouts', 'create_layout', 'batch_plot_pdf'.") },
                    { "layout_name", Prop("string", "Name for new layout (create_layout).") },
                    { "paper_size", Prop("string", "Paper size: 'A0', 'A1', 'A3' (default), or 'A4'.") },
                    { "landscape", Prop("boolean", "Landscape orientation (default true).") },
                    { "scale", Prop("number", "Viewport scale denominator (e.g. 50 for 1:50, 100 for 1:100; 0 or omitted = Fit drawing).") },
                    { "view_bbox", ArrProp("number", "Optional ModelSpace [minX, minY, maxX, maxY] to frame in Viewport.") },
                    { "title", Prop("string", "Title block header text for create_layout.") },
                    { "layouts", ArrProp("string", "Subset of layout names to plot in batch_plot_pdf (omit to plot all PaperSpace layouts).") },
                    { "output_pdf", Prop("string", "Destination .pdf file path for batch_plot_pdf.") }
                }, new string[] { "action" })));

            tools.Add(Tool("manage_block_library",
                "Persistent cross-project Company Block Library (%APPDATA%\\AIEngineer\\BlockLibrary): 'save' any drawing block via native Wblock (.dwg + metadata), 'list' saved library blocks, 'insert' any saved block into the active drawing at [x,y] with Undo, or 'delete'.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "One of: 'save', 'list', 'insert', 'delete'.") },
                    { "block_name", Prop("string", "Block name to save (falls back to selected block), insert, or delete.") },
                    { "save_as", Prop("string", "Optional custom name in library when saving.") },
                    { "description", Prop("string", "Optional engineering description when saving.") },
                    { "category", Prop("string", "Optional category label (e.g. 'Electrical', 'BMS') when saving.") },
                    { "insert_at", ArrProp("number", "Target [x, y] insertion coordinates for action='insert' (default [0, 0]).") },
                    { "scale", Prop("number", "Insertion scale factor (default 1.0).") },
                    { "rotation_deg", Prop("number", "Insertion rotation in degrees (default 0).") },
                    { "layer", Prop("string", "Target layer for inserted block (default '0').") },
                    { "color_index", Prop("integer", "Optional ACI color index override on insert.") },
                    { "zoom", Prop("boolean", "Zoom onto inserted block (default true).") },
                    { "library_dir", Prop("string", "Optional custom library folder path override.") }
                }, new string[] { "action" })));

            tools.Add(Tool("lighting_design_engine",
                "Automated indoor lighting calculation & closed-loop code-compliant fixture placement inside closed CAD room polygons (Rectangular, L-shaped sub-zones, U-shaped sub-zones, Circular polar rings, and Curved Bulge/Spline rooms via Constrained Lloyd relaxation) using Egyptian Code (ECP), EN 12464-1 (with 0.5m wall border exclusion & grid pitch), or CIBSE + Zonal Cavity UF + SHR + Sumpner inter-reflection + Legend-driven 3-mode luminaire resolution (`auto`/`legend`/`manual`) + optional real .ies/.ldt photometry, polygon-aware 3-phase wiring, optional `_AI_LUX_HEATMAP` Isolux map, `_AI_LIGHTING_TABLE`, Excel (.xlsx), and DIALux (.stf).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "standard", Prop("string", "Lighting standard: 'ECP' (Egyptian Code, default), 'EN12464', or 'CIBSE'.") },
                    { "fixture_source", Prop("string", "Luminaire source mode: 'auto' (default: picks best Legend fixture for space or standard preset), 'legend' (reads Watt/Lumens/Size/Beam/IP/IES & reuses exact block from drawing Legend DB), or 'manual' (strictly uses fixture_watts/fixture_lumens).") },
                    { "legend_tag", Prop("string", "Optional Legend symbol tag (e.g. 'F1', 'A1', 'L2') to look up and use from Project Legend DB.") },
                    { "prefer_legend_in_auto", Prop("boolean", "When fixture_source='auto', prefer matching luminaire from drawing Legend first if available (default true).") },
                    { "strict_legend_lumens", Prop("boolean", "If true and selected Legend item has Watts without explicit Lumens, return prompt instead of estimating at 100 lm/W (default false).") },
                    { "draw_isolux", Prop("boolean", "Draw color-coded Lux evaluation grid points & labels on `_AI_LUX_HEATMAP` (default false).") },
                    { "target_lux", Prop("number", "Optional explicit target illuminance in Lux (overrides room-type lookup).") },
                    { "ies_path", Prop("string", "Optional path to manufacturer .ies (LM-63) or .ldt (EULUMDAT) photometry file.") },
                    { "browse_ies", Prop("boolean", "Open Windows File Picker to select an .ies/.ldt photometry file.") },
                    { "block_name", Prop("string", "Luminaire BlockTableRecord name ('auto' default, or specify exact Legend/CAD block name).") },
                    { "fixture_lumens", Prop("number", "Luminaire luminous flux in Lumens (auto-computed as fixture_watts*100 when omitted with explicit fixture_watts; default 3600).") },
                    { "fixture_watts", Prop("number", "Luminaire power in Watts (e.g. 5, 12, 15, 18, 36). Preserved strictly when specified.") },
                    { "fixture_count", Prop("integer", "Optional exact total fixture count per room (e.g. 6 for 6x5W lamps).") },
                    { "grid_cols", Prop("integer", "Optional explicit grid columns X (e.g. 3 for a 3x2 layout).") },
                    { "grid_rows", Prop("integer", "Optional explicit grid rows Y (e.g. 2 for a 3x2 layout).") },
                    { "room_height_m", Prop("number", "Ceiling height in meters (default 3.0).") },
                    { "workplane_m", Prop("number", "Working plane height in meters (default 0.80).") },
                    { "mounting_height_m", Prop("number", "Luminaire mounting height in meters (defaults to room_height_m).") },
                    { "maintenance_factor", Prop("number", "Maintenance factor MF 0.4..1.0 (default 0.80).") },
                    { "reflectance_ceiling", Prop("number", "Ceiling reflectance 0.1..0.9 (default 0.70).") },
                    { "reflectance_walls", Prop("number", "Wall reflectance 0.1..0.85 (default 0.50).") },
                    { "reflectance_floor", Prop("number", "Floor reflectance 0.05..0.5 (default 0.20).") },
                    { "room_layer", Prop("string", "Optional layer pattern for closed room boundary Polylines.") },
                    { "room_name", Prop("string", "Optional single target room name/number filter (e.g. 'غرفة نوم 5' or 'Bedroom 5') so ONLY that room is lit without erasing other rooms.") },
                    { "room_names", ArrProp("string", "Optional list of target room names to design/update.") },
                    { "selected_only", Prop("boolean", "Restrict design to currently selected room Polylines.") },
                    { "handles", ArrProp("string", "Optional explicit room Polyline hex handles.") },
                    { "draw_fixtures", Prop("boolean", "Place symmetrical grid luminaire blocks inside each room (default true).") },
                    { "balance_circuits", Prop("boolean", "Color-balance fixtures across L1/L2/L3 phases and draw wiring loops (default true).") },
                    { "stamp_labels", Prop("boolean", "Stamp room Lux & fixture count labels on _AI_LIGHTING_LABELS inside rooms (default true; set false when user wants text ONLY inside the schedule table).") },
                    { "draw_table", Prop("boolean", "Draw Lighting Calculation Schedule on _AI_LIGHTING_TABLE (default true).") },
                    { "export_excel", Prop("boolean", "Export lighting calculation schedule to .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional Excel file output path.") },
                    { "export_stf", Prop("boolean", "Also generate a DIALux .stf file alongside the design (default false).") },
                    { "stf_path", Prop("string", "Optional .stf file output path.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_LIGHTING_* and E-LTG-* outputs (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto completed lighting schedule/drawing (default true).") }
                })));

            tools.Add(Tool("export_dialux_stf",
                "Export active AutoCAD closed room polygons (with inner room labels) and grouped luminaire blocks in meters to a multi-luminaire DIALux .stf (STFF 1.0.5) project file with per-room ceiling heights, optional pre-export missing-parameter table preview (`preview_missing_only`), interactive Windows review dialog (`interactive_dialog`), Project DB persistence (`save_to_project_db`), and optional clean DWG background copy.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "file_path", Prop("string", "Destination .stf file path (auto-named beside DWG or Desktop when omitted).") },
                    { "browse", Prop("boolean", "Open Windows Save File dialog for choosing .stf destination.") },
                    { "interactive_dialog", Prop("boolean", "Open interactive Windows DataGridView table dialog to review/edit per-room ceiling heights, workplane heights, and missing luminaire Watt/Lumen/IES specs before writing .stf.") },
                    { "preview_missing_only", Prop("boolean", "Dry-run scan returning detected rooms, luminaire groups, and exact missing_parameters_summary without writing the .stf file yet.") },
                    { "save_to_project_db", Prop("boolean", "Save confirmed room heights to dialux_rooms and luminaire specs to Project Legend DB (default true).") },
                    { "block_name", Prop("string", "Optional luminaire block name/pattern (auto-detects lighting blocks/layers if omitted).") },
                    { "fixture_layer", Prop("string", "Optional luminaire layer filter pattern.") },
                    { "room_layer", Prop("string", "Optional closed room boundary polyline layer filter.") },
                    { "ies_path", Prop("string", "Optional .ies/.ldt photometry file path referenced in the STF luminaire definition.") },
                    { "standard", Prop("string", "Lighting standard hint for space lux defaults: 'ECP' (default), 'EN12464', or 'CIBSE'.") },
                    { "fixture_lumens", Prop("number", "Fallback luminaire luminous flux in Lumens when missing from Project DB and overrides (default 3600).") },
                    { "fixture_watts", Prop("number", "Fallback luminaire wattage when missing from Project DB and overrides (default 36).") },
                    { "room_height_m", Prop("number", "Default room ceiling height in meters (default 3.0).") },
                    { "workplane_m", Prop("number", "Default working plane height in meters (default 0.80).") },
                    { "mounting_height_m", Prop("number", "Default luminaire mounting height in meters (defaults to room_height_m).") },
                    { "maintenance_factor", Prop("number", "Maintenance factor MF (default 0.80).") },
                    { "reflectance_ceiling", Prop("number", "Ceiling reflectance fraction 0..1 (default 0.70).") },
                    { "reflectance_walls", Prop("number", "Walls reflectance fraction 0..1 (default 0.50).") },
                    { "reflectance_floor", Prop("number", "Floor reflectance fraction 0..1 (default 0.20).") },
                    { "room_overrides", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional per-room parameter overrides keyed by room_name (saved to dialux_rooms when save_to_project_db=true)." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "room_name", Prop("string", "Target room label/name.") },
                                    { "space_category", Prop("string", "Room space classification (e.g. 'Office', 'Corridor', 'Classroom').") },
                                    { "ceiling_height_m", Prop("number", "Confirmed ceiling height in meters.") },
                                    { "mounting_height_m", Prop("number", "Confirmed luminaire mounting height in meters.") },
                                    { "workplane_m", Prop("number", "Working plane height in meters.") },
                                    { "target_lux", Prop("number", "Target maintained illuminance in Lux.") }
                                }, new string[] { "room_name" }) }
                        }
                    },
                    { "luminaire_overrides", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional per-luminaire block spec overrides keyed by block_name (saved to Project Legend DB when save_to_project_db=true)." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "block_name", Prop("string", "AutoCAD luminaire block name.") },
                                    { "watt", Prop("number", "Verified luminaire active wattage (W).") },
                                    { "lumens", Prop("number", "Verified luminaire luminous flux (lm).") },
                                    { "mounting_type", Prop("string", "Mounting type (e.g. 'recessed', 'surface', 'suspended', 'pole').") },
                                    { "ies_path", Prop("string", "Optional .ies/.ldt photometry file path.") }
                                }, new string[] { "block_name" }) }
                        }
                    },
                    { "export_clean_dwg", Prop("boolean", "Also save a clean DWG background copy + synthetic .ies luminaire files alongside the .stf file without altering the active document (default true).") }
                })));

            tools.Add(Tool("rebalance_lighting_from_dialux",
                "Parse a real DIALux evo calculation report file (.pdf, .csv, .xml, or .txt) or inline dialux_results[], match every room back to AutoCAD A-ROOMS (handling both Arabic and translated DIALux English names), detect rooms below ECP/EN12464 Lux or Uniformity U0 targets, automatically rebalance ONLY failing rooms with denser symmetric grids/luminaires inside AutoCAD + _AI_LIGHTING_TABLE, and re-export updated .stf + .ies + clean DWG.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "report_path", Prop("string", "Path to DIALux evo exported PDF, CSV, XML, or TXT report file.") },
                    { "browse", Prop("boolean", "Open Windows File Picker for choosing a DIALux PDF/CSV/XML report (default false).") },
                    { "standard", Prop("string", "'ECP' (default), 'EN12464', or 'CIBSE'.") },
                    { "min_uniformity_u0", Prop("number", "Optional explicit minimum uniformity U0 threshold override.") },
                    { "trim_overlit", Prop("boolean", "Also reduce fixtures in rooms exceeding 1.85x target Lux (default false).") },
                    { "re_export_stf", Prop("boolean", "Automatically re-export updated .stf + .ies + clean .dwg after rebalancing (default true).") },
                    { "stf_path", Prop("string", "Optional destination path for the updated .stf file.") },
                    { "room_height_m", Prop("number", "Ceiling height in meters for re-exported .stf (default 3.0).") },
                    { "dialux_results", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional inline list of DIALux measured results when user pasted numbers instead of a file." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "room_name", Prop("string", "Room name from DIALux.") },
                                    { "measured_lux", Prop("number", "Measured average Lux (Eav).") },
                                    { "measured_u0", Prop("number", "Optional measured uniformity U0.") }
                                }, new string[] { "room_name", "measured_lux" }) }
                        }
                    },
                    { "zoom", Prop("boolean", "Zoom onto updated drawing/table after rebalancing (default true).") }
                })));

            tools.Add(Tool("calculate_lv_electrical",
                "Deterministic Low-Voltage electrical engineering calculator (IEC 60364 / Egyptian Code ECP): computes design current Ib, standard circuit breaker In (MCB/MCCB/ACB) & Icu, ambient/grouping derating (Ca*Cg), copper/aluminum XLPE/PVC cable cross-section (with automatic parallel runs if needed), exact AC voltage drop (V & %, auto-upsizing if exceeding limit), protective earth PE size, and optional 3-phase short-circuit Isc + adiabatic thermal withstand check. Supports single circuit OR batch `circuits` array, optional AutoCAD table drawing (_AI_LV_CALC_TABLE), and Excel (.xlsx) export.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "name", Prop("string", "Circuit or feeder name (e.g. 'DB-1', 'AC-01', 'L1').") },
                    { "load_type", Prop("string", "Load category: 'power' (default, 3P, 5% VD limit), 'lighting' (1P default 220V, 3% VD limit), 'socket' (1P default 220V, 5% VD limit), 'motor' (3P, 1.25x safety), or 'feeder' (3P).") },
                    { "phases", Prop("integer", "1 for single-phase (default for 'lighting' & 'socket', 220V) or 3 for three-phase (default for 'power'/'motor'/'feeder', 380V).") },
                    { "voltage_v", Prop("number", "Nominal voltage in Volts (220/230 for 1P, 380/400 for 3P).") },
                    { "load_kw", Prop("number", "Active load in kW (provide one of load_kw, load_kva, load_hp, load_amps, or fixture_count + fixture_watt/fixture_va).") },
                    { "load_kva", Prop("number", "Apparent load in kVA.") },
                    { "load_hp", Prop("number", "Motor power in Horsepower (HP).") },
                    { "load_amps", Prop("number", "Direct load current in Amperes.") },
                    { "fixture_count", Prop("number", "Number of fixtures/luminaires on the circuit (use with fixture_watt or fixture_va for exact deterministic total load).") },
                    { "fixture_watt", Prop("number", "Actual active power per fixture in Watts (e.g. 40 for 40W lamp).") },
                    { "fixture_va", Prop("number", "Apparent power per fixture in VA when active Wattage is unknown.") },
                    { "power_factor", Prop("number", "Power factor cos(phi), 0.4..1.0 (default 0.85 power / 0.90 lighting).") },
                    { "efficiency", Prop("number", "Efficiency 0.4..1.0 (default 1.0, or 0.88 for HP motors).") },
                    { "demand_factor", Prop("number", "Demand factor (default 1.0).") },
                    { "safety_factor", Prop("number", "Breaker safety multiplier (default 1.0, or 1.25 for motors/continuous).") },
                    { "breaker_a", Prop("number", "Optional explicit breaker rating In in Amps (otherwise auto-selected).") },
                    { "cable_size_mm2", Prop("number", "Optional explicit existing/tagged cable cross-section in mm2 (e.g. 6 for 4x6+6mm2) to verify ampacity & VD% using that exact cable instead of auto-sizing smaller/larger.") },
                    { "pe_size_mm2", Prop("number", "Optional explicit PE conductor size in mm2 (e.g. 6).") },
                    { "parallel_runs", Prop("integer", "Optional number of parallel cable runs when evaluating an existing cable (default 1).") },
                    { "cable_designation", Prop("string", "Optional explicit cable designation string to preserve in output (e.g. '4x6+6mm2 Cu/XLPE').") },
                    { "length_m", Prop("number", "One-way cable route length in meters (default 25).") },
                    { "material", Prop("string", "Conductor material: 'Cu' (default) or 'Al'.") },
                    { "insulation", Prop("string", "Cable insulation: 'XLPE' (90C, default) or 'PVC' (70C).") },
                    { "install_method", Prop("string", "Installation method: 'tray' (default), 'conduit', 'buried', or 'free_air'.") },
                    { "ambient_temp_c", Prop("number", "Ambient temperature in Celsius (default 40C for Egypt/MENA).") },
                    { "grouped_circuits", Prop("integer", "Number of grouped touching circuits for Cg derating (default 1).") },
                    { "derating_factor", Prop("number", "Optional explicit combined derating factor overriding Ca*Cg.") },
                    { "max_vd_percent", Prop("number", "Maximum permitted voltage drop % (default 3% lighting, 5% power).") },
                    { "source_isc_ka", Prop("number", "Optional upstream 3-phase short-circuit current at panel/source in kA.") },
                    { "transformer_kva", Prop("number", "Optional supply transformer rating in kVA (used to compute source Isc if source_isc_ka is omitted).") },
                    { "transformer_uk_percent", Prop("number", "Optional transformer impedance uk% (default 6.0%).") },
                    { "fault_time_sec", Prop("number", "Protective device fault clearing time in seconds for adiabatic check (default 0.1s).") },
                    { "circuits", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional array of circuit objects (each with name, load_kw/load_kva/load_hp/load_amps or fixture_count + fixture_watt/fixture_va, length_m, etc.) to calculate a full panel/feeder schedule in one call." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "name", Prop("string", "Circuit or feeder name.") },
                                    { "load_type", Prop("string", "Load category: power, lighting, socket, motor, or feeder.") },
                                    { "phases", Prop("integer", "1 (default for lighting/socket) or 3 (default for power/motor/feeder).") },
                                    { "voltage_v", Prop("number", "Nominal voltage in Volts.") },
                                    { "load_kw", Prop("number", "Active load in kW.") },
                                    { "load_kva", Prop("number", "Apparent load in kVA.") },
                                    { "load_hp", Prop("number", "Motor power in HP.") },
                                    { "load_amps", Prop("number", "Direct load current in Amperes.") },
                                    { "fixture_count", Prop("number", "Number of fixtures/luminaires.") },
                                    { "fixture_watt", Prop("number", "Wattage per fixture (W).") },
                                    { "fixture_va", Prop("number", "Apparent VA per fixture.") },
                                    { "power_factor", Prop("number", "Power factor cos(phi).") },
                                    { "efficiency", Prop("number", "Efficiency.") },
                                    { "demand_factor", Prop("number", "Demand factor.") },
                                    { "safety_factor", Prop("number", "Breaker safety multiplier.") },
                                    { "breaker_a", Prop("number", "Optional explicit breaker rating In in Amps.") },
                                    { "cable_size_mm2", Prop("number", "Optional explicit cable cross-section in mm2 (e.g. 6).") },
                                    { "pe_size_mm2", Prop("number", "Optional explicit PE size in mm2.") },
                                    { "cable_designation", Prop("string", "Optional explicit cable designation.") },
                                    { "length_m", Prop("number", "One-way cable route length in meters.") },
                                    { "material", Prop("string", "Conductor material: Cu or Al.") },
                                    { "insulation", Prop("string", "Cable insulation: XLPE or PVC.") },
                                    { "install_method", Prop("string", "Installation method: tray, conduit, buried, or free_air.") },
                                    { "ambient_temp_c", Prop("number", "Ambient temperature in Celsius.") },
                                    { "grouped_circuits", Prop("integer", "Number of grouped touching circuits.") },
                                    { "derating_factor", Prop("number", "Optional explicit combined derating factor.") },
                                    { "max_vd_percent", Prop("number", "Maximum permitted voltage drop %.") }
                                })
                            }
                        }
                    },
                    { "draw_table", Prop("boolean", "Draw formatted Arabic/English calculation table on _AI_LV_CALC_TABLE in AutoCAD (default false).") },
                    { "table_position", Prop("string", "Table placement when draw_table=true: 'outside_right' (default), 'outside_left', 'outside_top', 'outside_bottom'.") },
                    { "export_excel", Prop("boolean", "Export formatted RTL Excel (.xlsx) calculation sheet (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx path.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_LV_CALC_TABLE table (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto drawn calculation table (default true).") }
                })));

            tools.Add(Tool("generate_panel_schedule_and_sld",
                "Generate an IEC 60364 / ECP balanced 3-phase (R/Y/B) Electrical Panel Schedule table (_AI_PANEL_SCHEDULE), crisp vector Single Line Diagram (_AI_SLD), main incomer breaker + feeder sizing, spare ways, and optional RTL Excel (.xlsx) workbook directly from the drawing's circuits (via Spatial-Grid batch tracing) or explicit circuits array.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "panel_name", Prop("string", "Optional Panel name filter (e.g. 'LP-B3.2'; omit or 'ALL' to generate all detected panels).") },
                    { "layer_filter", Prop("string", "Optional wire layer filter when auto-tracing drawing circuits.") },
                    { "color_filter", Prop("string", "Optional wire color key filter (e.g. 'ACI:6').") },
                    { "use_selected", Prop("boolean", "Restrict auto-tracing to currently selected wire layer (default false: scans whole drawing).") },
                    { "fixture_va", Prop("number", "Nominal VA per fixture block when computing circuit load (default 40.0).") },
                    { "voltage_ln_v", Prop("number", "Phase-to-Neutral nominal voltage in Volts (default 220.0).") },
                    { "voltage_ll_v", Prop("number", "Line-to-Line nominal voltage in Volts (default 380.0).") },
                    { "power_factor", Prop("number", "Power factor cos(phi) (default 0.90).") },
                    { "demand_factor", Prop("number", "Overall panel demand factor applied to connected kVA for main feeder sizing (default 0.85).") },
                    { "spare_percent", Prop("number", "Percentage of spare breaker ways added per panel (default 20.0).") },
                    { "feeder_length_m", Prop("number", "Main incoming feeder cable run length in meters (default 30.0).") },
                    { "max_vd_percent", Prop("number", "Maximum permitted voltage drop % for branch lighting/circuits (default 3.0).") },
                    { "material", Prop("string", "Conductor material: 'Cu' (default) or 'Al'.") },
                    { "insulation", Prop("string", "Cable insulation: 'XLPE' (default) or 'PVC'.") },
                    { "install_method", Prop("string", "Installation method: 'conduit' (default), 'tray', 'buried', or 'free_air'.") },
                    { "ambient_temp_c", Prop("number", "Ambient temperature in Celsius (default 40.0).") },
                    { "circuits", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional explicit circuits array instead of auto-tracing the drawing." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "circuit_name", Prop("string", "Circuit identifier (e.g. 'LP-B3.2/1').") },
                                    { "panel_name", Prop("string", "Parent panel board name (e.g. 'LP-B3.2').") },
                                    { "load_va", Prop("number", "Connected load in VA.") },
                                    { "load_kva", Prop("number", "Connected load in kVA.") },
                                    { "load_kw", Prop("number", "Connected active load in kW.") },
                                    { "blocks_count", Prop("integer", "Fixture count when estimating VA from fixture_va.") },
                                    { "length_m", Prop("number", "Circuit route length in meters.") },
                                    { "phases", Prop("integer", "1 or 3 phases.") },
                                    { "load_type", Prop("string", "Optional category: lighting, power, socket, or motor.") }
                                })
                            }
                        }
                    },
                    { "draw_panel_schedule", Prop("boolean", "Draw formatted Panel Schedule table on _AI_PANEL_SCHEDULE (default true).") },
                    { "draw_sld", Prop("boolean", "Draw vector Single Line Diagram (busbar, breakers, R/Y/B drops, feeder tags) on _AI_SLD (default true).") },
                    { "table_position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "table_gap", Prop("number", "Optional spacing gap from main drawing extents.") },
                    { "title", Prop("string", "Optional custom title banner.") },
                    { "replace_existing", Prop("boolean", "Erase previous _AI_PANEL_SCHEDULE and _AI_SLD entities before drawing (default true).") },
                    { "source", Prop("string", "Circuit source mode: 'auto' (default: scans drawing and merges locked circuits), 'saved_memory' (builds directly from merged saved/verified circuits across Lighting+Power DWGs in project_database in numeric order), or 'drawing'.") },
                    { "approved_only", Prop("boolean", "When source='saved_memory', include only circuits approved during Guided Inventory or user-locked (default false).") },
                    { "strict_legend_specs", Prop("boolean", "If true, NEVER assume 40 VA for blocks missing from Project Legend Spec DB; halt and ask the engineer via needs_user_specs/missing_spec_blocks (default false for compatibility; guided_circuit_inventory defaults true).") },
                    { "export_excel", Prop("boolean", "Export Panel Schedule to formatted RTL Excel .xlsx workbook (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path.") },
                    { "zoom", Prop("boolean", "Zoom AutoCAD viewport onto generated schedule/SLD (default true).") }
                })));

            tools.Add(Tool("audit_electrical_drawing",
                "Run a deterministic Consulting Electrical QA Audit across the active AutoCAD drawing: detects disconnected/orphan fixtures (ORPHAN_FIXTURE), overloaded circuits (OVERLOADED_CIRCUIT), duplicate circuit names (DUPLICATE_CIRCUIT_NAME), voltage drop exceeding IEC/ECP limit on minimum wire size (VOLTAGE_DROP_EXCEEDED with upsized cable recommendation), unnamed/open-end circuits (UNNAMED_CIRCUIT), and INSUNITS scale mismatches (UNIT_SCALE_MISMATCH). Draws color-coded QA markers and Arabic/English audit table on _AI_ELECTRICAL_QA with full Undo and optional RTL Excel export.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "layer_filter", Prop("string", "Optional wire layer pattern filter.") },
                    { "color_filter", Prop("string", "Optional wire color key filter.") },
                    { "use_selected", Prop("boolean", "Restrict scan to selected wire layer (default false: audits entire drawing).") },
                    { "fixture_va", Prop("number", "Nominal VA per fixture block (default 40.0).") },
                    { "max_circuit_va", Prop("number", "Maximum VA allowed per circuit before flagging OVERLOADED_CIRCUIT (default 1800.0).") },
                    { "max_fixtures_per_circuit", Prop("integer", "Maximum fixtures allowed per circuit before flagging overload (default 18).") },
                    { "min_cable_mm2", Prop("number", "Assumed branch wire size in mm2 when checking voltage drop limit (default 1.5).") },
                    { "max_vd_percent", Prop("number", "Maximum permitted branch voltage drop % (default 3.0).") },
                    { "voltage_ln_v", Prop("number", "Phase-to-Neutral voltage in Volts (default 220.0).") },
                    { "power_factor", Prop("number", "Assumed branch power factor (default 0.90).") },
                    { "draw_markers", Prop("boolean", "Draw severity-colored circles and [CODE] callouts at failing locations on _AI_ELECTRICAL_QA (default true).") },
                    { "draw_report_table", Prop("boolean", "Draw Arabic/English QA Audit Summary table on _AI_ELECTRICAL_QA (default true).") },
                    { "table_position", Prop("string", "'outside_right' (default), 'outside_left', 'outside_top', or 'outside_bottom'.") },
                    { "table_gap", Prop("number", "Optional spacing gap from main drawing extents.") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_ELECTRICAL_QA markers and table (default true).") },
                    { "export_excel", Prop("boolean", "Export full QA Audit findings to RTL Excel .xlsx workbook (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx path.") },
                    { "zoom", Prop("boolean", "Zoom onto drawn QA Audit table (default true).") }
                })));

            tools.Add(Tool("manage_project_legend_db",
                "Manage the persistent on-disk Project Legend Specification, Photometric & Fixture Database (saved under %LOCALAPPDATA%\\AI-Engineer\\project_db and mirrored beside the DWG as .ai-engineer-project-db.json): extract fixture blocks, Legend tags, descriptions, Watt/VA, Lumens (lm), Efficacy (lm/W), Dimensions (WxL / Ø), CCT, CRI, IP rating, Beam Angle, Mounting Type, and 'AS ABOVE' inheritance directly from the drawing's Legend or selected Legend entities, inspect/search the catalog, store verified block specs, and import/export via Excel (.xlsx).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Action to perform: 'get_catalog' (default), 'find_item', 'search', 'extract_from_drawing', 'extract_from_selection', 'set_item', 'set_items', 'export_excel', 'import_excel', or 'clear_catalog'.") },
                    { "query", Prop("string", "Search query / Legend description text for action='find_item'/'search' (or filtering 'get_catalog') returning matching blocks, Watt specs, and live placed_count/total_watt.") },
                    { "include_counts", Prop("boolean", "Include fast live ModelSpace placed_count and total_watt/total_va per matched Legend item.") },
                    { "block_name", Prop("string", "Target CAD block name for 'set_item' or filter for 'get_catalog'.") },
                    { "legend_tag", Prop("string", "Short Legend symbol tag (e.g. 'F1', 'A1', 'L2').") },
                    { "description", Prop("string", "Engineering description text from legend for 'set_item'.") },
                    { "watt", Prop("number", "Exact active wattage per fixture block in Watts (W) for 'set_item'.") },
                    { "va", Prop("number", "Apparent power per fixture block in VA for 'set_item' when Watt is omitted.") },
                    { "lumens", Prop("number", "Total luminous flux per luminaire in Lumens (lm).") },
                    { "efficacy_lm_w", Prop("number", "Luminous efficacy in lm/W (30..250) used when Lumens is derived from Watts.") },
                    { "width_m", Prop("number", "Luminaire physical width/diameter in meters.") },
                    { "length_m", Prop("number", "Luminaire physical length in meters.") },
                    { "height_m", Prop("number", "Luminaire physical height/depth in meters.") },
                    { "beam_angle_deg", Prop("number", "Photometric beam angle in degrees (10..180).") },
                    { "cct_kelvin", Prop("integer", "Correlated Color Temperature in Kelvin (e.g. 3000, 4000, 6500).") },
                    { "cri", Prop("integer", "Color Rendering Index Ra/CRI (50..100).") },
                    { "ip_rating", Prop("string", "Ingress protection code (e.g. 'IP44', 'IP65').") },
                    { "mounting_type", Prop("string", "Mounting type: 'Recessed', 'Surface', 'Suspended', 'Wall', 'Highbay', or 'Waterproof'.") },
                    { "ies_path", Prop("string", "Optional default .ies/.ldt photometry file path for this luminaire.") },
                    { "voltage_v", Prop("number", "Nominal voltage in Volts (e.g. 220, 230, 380).") },
                    { "power_factor", Prop("number", "Optional block power factor cos(phi) (0.4..1.0).") },
                    { "is_emergency", Prop("boolean", "Whether this block is an emergency/backup fixture.") },
                    { "category", Prop("string", "Optional load category filter or assignment: 'lighting', 'socket', 'hvac', 'motor', or 'panel'.") },
                    { "source", Prop("string", "Optional origin tag (defaults to 'user_verified' for set_item).") },
                    { "items", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Batch array of block specification objects for action='set_items'." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "block_name", Prop("string", "CAD block name.") },
                                    { "legend_tag", Prop("string", "Short Legend symbol tag.") },
                                    { "description", Prop("string", "Engineering specification text.") },
                                    { "watt", Prop("number", "Active Wattage (W).") },
                                    { "va", Prop("number", "Apparent VA.") },
                                    { "lumens", Prop("number", "Luminous flux (lm).") },
                                    { "efficacy_lm_w", Prop("number", "Efficacy (lm/W).") },
                                    { "width_m", Prop("number", "Width in meters.") },
                                    { "length_m", Prop("number", "Length in meters.") },
                                    { "height_m", Prop("number", "Height in meters.") },
                                    { "beam_angle_deg", Prop("number", "Beam angle in degrees.") },
                                    { "cct_kelvin", Prop("integer", "CCT Kelvin.") },
                                    { "cri", Prop("integer", "CRI/Ra.") },
                                    { "ip_rating", Prop("string", "IP rating.") },
                                    { "mounting_type", Prop("string", "Mounting type.") },
                                    { "ies_path", Prop("string", "Optional IES/LDT path.") },
                                    { "voltage_v", Prop("number", "Voltage (V).") },
                                    { "power_factor", Prop("number", "Power factor.") },
                                    { "is_emergency", Prop("boolean", "Emergency flag.") },
                                    { "category", Prop("string", "Category.") }
                                })
                            }
                        }
                    },
                    { "overwrite_verified", Prop("boolean", "Whether extract_from_drawing/extract_from_selection overwrites user_verified entries (default false).") },
                    { "visible_only", Prop("boolean", "Only scan visible layers when extracting from drawing (default true).") },
                    { "export_excel", Prop("boolean", "Also export the Project Legend DB catalog to RTL Excel .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional Excel .xlsx path for export_excel or import_excel.") },
                    { "sheet_name", Prop("string", "Optional Excel worksheet name for import_excel.") }
                })));

            tools.Add(Tool("capture_visual_view",
                "Render a crisp high-resolution vector PNG image directly from AutoCAD entities (currently selected area, active viewport, explicit bbox, or whole drawing) preserving colors, block geometry, exact DBText/MText/Attributes, dashed cyan selection frames, and non-overlapping [BlockName] badges, and attach the image visually for multimodal inspection.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "scope", Prop("string", "Capture region: 'auto' (selection if non-empty, else active viewport, else extents), 'selection', 'viewport', 'bbox', or 'extents'.") },
                    { "bbox", ArrProp("number", "Explicit 2D capture box [minX, minY, maxX, maxY] when scope='bbox'.") },
                    { "handles", ArrProp("string", "Optional explicit entity hex handles to frame.") },
                    { "padding_ratio", Prop("number", "Margin padding ratio around target region, 0.02..0.50 (default 0.12).") },
                    { "max_dimension_px", Prop("integer", "Longest image side in pixels, 640..2400 (default 1600).") },
                    { "include_surrounding", Prop("boolean", "Render surrounding visible text/geometry inside the padded box around selected entities (default true, essential when inspecting partial Legend selections).") },
                    { "highlight_selection", Prop("boolean", "Draw subtle dashed cyan boxes around explicitly selected entities (default true).") },
                    { "annotate_block_names", Prop("boolean", "Overlay compact non-overlapping [BlockName] pill badges next to visible named blocks (default true).") },
                    { "save_path", Prop("string", "Optional destination PNG file path (defaults to %LOCALAPPDATA%\\AI-Engineer\\visual_captures).") }
                })));

            tools.Add(Tool("design_panel_manufacturing_layout",
                "Design, snap, resize, trace, inspect depth layers, and draw a complete IEC 61439 industrial panel manufacturing assembly in 2D (GA + Side Cross-Section + CNC Mounting Plate Drilling + ACADE attributes), 8 ordered Z-depth 3D Solid3d layers (_AI_3D_00_ENCLOSURE .. _AI_3D_07_DOOR_DEADFRONT), dynamic grip-stretchable Cu busbars + Z-bend droppers + Comb busbars, interactive wire/device tracer, and bidirectional SLD <-> 2D/3D Panel synchronization.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "mode", Prop("string", "Mode: 'auto_2d_and_3d' (default), '2d_only', '3d_from_2d', 'snap_and_reroute', 'resize_busbar', 'trace_connections', 'sld_from_panel', 'panel_from_sld', or 'set_view_preset'.") },
                    { "panel_name", Prop("string", "Panel tag/name (e.g. 'MDB-01', 'MCC-1').") },
                    { "manufacturer", Prop("string", "Preferred switchgear vendor: 'Schneider Electric' (default), 'ABB', or 'Siemens'.") },
                    { "cable_entry", Prop("string", "Field cable entry side: 'bottom' (default) or 'top'.") },
                    { "source", Prop("string", "Input source when components[] is omitted: 'auto', 'saved_memory', 'circuits_only', or 'from_2d_layout'.") },
                    { "trace_target", Prop("string", "Wire number (e.g. 'W-02') or device tag (e.g. 'QF2', 'KM1') for mode='trace_connections' (uses active selection if omitted).") },
                    { "target_busbar_size", Prop("string", "Requested Cu busbar size (e.g. '28x6', '30x5', '40x10') for mode='resize_busbar' — snapped to nearest standard DIN 43671 size.") },
                    { "target_amps", Prop("number", "Optional target Amps for mode='resize_busbar' when dimension string is omitted.") },
                    { "view_preset", Prop("string", "Depth visibility preset for mode='set_view_preset': 'full_assembly', 'busbars_only', 'wiring_uncovered', 'no_door', 'cnc_drilling_only', 'components_only', '2d_only', or '3d_only'.") },
                    { "use_comb_busbar", Prop("boolean", "Add 1P/3P Cu Comb Busbar bridge across contiguous DIN-rail MCB rows (default true).") },
                    { "draw_side_section", Prop("boolean", "Draw 2D Side Cross-Section View with Z-depth stack & Door Clearance mm (default true).") },
                    { "draw_cnc_drilling", Prop("boolean", "Draw workshop CNC Mounting Plate M4/M5/M6 drill holes on _AI_CNC_DRILLING (default true).") },
                    { "ambient_temp_c", Prop("number", "Panel installation ambient temperature in C (default 35.0).") },
                    { "max_internal_temp_c", Prop("number", "Maximum permissible top internal panel temperature in C per IEC 61439 (default 55.0).") },
                    { "spare_percent", Prop("number", "Reserved spare DIN rail capacity percentage 10..50 (default 20.0).") },
                    { "incomer_amps", Prop("number", "Optional explicit main incomer rated current in Amps.") },
                    { "fault_ka", Prop("number", "Design short-circuit withstand rating in kA (default 25.0).") },
                    { "vault_dir", Prop("string", "Optional custom directory containing <part_number>.dwg / .step 3D CAD models from TraceParts or vendor libraries.") },
                    { "units_scale", Prop("number", "Optional mm-to-drawing-unit scale override (auto-detected from INSUNITS; defaults to 1.0 for mm panel drawings or 0.001 for Meter plans).") },
                    { "components", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional explicit list of panel switchgear components with optional Part Numbers, custom dimensions, and series connected_to targets." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "tag", Prop("string", "Device tag such as 'QFMAIN', 'QF1', 'KM1', 'VFD1'.") },
                                    { "part_number", Prop("string", "Catalog part number (e.g. 'LV429630', 'A9F74116', 'ATV320U22N4C', 'LC1D18M7').") },
                                    { "manufacturer", Prop("string", "Component vendor override.") },
                                    { "category", Prop("string", "One of: 'acb', 'mccb', 'mcb', 'contactor', 'vfd', 'psu', 'terminal'.") },
                                    { "poles", Prop("integer", "Pole count: 1 or 3.") },
                                    { "rating_a", Prop("number", "Rated current in Amps.") },
                                    { "qty", Prop("integer", "Quantity (default 1).") },
                                    { "width_mm", Prop("number", "Optional custom width override in mm.") },
                                    { "height_mm", Prop("number", "Optional custom height override in mm.") },
                                    { "depth_mm", Prop("number", "Optional custom depth override in mm.") },
                                    { "heat_loss_w", Prop("number", "Optional power heat dissipation in Watts.") },
                                    { "circuit_name", Prop("string", "Associated circuit tag.") },
                                    { "phase", Prop("string", "Phase assignment: 'R', 'Y', 'B', or 'RYB'.") },
                                    { "cable_mm2", Prop("number", "Outgoing conductor cross-section in mm2.") },
                                    { "wire_no", Prop("string", "Optional explicit wire ferrule number.") },
                                    { "connected_to", Prop("string", "Optional downstream device tag for series chains (e.g. QF2 -> 'KM1', KM1 -> 'VFD1').") }
                                })
                            }
                        }
                    },
                    { "circuits", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional circuit load definitions to auto-balance and convert into switchgear parts when components[] is omitted." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "name", Prop("string", "Circuit name.") },
                                    { "load_kw", Prop("number", "Connected load in kW.") },
                                    { "load_va", Prop("number", "Connected load in VA.") },
                                    { "phases", Prop("integer", "1 or 3.") },
                                    { "length_m", Prop("number", "Route length in meters.") }
                                })
                            }
                        }
                    },
                    { "draw_bom_table", Prop("boolean", "Draw formatted BOM & From-To Wire schedule on _AI_PANEL_BOM_TABLE (default true).") },
                    { "export_excel", Prop("boolean", "Export BOM + From-To Wire & Ferrule Cut List to RTL Excel .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path.") },
                    { "replace_existing", Prop("boolean", "Erase previous _AI_PANEL_2D_LAYOUT and _AI_3D_* entities before drawing (default true).") },
                    { "zoom", Prop("boolean", "Zoom AutoCAD viewport onto generated 2D/3D panel assembly (default true).") }
                })));

            tools.Add(Tool("guided_circuit_inventory",
                "Interactive Guided Circuit-by-Circuit & Panel-by-Panel Inventory Wizard with engineer supervision, forward auto-trace completion, exclusion memory, XData (AIENG_CIRCUIT_TAG) persistent circuit tagging across COPY/MOVE, instant saved-circuit recall for editing ('recall'), cross-plan Lighting+Power numeric merging (across sibling DWGs via project_database.json), strict zero-hallucination Legend Watt/VA gate, random on-demand circuit inspection (`inspect_selection`), coverage & missing-circuit gap auditing (`audit_remaining`), and merged Panel Schedule + SLD + Excel export.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Wizard action: 'start' (scan & focus first unapproved circuit), 'status', 'add_selection' (add missed lines/blocks and auto-trace forward), 'remove_selection' (exclude wrong curves/blocks permanently from refresh), 'refresh' (re-trace & recalculate keeping exclusions), 'rename' (update circuit_name/panel_name/discipline), 'approve_next' (aliases 'ok'/'approve': verify specs, stamp XData AIENG_CIRCUIT_TAG, lock & save, draw stacked panel board in numeric order, and jump to next circuit), 'recall' (aliases 'edit'/'edit_circuit'/'open'/'show': reload any saved circuit into active wizard with add/remove/refresh/approve controls, recovering handles via XData scan if copied), 'skip', 'jump' (by circuit_name or 1-based index), 'stop', 'inspect_selection' (random ad-hoc circuit inspection without changing active queue), 'audit_remaining' (highlight un-inventoried fixtures and report missing circuit numbers per panel), or 'export_merged_panels' (unified Lighting+Power Panel Schedule + SLD + Excel).") },
                    { "discipline", Prop("string", "Filter circuits by discipline during 'start' or set for 'rename'/'inspect_selection': 'lighting', 'power', or 'all' (default: lighting first, then power; merges into numeric panel order).") },
                    { "panel_filter", Prop("string", "Optional Panel name filter for 'start' or 'export_merged_panels' (e.g. 'DB-1').") },
                    { "circuit_name", Prop("string", "Target circuit tag for 'recall', 'jump', 'rename', or 'inspect_selection' (e.g. 'DB-1/5').") },
                    { "panel_name", Prop("string", "Target panel name for 'rename', 'inspect_selection', or 'export_merged_panels'.") },
                    { "index", Prop("integer", "1-based queue index for action='jump'.") },
                    { "handles", ArrProp("string", "Optional explicit entity hex handles for 'add_selection', 'remove_selection', or 'inspect_selection' (defaults to active AutoCAD selection).") },
                    { "strict_legend_specs", Prop("boolean", "Strict zero-hallucination gate: NEVER assume 40 VA if any fixture block is missing from Project Legend Spec DB; halt & ask engineer instead (default true).") },
                    { "allow_pending_specs", Prop("boolean", "Explicit override allowing approval/save even when missing_spec_blocks exist (default false).") },
                    { "include_already_approved", Prop("boolean", "Include previously approved circuits when restarting inventory (default false).") },
                    { "mix_disciplines", Prop("boolean", "When discipline='all', interleave lighting and power strictly by circuit number during queue walk instead of finishing lighting first (default false).") },
                    { "auto_draw_board", Prop("boolean", "Automatically render/update the numerically stacked per-panel board on _AI_BLOCK_LEGEND on each approval (default true).") },
                    { "save_to_panel", Prop("boolean", "For action='inspect_selection': save inspected random circuit directly into its numeric panel slot in project DB and stamp XData AIENG_CIRCUIT_TAG (default false).") },
                    { "follow_connected", Prop("boolean", "For action='inspect_selection': follow connected wires and blocks from the selected seed (default true).") },
                    { "highlight", Prop("boolean", "For action='audit_remaining': draw red highlight rings on un-inventoried orphan fixtures and select them in AutoCAD (default true).") },
                    { "export_excel", Prop("boolean", "For action='export_merged_panels': export merged Panel Schedule workbook to .xlsx (default true).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path for merged export.") },
                    { "zoom", Prop("boolean", "Zoom AutoCAD viewport onto current circuit or orphan fixtures (default true).") }
                }, new string[] { "action" })));

            tools.Add(Tool("build_distribution_network_and_sld",
                "Build full project MV/LV electrical distribution hierarchy (RMU -> Transformer -> MDB -> Standby Generator + ATS -> SMDB -> DB / Feeder Pillar / Landscape Lighting Pole), discover cable routing in AutoCAD or hydrate saved panel demand loads from project_database.json (with strict missing-load gate), perform deterministic IEC 60364 / IEC 60909 / ECP sizing (transformer kVA & % loading, MV cable, generator kVA, 4P ATS, feeder breakers/cables, cumulative voltage drop %, and bus Isc kA including buried landscape feeders), draw native Master SLD (_AI_MASTER_SLD) + Feeder Schedule (_AI_FEEDER_SCHEDULE) with Undo, and export multi-sheet Excel workbook (.xlsx).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "source", Prop("string", "Topology source: 'auto' (default: scan CAD routing first, else synthesize from project DB), 'drawing_routing', 'merged_project', or 'explicit'.") },
                    { "use_selected", Prop("boolean", "Restrict CAD routing scan to currently selected entities (default false).") },
                    { "strict_loads", Prop("boolean", "Halt and return blocked_for_missing_loads if any downstream DB, feeder pillar, or landscape pole lacks measured/explicit load (default true).") },
                    { "allow_missing_loads", Prop("boolean", "Explicit override to allow 0 kVA placeholder nodes when strict_loads is enabled (default false).") },
                    { "draw_in_cad", Prop("boolean", "Draw Master SLD on _AI_MASTER_SLD and Master Feeder Schedule table on _AI_FEEDER_SCHEDULE (default true).") },
                    { "replace_existing", Prop("boolean", "Replace previous _AI_MASTER_SLD and _AI_FEEDER_SCHEDULE entities before redrawing (default true).") },
                    { "export_excel", Prop("boolean", "Export multi-sheet Excel workbook (Master Summary, Master Feeder Schedule, Transformer & ATS, Landscape Feeders) to .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx file path.") },
                    { "zoom", Prop("boolean", "Zoom AutoCAD viewport onto generated Master SLD & Feeder Schedule (default true).") },
                    { "default_feeder_length_m", Prop("number", "Fallback feeder route length in meters when not measured in CAD or specified per node (default 25).") },
                    { "riser_allowance_m", Prop("number", "Vertical riser allowance in meters added to CAD-traced cable routing runs (default 4).") },
                    { "max_total_vd_percent", Prop("number", "Maximum permitted cumulative voltage drop % from transformer/MDB to furthest panel or landscape pole (default 5.0).") },
                    { "include_rmu", Prop("boolean", "Include upstream 11kV Ring Main Unit when synthesizing distribution tree from project DB (default true).") },
                    { "include_generator_ats", Prop("boolean", "Include Standby Generator + ATS branch even if no emergency panels were tagged yet (default false).") },
                    { "transformer_kva", Prop("number", "Optional explicit transformer standard rating override in kVA.") },
                    { "title", Prop("string", "Optional custom title for Master SLD and Feeder Schedule.") },
                    { "nodes", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional explicit distribution tree nodes ordered from upstream to downstream." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "name", Prop("string", "Equipment or panel tag (e.g. 'RMU-1', 'TX-1', 'MDB-1', 'GEN-1', 'ATS-1', 'SMDB-1', 'DB-1', 'FP-LAND-1', 'POLE-1').") },
                                    { "kind", Prop("string", "Node type: 'rmu', 'transformer', 'generator', 'ats', 'mdb', 'smdb', 'db', 'feeder_pillar', 'landscape_pole', or 'motor_load'.") },
                                    { "parent", Prop("string", "Upstream parent equipment/panel name.") },
                                    { "feeder_length_m", Prop("number", "One-way feeder cable length in meters.") },
                                    { "load_kw", Prop("number", "Direct active demand/connected load in kW (omit to hydrate downstream DBs or project DB).") },
                                    { "load_kva", Prop("number", "Direct apparent load in kVA.") },
                                    { "demand_factor", Prop("number", "Demand/diversity factor applied at this node.") },
                                    { "power_factor", Prop("number", "Power factor cos(phi) (default 0.85).") },
                                    { "phases", Prop("integer", "Number of phases: 3 (default) or 1.") },
                                    { "voltage_v", Prop("number", "Nominal voltage in Volts (default 380 for 3P, 220 for 1P).") },
                                    { "install_method", Prop("string", "Installation method: 'tray', 'buried', 'conduit', or 'free_air'.") },
                                    { "ambient_temp_c", Prop("number", "Ambient or soil temperature in Celsius (default 40C indoor / 35C buried).") },
                                    { "grouped_circuits", Prop("integer", "Number of grouped circuits/cables for Cg derating (default 1).") },
                                    { "material", Prop("string", "Conductor material: 'CU' or 'AL'.") },
                                    { "insulation", Prop("string", "Insulation type: 'XLPE' or 'PVC'.") },
                                    { "max_vd_percent", Prop("number", "Maximum permitted feeder voltage drop % for this segment.") },
                                    { "transformer_kva", Prop("number", "Explicit transformer rating in kVA for transformer nodes.") },
                                    { "impedance_pct", Prop("number", "Transformer impedance uk% (default 5.0%).") },
                                    { "hv_voltage_kv", Prop("number", "Primary MV voltage in kV for MV cable sizing (default 11.0).") },
                                    { "mv_fault_mva", Prop("number", "MV grid short-circuit level in MVA (default 250).") },
                                    { "is_emergency", Prop("boolean", "Mark node as emergency/essential standby-backed load.") },
                                    { "is_landscape", Prop("boolean", "Mark node as outdoor/landscape feeder (defaults install_method to buried).") }
                                }, new string[] { "name" }) }
                        }
                    }
                })));

            tools.Add(Tool("design_architectural_floorplan",
                "Deterministic Egyptian-Code parametric architectural floor-plan engine (zero raw-coordinate overlap): validates mathematical dimension closure (`validate_only`), solves banded room grids + sub-rows with exact wall thickness (default 0.20m), cuts real door openings out of double-line walls with swing arcs, runs a mandatory BFS connectivity gate from Main Entrance (no bedroom-through-bedroom or trapped bathrooms), places >=10% exterior ventilation windows, draws clean `A-ROOMS` boundaries for lighting/DIALux/MEP tools, and adds dimensions & optional front garden.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "'validate_only' (Stage 0 mathematical & topology check before drawing) or 'build' (default).") },
                    { "building_type", Prop("string", "Building template for auto_layout: 'residential' (default), 'school', or 'hospital'.") },
                    { "auto_layout", Prop("boolean", "Set true (or omit bands/rooms with total_area_m2 + building_type/bedrooms) to let the Egyptian-Code deterministic architectural solver automatically generate an optimal non-overlapping zoned floor plan.") },
                    { "total_area_m2", Prop("number", "Target total building area in m2 (e.g. 96, 150, 260 for residential; 450+ for school; 500+ for hospital) used with auto_layout.") },
                    { "bedrooms", Prop("integer", "Number of bedrooms (1..6) for residential auto_layout.") },
                    { "classrooms", Prop("integer", "Number of classrooms (2..8) for school auto_layout.") },
                    { "wards", Prop("integer", "Number of inpatient wards (1..4) for hospital auto_layout.") },
                    { "operating_rooms", Prop("integer", "Number of operating theatres (0..2) for hospital auto_layout.") },
                    { "bathrooms", Prop("integer", "Number of bathrooms (1..3) for auto_layout.") },
                    { "has_kitchen", Prop("boolean", "Include kitchen in auto_layout (default true).") },
                    { "has_living", Prop("boolean", "Include shared living hall in auto_layout (default true for >=115m2).") },
                    { "has_entrance", Prop("boolean", "Include entrance foyer in auto_layout (default true).") },
                    { "total_width_m", Prop("number", "Total building footprint width X in meters (e.g. 16.0).") },
                    { "total_depth_m", Prop("number", "Total building footprint depth Y in meters (e.g. 16.25).") },
                    { "wall_thickness_m", Prop("number", "Wall thickness in meters (default 0.20 = 20cm).") },
                    { "door_width_m", Prop("number", "Default door opening width in meters for all doors in this sketch/plan (e.g. 1.0).") },
                    { "sketch_mode", Prop("boolean", "Set true when tracing a hand sketch ('كروكي') verbatim: supports L-shaped vertices_m polygons, touching centerline coordinates, explicit_doors/explicit_windows placement, and relaxes Egyptian-Code privacy blocks into advisory warnings.") },
                    { "auto_connect_circulation", Prop("boolean", "When sketch_mode=true and explicit_doors is supplied, set false (default) to avoid adding extra doors between circulation rooms.") },
                    { "preview_only", Prop("boolean", "If true, places generated entities on red _AI_PREVIEW_REVIEW with original layer metadata so 'تمام' commits them to A-WALLS/A-ROOMS/etc.") },
                    { "coordinate_mode", Prop("string", "'auto' (default, detects touching wall-centerline vs clear-gap coords), 'centerline', or 'clear'.") },
                    { "draw_windows", Prop("boolean", "Draw exterior windows (default true; set false if sketch explicitly wants walls & doors only).") },
                    { "entrance_side", Prop("string", "Main entrance exterior side: 'south' (front, default), 'north', 'east', or 'west'.") },
                    { "auto_balance", Prop("boolean", "Proportionally balance flexible bands/cells to close total dimensions cleanly (default true).") },
                    { "origin_m", ArrProp("number", "Optional [x, y] origin in meters (default [0, 0]).") },
                    { "front_garden", ObjSchema(new Dictionary<string, object>
                        {
                            { "width_m", Prop("number", "Garden width in meters.") },
                            { "depth_m", Prop("number", "Garden depth in meters.") },
                            { "label", Prop("string", "Garden label.") }
                        })
                    },
                    { "bands", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Horizontal bands from South (front) to North (back), or top-to-bottom if from_top=true." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "depth_m", Prop("number", "Clear interior band depth in meters (omit or 0 for auto-fit).") },
                                    { "cells", new Dictionary<string, object>
                                        {
                                            { "type", "array" },
                                            { "description", "Left-to-right rooms inside this band." },
                                            { "items", ObjSchema(new Dictionary<string, object>
                                                {
                                                    { "name", Prop("string", "Room label (e.g. 'غرفة نوم 5', 'الاستقبال', 'الصالة المشتركة').") },
                                                    { "category", Prop("string", "Category: 'reception', 'living', 'corridor', 'lobby', 'kitchen', 'bathroom', 'guest_wc', 'bedroom', 'master_bedroom', 'ensuite', 'dressing', 'storage', 'staircase'.") },
                                                    { "width_m", Prop("number", "Clear interior width in meters (omit or 0 for auto-fit).") },
                                                    { "ensuite_for", Prop("string", "Optional master bedroom name for ensuite bath.") },
                                                    { "sub_rows", new Dictionary<string, object>
                                                        {
                                                            { "type", "array" },
                                                            { "description", "Optional vertical sub-rooms stacked inside this column (South to North)." },
                                                            { "items", ObjSchema(new Dictionary<string, object>
                                                                {
                                                                    { "name", Prop("string", "Sub-room name.") },
                                                                    { "category", Prop("string", "Sub-room category.") },
                                                                    { "depth_m", Prop("number", "Clear interior depth in meters.") }
                                                                }, new string[] { "name" }) }
                                                        }
                                                    }
                                                }) }
                                        }
                                    }
                                }, new string[] { "cells" }) }
                        }
                    },
                    { "rooms", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Explicit rooms for custom/irregular/L-shaped sketches: either [x_m, y_m, width_m, depth_m] OR rectilinear polygon vertices_m: [[x,y], ...]." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "name", Prop("string", "Room name.") },
                                    { "category", Prop("string", "Room category.") },
                                    { "x_m", Prop("number", "Min X in meters (rectangle mode).") },
                                    { "y_m", Prop("number", "Min Y in meters (rectangle mode).") },
                                    { "width_m", Prop("number", "Width in meters (rectangle mode).") },
                                    { "depth_m", Prop("number", "Depth in meters (rectangle mode).") },
                                    { "vertices_m", new Dictionary<string, object> { { "type", "array" }, { "description", "Optional closed rectilinear polygon points [[x,y],...] in meters for L-shaped/stepped wings." }, { "items", ArrProp("number", "[x_m, y_m] vertex.") } } }
                                }, new string[] { "name" }) }
                        }
                    },
                    { "explicit_doors", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional explicit door links overriding automatic zoning." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "from", Prop("string", "Source room name/id or 'EXTERIOR'.") },
                                    { "to", Prop("string", "Target room name/id.") },
                                    { "side", Prop("string", "Wall side relative to 'to' room: 'north', 'south', 'east', or 'west'.") },
                                    { "width_m", Prop("number", "Door opening width in meters.") },
                                    { "offset_m", Prop("number", "Optional distance in meters from the start of the wall.") },
                                    { "position", Prop("string", "Optional wall placement: 'start', 'center', or 'end'.") },
                                    { "hinge_end", Prop("string", "Optional hinge end: 'start' or 'end'.") },
                                    { "swing_into", Prop("string", "Optional swing direction: 'to' (default) or 'from'.") },
                                    { "open_passage", Prop("boolean", "True for open cased arch without door leaf.") }
                                }, new string[] { "from", "to" }) }
                        }
                    },
                    { "explicit_windows", new Dictionary<string, object>
                        {
                            { "type", "array" },
                            { "description", "Optional explicit window placements for hand sketches (when provided in sketch_mode, suppresses heuristic windows)." },
                            { "items", ObjSchema(new Dictionary<string, object>
                                {
                                    { "room", Prop("string", "Target room name or id.") },
                                    { "side", Prop("string", "Exterior wall side: 'north', 'south', 'east', or 'west'.") },
                                    { "width_m", Prop("number", "Window width in meters (default 1.20).") },
                                    { "height_m", Prop("number", "Window height in meters (default 1.25).") },
                                    { "offset_m", Prop("number", "Optional offset along exterior wall in meters.") }
                                }, new string[] { "room", "side" }) }
                        }
                    },
                    { "from_top", Prop("boolean", "Set true if bands are ordered North-to-South instead of South-to-North.") },
                    { "replace_existing", Prop("boolean", "Replace previous A-WALLS/A-ROOMS/A-DOORS-WINDOWS/A-GARDEN/A-TEXT/A-DIM entities (default true).") },
                    { "draw_dimensions", Prop("boolean", "Draw overall building dimensions on A-DIM (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto completed architectural plan (default true).") }
                })));

            tools.Add(Tool("create_dynamic_room",
                "Creates or updates a full interactive Dynamic Room using the unified Dynamic Architecture Engine inside AutoCAD: all 4 walls and corners have live cyan push/pull directional arrows and corner grips (L-shape in ANY corner, multiple U-notches anywhere, curved walls, per-wall or room thickness), real interactive Door & Window blocks with slide grips, cyan width arrows, thickness/depth control (AIENGDYNOPTHICK), adding extra windows/doors, and live auto-updating dimensions. When rooms already exist and replace_existing is false, calling action='create' automatically places a separate detached room spaced cleanly to the right (2m gap); only pass snap_to_room/snap_side if the user asks to attach a room directly onto the side of another room.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "'create' (default), 'update' (edits existing dynamic room in-place), or 'inspect' (lists dynamic rooms).") },
                    { "handle", Prop("string", "Optional handle of an existing dynamic room to update.") },
                    { "name", Prop("string", "Room label text (default 'غرفة').") },
                    { "width_m", Prop("number", "Clear interior room width in meters (default 5.0).") },
                    { "depth_m", Prop("number", "Clear interior room depth in meters (default 4.0).") },
                    { "wall_thickness_m", Prop("number", "Wall thickness in meters, 0.08..0.60 (default 0.20).") },
                    { "shape", Prop("string", "'rectangle' (default) or 'l_shape'.") },
                    { "notch_corner", Prop("string", "Corner for initial L-shape cutout: 'ne' (default), 'nw', 'se', or 'sw'.") },
                    { "notch_width_m", Prop("number", "Optional corner cutout width in meters for L-shape.") },
                    { "notch_depth_m", Prop("number", "Optional corner cutout depth in meters for L-shape.") },
                    { "has_door", Prop("boolean", "Include interactive Door Block (default true).") },
                    { "door_side", Prop("string", "Door wall side: 'south' (default), 'north', 'east', or 'west'.") },
                    { "door_width_m", Prop("number", "Door opening width in meters (default 1.00).") },
                    { "door_thickness_m", Prop("number", "Optional door frame/jamb thickness/depth in meters.") },
                    { "door_offset_m", Prop("number", "Clear distance from wall inner start to door opening in meters.") },
                    { "door_hinge_end", Prop("boolean", "Hinge at far end of opening instead of start (default false).") },
                    { "door_swing_out", Prop("boolean", "Door swings outward instead of inward (default false).") },
                    { "has_window", Prop("boolean", "Include interactive Window Block (default true).") },
                    { "window_side", Prop("string", "Window wall side: 'north' (default), 'south', 'east', or 'west'.") },
                    { "window_width_m", Prop("number", "Window opening width in meters (default 1.50).") },
                    { "window_thickness_m", Prop("number", "Optional window frame thickness/depth in meters.") },
                    { "window_offset_m", Prop("number", "Optional clear distance from wall inner start (-1 = centered).") },
                    { "draw_dimensions", Prop("boolean", "Draw auto-updating subtle dimensions (default true).") },
                    { "origin_m", ArrProp("number", "Optional [x, y] insertion origin in meters (default [0, 0]).") },
                    { "replace_existing", Prop("boolean", "Replace previous dynamic rooms before creating (default false).") },
                    { "zoom", Prop("boolean", "Zoom onto the dynamic room (default true).") }
                })));

            tools.Add(Tool("extract_sketch_from_cad",
                "Extract a rough architectural CAD sketch (LINE/LWPOLYLINE wall lines or closed room polylines + TEXT/MTEXT room labels) from the current AutoCAD selection or ModelSpace into structured rooms[] coordinates, and optionally build the clean architectural floorplan via design_architectural_floorplan(sketch_mode: true).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "selected_only", Prop("boolean", "Restrict extraction to currently selected AutoCAD entities (auto-used if selection is non-empty).") },
                    { "handles", ArrProp("string", "Optional explicit entity handles to extract.") },
                    { "wall_thickness_m", Prop("number", "Wall thickness in meters when build=true (default 0.20).") },
                    { "snap_tolerance_m", Prop("number", "Orthogonal line clustering tolerance in meters (default 0.10).") },
                    { "units_per_m", Prop("number", "Optional drawing units per meter override.") },
                    { "build", Prop("boolean", "If true, immediately draws the clean architectural plan via design_architectural_floorplan(sketch_mode: true).") },
                    { "preview_only", Prop("boolean", "If true and build=true, draws on _AI_PREVIEW_REVIEW in red for 'تمام' approval (default true).") },
                    { "replace_existing", Prop("boolean", "Replace previous A-WALLS/A-ROOMS layers when build=true (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto extracted floorplan when build=true (default true).") }
                })));

            tools.Add(Tool("dynamic_architecture",
                "AI On-Demand Dynamic Lego Rooms, Sliding Doors/Windows & ACIS Boolean Wall Fusion engine: converts an existing floorplan/sketch in-place into editable smart room polylines (supporting grip stretch, vertex breaking, U-notches, curved Arc walls, and COPY/MOVE Lego snapping where touching walls fuse cleanly to single wall thickness via ACIS Region BoolUnite/BoolSubtract), inserts/slides/resizes/flips detailed framed doors & double-glazed windows with automatic wall cutout & healing, fuses structural columns, maintains live chain dimensions + m² room labels, and supports bake_and_freeze / restore_original.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Action: 'convert_in_place', 'add_room', 'rename_room', 'rotate_room', 'add_notch_u', 'set_edge_curve', 'set_wall_thickness', 'add_door', 'modify_door', 'add_window', 'modify_window', 'add_column', 'clone_or_mirror_rooms', 'sync_dynamic', 'bake_and_freeze', 'restore_original', or 'status'.") },
                    { "snap_mode", Prop("string", "Snap basis for convert_in_place: 'centerline' (default, walls overlap to single thickness on shared edge) or 'clear_interior'.") },
                    { "wall_thickness_m", Prop("number", "Wall thickness in meters (e.g. 0.12, 0.20, 0.25).") },
                    { "keep_backup", Prop("boolean", "Archive original static entities on frozen/locked A-ORIG-BACKUP during convert_in_place (default true).") },
                    { "draw_dimensions", Prop("boolean", "Generate live chain dimensions broken at doors & windows (default true).") },
                    { "room_name", Prop("string", "Target room name or room_id (e.g. 'غرفة نوم 1', 'R1').") },
                    { "room_names", ArrProp("string", "Optional list of room names for clone_or_mirror_rooms.") },
                    { "name", Prop("string", "Room display name for add_room or rename_room.") },
                    { "new_name", Prop("string", "New display name for rename_room (also updates room category/lighting classification).") },
                    { "category", Prop("string", "Room category: bedroom, master_bedroom, bathroom, kitchen, living, corridor, etc.") },
                    { "x_m", Prop("number", "Room origin X in meters for add_room.") },
                    { "y_m", Prop("number", "Room origin Y in meters for add_room.") },
                    { "width_m", Prop("number", "Width in meters (room width, notch width, door/window width, or column width).") },
                    { "depth_m", Prop("number", "Depth in meters (room depth, notch depth, or column depth).") },
                    { "vertices_m", PtArrayProp("Optional custom polygon vertices [x_m, y_m] or [x_m, y_m, bulge] for add_room.") },
                    { "snap_to_room", Prop("string", "Optional existing room name/id to snap the new Lego room against.") },
                    { "snap_side", Prop("string", "Side of snap_to_room: 'east', 'west', 'north', or 'south'.") },
                    { "side", Prop("string", "Wall side for notch/curve/opening: 'south', 'north', 'east', or 'west'.") },
                    { "edge_index", Prop("integer", "Optional explicit 0-based polyline vertex edge index.") },
                    { "offset_m", Prop("number", "Distance from edge start in meters.") },
                    { "station_ratio", Prop("number", "Normalized position along wall edge (0.0..1.0).") },
                    { "inward", Prop("boolean", "For add_notch_u: indent inward (true) or bump outward (false).") },
                    { "bulge", Prop("number", "Explicit polyline bulge for set_edge_curve (0 = straight line).") },
                    { "sagitta_m", Prop("number", "Curve sagitta/arc height in meters for set_edge_curve.") },
                    { "outward", Prop("boolean", "For set_edge_curve: bow outward (true) or inward (false).") },
                    { "opening_id", Prop("string", "Door/window ID for modify_door or modify_window (e.g. 'D1', 'W1').") },
                    { "x", Prop("number", "World X coordinate in meters for add_door/add_window/add_column.") },
                    { "y", Prop("number", "World Y coordinate in meters for add_door/add_window/add_column.") },
                    { "flip_swing", Prop("boolean", "Flip door swing direction inside/outside.") },
                    { "flip_hinge", Prop("boolean", "Swap door hinge side left/right.") },
                    { "mirror_x", Prop("boolean", "Mirror cloned rooms horizontally.") },
                    { "mirror_y", Prop("boolean", "Mirror cloned rooms vertically.") },
                    { "offset_x_m", Prop("number", "X shift in meters for clone_or_mirror_rooms.") },
                    { "offset_y_m", Prop("number", "Y shift in meters for clone_or_mirror_rooms.") }
                }, new string[] { "action" })));

            tools.Add(Tool("design_electrical_floorplan",
                "Multi-stage IEC/ECP residential & building MEP electrical drafting engine on top of A-ROOMS/A-WALLS: places light switches at door latch sides strictly clear of door swing arcs, perpendicular corner walls, and windows (ECP exterior switch for baths), places 16A/IP44 wall sockets + dedicated 20A AC points clear of doors/windows, places Distribution Board (DB-1), routes clean orthogonal lighting/power circuits, and draws _AI_MEP_SCHEDULE. IMPORTANT: When the engineer asks ONLY for light switches / without sockets ('مفاتيح الإنارة فقط' / 'من غير السوكيت' / 'بدون برايز' / 'بدون شوب دروينج'), set scope='switches_only' (or draw_sockets=false, route_circuits=false).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "scope", Prop("string", "'all' (default), 'switches_only' (places switches + DB-1 ONLY with NO sockets/wires/schedule), 'lighting_only', 'power_only', or 'switches_and_sockets'.") },
                    { "building_type", Prop("string", "Building type: 'residential', 'school', or 'hospital' (auto-inferred from rooms if omitted). Hospitals auto-add IPS/UPS critical medical & 3-phase Radiology circuits; schools & hospitals auto-add Emergency (EM) escape circuits.") },
                    { "room_name", Prop("string", "Optional single target room name filter (e.g. 'غرفة نوم 5').") },
                    { "room_names", ArrProp("string", "Optional list of target room names.") },
                    { "panel_name", Prop("string", "Distribution panel name (default 'DB-1').") },
                    { "standard", Prop("string", "'ECP' (default), 'EN12464', or 'CIBSE'.") },
                    { "auto_place_lighting", Prop("boolean", "Run lighting_design_engine automatically first if E-LTG-FIXT fixtures are not placed yet (default true for 'all'/'lighting_only', false for 'switches_only').") },
                    { "recompute_lighting", Prop("boolean", "Force recomputing lighting fixtures before switches & wiring (default false).") },
                    { "draw_switches", Prop("boolean", "Place light switches at door latch sides clear of swings and windows (default true unless 'power_only').") },
                    { "draw_sockets", Prop("boolean", "Place wall sockets and AC points (default false for 'switches_only', true for 'all'/'power_only'/'switches_and_sockets').") },
                    { "draw_panel", Prop("boolean", "Place DB panel block (default true).") },
                    { "route_circuits", Prop("boolean", "Route orthogonal home-run circuits to DB (default false for 'switches_only'/'switches_and_sockets').") },
                    { "draw_schedule", Prop("boolean", "Draw _AI_MEP_SCHEDULE outside drawing bounds (default true when routing circuits, false for 'switches_only').") },
                    { "symbol_scale", Prop("number", "Visual scale factor for switch/socket symbols (default 1.0; use 1.5..2.0 when asked to enlarge switches 'كبر المفاتيح').") },
                    { "include_back_boxes", Prop("boolean", "Draw red shop-drawing flush back boxes ('بوكس وراها') on E-LTG-SW-BOX behind each light switch (default false).") },
                    { "export_excel", Prop("boolean", "Export MEP circuit schedule to .xlsx (default false).") },
                    { "excel_path", Prop("string", "Optional destination .xlsx path.") },
                    { "replace_existing", Prop("boolean", "Replace previous E-LTG-SW/E-PWR-SOCK/E-LTG-WIRE/E-PWR-WIRE outputs (default true).") },
                    { "zoom", Prop("boolean", "Zoom onto completed electrical plan (default true).") }
                })));

            tools.Add(Tool("electrical_shop_drawing",
                "Interactive Electrical Shop-Drawing Routing & Cumulative BOQ Engine: discovers panels/circuits, exposes conduit/tray/cable/wire catalogs, routes tangent-curved elbow polylines (and single selectable CAD BlockReference cable trays with clean rails/rungs/lips) with 3m stick cutting, couplings, adapters & clamps, supports 2-pass workflow (conductor_mode='empty' first -> assign_wires_to_route later with NEC/IEC conduit fill % check), adds flexible whips (add_flexible_whip), places live devices/sockets/switches/luminaires (place_device), deletes routes updating BOQ (delete_route), dynamically resyncs moved/rotated/resized/erased entities, creates dedicated per-circuit BOQ table on _AI_SHOP_ROUTE_BOQ + selects ALL connected components/boxes/luminaires on screen (route_boq_and_select), and updates live BOQ tables + Excel.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Action: 'convert_cad_lines' (converts selected Lines/Polylines/Arcs/Splines into tracked Shop routes & updates BOQ), 'trace_curve', 'configure_defaults', 'update_route', 'split_route', 'list_catalog', 'discover_panels', 'route_path', 'route_boq_and_select', 'resolve_crossings', 'route_parallel_bank', 'branch_from_bank', 'add_tray_branch', 'add_tray_vertical_drop', 'assign_wires_to_route', 'add_flexible_whip', 'offset_fillet_lamps', 'fillet_join', 'renumber_from_panel', 'update_route_style', 'place_device', 'place_box', 'delete_route', 'check_conduit_fill', 'sync_dynamic', 'update_boq', 'export_excel', or 'status'.") },
                    { "offset_m", Prop("number", "Optional parallel offset distance in meters for 'trace_curve'.") },
                    { "route_id", Prop("string", "Existing Shop route ID for split_route, update_route, assign_wires_to_route, add_flexible_whip, or delete_route.") },
                    { "apply_to_all", Prop("boolean", "For 'update_route' / 'configure_defaults': apply updated carrier/stick/buried trench/cable specs to ALL existing Shop Drawing routes.") },
                    { "installation_type", Prop("string", "'surface' (overhead/ceiling with clamps & rods) or 'buried' (underground direct-buried trench with excavation, bedding sand, top sand & warning tape).") },
                    { "trench_depth_m", Prop("number", "Buried trench excavation depth in meters (e.g. 0.80).") },
                    { "trench_width_m", Prop("number", "Buried trench width in meters (default 0.40).") },
                    { "sand_bottom_m", Prop("number", "Bedding sand thickness below conduit/cable in meters (e.g. 0.10 = 10cm).") },
                    { "sand_top_m", Prop("number", "Protective sand thickness above conduit/cable in meters (e.g. 0.10 = 10cm).") },
                    { "include_warning_tape", Prop("boolean", "Include underground yellow warning tape along buried trench (default true).") },
                    { "cable_spec", Prop("string", "Custom cable notation e.g. '4x6+6', '3x4x6+6' (3 runs of 4x6+6), '4x25+16', parsed cleanly without losing cores.") },
                    { "cable_phase_spec", Prop("string", "Phase/neutral/earth structure e.g. 'L+N+E', '3L+N', '3L+N+E'.") },
                    { "cable_earth_size_mm2", Prop("number", "Dedicated separate earth conductor size in mm2 (0 = same size as phase, or 6/10/16).") },
                    { "runs_count", Prop("integer", "Number of parallel cable runs per route (default 1; e.g. 3 for '3x4x6+6').") },
                    { "panel_name", Prop("string", "Distribution panel name (e.g. 'DB-L1').") },
                    { "circuit_name", Prop("string", "Circuit/line identifier (e.g. 'R1', 'L3').") },
                    { "work_mode", Prop("string", "Active context work mode: 'conduit', 'wires', or 'cable'.") },
                    { "carrier_kind", Prop("string", "'conduit', 'tray', 'ladder', 'trunking', or 'direct_cable'.") },
                    { "conduit_type", Prop("string", "'PVC', 'UPVC', 'EMT', 'IMC', 'RGS', or 'Flexible'.") },
                    { "conduit_diameter_mm", Prop("number", "Nominal conduit diameter in mm (16, 20, 25, 32, 40, 50, 63, 75, 100).") },
                    { "flexible_drop_m", Prop("number", "Flexible whip drop length in meters per fixture/termination (or standalone whip).") },
                    { "flexible_diameter_mm", Prop("number", "Flexible conduit diameter in mm (default 20).") },
                    { "tray_width_mm", Prop("number", "Cable tray/ladder width in mm (50..600).") },
                    { "tray_height_mm", Prop("number", "Cable tray side-rail height in mm (50, 75, 100).") },
                    { "standard_stick_m", Prop("number", "Standard conduit/tray stick length in meters before inserting a coupling (default 3.0).") },
                    { "clamp_spacing_m", Prop("number", "Support clamp/hanger spacing in meters (default 1.2 for conduit, 1.5 for tray).") },
                    { "elbow_radius_m", Prop("number", "Custom bending/elbow radius in meters for corners (sets custom_elbow_radius=true).") },
                    { "conduit_line_width_mm", Prop("number", "Visual polyline thickness in mm for conduit (0 = auto by diameter).") },
                    { "elbow_style", Prop("string", "Elbow bend geometry style: 'arc' (smooth curved elbow), 'chamfer' (45-deg beveled miter elbow), or 'sharp' (0mm miter corner).") },
                    { "tray_bend_factor", Prop("number", "Cable tray bend radius/throat multiplier relative to tray_width_mm (e.g. 0.5, 1.0, 1.5, 2.0).") },
                    { "custom_elbow_radius", Prop("boolean", "Use explicit elbow_radius_m even on Cable Trays instead of width-proportional tray_bend_factor.") },
                    { "conductor_mode", Prop("string", "'empty' (conduit-first pass with no wires yet), 'wires' (individual P/N/R/E wires), or 'cable' (multi-core cable).") },
                    { "wire_preset", Prop("string", "Quick wire role preset: 'P+N+E', 'P+R+E', 'P+R+N+E', 'R+N+E', or 'P+2R+N+E'.") },
                    { "wire_size_mm2", Prop("number", "Default wire cross-section in mm2 (1.5, 2.5, 4, 6, 10, 16).") },
                    { "cable_type", Prop("string", "'Cu/XLPE/PVC', 'Cu/XLPE/SWA/PVC', 'Cu/PVC', or 'LSZH Fire-Rated'.") },
                    { "cable_cores", Prop("string", "Core arrangement: '2C', '3C', '4C', '3.5C', '4C+E', '5C'.") },
                    { "cable_size_mm2", Prop("number", "Cable conductor size in mm2.") },
                    { "crossing_mode", Prop("string", "Crossing handling mode: 'smaller_group_cuts' (default: smaller bundle/single pipe gets cut and adjacent crossings merge wider; larger group crosses unbroken), 'larger_group_cuts', 'active_cuts_existing', 'existing_cuts_active', 'jumper_arc', or 'none'.") },
                    { "crossing_gap_m", Prop("number", "Visual crossing break gap or jumper diameter in meters (default 0.18). Never subtracted from BOQ.") },
                    { "custom_color_index", Prop("integer", "Optional AutoCAD ACI color index (0 = auto distinct contrasting color per nearby conduit).") },
                    { "conduit_count", Prop("integer", "Number of parallel conduits in 'route_parallel_bank' (2-16, default 4).") },
                    { "spacing_m", Prop("number", "Center-to-center spacing in meters between parallel bank conduits (default 0.08).") },
                    { "bank_id", Prop("string", "Identifier of an existing parallel bank for 'branch_from_bank'.") },
                    { "lane_index", Prop("integer", "Zero-based lane index inside a parallel bank when branching.") },
                    { "circuit_names", ArrProp("string", "Ordered circuit names for each lane of 'route_parallel_bank' (e.g. ['L1','L2','S1','S2']).") },
                    { "trim_downstream", Prop("boolean", "In 'branch_from_bank': true peels the lane off into the room; false adds a junction-box tee.") },
                    { "branch_point", ArrProp("number", "Optional [x, y] takeoff point on bank lane for 'branch_from_bank'.") },
                    { "target_points", PtArrayProp("Ordered [x, y] branch destination vertices for 'branch_from_bank'.") },
                    { "main_route_id", Prop("string", "Main cable tray/ladder route_id for 'add_tray_branch'.") },
                    { "branch_width_mm", Prop("number", "Branch tray width in mm for 'add_tray_branch' (triggers equal vs reducing Tee automatically).") },
                    { "branch_angle_deg", Prop("number", "Custom horizontal angle in degrees for 'add_tray_branch' Tee/L fittings (e.g. 30, 45, 60, 90).") },
                    { "fitting_kind", Prop("string", "Tray fitting kind ('tee_equal', 'tee_reducing', 'elbow_90', 'elbow_45', 'elbow', 'cross_4way', 'reducer', 'vertical_drop_90', 'vertical_rise_90').") },
                    { "elevation_delta_m", Prop("number", "Vertical level change in meters for 'add_tray_vertical_drop' (negative = drop, positive = rise).") },
                    { "transition_back_horizontal", Prop("boolean", "Add a second vertical elbow returning horizontal after drop/rise (default false).") },
                    { "slab_height_m", Prop("number", "Concrete slab soffit height in meters for threaded rod support length (default 3.60).") },
                    { "mount_elevation_m", Prop("number", "Conduit/tray mounting elevation in meters (default 3.00).") },
                    { "threaded_rod_size", Prop("string", "Threaded rod size: 'M8' or 'M10' (default 'M10').") },
                    { "include_support_hardware", Prop("boolean", "Include threaded rods, Fischer anchors, Unistrut C-channels & nuts/washers in live BOQ (default true).") },
                    { "points", PtArrayProp("Ordered [x, y] route vertices for 'route_path', 'route_parallel_bank', or 'add_tray_branch'.") },
                    { "use_selection", Prop("boolean", "For 'route_path': automatically read selected luminaires/switches/panel in AutoCAD and connect them cleanly with switch_box & lamp_box nodes.") },
                    { "room_name", Prop("string", "Optional room name to collect fixtures & switch automatically when points/selection are omitted in 'route_path'.") },
                    { "include_panel", Prop("boolean", "Include DB panel anchor automatically in selection/room routing (default true).") },
                    { "include_switch", Prop("boolean", "Include room switch + switch_box automatically in selection/room routing (default true).") },
                    { "x", Prop("number", "X coordinate for 'place_box', 'place_device', 'assign_wires_to_route', or 'add_flexible_whip'.") },
                    { "y", Prop("number", "Y coordinate for 'place_box', 'place_device', 'assign_wires_to_route', or 'add_flexible_whip'.") },
                    { "box_kind", Prop("string", "Box type for place_box: 'junction_box', 'pull_box', 'switch_box', 'lamp_box', 'socket_box', or 'ac_box'.") },
                    { "device_kind", Prop("string", "Device kind for place_device: 'socket_16a', 'socket_double', 'socket_ac_20a', 'switch_1g', 'switch_2g', 'switch_2way', 'luminaire', 'pull_box', 'back_box', or 'flex_whip'.") },
                    { "legend_tag", Prop("string", "Optional Legend tag (e.g. 'L1') when placing a luminaire device.") },
                    { "count", Prop("integer", "Device count for place_device (default 1).") },
                    { "reuse_offcuts", Prop("boolean", "Use 1D bin packing for cut offcut reuse in stick counts (default true).") },
                    { "auto_tag", Prop("boolean", "Automatically place clear-space Leader tag on route or primary parallel-bank lane (default true).") },
                    { "update_boq", Prop("boolean", "Automatically append/update cumulative BOQ table (default true).") },
                    { "export_excel", Prop("boolean", "Export Shop Drawing BOQ workbook to .xlsx.") }
                }, new string[] { "action" })));

            tools.Add(Tool("project_boq_and_manpower",
                "Live Architectural & Finishes BOQ, Gypsum Board Zones, Skilled/Helper/Engineer Man-Hours Scheduler & Flexible Custom Formula Engine: computes net masonry (shared walls once minus openings), net interior plaster/paint (deducting doors & windows), bathroom/kitchen wall ceramic, floor marble/porcelain/ceramic/HDF, net skirting minus doors, plain ceilings, Gypsum Board & cove lighting polygons, calculates manpower/man-hours (Skilled Worker + Helper + Engineer hours & crew headcounts), saves customizable productivity norms & arithmetic custom rules into project_database.json (working live without C# recompilation), renders tables on _AI_ARCH_BOQ_TABLE & _AI_MANPOWER_TABLE, and exports multi-sheet .xlsx.",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Action: 'full_boq_and_manpower' (default), 'arch_boq', 'manpower_schedule', 'set_room_finish', 'add_gypsum_zone', 'remove_gypsum_zone', 'set_productivity_norm', 'set_custom_rule', 'delete_custom_rule', 'list_norms_and_rules', or 'export_excel'.") },
                    { "ceiling_height_m", Prop("number", "Floor-to-ceiling clear height in meters (default 3.00).") },
                    { "door_height_m", Prop("number", "Door opening height in meters deducted from walls (default 2.15).") },
                    { "window_height_m", Prop("number", "Window opening height in meters deducted from walls (default 1.20).") },
                    { "wet_wall_tile_height_m", Prop("number", "Ceramic wall tile height in meters for bathrooms/kitchens (default 2.40).") },
                    { "hours_per_day", Prop("number", "Shift duration in hours per workday (default 8.0).") },
                    { "target_duration_days", Prop("number", "Optional target execution duration in days to size crew headcounts (Skilled + Helper + Engineer).") },
                    { "auto_update", Prop("boolean", "Enable automatic live refresh of Arch BOQ & Manpower tables whenever rooms/openings/shop routes change.") },
                    { "auto_update_arch_boq", Prop("boolean", "Enable auto-refresh for _AI_ARCH_BOQ_TABLE on Dynamic Architecture edits.") },
                    { "auto_update_manpower", Prop("boolean", "Enable auto-refresh for _AI_MANPOWER_TABLE on BOQ edits.") },
                    { "room_name", Prop("string", "Room name, room_id, or category for set_room_finish / add_gypsum_zone.") },
                    { "floor_finish", Prop("string", "Floor material: 'marble', 'porcelain', 'ceramic', 'hdf', or 'epoxy'.") },
                    { "wall_finish", Prop("string", "Wall material: 'paint' or 'ceramic'.") },
                    { "ceiling_finish", Prop("string", "Ceiling material: 'plaster', 'gypsum_flat', 'gypsum_dropped', or 'gypsum_moisture'.") },
                    { "gypsum_cove_m", Prop("number", "Additional gypsum cove/beit-nour linear meters for the room.") },
                    { "zone_id", Prop("string", "Gypsum zone identifier for add_gypsum_zone / remove_gypsum_zone.") },
                    { "name", Prop("string", "Display name for gypsum zone.") },
                    { "gypsum_kind", Prop("string", "'flat', 'dropped', 'moisture_resistant', or 'cove_soffit'.") },
                    { "drop_cm", Prop("number", "Ceiling drop depth in cm (default 15).") },
                    { "cove_light_m", Prop("number", "Optional explicit cove light linear meters (defaults to zone perimeter for dropped/cove zones).") },
                    { "vertices_m", PtArrayProp("Polygon vertices [[x_m, y_m], ...] in meters defining a Gypsum Board ceiling zone.") },
                    { "x_m", Prop("number", "Rectangle origin X in meters for add_gypsum_zone when vertices_m omitted.") },
                    { "y_m", Prop("number", "Rectangle origin Y in meters for add_gypsum_zone when vertices_m omitted.") },
                    { "width_m", Prop("number", "Rectangle width in meters for add_gypsum_zone.") },
                    { "depth_m", Prop("number", "Rectangle depth in meters for add_gypsum_zone.") },
                    { "norm_key", Prop("string", "Productivity norm key to customize (e.g. 'elec_wire_m', 'arch_plaster_m2', 'arch_gypsum_m2').") },
                    { "rule_id", Prop("string", "Custom BOQ rule ID for set_custom_rule / delete_custom_rule.") },
                    { "title_ar", Prop("string", "Arabic item title for set_productivity_norm or set_custom_rule.") },
                    { "trade", Prop("string", "Trade category: 'كهرباء', 'معماري وتشطيبات', or 'مخصص'.") },
                    { "unit", Prop("string", "Unit of measure (e.g. 'م²', 'م.ط', 'حبة').") },
                    { "formula_expr", Prop("string", "Safe arithmetic formula using live metrics (e.g. 'wet_rooms_floor_m2 * 1.15 + ceil(doors_count / 2)').") },
                    { "manual_quantity", Prop("number", "Fallback or fixed numeric quantity if no formula_expr is set.") },
                    { "crew_output_per_day", Prop("number", "Crew daily productivity rate per crew-day in the item's unit.") },
                    { "skilled_workers_per_crew", Prop("number", "Number of skilled technicians/craftsmen per crew.") },
                    { "helpers_per_crew", Prop("number", "Number of helpers/assistants per crew.") },
                    { "engineer_hours_per_crew_day", Prop("number", "Supervising engineer hours allocated per crew-day.") },
                    { "waste_percent", Prop("number", "Material waste percentage (e.g. 5, 8).") },
                    { "unit_price", Prop("number", "Optional unit price for estimated cost calculation.") },
                    { "export_excel", Prop("boolean", "Export full unified Shop + Arch + Manpower workbook to .xlsx.") }
                })));

            tools.Add(Tool("autolisp_assistant",
                "Autonomous AutoLISP Self-Testing Sandbox, Lightweight Command Library & Dynamic/Parametric Block Studio: validates & executes AutoLISP synchronously inside AutoCAD with full error capture and Undo rollback (action='test_and_run' / 'trial_run' — ALWAYS prefer entmakex/vla-* over interactive (command)), automatically purges temporary LISP symbols & runs (gc) so AutoCAD stays lightweight (cleanup_memory=true, purge_memory, unload_command), saves verified lazy-loaded commands to library (save_command, run_saved_command, list_commands, delete_command), inspects native AutoCAD Dynamic Blocks (inspect_dynamic_block), converts selected shapes or multi-state definitions into Parametric/Dynamic blocks (create_parametric_block), and updates visibility states, flip, scale/width/height, or native DynamicBlockReferenceProperty values (update_dynamic_block).",
                ObjSchema(new Dictionary<string, object>
                {
                    { "action", Prop("string", "Action: 'validate', 'test_and_run', 'trial_run', 'execute', 'save_command', 'run_saved_command', 'list_commands', 'unload_command', 'purge_memory', 'delete_command', 'inspect_dynamic_block', 'create_parametric_block', 'update_dynamic_block', or 'status'.") },
                    { "code", Prop("string", "AutoLISP source code to validate, trial-test, execute, or save. Prefer (entmakex ...) / (vla-*) for synchronous verification.") },
                    { "invoke_expr", Prop("string", "Optional LISP call expression to evaluate right after loading code (e.g. '(c:MY_CMD)' or '(draw_custom 2.5)').") },
                    { "trial_only", Prop("boolean", "If true, runs test live inside AutoCAD, captures result/created entity preview, then automatically rolls back all test entities.") },
                    { "cleanup_memory", Prop("boolean", "Unbind loaded temporary LISP symbols via (setq sym nil) + (gc) after running so AutoCAD RAM stays clean (default true).") },
                    { "sync_command_guard", Prop("boolean", "Reject bare interactive (command ...) during synchronous API trial runs with a rewrite hint (default true).") },
                    { "verify_before_save", Prop("boolean", "Run an isolated trial verification automatically before saving a pure-LISP command (default true).") },
                    { "command_name", Prop("string", "Uppercase saved command identifier (e.g. 'MY_CUSTOM_TRAY') for save_command, run_saved_command, unload_command, or delete_command.") },
                    { "title_ar", Prop("string", "Arabic display title for saved command.") },
                    { "description", Prop("string", "Technical description of what the saved command does.") },
                    { "category", Prop("string", "'geometry', 'dynamic_block', 'shop_drawing', 'calculation', or 'utility'.") },
                    { "params_hint", Prop("string", "Usage/parameter hint for saved command.") },
                    { "lazy_load", Prop("boolean", "Keep saved command unloaded on disk and load on demand only (default true).") },
                    { "unload_after_run", Prop("boolean", "Automatically free LISP symbols from RAM after running saved command (default true).") },
                    { "block_name", Prop("string", "Target or new block name for inspect_dynamic_block, create_parametric_block, or update_dynamic_block.") },
                    { "handle", Prop("string", "Specific BlockReference hex handle for inspect_dynamic_block or update_dynamic_block.") },
                    { "handles", ArrProp("string", "Explicit entity handles to convert via create_parametric_block.") },
                    { "selected_only", Prop("boolean", "Use currently selected AutoCAD objects (default true).") },
                    { "replace_selection", Prop("boolean", "Replace selected source entities with the newly created parametric block (default true).") },
                    { "default_state_name", Prop("string", "Display name for initial state when creating parametric block from selection (default 'قياسي').") },
                    { "add_flip_state", Prop("boolean", "Automatically add a mirrored 'معكوس (Flip)' visibility state when converting selected shapes.") },
                    { "add_rotate_90_state", Prop("boolean", "Automatically add a 90-deg rotated visibility state when converting selected shapes.") },
                    { "states", new Dictionary<string, object> { { "type", "array" }, { "description", "Optional array of state objects [{name, entities}] when building multi-state parametric blocks from scratch." }, { "items", new Dictionary<string, object> { { "type", "object" } } } } },
                    { "entities", new Dictionary<string, object> { { "type", "array" }, { "description", "Single-state entity specs when not using selected_only or states[]." }, { "items", new Dictionary<string, object> { { "type", "object" } } } } },
                    { "base_point", ArrProp("number", "Optional [x, y] or [x, y, z] origin for create_parametric_block.") },
                    { "insert_at", ArrProp("number", "Optional [x, y] placement coordinates for create_parametric_block.") },
                    { "state_name", Prop("string", "Target visibility state name for update_dynamic_block.") },
                    { "state_index", Prop("integer", "Target zero-based state index for update_dynamic_block.") },
                    { "next_state", Prop("boolean", "Cycle to the next visibility state on the target parametric block.") },
                    { "flip_x", Prop("boolean", "Mirror flip along X axis for update_dynamic_block.") },
                    { "flip_y", Prop("boolean", "Mirror flip along Y axis for update_dynamic_block.") },
                    { "width_m", Prop("number", "Parametric width reference/target in meters.") },
                    { "height_m", Prop("number", "Parametric height reference/target in meters.") },
                    { "scale_x", Prop("number", "Explicit X scale multiplier for update_dynamic_block.") },
                    { "scale_y", Prop("number", "Explicit Y scale multiplier for update_dynamic_block.") },
                    { "rotation_deg", Prop("number", "Block rotation angle in degrees for update_dynamic_block.") },
                    { "lisp_generator", Prop("string", "Optional saved LISP command name associated with a parametric block.") },
                    { "properties", new Dictionary<string, object> { { "type", "object" }, { "description", "Native AutoCAD Dynamic Block property map (e.g. {'Visibility1': 'Open', 'Distance1': 2.0})." } } }
                }, new string[] { "action" })));

            return tools;
        }

        private static Dictionary<string, object> Tool(string name, string description, Dictionary<string, object> parameters)
        {
            return new Dictionary<string, object>
            {
                { "name", name },
                { "description", description },
                { "parameters", parameters }
            };
        }

        private static Dictionary<string, object> ObjSchema(Dictionary<string, object> props, string[] required = null)
        {
            Dictionary<string, object> d = new Dictionary<string, object>
            {
                { "type", "object" },
                { "properties", props ?? new Dictionary<string, object>() }
            };
            if (required != null && required.Length > 0) d["required"] = required;
            return d;
        }

        private static Dictionary<string, object> Prop(string typeName, string description)
        {
            return new Dictionary<string, object>
            {
                { "type", typeName },
                { "description", description }
            };
        }

        private static Dictionary<string, object> ArrProp(string itemType, string description)
        {
            return new Dictionary<string, object>
            {
                { "type", "array" },
                { "description", description },
                { "items", new Dictionary<string, object> { { "type", itemType } } }
            };
        }

        private static Dictionary<string, object> PtArrayProp(string description)
        {
            return new Dictionary<string, object>
            {
                { "type", "array" },
                { "description", description },
                { "items", new Dictionary<string, object>
                    {
                        { "type", "array" },
                        { "items", new Dictionary<string, object> { { "type", "number" } } }
                    }
                }
            };
        }

        // ==================== JSON Dict Helpers ====================

        private static object GetObj(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }

        private static string GetStr(Dictionary<string, object> d, string key, string defVal)
        {
            object v = GetObj(d, key);
            return v != null ? v.ToString() : defVal;
        }

        private static Dictionary<string, object> AsDict(object o)
        {
            return o as Dictionary<string, object>;
        }

        private static List<object> AsList(object o)
        {
            List<object> res = new List<object>();
            if (o == null || o is string) return res;
            IEnumerable en = o as IEnumerable;
            if (en != null)
            {
                foreach (object item in en) res.Add(item);
            }
            return res;
        }
    }
}
