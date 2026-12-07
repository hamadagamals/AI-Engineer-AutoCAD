using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows.Forms;
using Eplan.EplApi.ApplicationFramework;
using Eplan.EplApi.DataModel;
using Eplan.EplApi.Gui;

[assembly: AssemblyTitle("Eplan.EplAddIn.AIEngineerTest")]
[assembly: AssemblyDescription("Minimal AI-Engineer IEplAddIn + Ribbon + Chat Window test for EPLAN Electric P8 2022")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace Eplan.EplAddIn.AIEngineerTest
{
    internal static class TestLogger
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "AIEngineerEplanTest", "addin_test.log");

        public static void Log(string msg)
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
                // Keep add-in callbacks resilient if logging fails.
            }
        }
    }

    public class AddInModule : IEplAddIn
    {
        public bool OnRegister(ref bool bLoadOnStart)
        {
            bLoadOnStart = true;
            TestLogger.Log("OnRegister called (bLoadOnStart=true)");
            return true;
        }

        public bool OnUnregister()
        {
            TestLogger.Log("OnUnregister called");
            return true;
        }

        public bool OnInit()
        {
            TestLogger.Log("OnInit called inside process: " + System.Diagnostics.Process.GetCurrentProcess().ProcessName);
            return true;
        }

        public bool OnInitGui()
        {
            TestLogger.Log("OnInitGui called");
            try
            {
                RibbonBar ribbon = new RibbonBar();
                RibbonTab tab = ribbon.GetTab("AI-Engineer") ?? ribbon.AddTab("AI-Engineer");
                RibbonCommandGroup group = tab.GetCommandGroup("AI Assistant") ?? tab.AddCommandGroup("AI Assistant");
                RibbonCommand cmd = group.GetCommand("AI Chat Test");
                if (cmd == null)
                {
                    cmd = group.AddCommand("AI Chat Test", "AIENG_EPLAN_TEST");
                    if (cmd != null)
                    {
                        cmd.TooltipText = "Open AI-Engineer Test Chat Window";
                        cmd.Description = "Test IEplAddIn loading and Ribbon command inside EPLAN P8 2022";
                    }
                }
                TestLogger.Log("Ribbon UI registered successfully (Tab=AI-Engineer, Command=AI Chat Test -> AIENG_EPLAN_TEST)");
            }
            catch (Exception ex)
            {
                TestLogger.Log("OnInitGui ERROR: " + ex.GetType().FullName + ": " + ex.Message);
            }
            return true;
        }

        public bool OnExit()
        {
            TestLogger.Log("OnExit called");
            return true;
        }
    }

    public class OpenTestChatAction : IEplAction
    {
        private static TestChatForm _activeForm;

        public bool OnRegister(ref string Name, ref int Ordinal)
        {
            Name = "AIENG_EPLAN_TEST";
            Ordinal = 20;
            TestLogger.Log("Action OnRegister called (Name=" + Name + ", Ordinal=" + Ordinal + ")");
            return true;
        }

        public void GetActionProperties(ref ActionProperties actionProperties)
        {
        }

        public bool Execute(ActionCallingContext oActionCallingContext)
        {
            TestLogger.Log("Action Execute(AIENG_EPLAN_TEST) called");
            try
            {
                if (_activeForm != null && !_activeForm.IsDisposed)
                {
                    _activeForm.RefreshContext();
                    _activeForm.BringToFront();
                    _activeForm.Activate();
                    return true;
                }

                _activeForm = new TestChatForm();
                if (Application.MessageLoop)
                    _activeForm.Show();
                else
                    _activeForm.ShowDialog();
            }
            catch (Exception ex)
            {
                TestLogger.Log("Execute ERROR: " + ex.GetType().FullName + ": " + ex.Message);
                MessageBox.Show(
                    "AI-Engineer Test Error:\n" + ex.Message,
                    "AI-Engineer EPLAN Test",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
            return true;
        }
    }

    internal sealed class TestChatForm : Form
    {
        private readonly Label _statusLabel;
        private readonly RichTextBox _chatLog;
        private readonly TextBox _inputBox;
        private readonly Button _sendButton;

        public TestChatForm()
        {
            Text = "AI-Engineer â€” EPLAN P8 Test Chat (IEplAddIn)";
            Size = new Size(480, 560);
            MinimumSize = new Size(380, 420);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(20, 24, 33);
            ForeColor = Color.FromArgb(236, 240, 248);
            Font = new Font("Segoe UI", 9.5f);

            Panel header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 68,
                BackColor = Color.FromArgb(28, 34, 48),
                Padding = new Padding(12, 10, 12, 8)
            };

            Label titleLabel = new Label
            {
                Text = "AI-Engineer Pro â€” EPLAN Electric P8 2022 (Add-in Test)",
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
                Text = "Checking EPLAN + AI-Engineer Bridge..."
            };

            header.Controls.Add(_statusLabel);
            header.Controls.Add(titleLabel);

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

            _sendButton = new Button
            {
                Text = "Send",
                Dock = DockStyle.Right,
                Width = 84,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 125, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _sendButton.FlatAppearance.BorderSize = 0;
            _sendButton.Click += (s, e) => SendUserMessage();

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
                    SendUserMessage();
                }
            };

            inputPanel.Controls.Add(_inputBox);
            inputPanel.Controls.Add(_sendButton);

            Controls.Add(_chatLog);
            Controls.Add(inputPanel);
            Controls.Add(header);

            RefreshContext();
        }

        public void RefreshContext()
        {
            string projectText = "No active project";
            try
            {
                using (new LockingStep())
                using (ProjectManager pm = new ProjectManager())
                {
                    Project proj = pm.CurrentProject;
                    if (proj != null)
                        projectText = proj.ProjectName + " (" + proj.Pages.Length + " pages)";
                }
            }
            catch (Exception ex)
            {
                projectText = "Project read: " + ex.Message;
            }

            string bridgeText = CheckBridgeHealth();
            _statusLabel.Text = "Project: " + projectText + "  |  Bridge: " + bridgeText;
            AppendLine("System", "IEplAddIn loaded inside " + System.Diagnostics.Process.GetCurrentProcess().ProcessName + ".");
            AppendLine("System", "Active Project: " + projectText);
            AppendLine("System", "AI-Engineer Bridge (127.0.0.1:8765): " + bridgeText);
        }

        private static string CheckBridgeHealth()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8765/health");
                req.Timeout = 1200;
                req.Method = "GET";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                return "Offline (" + ex.Message + ")";
            }
        }

        private void SendUserMessage()
        {
            string msg = (_inputBox.Text ?? string.Empty).Trim();
            if (msg.Length == 0)
                return;
            _inputBox.Clear();
            AppendLine("You", msg);
            string bridge = CheckBridgeHealth();
            AppendLine("AI-Engineer (Test)", "ØªÙ… Ø§Ø³ØªÙ„Ø§Ù… Ø±Ø³Ø§Ù„ØªÙƒ Ø¯Ø§Ø®Ù„ EPLAN Ø¨Ù†Ø¬Ø§Ø­! Ø§ØªØµØ§Ù„ Ø§Ù„Ø¬Ø³Ø±: " + bridge);
        }

        private void AppendLine(string sender, string text)
        {
            _chatLog.AppendText("[" + sender + "] " + text + Environment.NewLine + Environment.NewLine);
            _chatLog.ScrollToCaret();
        }
    }
}
