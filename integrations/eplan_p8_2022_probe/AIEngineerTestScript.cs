using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Windows.Forms;
using Eplan.EplApi.ApplicationFramework;
using Eplan.EplApi.Gui;
using Eplan.EplApi.Scripting;

public class AIEngineerTestScript
{
    private static readonly string LogPath =
        Path.Combine(Path.GetTempPath(), "AIEngineerEplanTest", "script_test.log");

    private static TestChatForm _activeForm;

    private static void Log(string msg)
    {
        try
        {
            string dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.AppendAllText(
                LogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + msg + Environment.NewLine
            );
        }
        catch
        {
        }
    }

    private static void EnsureRibbonButton()
    {
        try
        {
            RibbonBar ribbon = new RibbonBar();
            RibbonTab tab = ribbon.GetTab("AI-Engineer") ?? ribbon.AddTab("AI-Engineer");
            RibbonCommandGroup grp = tab.GetCommandGroup("AI Assistant") ?? tab.AddCommandGroup("AI Assistant");
            RibbonCommand cmd = grp.GetCommand("AI Chat Test");
            if (cmd == null)
            {
                cmd = grp.AddCommand("AI Chat Test", "AIENG_SCRIPT_CHAT");
                if (cmd != null)
                {
                    cmd.TooltipText = "Open AI-Engineer Chat Window inside EPLAN P8 2022";
                    cmd.Description = "Verified EPLAN C# Script Ribbon + Chat Window";
                }
            }
            Log("EnsureRibbonButton OK");
        }
        catch (Exception ex)
        {
            Log("EnsureRibbonButton ERROR: " + ex.GetType().FullName + ": " + ex.Message);
        }
    }

    [DeclareRegister]
    public void OnRegisterScript()
    {
        Log("DeclareRegister called in process: " + System.Diagnostics.Process.GetCurrentProcess().ProcessName);
        // RibbonBar exists only when GUI MainFrame is loaded (not during offline registration).
        string proc = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        if (proc.IndexOf("EPLAN", StringComparison.OrdinalIgnoreCase) >= 0 ||
            proc.IndexOf("W3", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            EnsureRibbonButton();
        }
    }

    [DeclareUnregister]
    public void OnUnregisterScript()
    {
        Log("DeclareUnregister called");
    }

    [DeclareEventHandler("onMainStart")]
    public void OnMainStart()
    {
        Log("onMainStart called in process: " + System.Diagnostics.Process.GetCurrentProcess().ProcessName);
        EnsureRibbonButton();
    }

    [DeclareAction("AIENG_SCRIPT_CHAT")]
    public void OpenChatAction()
    {
        Log("Action AIENG_SCRIPT_CHAT executed!");
        try
        {
            if (_activeForm != null && !_activeForm.IsDisposed)
            {
                _activeForm.RefreshStatus();
                _activeForm.BringToFront();
                _activeForm.Activate();
                return;
            }
            _activeForm = new TestChatForm();
            if (Application.MessageLoop)
                _activeForm.Show();
            else
                _activeForm.ShowDialog();
        }
        catch (Exception ex)
        {
            Log("OpenChatAction ERROR: " + ex.Message);
            MessageBox.Show("AI-Engineer Script Error:\n" + ex.Message, "AI-Engineer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private sealed class TestChatForm : Form
    {
        private readonly Label _statusLabel;
        private readonly RichTextBox _chatLog;
        private readonly TextBox _inputBox;

        public TestChatForm()
        {
            Text = "AI-Engineer â€” EPLAN P8 Test Chat (C# Script)";
            Size = new Size(460, 540);
            MinimumSize = new Size(360, 400);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(20, 24, 33);
            ForeColor = Color.FromArgb(236, 240, 248);
            Font = new Font("Segoe UI", 9.5f);

            Panel header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.FromArgb(28, 34, 48),
                Padding = new Padding(12, 10, 12, 8)
            };
            Label title = new Label
            {
                Text = "AI-Engineer â€” EPLAN P8 2022 (Live Script UI)",
                Dock = DockStyle.Top,
                Height = 24,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(120, 195, 255)
            };
            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(165, 230, 180),
                Font = new Font("Segoe UI", 8.5f),
                Text = "Ready inside EPLAN"
            };
            header.Controls.Add(_statusLabel);
            header.Controls.Add(title);

            _chatLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(15, 18, 25),
                ForeColor = Color.FromArgb(228, 233, 242),
                Font = new Font("Segoe UI", 9.5f)
            };

            Panel inputPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 56,
                BackColor = Color.FromArgb(28, 34, 48),
                Padding = new Padding(10)
            };
            Button sendBtn = new Button
            {
                Text = "Send",
                Dock = DockStyle.Right,
                Width = 84,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 125, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            sendBtn.FlatAppearance.BorderSize = 0;
            sendBtn.Click += (s, e) => SendMsg();

            _inputBox = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 22, 30),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10f)
            };
            _inputBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    SendMsg();
                }
            };
            inputPanel.Controls.Add(_inputBox);
            inputPanel.Controls.Add(sendBtn);

            Controls.Add(_chatLog);
            Controls.Add(inputPanel);
            Controls.Add(header);

            RefreshStatus();
        }

        public void RefreshStatus()
        {
            string proc = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            string bridge = PingBridge();
            _statusLabel.Text = "Process: " + proc + "  |  Bridge: " + bridge;
            Append("System", "AI-Engineer test chat loaded inside " + proc + " via EPLAN C# Script.");
        }

        private void SendMsg()
        {
            string txt = (_inputBox.Text ?? "").Trim();
            if (txt.Length == 0) return;
            _inputBox.Clear();
            Append("You", txt);
            Append("AI-Engineer (Test)", "ØªÙ… Ø§Ø³ØªÙ„Ø§Ù… Ø±Ø³Ø§Ù„ØªÙƒ Ø¨Ù†Ø¬Ø§Ø­ Ù…Ù† Ø¯Ø§Ø®Ù„ ÙˆØ§Ø¬Ù‡Ø© EPLAN! (" + txt + ")");
        }

        private void Append(string who, string msg)
        {
            _chatLog.AppendText("[" + who + "] " + msg + Environment.NewLine + Environment.NewLine);
            _chatLog.ScrollToCaret();
        }

        private static string PingBridge()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8765/health");
                req.Timeout = 1000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    return "Online (" + (int)resp.StatusCode + ")";
            }
            catch
            {
                return "Offline";
            }
        }
    }
}
