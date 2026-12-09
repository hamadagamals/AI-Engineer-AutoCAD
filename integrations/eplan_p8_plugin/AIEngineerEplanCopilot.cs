using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Eplan.EplApi.ApplicationFramework;
using Eplan.EplApi.Base;
using Eplan.EplApi.Gui;
using Eplan.EplApi.Scripting;

public class AIEngineerEplanCopilot
{
    private const string BridgeBaseUrl = "http://127.0.0.1:8788";
    private static CopilotForm _activeForm;

    private static void EnsureRibbonButtons()
    {
        try
        {
            RibbonBar ribbon = new RibbonBar();
            RibbonTab tab = ribbon.GetTab("AI-Engineer") ?? ribbon.AddTab("AI-Engineer");
            RibbonCommandGroup grp = tab.GetCommandGroup("AI Copilot") ?? tab.AddCommandGroup("AI Copilot");

            AddCmdIfMissing(grp, "AI Copilot", "AIENG_COPILOT_OPEN", "Open AI-Engineer Copilot inside EPLAN P8 2022");
            AddCmdIfMissing(grp, "Quick Audit", "AIENG_COPILOT_AUDIT", "Audit active EPLAN project for missing parts, wiring, and titles");
            AddCmdIfMissing(grp, "API Settings", "AIENG_COPILOT_SETTINGS", "Configure Gemini / Claude / OpenAI API Keys (DPAPI encrypted)");
        }
        catch
        {
        }
    }

    private static void AddCmdIfMissing(RibbonCommandGroup grp, string text, string action, string tooltip)
    {
        RibbonCommand cmd = grp.GetCommand(text);
        if (cmd == null)
        {
            cmd = grp.AddCommand(text, action);
            if (cmd != null)
            {
                cmd.TooltipText = tooltip;
                cmd.Description = tooltip;
            }
        }
    }

    [DeclareRegister]
    public void OnRegisterScript()
    {
        string proc = Process.GetCurrentProcess().ProcessName;
        if (proc.IndexOf("EPLAN", StringComparison.OrdinalIgnoreCase) >= 0 ||
            proc.IndexOf("W3", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            EnsureRibbonButtons();
        }
    }

    [DeclareUnregister]
    public void OnUnregisterScript() { }

    [DeclareEventHandler("onMainStart")]
    public void OnMainStart()
    {
        EnsureRibbonButtons();
    }

    [DeclareAction("AIENG_COPILOT_OPEN")]
    public void OpenCopilotAction()
    {
        ShowCopilotWindow(false, false);
    }

    [DeclareAction("AIENG_COPILOT_AUDIT")]
    public void QuickAuditAction()
    {
        ShowCopilotWindow(true, false);
    }

    [DeclareAction("AIENG_COPILOT_SETTINGS")]
    public void OpenSettingsAction()
    {
        ShowCopilotWindow(false, true);
    }

    private static void ShowCopilotWindow(bool runAudit, bool openSettings)
    {
        try
        {
            if (_activeForm != null && !_activeForm.IsDisposed)
            {
                _activeForm.DetectActiveProject();
                _activeForm.BringToFront();
                _activeForm.Activate();
            }
            else
            {
                _activeForm = new CopilotForm();
                if (Application.MessageLoop) _activeForm.Show();
                else _activeForm.ShowDialog();
            }

            if (openSettings) _activeForm.OpenApiSettingsDialog();
            else if (runAudit) _activeForm.TriggerPrompt("افحص المشروع الحالي بالكامل واعرض ملخص الأخطاء والعناصر الناقصة والـ BOM.");
        }
        catch (Exception ex)
        {
            MessageBox.Show("AI-Engineer EPLAN Error:\n" + ex.Message, "AI-Engineer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string ResolveWorkerExePath()
    {
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string installed = Path.Combine(localApp, "AI-Engineer", "eplan_p8_plugin", "AIEngineer.Eplan.Worker.exe");
        if (File.Exists(installed)) return installed;

        string fallback = @"D:\projects\AI-Engineer-AutoCAD\integrations\eplan_p8_plugin\bin\AIEngineer.Eplan.Worker.exe";
        if (File.Exists(fallback)) return fallback;
        return "";
    }

    private static string TryDetectElkPath()
    {
        try
        {
            string pPath = PathMap.SubstitutePath("$(P)");
            if (!string.IsNullOrWhiteSpace(pPath) && pPath != "$(P)")
            {
                if (File.Exists(pPath + ".elk")) return pPath + ".elk";
                string dir = Path.GetDirectoryName(pPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    string[] elks = Directory.GetFiles(dir, "*.elk");
                    if (elks.Length > 0) return elks[0];
                }
            }
        }
        catch { }
        return "";
    }

    private static bool TryCloseProjectInGui(string elkPath)
    {
        try
        {
            CommandLineInterpreter cli = new CommandLineInterpreter();
            if (!string.IsNullOrWhiteSpace(elkPath))
            {
                ActionCallingContext ctx = new ActionCallingContext();
                ctx.AddParameter("Project", elkPath);
                if (cli.Execute("XPrjActionProjectClose", ctx)) return true;
            }
            return cli.Execute("XPrjActionProjectClose");
        }
        catch { return false; }
    }

    private static bool TryOpenProjectInGui(string elkPath, string firstPageName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(elkPath) || !File.Exists(elkPath)) return false;
            CommandLineInterpreter cli = new CommandLineInterpreter();
            bool opened = false;

            ActionCallingContext ctx = new ActionCallingContext();
            ctx.AddParameter("Project", elkPath);
            opened = cli.Execute("XPrjActionProjectOpen", ctx);
            if (!opened)
            {
                ActionCallingContext ctx2 = new ActionCallingContext();
                ctx2.AddParameter("Project", elkPath);
                opened = cli.Execute("ProjectOpen", ctx2);
            }
            if (!opened)
            {
                opened = cli.Execute("XPrjActionProjectOpen /Project:\"" + elkPath + "\"");
            }

            if (opened && !string.IsNullOrWhiteSpace(firstPageName))
            {
                try
                {
                    ActionCallingContext ectx = new ActionCallingContext();
                    ectx.AddParameter("PAGENAME", firstPageName);
                    ectx.AddParameter("PROJECTNAME", elkPath);
                    cli.Execute("edit", ectx);
                }
                catch { }
            }
            return opened;
        }
        catch { return false; }
    }

    private sealed class CopilotForm : Form
    {
        private readonly Label _statusLabel;
        private readonly TextBox _projectPathBox;
        private readonly ComboBox _providerCombo;
        private readonly CheckBox _previewChk;
        private readonly CheckBox _autoSyncChk;
        private readonly CheckBox _voiceAutoSendChk;
        private readonly Panel _approvalBar;
        private readonly Label _approvalLabel;
        private readonly RichTextBox _chatLog;
        private readonly TextBox _inputBox;
        private readonly Button _sendButton;
        private readonly Button _micButton;
        private readonly System.Windows.Forms.Timer _micTimer;
        private bool _isRecording;
        private DateTime _recordStartUtc;
        private string _pendingPlanId = "";

        public CopilotForm()
        {
            Text = "AI-Engineer Copilot — EPLAN Electric P8 2022";
            Size = new Size(700, 740);
            MinimumSize = new Size(520, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(15, 20, 30);
            ForeColor = Color.FromArgb(236, 240, 248);
            Font = new Font("Segoe UI", 9.5f);

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 160, BackColor = Color.FromArgb(23, 30, 44), Padding = new Padding(12) };

            Panel titleRow = new Panel { Dock = DockStyle.Top, Height = 30 };
            Label titleLbl = new Label
            {
                Text = "AI-Engineer Copilot (EPLAN P8 2022)",
                Dock = DockStyle.Left,
                Width = 280,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                ForeColor = Color.FromArgb(96, 195, 255)
            };

            Button rollbackBtn = MakeSmallButton("Rollback", 76, Color.FromArgb(140, 56, 56));
            rollbackBtn.Dock = DockStyle.Right;
            rollbackBtn.Click += (s, e) => RunRollback();

            Button settingsBtn = MakeSmallButton("API Keys", 76, Color.FromArgb(46, 56, 78));
            settingsBtn.Dock = DockStyle.Right;
            settingsBtn.Click += (s, e) => OpenApiSettingsDialog();

            Button startWorkerBtn = MakeSmallButton("Bridge", 66, Color.FromArgb(35, 110, 75));
            startWorkerBtn.Dock = DockStyle.Right;
            startWorkerBtn.Click += (s, e) => EnsureWorkerRunning();

            _providerCombo = new ComboBox
            {
                Dock = DockStyle.Right,
                Width = 88,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(18, 22, 32),
                ForeColor = Color.White
            };
            _providerCombo.Items.AddRange(new object[] { "gemini", "claude", "openai" });
            _providerCombo.SelectedIndex = 0;

            titleRow.Controls.Add(titleLbl);
            titleRow.Controls.Add(_providerCombo);
            titleRow.Controls.Add(startWorkerBtn);
            titleRow.Controls.Add(settingsBtn);
            titleRow.Controls.Add(rollbackBtn);

            Panel projRow = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(0, 4, 0, 0) };
            _projectPathBox = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(13, 17, 26),
                ForeColor = Color.FromArgb(220, 230, 245),
                BorderStyle = BorderStyle.FixedSingle
            };
            Button openGuiBtn = MakeSmallButton("Open EPLAN", 84, Color.FromArgb(35, 110, 75));
            openGuiBtn.Dock = DockStyle.Right;
            openGuiBtn.Click += (s, e) => OpenProjectAndFirstPageInGui();
            Button newExcelBtn = MakeSmallButton("New + Excel", 88, Color.FromArgb(32, 120, 145));
            newExcelBtn.Dock = DockStyle.Right;
            newExcelBtn.Click += (s, e) => OpenCreateFromExcelDialog();
            Button attachSpecBtn = MakeSmallButton("Specs File", 76, Color.FromArgb(46, 56, 78));
            attachSpecBtn.Dock = DockStyle.Right;
            attachSpecBtn.Click += (s, e) => AttachSpecsFile();
            Button browseBtn = MakeSmallButton("Browse", 64, Color.FromArgb(46, 56, 78));
            browseBtn.Dock = DockStyle.Right;
            browseBtn.Click += (s, e) => BrowseElk();
            projRow.Controls.Add(_projectPathBox);
            projRow.Controls.Add(browseBtn);
            projRow.Controls.Add(openGuiBtn);
            projRow.Controls.Add(attachSpecBtn);
            projRow.Controls.Add(newExcelBtn);

            Panel optionsRow = new Panel { Dock = DockStyle.Top, Height = 28, Padding = new Padding(0, 4, 0, 0) };
            _previewChk = new CheckBox
            {
                Text = "Preview & Approve",
                Dock = DockStyle.Left,
                Width = 150,
                Checked = true,
                ForeColor = Color.FromArgb(210, 225, 245)
            };
            _voiceAutoSendChk = new CheckBox
            {
                Text = "Voice Auto-Send",
                Dock = DockStyle.Left,
                Width = 145,
                Checked = true,
                ForeColor = Color.FromArgb(165, 215, 255)
            };
            _autoSyncChk = new CheckBox
            {
                Text = "Auto-Sync EPLAN GUI",
                Dock = DockStyle.Right,
                Width = 170,
                Checked = true,
                ForeColor = Color.FromArgb(165, 230, 180)
            };
            optionsRow.Controls.Add(_voiceAutoSendChk);
            optionsRow.Controls.Add(_previewChk);
            optionsRow.Controls.Add(_autoSyncChk);

            FlowLayoutPanel quickBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(0, 4, 0, 0),
                WrapContents = false,
                AutoScroll = true
            };
            AddQuickChip(quickBar, "New Project", "أنشئ مشروع EPLAN جديد مع صفحة غلاف وصفحة مخطط رقم 1.");
            AddDirectOpChip(quickBar, "Project", "inspect_project", "{}");
            AddDirectOpChip(quickBar, "Pages", "list_pages", "{\"limit\":50}");
            AddDirectOpChip(quickBar, "Audit", "audit_project", "{\"runEplanCheck\":false}");
            AddDirectOpChip(quickBar, "BOM", "calculate_bom", "{}");
            AddDirectOpChip(quickBar, "Export CSV", "export_bom_csv", "{}");
            AddDirectOpChip(quickBar, "Panel 2D", "generate_2d_panel_layout", "{\"counter\":\"900\"}");
            AddDirectOpChip(quickBar, "Panel 3D", "generate_3d_panel_layout", "{\"counter\":\"901\",\"openViewer\":true}");
            Button sldBtn = MakeSmallButton("Draw SLD", 78, Color.FromArgb(42, 95, 128));
            sldBtn.Height = 24;
            sldBtn.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            sldBtn.Click += (s, e) => OpenDrawSldDialog();
            quickBar.Controls.Add(sldBtn);
            AddQuickChip(quickBar, "Sizing", "احسب القاطع والكابل وهبوط الجهد لمحرك 15 ك.و 400 فولت بطول 35 متر.");
            AddQuickChip(quickBar, "Trace -Q1", "تتبع القاطع -Q1 ونقطه المساعدة وهل التوصيل مكتمل.");

            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(165, 230, 180),
                Font = new Font("Segoe UI", 8.5f),
                Text = "Checking Bridge..."
            };

            topPanel.Controls.Add(_statusLabel);
            topPanel.Controls.Add(quickBar);
            topPanel.Controls.Add(optionsRow);
            topPanel.Controls.Add(projRow);
            topPanel.Controls.Add(titleRow);

            _approvalBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 42,
                BackColor = Color.FromArgb(35, 45, 70),
                Padding = new Padding(10, 6, 10, 6),
                Visible = false
            };
            _approvalLabel = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Plan staged for approval...",
                ForeColor = Color.FromArgb(250, 220, 130),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Button approveBtn = MakeSmallButton("Approve (تمام)", 115, Color.FromArgb(30, 145, 90));
            approveBtn.Dock = DockStyle.Right;
            approveBtn.Click += (s, e) => ApprovePendingPlan();
            Button rejectBtn = MakeSmallButton("Reject", 76, Color.FromArgb(145, 55, 55));
            rejectBtn.Dock = DockStyle.Right;
            rejectBtn.Click += (s, e) => RejectPendingPlan();
            _approvalBar.Controls.Add(_approvalLabel);
            _approvalBar.Controls.Add(rejectBtn);
            _approvalBar.Controls.Add(approveBtn);

            _chatLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                RightToLeft = RightToLeft.Yes,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(12, 16, 24),
                ForeColor = Color.FromArgb(228, 233, 242),
                Font = new Font("Segoe UI", 9.5f)
            };

            Panel inputPanel = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Color.FromArgb(23, 30, 44), Padding = new Padding(10) };
            _sendButton = MakeSmallButton("Send", 84, Color.FromArgb(37, 120, 230));
            _sendButton.Dock = DockStyle.Right;
            _sendButton.Click += (s, e) => SendUserPrompt();

            _micButton = MakeSmallButton("Mic", 76, Color.FromArgb(46, 82, 118));
            _micButton.Dock = DockStyle.Right;
            _micButton.Click += (s, e) => ToggleVoiceRecording();

            _micTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _micTimer.Tick += (s, e) =>
            {
                if (_isRecording)
                {
                    int sec = Math.Max(0, (int)(DateTime.UtcNow - _recordStartUtc).TotalSeconds);
                    _micButton.Text = "Stop " + sec + "s";
                }
            };

            _inputBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                BackColor = Color.FromArgb(13, 17, 26),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10f)
            };
            _inputBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    SendUserPrompt();
                }
            };
            inputPanel.Controls.Add(_inputBox);
            inputPanel.Controls.Add(_micButton);
            inputPanel.Controls.Add(_sendButton);

            Controls.Add(_chatLog);
            Controls.Add(_approvalBar);
            Controls.Add(inputPanel);
            Controls.Add(topPanel);

            DetectActiveProject();
            EnsureWorkerRunning();
        }

        private void AddQuickChip(FlowLayoutPanel bar, string label, string prompt)
        {
            Button b = MakeSmallButton(label, 82, Color.FromArgb(34, 45, 66));
            b.Height = 24;
            b.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            b.Click += (s, e) => TriggerPrompt(prompt);
            bar.Controls.Add(b);
        }

        private void AddDirectOpChip(FlowLayoutPanel bar, string label, string opName, string argsJson)
        {
            Button b = MakeSmallButton(label, 78, Color.FromArgb(32, 60, 82));
            b.Height = 24;
            b.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            b.Click += (s, e) => RunDirectOperation(label, opName, argsJson);
            bar.Controls.Add(b);
        }

        private void OpenProjectAndFirstPageInGui()
        {
            string elk = (_projectPathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(elk) || !File.Exists(elk))
            {
                MessageBox.Show("Select an existing .elk project file first.", "AI-Engineer");
                return;
            }
            _statusLabel.Text = "Opening project & first page in EPLAN...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string firstPage = "";
                try
                {
                    string pgJson = PostJson(BridgeBaseUrl + "/api/eplan/op", "{\"operation\":\"list_pages\",\"elkPath\":" + JsonEscape(elk) + ",\"args\":{\"limit\":1}}");
                    firstPage = ExtractJsonString(pgJson, "name");
                }
                catch { }
                BeginInvoke((System.Action)(() =>
                {
                    bool ok = TryOpenProjectInGui(elk, firstPage);
                    if (ok)
                    {
                        AppendLine("EPLAN GUI", "تم فتح المشروع" + (string.IsNullOrEmpty(firstPage) ? "" : " والصفحة (" + firstPage + ")") + " داخل واجهة EPLAN بنجاح.");
                        _statusLabel.Text = "Project opened in EPLAN GUI";
                    }
                    else
                    {
                        AppendLine("EPLAN GUI", "تعذر فتح المشروع تلقائياً — يمكنك فتحه يدوياً من File -> Open: " + elk);
                        _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                    }
                }));
            });
        }

        private void RunDirectOperation(string label, string opName, string argsJson)
        {
            string elk = (_projectPathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(elk) || !File.Exists(elk))
            {
                AppendLine("System", "يرجى اختيار ملف مشروع (.elk) أولاً أو إنشاء مشروع جديد.");
                return;
            }
            bool closedForSync = _autoSyncChk.Checked && TryCloseProjectInGui(elk);
            _statusLabel.Text = "Running " + label + " (Zero-Quota Direct EPLAN)...";

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string body = "{\"operation\":" + JsonEscape(opName) + ",\"elkPath\":" + JsonEscape(elk) + ",\"args\":" + argsJson + "}";
                    string resp = PostJson(BridgeBaseUrl + "/api/eplan/op", body);
                    string focusPg = ExtractJsonString(resp, "pageName");
                    if (string.IsNullOrEmpty(focusPg)) focusPg = ExtractJsonString(resp, "focusPageName");
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync || opName == "generate_2d_panel_layout" || opName == "generate_3d_panel_layout" || opName == "draw_single_line_diagram")
                            TryOpenProjectInGui(elk, focusPg);
                        AppendLine(label + " (Direct)", resp);
                        _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync) TryOpenProjectInGui(elk, "");
                        AppendLine("Error", ex.Message);
                        _statusLabel.Text = "Operation failed";
                    }));
                }
            });
        }

        private static Button MakeSmallButton(string text, int width, Color bg)
        {
            Button b = new Button
            {
                Text = text,
                Width = width,
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        public void DetectActiveProject()
        {
            string detected = TryDetectElkPath();
            if (!string.IsNullOrEmpty(detected) && string.IsNullOrWhiteSpace(_projectPathBox.Text))
                _projectPathBox.Text = detected;
        }

        private void BrowseElk()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "EPLAN Project (*.elk)|*.elk";
                if (ofd.ShowDialog() == DialogResult.OK)
                    _projectPathBox.Text = ofd.FileName;
            }
        }

        private void AttachSpecsFile()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "Spec / Schedule Files (*.xlsx;*.csv;*.txt;*.json)|*.xlsx;*.csv;*.txt;*.json";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    _inputBox.Text = "اقرأ ملف المواصفات التالي وطبقه/قارنه مع المشروع: " + ofd.FileName;
                }
            }
        }

        private void EnsureWorkerRunning()
        {
            if (CheckHealth())
            {
                _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                return;
            }

            string exe = ResolveWorkerExePath();
            if (string.IsNullOrEmpty(exe))
            {
                _statusLabel.Text = "Bridge Offline — Worker exe not built yet.";
                return;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, "--server --port 8788");
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process.Start(psi);
                _statusLabel.Text = "Starting EPLAN Worker Bridge (~10s)...";

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    for (int i = 0; i < 30; i++)
                    {
                        Thread.Sleep(1000);
                        if (CheckHealth())
                        {
                            BeginInvoke((System.Action)(() => _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready"));
                            return;
                        }
                    }
                    BeginInvoke((System.Action)(() => _statusLabel.Text = "Bridge failed to respond on 127.0.0.1:8788"));
                });
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "Bridge start error: " + ex.Message;
            }
        }

        private static bool CheckHealth()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(BridgeBaseUrl + "/health");
                req.Timeout = 1000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    return (int)resp.StatusCode == 200;
            }
            catch { return false; }
        }

        private void ToggleVoiceRecording()
        {
            if (!_isRecording)
            {
                _micButton.Enabled = false;
                _statusLabel.Text = "Starting microphone...";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        string resp = PostJson(BridgeBaseUrl + "/api/voice/start", "{}");
                        bool ok = resp.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;
                        BeginInvoke((System.Action)(() =>
                        {
                            _micButton.Enabled = true;
                            if (ok)
                            {
                                _isRecording = true;
                                _recordStartUtc = DateTime.UtcNow;
                                _micButton.BackColor = Color.FromArgb(185, 50, 50);
                                _micButton.Text = "Stop 0s";
                                _micTimer.Start();
                                _statusLabel.Text = "Recording voice... Speak now, then click Stop.";
                            }
                            else
                            {
                                string err = ExtractJsonString(resp, "error");
                                AppendLine("Voice Error", string.IsNullOrEmpty(err) ? resp : err);
                                _statusLabel.Text = "Mic failed";
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        BeginInvoke((System.Action)(() =>
                        {
                            _micButton.Enabled = true;
                            AppendLine("Voice Error", ex.Message);
                            _statusLabel.Text = "Bridge Offline";
                        }));
                    }
                });
            }
            else
            {
                _isRecording = false;
                _micTimer.Stop();
                _micButton.Enabled = false;
                _micButton.BackColor = Color.FromArgb(46, 82, 118);
                _micButton.Text = "Mic";
                _statusLabel.Text = "Transcribing voice...";

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        string resp = PostJson(BridgeBaseUrl + "/api/voice/stop", "{}");
                        bool ok = resp.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;
                        string transcript = ExtractJsonString(resp, "transcript");
                        string err = ExtractJsonString(resp, "error");
                        BeginInvoke((System.Action)(() =>
                        {
                            _micButton.Enabled = true;
                            if (ok && !string.IsNullOrWhiteSpace(transcript))
                            {
                                _inputBox.Text = transcript.Trim();
                                _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                                if (_voiceAutoSendChk.Checked)
                                {
                                    SendUserPrompt();
                                }
                            }
                            else
                            {
                                AppendLine("Voice", string.IsNullOrEmpty(err) ? "لم يتم التعرف على كلام واضح." : err);
                                _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        BeginInvoke((System.Action)(() =>
                        {
                            _micButton.Enabled = true;
                            AppendLine("Voice Error", ex.Message);
                            _statusLabel.Text = "Transcription failed";
                        }));
                    }
                });
            }
        }

        public void TriggerPrompt(string prompt)
        {
            _inputBox.Text = prompt;
            SendUserPrompt();
        }

        private void SendUserPrompt()
        {
            string msg = (_inputBox.Text ?? "").Trim();
            if (msg.Length == 0) return;

            string elk = (_projectPathBox.Text ?? "").Trim();
            string prov = Convert.ToString(_providerCombo.SelectedItem) ?? "gemini";
            bool confirm = _previewChk.Checked;
            bool autoSync = _autoSyncChk.Checked;

            _inputBox.Clear();
            AppendLine("You", msg);
            _sendButton.Enabled = false;
            _statusLabel.Text = "Thinking & reading EPLAN DataModel...";

            bool closedForSync = false;
            if (!confirm && autoSync && !string.IsNullOrEmpty(elk))
            {
                closedForSync = TryCloseProjectInGui(elk);
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string json = "{\"message\":" + JsonEscape(msg)
                        + ",\"elkPath\":" + JsonEscape(elk)
                        + ",\"provider\":" + JsonEscape(prov)
                        + ",\"confirmBeforeWrite\":" + (confirm ? "true" : "false")
                        + ",\"isArabic\":true}";

                    string respJson = PostJson(BridgeBaseUrl + "/api/chat", json);
                    string replyText = ExtractJsonString(respJson, "reply");
                    string planId = ExtractJsonString(respJson, "pendingPlanId");
                    string newElk = ExtractJsonString(respJson, "newElkPath");
                    string focusPg = ExtractJsonString(respJson, "focusPageName");
                    bool mutated = respJson.IndexOf("\"mutatedProject\":true", StringComparison.Ordinal) >= 0;
                    bool awaiting = respJson.IndexOf("\"awaitingApproval\":true", StringComparison.Ordinal) >= 0;
                    if (string.IsNullOrEmpty(replyText)) replyText = respJson;

                    BeginInvoke((System.Action)(() =>
                    {
                        if (!string.IsNullOrEmpty(newElk))
                        {
                            _projectPathBox.Text = newElk;
                            if (autoSync) TryOpenProjectInGui(newElk, focusPg);
                        }
                        else if ((closedForSync || mutated) && autoSync && !string.IsNullOrEmpty(elk))
                        {
                            TryOpenProjectInGui(elk, focusPg);
                        }
                        AppendLine("AI-Engineer", replyText);
                        if (awaiting && !string.IsNullOrEmpty(planId))
                        {
                            _pendingPlanId = planId;
                            _approvalLabel.Text = "Plan ready — click [Approve (تمام)] to execute with backup.";
                            _approvalBar.Visible = true;
                        }
                        else
                        {
                            _pendingPlanId = "";
                            _approvalBar.Visible = false;
                        }
                        _sendButton.Enabled = true;
                        _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync) TryOpenProjectInGui(elk, "");
                        AppendLine("Error", ex.Message);
                        _sendButton.Enabled = true;
                        _statusLabel.Text = "Request failed";
                    }));
                }
            });
        }

        private void ApprovePendingPlan()
        {
            if (string.IsNullOrEmpty(_pendingPlanId)) return;
            string elk = (_projectPathBox.Text ?? "").Trim();
            string planId = _pendingPlanId;
            bool closedForSync = _autoSyncChk.Checked && !string.IsNullOrEmpty(elk) && TryCloseProjectInGui(elk);

            _approvalBar.Visible = false;
            _statusLabel.Text = "Applying approved plan with automatic backup...";

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string respJson = PostJson(BridgeBaseUrl + "/api/plan/approve", "{\"planId\":" + JsonEscape(planId) + "}");
                    string replyText = ExtractJsonString(respJson, "reply");
                    string newElk = ExtractJsonString(respJson, "newElkPath");
                    string focusPg = ExtractJsonString(respJson, "focusPageName");
                    bool mutated = respJson.IndexOf("\"mutatedProject\":true", StringComparison.Ordinal) >= 0;
                    if (string.IsNullOrEmpty(replyText)) replyText = respJson;
                    BeginInvoke((System.Action)(() =>
                    {
                        if (!string.IsNullOrEmpty(newElk))
                        {
                            _projectPathBox.Text = newElk;
                            if (_autoSyncChk.Checked) TryOpenProjectInGui(newElk, focusPg);
                        }
                        else if ((closedForSync || mutated) && _autoSyncChk.Checked && !string.IsNullOrEmpty(elk))
                        {
                            TryOpenProjectInGui(elk, focusPg);
                        }
                        _pendingPlanId = "";
                        AppendLine("AI-Engineer (Executed)", replyText);
                        _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync) TryOpenProjectInGui(elk, "");
                        AppendLine("Error", ex.Message);
                        _statusLabel.Text = "Approval execution failed";
                    }));
                }
            });
        }

        private void RejectPendingPlan()
        {
            _pendingPlanId = "";
            _approvalBar.Visible = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { PostJson(BridgeBaseUrl + "/api/plan/reject", "{}"); } catch { }
            });
            AppendLine("System", "تم إلغاء خطة التعديل — لم يتم تغيير أي بيانات في المشروع.");
        }

        private void RunRollback()
        {
            string elk = (_projectPathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(elk))
            {
                MessageBox.Show("Select an EPLAN project (.elk) first.", "AI-Engineer");
                return;
            }
            if (MessageBox.Show("Restore the project to the state before the last AI mutation?", "Rollback Confirmation", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            bool closedForSync = _autoSyncChk.Checked && TryCloseProjectInGui(elk);
            _statusLabel.Text = "Rolling back to latest backup...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string resp = PostJson(BridgeBaseUrl + "/api/eplan/rollback", "{\"elkPath\":" + JsonEscape(elk) + "}");
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync) TryOpenProjectInGui(elk, "");
                        AppendLine("Rollback", resp);
                        _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((System.Action)(() =>
                    {
                        if (closedForSync) TryOpenProjectInGui(elk, "");
                        AppendLine("Rollback Error", ex.Message);
                    }));
                }
            });
        }

        public void OpenDrawSldDialog()
        {
            string elk = (_projectPathBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(elk) || !File.Exists(elk))
            {
                MessageBox.Show("Select or create an .elk project file first.", "AI-Engineer");
                return;
            }
            using (Form dlg = new Form())
            {
                dlg.Text = "Draw Distribution Panel Single Line Diagram (SLD)";
                dlg.Size = new Size(460, 320);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BackColor = Color.FromArgb(20, 26, 38);
                dlg.ForeColor = Color.White;

                Label pLbl = new Label { Text = "Panel Name:", Left = 16, Top = 14, Width = 190 };
                TextBox pBox = new TextBox { Text = "MDB-01", Left = 16, Top = 36, Width = 190 };

                Label vLbl = new Label { Text = "Supply Voltage:", Left = 226, Top = 14, Width = 200 };
                TextBox vBox = new TextBox { Text = "3x400V / 230V 50Hz", Left = 226, Top = 36, Width = 200 };

                Label mLbl = new Label { Text = "Main Breaker Rating (e.g. 40A):", Left = 16, Top = 70, Width = 190 };
                TextBox mBox = new TextBox { Text = "40A", Left = 16, Top = 92, Width = 190 };

                Label mcLbl = new Label { Text = "Main Cable Spec:", Left = 226, Top = 70, Width = 200 };
                TextBox mcBox = new TextBox { Text = "4x10mm2 Cu", Left = 226, Top = 92, Width = 200 };

                Label bcLbl = new Label { Text = "Number of Branch Breakers:", Left = 16, Top = 126, Width = 190 };
                TextBox bcBox = new TextBox { Text = "4", Left = 16, Top = 148, Width = 190 };

                Label brLbl = new Label { Text = "Branch Breaker Rating (e.g. 16A):", Left = 226, Top = 126, Width = 200 };
                TextBox brBox = new TextBox { Text = "16A", Left = 226, Top = 148, Width = 200 };

                Label cabLbl = new Label { Text = "Branch Cable Spec:", Left = 16, Top = 182, Width = 410 };
                TextBox cabBox = new TextBox { Text = "3x2.5mm2 Cu", Left = 16, Top = 204, Width = 410 };

                Button runBtn = MakeSmallButton("Draw SLD in EPLAN", 150, Color.FromArgb(35, 120, 145));
                runBtn.Left = 276; runBtn.Top = 240; runBtn.Height = 32;
                runBtn.Click += (s, e) =>
                {
                    int bCount;
                    if (!int.TryParse(bcBox.Text.Trim(), out bCount) || bCount < 1) bCount = 4;
                    string argsJson = "{"
                        + "\"panelName\":" + JsonEscape(pBox.Text.Trim())
                        + ",\"supplyVoltage\":" + JsonEscape(vBox.Text.Trim())
                        + ",\"mainBreakerRating\":" + JsonEscape(mBox.Text.Trim())
                        + ",\"mainCableSpec\":" + JsonEscape(mcBox.Text.Trim())
                        + ",\"branchCount\":" + bCount
                        + ",\"branchRating\":" + JsonEscape(brBox.Text.Trim())
                        + ",\"branchCableSpec\":" + JsonEscape(cabBox.Text.Trim())
                        + "}";
                    dlg.Close();
                    RunDirectOperation("Draw SLD", "draw_single_line_diagram", argsJson);
                };

                dlg.Controls.AddRange(new Control[] { pLbl, pBox, vLbl, vBox, mLbl, mBox, mcLbl, mcBox, bcLbl, bcBox, brLbl, brBox, cabLbl, cabBox, runBtn });
                dlg.ShowDialog(this);
            }
        }

        public void OpenCreateFromExcelDialog()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "Create New EPLAN Project from Excel";
                dlg.Size = new Size(490, 270);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BackColor = Color.FromArgb(20, 26, 38);
                dlg.ForeColor = Color.White;

                Label nLbl = new Label { Text = "New Project Name:", Left = 16, Top = 16, Width = 440 };
                TextBox nBox = new TextBox { Text = "Panel_Project_" + DateTime.Now.ToString("yyyyMMdd_HHmm"), Left = 16, Top = 38, Width = 440 };

                Label fLbl = new Label { Text = "Components Excel / CSV File (.xlsx or .csv):", Left = 16, Top = 74, Width = 440 };
                TextBox fBox = new TextBox { Left = 16, Top = 96, Width = 350 };
                Button pickBtn = MakeSmallButton("Browse...", 82, Color.FromArgb(46, 56, 78));
                pickBtn.Left = 374; pickBtn.Top = 95; pickBtn.Height = 24;
                pickBtn.Click += (s, e) =>
                {
                    using (OpenFileDialog ofd = new OpenFileDialog())
                    {
                        ofd.Filter = "Excel / CSV (*.xlsx;*.csv)|*.xlsx;*.csv";
                        if (ofd.ShowDialog() == DialogResult.OK) fBox.Text = ofd.FileName;
                    }
                };

                Label dLbl = new Label { Text = "Description / Customer (optional):", Left = 16, Top = 132, Width = 440 };
                TextBox dBox = new TextBox { Left = 16, Top = 154, Width = 440 };

                Button runBtn = MakeSmallButton("Create & Import", 140, Color.FromArgb(32, 120, 145));
                runBtn.Left = 316; runBtn.Top = 192; runBtn.Height = 32;
                runBtn.Click += (s, e) =>
                {
                    string projName = nBox.Text.Trim();
                    string excelPath = fBox.Text.Trim();
                    string desc = dBox.Text.Trim();
                    if (string.IsNullOrEmpty(projName)) { MessageBox.Show("Enter a project name."); return; }
                    if (string.IsNullOrEmpty(excelPath) || !File.Exists(excelPath)) { MessageBox.Show("Choose an existing .xlsx or .csv file."); return; }

                    dlg.Close();
                    _statusLabel.Text = "Creating EPLAN project & importing Excel components...";
                    AppendLine("System", "Creating project '" + projName + "' from " + Path.GetFileName(excelPath) + "...");

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            string payload = "{\"operation\":\"create_project_from_excel\",\"elkPath\":\"\",\"args\":{"
                                + "\"projectName\":" + JsonEscape(projName)
                                + ",\"filePath\":" + JsonEscape(excelPath)
                                + ",\"description\":" + JsonEscape(desc)
                                + ",\"placeOnSchematics\":true}}";
                            string resp = PostJson(BridgeBaseUrl + "/api/eplan/op", payload);
                            string newElk = ExtractJsonString(resp, "elkPath");
                            string focusPg = ExtractJsonString(resp, "focusPageName");
                            BeginInvoke((System.Action)(() =>
                            {
                                if (!string.IsNullOrEmpty(newElk) && File.Exists(newElk))
                                {
                                    _projectPathBox.Text = newElk;
                                    if (_autoSyncChk.Checked) TryOpenProjectInGui(newElk, focusPg);
                                }
                                AppendLine("Project Created", resp);
                                _statusLabel.Text = "Bridge Online (127.0.0.1:8788) | Ready";
                            }));
                        }
                        catch (Exception ex)
                        {
                            BeginInvoke((System.Action)(() =>
                            {
                                AppendLine("Create Error", ex.Message);
                                _statusLabel.Text = "Create project failed";
                            }));
                        }
                    });
                };

                dlg.Controls.AddRange(new Control[] { nLbl, nBox, fLbl, fBox, pickBtn, dLbl, dBox, runBtn });
                dlg.ShowDialog(this);
            }
        }

        public void OpenApiSettingsDialog()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "AI-Engineer — Multi-LLM BYOK Settings";
                dlg.Size = new Size(440, 290);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BackColor = Color.FromArgb(20, 26, 38);
                dlg.ForeColor = Color.White;

                Label pLbl = new Label { Text = "Provider (gemini / claude / openai):", Left = 16, Top = 16, Width = 390 };
                TextBox pBox = new TextBox { Text = Convert.ToString(_providerCombo.SelectedItem) ?? "gemini", Left = 16, Top = 38, Width = 390 };

                Label kLbl = new Label { Text = "API Key (stored encrypted via Win32 DPAPI):", Left = 16, Top = 74, Width = 390 };
                TextBox kBox = new TextBox { Left = 16, Top = 96, Width = 390, UseSystemPasswordChar = true };

                Label mLbl = new Label { Text = "Model (optional e.g. gemini-2.5-flash, gpt-4.1):", Left = 16, Top = 132, Width = 390 };
                TextBox mBox = new TextBox { Left = 16, Top = 154, Width = 390 };

                Button saveBtn = MakeSmallButton("Save", 100, Color.FromArgb(37, 120, 230));
                saveBtn.Left = 306;
                saveBtn.Top = 198;
                saveBtn.Height = 32;
                saveBtn.Click += (s, e) =>
                {
                    try
                    {
                        string prov = pBox.Text.Trim().ToLowerInvariant();
                        string keyField = prov == "claude" ? "claudeApiKey" : prov == "openai" ? "openAIApiKey" : "geminiApiKey";
                        string modelField = prov == "claude" ? "claudeModel" : prov == "openai" ? "openAIModel" : "geminiModel";
                        StringBuilder sb = new StringBuilder();
                        sb.Append("{\"provider\":").Append(JsonEscape(prov));
                        if (!string.IsNullOrWhiteSpace(kBox.Text))
                            sb.Append(",\"").Append(keyField).Append("\":").Append(JsonEscape(kBox.Text.Trim()));
                        if (!string.IsNullOrWhiteSpace(mBox.Text))
                            sb.Append(",\"").Append(modelField).Append("\":").Append(JsonEscape(mBox.Text.Trim()));
                        sb.Append("}");
                        PostJson(BridgeBaseUrl + "/api/config", sb.ToString());
                        int idx = _providerCombo.Items.IndexOf(prov);
                        if (idx >= 0) _providerCombo.SelectedIndex = idx;
                        dlg.Close();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Failed to save settings: " + ex.Message);
                    }
                };

                dlg.Controls.AddRange(new Control[] { pLbl, pBox, kLbl, kBox, mLbl, mBox, saveBtn });
                dlg.ShowDialog(this);
            }
        }

        private void AppendLine(string sender, string text)
        {
            _chatLog.AppendText("[" + sender + "] " + text + Environment.NewLine + Environment.NewLine);
            _chatLog.ScrollToCaret();
        }

        private static string PostJson(string url, string jsonBody)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = 300000;
            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        string errBody = sr.ReadToEnd();
                        if (!string.IsNullOrWhiteSpace(errBody)) return errBody;
                    }
                }
                throw;
            }
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            string needle = "\"" + key + "\":\"";
            int idx = json.IndexOf(needle, StringComparison.Ordinal);
            if (idx < 0) return "";
            idx += needle.Length;
            StringBuilder sb = new StringBuilder();
            while (idx < json.Length)
            {
                char c = json[idx++];
                if (c == '"') break;
                if (c == '\\' && idx < json.Length)
                {
                    char esc = json[idx++];
                    if (esc == 'n') sb.Append('\n');
                    else if (esc == 'r') sb.Append('\r');
                    else if (esc == 't') sb.Append('\t');
                    else if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                    else if (esc == 'u' && idx + 4 <= json.Length)
                    {
                        string hex = json.Substring(idx, 4);
                        int code;
                        if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out code))
                            sb.Append((char)code);
                        idx += 4;
                    }
                    else sb.Append(esc);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
