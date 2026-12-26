using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WeChatLocation
{
    internal sealed class CxlpForm : Form
    {
        private static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string RuntimeDir = Path.Combine(BaseDir, "runtime");
        private static readonly string NodeExe = Path.Combine(RuntimeDir, "node.exe");
        private static readonly string PythonExe = Path.Combine(RuntimeDir, "python", "python.exe");
        private static readonly string TempDir = Path.Combine(RuntimeDir, "tmp");
        private static readonly string CxlpDir = Path.Combine(RuntimeDir, "cxlp");
        private static readonly string BridgePath = Path.Combine(CxlpDir, "bridge.py");
        private static readonly string GrabScript = Path.Combine(CxlpDir, "cxlp-grab.cjs");
        private static readonly string TimerPath = Path.Combine(CxlpDir, "timer.json");
        private static readonly string AppId = "wx1b7a84c10639ca51";

        private Label lblAccount;
        private Button btnGrab;
        private Button btnPaste;
        private Button btnVerify;
        private Button btnClear;
        private ComboBox cboMode;
        private ComboBox cboPace;
        private TextBox txtDistance;
        private CheckBox chkRand;
        private CheckBox chkGyr;
        private CheckBox chkRunTime;
        private DateTimePicker dtpRunDate;
        private ComboBox cboRunHour;
        private ComboBox cboRunMinute;
        private Button btnRun;
        private Button btnCancel;
        private Label lblRunStatus;
        private CheckBox chkTimer;
        private TextBox txtMorning;
        private TextBox txtEvening;
        private Button btnSaveTimer;
        private Label lblTimerInfo;
        private TextBox txtStats;
        private Button btnStats;
        private TextBox txtLog;
        private System.Windows.Forms.Timer uiTimer;

        private readonly string[] paceLabels = new string[]
        {
            "自动", "3'00\"/公里", "3'30\"/公里", "4'00\"/公里", "4'30\"/公里",
            "5'00\"/公里", "5'30\"/公里", "6'00\"/公里", "6'30\"/公里",
            "7'00\"/公里", "7'30\"/公里", "8'00\"/公里", "9'00\"/公里", "10'00\"/公里"
        };
        private readonly int[] paceValues = new int[]
        {
            0, 180, 210, 240, 270, 300, 330, 360, 390, 420, 450, 480, 540, 600
        };

        private Process runProc;
        private volatile bool busy;
        private volatile bool cancelRequested;
        private volatile bool runResultSeen;
        private string runResultJson = "";
        private readonly object runLock = new object();
        private bool closing;
        private bool loggedIn;

        private bool timerOn;
        private string timerMorning = "06:30";
        private string timerEvening = "18:00";
        private string timerLastM = "";
        private string timerLastE = "";

        public CxlpForm()
        {
            InitializeUi();
            LoadTimerConfig();
            RefreshAccountSync();
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 15000;
            uiTimer.Tick += new EventHandler(uiTimer_Tick);
            uiTimer.Start();
            this.FormClosing += new FormClosingEventHandler(CxlpForm_FormClosing);
        }

        private static string Q(string s)
        {
            return "\"" + s.Replace("\"", "\\\"") + "\"";
        }

        private static string JsonEscape(string s)
        {
            if (s == null) s = "";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string ExtractObjectField(string json, string name)
        {
            if (json == null) return "";
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\\{([^{}]*)\\}");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static string ExtractArrayField(string json, string name)
        {
            if (json == null) return "";
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\\[");
            if (!m.Success) return "";
            int start = m.Index + m.Length;
            int depth = 1;
            bool inStr = false;
            bool esc = false;
            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                }
                else
                {
                    if (c == '"') inStr = true;
                    else if (c == '[') depth++;
                    else if (c == ']')
                    {
                        depth--;
                        if (depth == 0) return json.Substring(start, i - start);
                    }
                }
            }
            return "";
        }

        private static string JsonScalar(string json, string name)
        {
            if (json == null) return "";
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(\"(?:\\\\.|[^\"\\\\])*\"|-?\\d+(?:\\.\\d+)?|true|false|null)");
            if (!m.Success) return "";
            string v = m.Groups[1].Value;
            if (v.Length >= 2 && v[0] == '"')
            {
                string raw = v.Substring(1, v.Length - 2);
                try { return Regex.Unescape(raw); } catch { return raw; }
            }
            if (v == "null") return "";
            return v;
        }

        private static bool JsonBoolField(string json, string name)
        {
            return JsonScalar(json, name).ToLowerInvariant() == "true";
        }

        private static string LastJsonLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length > 0 && line[0] == '{') return line;
            }
            return "";
        }

        private static string FirstJsonLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length > 0 && line[0] == '{') return line;
            }
            return "";
        }

        private void InitializeUi()
        {
            this.Text = "苍霞乐跑 - 简单版";
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MinimizeBox = false;
            this.MaximizeBox = false;
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.ClientSize = new Size(760, 760);
            this.Font = new Font("Microsoft YaHei UI", 9F);

            Label hint = new Label();
            hint.Text = "先在主窗口启动服务并在微信打开「苍霞乐跑」→ 读取登录态 → 选择模式后开始跑步。只需操作一次登录态，之后可直接跑步。";
            hint.Location = new Point(12, 8);
            hint.Size = new Size(736, 32);
            hint.ForeColor = Color.FromArgb(70, 70, 70);
            this.Controls.Add(hint);

            GroupBox grpAccount = new GroupBox();
            grpAccount.Text = "账号";
            grpAccount.Location = new Point(12, 44);
            grpAccount.Size = new Size(736, 100);
            this.Controls.Add(grpAccount);

            btnGrab = new Button();
            btnGrab.Text = "① 一键读取微信登录态";
            btnGrab.Location = new Point(12, 24);
            btnGrab.Size = new Size(190, 32);
            btnGrab.Click += new EventHandler(btnGrab_Click);
            grpAccount.Controls.Add(btnGrab);

            btnPaste = new Button();
            btnPaste.Text = "粘贴登录态";
            btnPaste.Location = new Point(210, 24);
            btnPaste.Size = new Size(100, 32);
            btnPaste.Click += new EventHandler(btnPaste_Click);
            grpAccount.Controls.Add(btnPaste);

            btnVerify = new Button();
            btnVerify.Text = "验证";
            btnVerify.Location = new Point(320, 24);
            btnVerify.Size = new Size(76, 32);
            btnVerify.Click += new EventHandler(btnVerify_Click);
            grpAccount.Controls.Add(btnVerify);

            btnClear = new Button();
            btnClear.Text = "清除";
            btnClear.Location = new Point(406, 24);
            btnClear.Size = new Size(76, 32);
            btnClear.Click += new EventHandler(btnClear_Click);
            grpAccount.Controls.Add(btnClear);

            lblAccount = new Label();
            lblAccount.Text = "未登录：请先点「一键读取微信登录态」";
            lblAccount.Location = new Point(12, 64);
            lblAccount.Size = new Size(712, 24);
            lblAccount.ForeColor = Color.DimGray;
            grpAccount.Controls.Add(lblAccount);

            GroupBox grpRun = new GroupBox();
            grpRun.Text = "跑步";
            grpRun.Location = new Point(12, 152);
            grpRun.Size = new Size(736, 190);
            this.Controls.Add(grpRun);

            Label lblMode = new Label();
            lblMode.Text = "模式";
            lblMode.Location = new Point(12, 30);
            lblMode.AutoSize = true;
            grpRun.Controls.Add(lblMode);

            cboMode = new ComboBox();
            cboMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMode.Location = new Point(52, 26);
            cboMode.Size = new Size(180, 24);
            cboMode.Items.AddRange(new object[] { "定向跑（计入成绩）", "自由跑（不计成绩）" });
            cboMode.SelectedIndex = 0;
            grpRun.Controls.Add(cboMode);

            Label lblPace = new Label();
            lblPace.Text = "配速";
            lblPace.Location = new Point(248, 30);
            lblPace.AutoSize = true;
            grpRun.Controls.Add(lblPace);

            cboPace = new ComboBox();
            cboPace.DropDownStyle = ComboBoxStyle.DropDownList;
            cboPace.Location = new Point(288, 26);
            cboPace.Size = new Size(130, 24);
            cboPace.Items.AddRange(paceLabels);
            cboPace.SelectedIndex = 0;
            grpRun.Controls.Add(cboPace);

            Label lblDistance = new Label();
            lblDistance.Text = "距离(km)";
            lblDistance.Location = new Point(438, 30);
            lblDistance.AutoSize = true;
            grpRun.Controls.Add(lblDistance);

            txtDistance = new TextBox();
            txtDistance.Location = new Point(506, 26);
            txtDistance.Size = new Size(64, 24);
            grpRun.Controls.Add(txtDistance);

            Label lblAuto = new Label();
            lblAuto.Text = "留空=自动";
            lblAuto.Location = new Point(578, 30);
            lblAuto.AutoSize = true;
            lblAuto.ForeColor = Color.DimGray;
            grpRun.Controls.Add(lblAuto);

            chkRand = new CheckBox();
            chkRand.Text = "随机化轨迹参数";
            chkRand.Location = new Point(12, 66);
            chkRand.AutoSize = true;
            chkRand.Checked = true;
            grpRun.Controls.Add(chkRand);

            chkGyr = new CheckBox();
            chkGyr.Text = "提交陀螺仪";
            chkGyr.Location = new Point(160, 66);
            chkGyr.AutoSize = true;
            chkGyr.Checked = true;
            grpRun.Controls.Add(chkGyr);

            btnRun = new Button();
            btnRun.Text = "开始跑步";
            btnRun.Location = new Point(380, 56);
            btnRun.Size = new Size(150, 38);
            btnRun.Click += new EventHandler(btnRun_Click);
            grpRun.Controls.Add(btnRun);

            btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Location = new Point(540, 56);
            btnCancel.Size = new Size(84, 38);
            btnCancel.Enabled = false;
            btnCancel.Click += new EventHandler(btnCancel_Click);
            grpRun.Controls.Add(btnCancel);

            lblRunStatus = new Label();
            lblRunStatus.Text = "就绪";
            lblRunStatus.Location = new Point(12, 102);
            lblRunStatus.Size = new Size(712, 24);
            lblRunStatus.ForeColor = Color.DimGray;
            grpRun.Controls.Add(lblRunStatus);

            chkRunTime = new CheckBox();
            chkRunTime.Text = "指定记录开始时间";
            chkRunTime.Location = new Point(12, 126);
            chkRunTime.AutoSize = true;
            grpRun.Controls.Add(chkRunTime);

            dtpRunDate = new DateTimePicker();
            dtpRunDate.Format = DateTimePickerFormat.Short;
            dtpRunDate.Location = new Point(160, 122);
            dtpRunDate.Size = new Size(120, 24);
            dtpRunDate.Value = DateTime.Today;
            grpRun.Controls.Add(dtpRunDate);

            cboRunHour = new ComboBox();
            cboRunHour.DropDownStyle = ComboBoxStyle.DropDownList;
            cboRunHour.Location = new Point(288, 122);
            cboRunHour.Size = new Size(50, 24);
            for (int h = 0; h < 24; h++)
            {
                cboRunHour.Items.Add(h.ToString("00"));
            }
            cboRunHour.SelectedIndex = DateTime.Now.Hour;
            grpRun.Controls.Add(cboRunHour);

            Label lblHour = new Label();
            lblHour.Text = "时";
            lblHour.Location = new Point(340, 126);
            lblHour.AutoSize = true;
            grpRun.Controls.Add(lblHour);

            cboRunMinute = new ComboBox();
            cboRunMinute.DropDownStyle = ComboBoxStyle.DropDownList;
            cboRunMinute.Location = new Point(358, 122);
            cboRunMinute.Size = new Size(50, 24);
            for (int m = 0; m < 60; m++)
            {
                cboRunMinute.Items.Add(m.ToString("00"));
            }
            cboRunMinute.SelectedIndex = DateTime.Now.Minute;
            grpRun.Controls.Add(cboRunMinute);

            Label lblMinute = new Label();
            lblMinute.Text = "分";
            lblMinute.Location = new Point(410, 126);
            lblMinute.AutoSize = true;
            grpRun.Controls.Add(lblMinute);

            Label lblRunTimeTip = new Label();
            lblRunTimeTip.Text = "未勾选则不使用；改时间会自动勾选。";
            lblRunTimeTip.Location = new Point(432, 126);
            lblRunTimeTip.Size = new Size(294, 22);
            lblRunTimeTip.ForeColor = Color.FromArgb(110, 110, 110);
            grpRun.Controls.Add(lblRunTimeTip);

            dtpRunDate.ValueChanged += delegate { chkRunTime.Checked = true; };
            cboRunHour.SelectedIndexChanged += delegate { chkRunTime.Checked = true; };
            cboRunMinute.SelectedIndexChanged += delegate { chkRunTime.Checked = true; };

            Label lblRunTip = new Label();
            lblRunTip.Text = "定向跑会计入成绩；自由跑用于测试链路。两次提交间隔太近时，服务器会提示需要等待。";
            lblRunTip.Location = new Point(12, 160);
            lblRunTip.Size = new Size(712, 22);
            lblRunTip.ForeColor = Color.FromArgb(110, 110, 110);
            grpRun.Controls.Add(lblRunTip);

            GroupBox grpTimer = new GroupBox();
            grpTimer.Text = "本机定时";
            grpTimer.Location = new Point(12, 350);
            grpTimer.Size = new Size(736, 110);
            this.Controls.Add(grpTimer);

            chkTimer = new CheckBox();
            chkTimer.Text = "启用定时";
            chkTimer.Location = new Point(12, 24);
            chkTimer.AutoSize = true;
            grpTimer.Controls.Add(chkTimer);

            Label lblMorning = new Label();
            lblMorning.Text = "早";
            lblMorning.Location = new Point(106, 28);
            lblMorning.AutoSize = true;
            grpTimer.Controls.Add(lblMorning);

            txtMorning = new TextBox();
            txtMorning.Location = new Point(130, 24);
            txtMorning.Size = new Size(60, 24);
            txtMorning.Text = "06:30";
            grpTimer.Controls.Add(txtMorning);

            Label lblEvening = new Label();
            lblEvening.Text = "晚";
            lblEvening.Location = new Point(208, 28);
            lblEvening.AutoSize = true;
            grpTimer.Controls.Add(lblEvening);

            txtEvening = new TextBox();
            txtEvening.Location = new Point(232, 24);
            txtEvening.Size = new Size(60, 24);
            txtEvening.Text = "18:00";
            grpTimer.Controls.Add(txtEvening);

            btnSaveTimer = new Button();
            btnSaveTimer.Text = "保存定时";
            btnSaveTimer.Location = new Point(312, 22);
            btnSaveTimer.Size = new Size(94, 28);
            btnSaveTimer.Click += new EventHandler(btnSaveTimer_Click);
            grpTimer.Controls.Add(btnSaveTimer);

            lblTimerInfo = new Label();
            lblTimerInfo.Text = "未启用";
            lblTimerInfo.Location = new Point(12, 58);
            lblTimerInfo.Size = new Size(712, 22);
            lblTimerInfo.ForeColor = Color.DimGray;
            grpTimer.Controls.Add(lblTimerInfo);

            Label lblTimerTip = new Label();
            lblTimerTip.Text = "到点后 2 分钟内自动按上方设置执行一次；需要保持本窗口打开。";
            lblTimerTip.Location = new Point(12, 82);
            lblTimerTip.Size = new Size(712, 22);
            lblTimerTip.ForeColor = Color.FromArgb(110, 110, 110);
            grpTimer.Controls.Add(lblTimerTip);

            GroupBox grpStats = new GroupBox();
            grpStats.Text = "成绩";
            grpStats.Location = new Point(12, 468);
            grpStats.Size = new Size(736, 90);
            this.Controls.Add(grpStats);

            btnStats = new Button();
            btnStats.Text = "刷新成绩";
            btnStats.Location = new Point(12, 24);
            btnStats.Size = new Size(96, 30);
            btnStats.Click += new EventHandler(btnStats_Click);
            grpStats.Controls.Add(btnStats);

            txtStats = new TextBox();
            txtStats.Location = new Point(120, 22);
            txtStats.Size = new Size(604, 56);
            txtStats.Multiline = true;
            txtStats.ReadOnly = true;
            txtStats.ScrollBars = ScrollBars.Vertical;
            txtStats.BackColor = Color.FromArgb(250, 250, 250);
            txtStats.Font = new Font("Microsoft YaHei UI", 8.5F);
            grpStats.Controls.Add(txtStats);

            GroupBox grpLog = new GroupBox();
            grpLog.Text = "日志";
            grpLog.Location = new Point(12, 566);
            grpLog.Size = new Size(736, 180);
            this.Controls.Add(grpLog);

            txtLog = new TextBox();
            txtLog.Location = new Point(12, 24);
            txtLog.Size = new Size(712, 144);
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BackColor = Color.FromArgb(250, 250, 250);
            txtLog.Font = new Font("Consolas", 8.5F);
            grpLog.Controls.Add(txtLog);
        }

        private bool RuntimeOk()
        {
            return File.Exists(PythonExe) && File.Exists(BridgePath) && File.Exists(GrabScript) && File.Exists(NodeExe);
        }

        private ProcessStartInfo BuildPythonPsi(string command)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = PythonExe;
            psi.Arguments = Q(BridgePath) + " " + command;
            psi.WorkingDirectory = CxlpDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";
            psi.EnvironmentVariables["PYTHONPATH"] = Path.Combine(RuntimeDir, "pylib") + ";" + CxlpDir;
            psi.EnvironmentVariables["TEMP"] = TempDir;
            psi.EnvironmentVariables["TMP"] = TempDir;
            return psi;
        }

        private ProcessStartInfo BuildNodePsi()
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = NodeExe;
            psi.Arguments = Q(GrabScript) + " " + AppId + " 62000";
            psi.WorkingDirectory = CxlpDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.EnvironmentVariables["TEMP"] = TempDir;
            psi.EnvironmentVariables["TMP"] = TempDir;
            psi.EnvironmentVariables["NODE_NO_WARNINGS"] = "1";
            return psi;
        }

        private sealed class CaptureResult
        {
            public int ExitCode;
            public string StdOut = "";
            public string StdErr = "";
        }

        private static CaptureResult RunCaptureProcess(ProcessStartInfo psi, string stdinText, int timeoutMs)
        {
            CaptureResult res = new CaptureResult();
            try
            {
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.Start();
                    if (psi.RedirectStandardInput && stdinText != null)
                    {
                        byte[] inputBytes = new UTF8Encoding(false).GetBytes(stdinText);
                        p.StandardInput.BaseStream.Write(inputBytes, 0, inputBytes.Length);
                        p.StandardInput.BaseStream.Flush();
                    }
                    if (psi.RedirectStandardInput)
                    {
                        p.StandardInput.Close();
                    }
                    Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                    Task<string> errTask = p.StandardError.ReadToEndAsync();
                    bool exited = p.WaitForExit(timeoutMs);
                    if (!exited)
                    {
                        try { p.Kill(); } catch { }
                        res.ExitCode = -1;
                    }
                    else
                    {
                        res.ExitCode = p.ExitCode;
                    }
                    try { res.StdOut = outTask.Result; } catch { }
                    try { res.StdErr = errTask.Result; } catch { }
                }
            }
            catch (Exception ex)
            {
                res.ExitCode = -1;
                res.StdErr = ex.Message;
            }
            return res;
        }

        private CaptureResult RunBridgeCapture(string command, string stdinText, int timeoutMs)
        {
            return RunCaptureProcess(BuildPythonPsi(command), stdinText, timeoutMs);
        }

        private void AppendLog(string line)
        {
            if (closing || line == null) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(delegate { AppendLogUi(line); })); } catch { }
            }
            else
            {
                AppendLogUi(line);
            }
        }

        private void AppendLogUi(string line)
        {
            if (closing) return;
            if (line.Length > 1200) line = line.Substring(0, 1200) + " ...";
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss ") + line + "\r\n");
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        private void SetAccountLabel(string text, Color color)
        {
            lblAccount.Text = text;
            lblAccount.ForeColor = color;
        }

        private void ApplyAccountJson(string json)
        {
            string acc = ExtractObjectField(json, "account");
            if (string.IsNullOrEmpty(acc))
            {
                loggedIn = false;
                SetAccountLabel("未登录：请先点「一键读取微信登录态」或「粘贴登录态」", Color.DimGray);
                UpdateButtons();
                return;
            }
            string name = JsonScalar(acc, "name");
            string num = JsonScalar(acc, "student_num");
            string uid = JsonScalar(acc, "uid");
            if (uid.Length == 0)
            {
                loggedIn = false;
                SetAccountLabel("未登录：请先读取或录入登录态", Color.DimGray);
            }
            else
            {
                loggedIn = true;
                string who = name.Length > 0 ? name : "未知姓名";
                string sn = num.Length > 0 ? num : ("uid " + uid);
                SetAccountLabel("已登录：" + who + " / " + sn + "（数据仅存本机 accounts.json）", Color.ForestGreen);
            }
            UpdateButtons();
        }

        private void RefreshAccountSync()
        {
            if (!RuntimeOk())
            {
                loggedIn = false;
                SetAccountLabel("缺少 runtime\\python 或 runtime\\cxlp 文件，请确认程序完整。", Color.Firebrick);
                UpdateButtons();
                return;
            }
            CaptureResult r = RunBridgeCapture("account", "", 15000);
            string line = FirstJsonLine(r.StdOut);
            if (line.Length == 0)
            {
                SetAccountLabel("读取账号失败：" + (r.StdErr.Length > 0 ? r.StdErr.Trim() : "无返回"), Color.Firebrick);
                UpdateButtons();
                return;
            }
            ApplyAccountJson(line);
        }

        private void UpdateButtons()
        {
            bool ok = RuntimeOk();
            bool b = busy;
            btnGrab.Enabled = ok && !b;
            btnPaste.Enabled = ok && !b;
            btnVerify.Enabled = ok && !b && loggedIn;
            btnClear.Enabled = ok && !b;
            btnStats.Enabled = ok && !b && loggedIn;
            btnRun.Enabled = ok && !b && loggedIn;
            btnCancel.Enabled = b;
            btnSaveTimer.Enabled = !b;
            if (cboMode != null) cboMode.Enabled = !b;
            cboPace.Enabled = !b;
            txtDistance.Enabled = !b;
            chkRand.Enabled = !b;
            chkGyr.Enabled = !b;
        }

        private void ShowMessageOnUi(string title, string text, MessageBoxIcon icon)
        {
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!closing) MessageBox.Show(this, text, title, MessageBoxButtons.OK, icon);
                }));
            }
            catch { }
        }

        private void HandleAccountResponse(string title, string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                AppendLog(title + "失败：没有返回结果");
                SetAccountLabel("操作失败：" + title, Color.Firebrick);
                UpdateButtons();
                return;
            }
            bool ok = JsonBoolField(json, "ok");
            string msg = JsonScalar(json, "message");
            ApplyAccountJson(json);
            string line = title + (ok ? "成功" : "失败") + (msg.Length > 0 ? "：" + msg : "");
            AppendLog(line);
            if (!ok)
            {
                if (msg.Length > 0) ShowMessageOnUi(title + "失败", msg, MessageBoxIcon.Warning);
                else if (title.IndexOf("验证") >= 0 || title.IndexOf("读取") >= 0)
                    MessageBox.Show(this, line, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                lblRunStatus.Text = "登录态有效，可以开始跑步";
                lblRunStatus.ForeColor = Color.ForestGreen;
            }
            UpdateButtons();
        }

        private bool CheckAccountReady()
        {
            if (!loggedIn)
            {
                MessageBox.Show(this, "请先点「一键读取微信登录态」，或点「粘贴登录态」录入。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            return true;
        }

        private void btnGrab_Click(object sender, EventArgs e)
        {
            if (!RuntimeOk())
            {
                MessageBox.Show(this, "缺少 runtime\\python 或 runtime\\cxlp 文件。", "文件缺失", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (busy) return;
            SetAccountLabel("正在读取微信小程序登录态...", Color.DarkOrange);
            Thread t = new Thread(delegate()
            {
                CaptureResult nr = RunCaptureProcess(BuildNodePsi(), null, 25000);
                string nline = LastJsonLine(nr.StdOut);
                string nerr = "";
                if (nline.Length == 0)
                {
                    nerr = nr.StdErr.Trim();
                    if (nerr.Length == 0) nerr = "无法连接定位服务，请确认已在主窗口启动服务并打开苍霞乐跑小程序。";
                    BeginInvoke(new Action(delegate
                    {
                        AppendLog("读取微信登录态失败：" + nerr);
                        SetAccountLabel("读取失败：" + nerr, Color.Firebrick);
                        UpdateButtons();
                    }));
                    return;
                }
                if (!JsonBoolField(nline, "ok"))
                {
                    nerr = JsonScalar(nline, "err");
                    if (nerr.Length == 0) nerr = "小程序存储里未找到登录数据";
                    BeginInvoke(new Action(delegate
                    {
                        AppendLog("读取微信登录态失败：" + nerr);
                        SetAccountLabel("读取失败：" + nerr, Color.Firebrick);
                        UpdateButtons();
                    }));
                    return;
                }
                CaptureResult pr = RunBridgeCapture("grab", nline, 60000);
                string pline = LastJsonLine(pr.StdOut);
                if (pline.Length == 0)
                {
                    string perr = pr.StdErr.Trim();
                    if (perr.Length == 0) perr = "保存登录态失败，没有返回结果";
                    BeginInvoke(new Action(delegate
                    {
                        AppendLog("读取微信登录态失败：" + perr);
                        SetAccountLabel("读取失败：" + perr, Color.Firebrick);
                        UpdateButtons();
                    }));
                    return;
                }
                BeginInvoke(new Action(delegate
                {
                    AppendLog("已从微信读取登录态");
                    HandleAccountResponse("读取登录态", pline);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void btnPaste_Click(object sender, EventArgs e)
        {
            if (!RuntimeOk()) { MessageBox.Show(this, "缺少 runtime\\python 或 runtime\\cxlp 文件。", "文件缺失", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            if (busy) return;
            using (CxlpLoginDialog dlg = new CxlpLoginDialog())
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string payload = "{\"text\":" + JsonEscape(dlg.LoginText) +
                    ",\"uid\":" + JsonEscape(dlg.Uid) +
                    ",\"token\":" + JsonEscape(dlg.Token) + "}";
                SetAccountLabel("正在验证登录态...", Color.DarkOrange);
                Thread t = new Thread(delegate()
                {
                    CaptureResult r = RunBridgeCapture("login", payload, 60000);
                    string line = LastJsonLine(r.StdOut);
                    if (line.Length == 0)
                    {
                        string err = r.StdErr.Trim();
                        if (err.Length == 0) err = "登录态验证失败，没有返回结果";
                        BeginInvoke(new Action(delegate
                        {
                            AppendLog("录入登录态失败：" + err);
                            SetAccountLabel("录入失败：" + err, Color.Firebrick);
                            UpdateButtons();
                        }));
                        return;
                    }
                    BeginInvoke(new Action(delegate
                    {
                        HandleAccountResponse("录入登录态", line);
                    }));
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        private void btnVerify_Click(object sender, EventArgs e)
        {
            if (busy || !CheckRuntimeOk()) return;
            SetAccountLabel("正在验证账号...", Color.DarkOrange);
            Thread t = new Thread(delegate()
            {
                CaptureResult r = RunBridgeCapture("verify", "", 60000);
                string line = LastJsonLine(r.StdOut);
                if (line.Length == 0)
                {
                    string err = r.StdErr.Trim();
                    if (err.Length == 0) err = "验证失败";
                    BeginInvoke(new Action(delegate
                    {
                        AppendLog("验证失败：" + err);
                        SetAccountLabel("验证失败：" + err, Color.Firebrick);
                        UpdateButtons();
                    }));
                    return;
                }
                BeginInvoke(new Action(delegate { HandleAccountResponse("验证", line); }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private bool CheckRuntimeOk()
        {
            if (!RuntimeOk())
            {
                MessageBox.Show(this, "缺少 runtime\\python 或 runtime\\cxlp 文件。", "文件缺失", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            return true;
        }

        private void btnClear_Click(object sender, EventArgs e)
        {
            if (busy || !CheckRuntimeOk()) return;
            if (MessageBox.Show(this, "清除本机保存的登录态？", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            CaptureResult r = RunBridgeCapture("clear", "", 15000);
            loggedIn = false;
            SetAccountLabel("未登录：请先点「一键读取微信登录态」", Color.DimGray);
            txtStats.Text = "";
            lblRunStatus.Text = "已清除登录态";
            lblRunStatus.ForeColor = Color.DimGray;
            AppendLog("已清除登录态");
            UpdateButtons();
        }

        private DateTime SelectedRunTime()
        {
            int hour = cboRunHour.SelectedIndex >= 0 ? cboRunHour.SelectedIndex : 0;
            int minute = cboRunMinute.SelectedIndex >= 0 ? cboRunMinute.SelectedIndex : 0;
            return dtpRunDate.Value.Date.AddHours(hour).AddMinutes(minute);
        }

        private string BuildRunConfigJson(bool isAuto)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"mode\":").Append(cboMode.SelectedIndex == 1 ? "\"free\"" : "\"directed\"");
            sb.Append(",\"rand\":").Append(chkRand.Checked ? "true" : "false");
            sb.Append(",\"no_gyr\":").Append(chkGyr.Checked ? "false" : "true");
            if (cboPace.SelectedIndex > 0 && cboPace.SelectedIndex < paceValues.Length)
            {
                sb.Append(",\"pace\":").Append(paceValues[cboPace.SelectedIndex].ToString(CultureInfo.InvariantCulture));
            }
            string dist = txtDistance.Text.Trim();
            if (dist.Length > 0)
            {
                double km;
                if (!double.TryParse(dist, NumberStyles.Float, CultureInfo.InvariantCulture, out km) || km <= 0 || km > 30)
                {
                    MessageBox.Show(this, "距离请填大于 0 的数字（公里），或留空自动。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                sb.Append(",\"distance\":").Append((km * 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
            }
            if (!isAuto && chkRunTime.Checked)
            {
                DateTime chosen = SelectedRunTime();
                if (chosen.Year < 2000 || chosen.Year > 2100)
                {
                    MessageBox.Show(this, "指定时间请在 2000-2100 年之间。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                long epoch = (long)((chosen.ToUniversalTime()
                    - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
                sb.Append(",\"start_time\":").Append(epoch.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append("}");
            return sb.ToString();
        }

        private void btnRun_Click(object sender, EventArgs e)
        {
            if (!CheckAccountReady() || busy || !CheckRuntimeOk()) return;
            if (!chkRunTime.Checked && Math.Abs((SelectedRunTime() - DateTime.Now).TotalSeconds) >= 300)
            {
                DialogResult dr = MessageBox.Show(this,
                    "界面上的日期/时间与现在不同，但“指定记录开始时间”没有勾选。\n\n"
                    + "选择“是”：勾选并按 " + SelectedRunTime().ToString("yyyy-MM-dd HH:mm") + " 提交；\n"
                    + "选择“否”：不勾选，按当前时间提交；选择“取消”返回。",
                    "确认开始时间", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel) return;
                if (dr == DialogResult.Yes) chkRunTime.Checked = true;
            }
            StartRunFromUi(false);
        }

        private void StartRunFromUi(bool auto)
        {
            if (busy || closing) return;
            string cfg = BuildRunConfigJson(auto);
            if (cfg == null) return;
            busy = true;
            cancelRequested = false;
            runResultSeen = false;
            runResultJson = "";
            lblRunStatus.Text = auto ? "定时任务执行中..." : "正在提交，请稍候...";
            lblRunStatus.ForeColor = Color.DarkOrange;
            UpdateButtons();
            AppendLog(auto ? "=== 定时自动跑步 ===" : "=== 开始跑步 ===");
            if (!auto)
            {
                if (chkRunTime.Checked)
                    AppendLog("记录开始时间：" + SelectedRunTime().ToString("yyyy-MM-dd HH:mm") + "（指定）");
                else
                    AppendLog("记录开始时间：按当前时间（未勾选“指定记录开始时间”）");
            }
            try
            {
                ProcessStartInfo psi = BuildPythonPsi("run");
                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += new DataReceivedEventHandler(delegate(object s, DataReceivedEventArgs a)
                {
                    if (a.Data == null) return;
                    HandleRunLine(a.Data);
                });
                p.ErrorDataReceived += new DataReceivedEventHandler(delegate(object s, DataReceivedEventArgs a)
                {
                    if (a.Data != null && a.Data.Trim().Length > 0) AppendLog(a.Data);
                });
                p.Exited += new EventHandler(delegate(object s, EventArgs a)
                {
                    try
                    {
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            Thread.Sleep(500);
                            try { BeginInvoke(new Action(HandleRunExited)); } catch { }
                        });
                    }
                    catch { }
                });
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                try
                {
                    byte[] inputBytes = new UTF8Encoding(false).GetBytes(cfg);
                    p.StandardInput.BaseStream.Write(inputBytes, 0, inputBytes.Length);
                    p.StandardInput.BaseStream.Flush();
                }
                catch { }
                try { p.StandardInput.Close(); } catch { }
                runProc = p;
            }
            catch (Exception ex)
            {
                busy = false;
                lblRunStatus.Text = "启动失败：" + ex.Message;
                lblRunStatus.ForeColor = Color.Firebrick;
                AppendLog("启动失败：" + ex.Message);
                UpdateButtons();
            }
        }

        private void HandleRunLine(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0 && trimmed[0] == '{')
            {
                string type = JsonScalar(trimmed, "type");
                if (type == "log")
                {
                    string msg = JsonScalar(trimmed, "msg");
                    AppendLog(msg);
                    return;
                }
                if (type == "result")
                {
                    lock (runLock)
                    {
                        runResultJson = trimmed;
                        runResultSeen = true;
                    }
                    try { BeginInvoke(new Action(HandleRunResult)); } catch { }
                    return;
                }
            }
            AppendLog(line);
        }

        private void HandleRunResult()
        {
            string json;
            lock (runLock)
            {
                json = runResultJson;
            }
            if (string.IsNullOrEmpty(json)) return;
            busy = false;
            bool ok = JsonBoolField(json, "ok");
            string reason = JsonScalar(json, "reason");
            if (ok)
            {
                string rid = JsonScalar(json, "record_id");
                string status = JsonScalar(json, "status");
                string distance = JsonScalar(json, "distance");
                string used = JsonScalar(json, "used");
                lblRunStatus.Text = "完成：记录号 " + rid + "，状态 " + status + "，距离 " + distance + " km，用时 " + used + " 秒";
                lblRunStatus.ForeColor = Color.ForestGreen;
                AppendLog("跑步完成：记录号 " + rid + "，状态 " + status + (reason.Length > 0 ? "（" + reason + "）" : ""));
                StartStatsRefresh(2500);
            }
            else
            {
                if (cancelRequested)
                {
                    lblRunStatus.Text = "已取消";
                    lblRunStatus.ForeColor = Color.DimGray;
                    AppendLog("已取消本次跑步");
                }
                else
                {
                    lblRunStatus.Text = "失败：" + reason;
                    lblRunStatus.ForeColor = Color.Firebrick;
                    AppendLog("跑步失败：" + reason);
                }
            }
            UpdateButtons();
        }

        private void HandleRunExited()
        {
            if (runProc != null && runProc.HasExited)
            {
                try { runProc.Dispose(); } catch { }
                runProc = null;
            }
            lock (runLock)
            {
                if (!runResultSeen && busy)
                {
                    busy = false;
                    lblRunStatus.Text = cancelRequested ? "已取消" : "进程已结束，但没有收到结果";
                    lblRunStatus.ForeColor = cancelRequested ? Color.DimGray : Color.Firebrick;
                    AppendLog(lblRunStatus.Text);
                    UpdateButtons();
                }
            }
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            if (runProc == null) return;
            cancelRequested = true;
            try { runProc.Kill(); } catch { }
            AppendLog("已请求取消...");
        }

        private void StartStatsRefresh(int delayMs)
        {
            Thread t = new Thread(delegate()
            {
                if (delayMs > 0) Thread.Sleep(delayMs);
                try { if (!closing) BeginInvoke(new Action(RefreshStatsAsync)); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void btnStats_Click(object sender, EventArgs e)
        {
            if (!CheckAccountReady() || busy || !CheckRuntimeOk()) return;
            RefreshStatsAsync();
        }

        private void RefreshStatsAsync()
        {
            if (busy) return;
            Thread t = new Thread(delegate()
            {
                CaptureResult r = RunBridgeCapture("stats", "", 60000);
                string line = LastJsonLine(r.StdOut);
                if (line.Length == 0)
                {
                    string err = r.StdErr.Trim();
                    if (err.Length == 0) err = "查询失败";
                    BeginInvoke(new Action(delegate { txtStats.Text = "查询失败：" + err; AppendLog("查询成绩失败：" + err); }));
                    return;
                }
                BeginInvoke(new Action(delegate
                {
                    ApplyAccountJson(line);
                    ShowStatsJson(line);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ShowStatsJson(string json)
        {
            string statsObj = ExtractObjectField(json, "stats");
            string totalNum = JsonScalar(statsObj, "total_num");
            string totalDist = JsonScalar(statsObj, "total_distance");
            string scoreNum = JsonScalar(statsObj, "total_score_num");
            string scoreDist = JsonScalar(statsObj, "total_score_distance");
            StringBuilder sb = new StringBuilder();
            sb.Append("本学期：累计 ").Append(totalNum.Length > 0 ? totalNum : "—").Append(" 次 / ")
              .Append(totalDist.Length > 0 ? totalDist : "—").Append(" km；有效 ")
              .Append(scoreNum.Length > 0 ? scoreNum : "—").Append(" 次 / ")
              .Append(scoreDist.Length > 0 ? scoreDist : "—").AppendLine(" km");
            string arr = ExtractArrayField(json, "recent");
            MatchCollection objs = Regex.Matches(arr, "\\{[^{}]*\\}");
            int shown = 0;
            foreach (Match om in objs)
            {
                if (shown >= 4) break;
                string o = om.Value;
                string date = JsonScalar(o, "date");
                string typeTxt = JsonScalar(o, "typeTxt");
                string dis = JsonScalar(o, "dis");
                string used = JsonScalar(o, "used");
                string status = JsonScalar(o, "status");
                string st = status;
                if (status == "11" || status == "14") st = "已完成";
                else if (status == "0") st = "不计成绩";
                else if (status.Length == 0) st = "—";
                sb.Append(date.Length > 0 ? date : "—").Append("  ").Append(typeTxt.Length > 0 ? typeTxt : "—")
                  .Append("  ").Append(dis.Length > 0 ? dis : "0").Append(" km  ")
                  .Append(used.Length > 0 ? used : "—").Append(" s  ").AppendLine(st);
                shown++;
            }
            if (shown == 0) sb.AppendLine("暂无最近记录");
            string msg = JsonScalar(json, "message");
            if (msg.Length > 0) sb.Append("提示：").Append(msg);
            txtStats.Text = sb.ToString();
        }

        private bool TryNormalizeTime(string text, out string normalized)
        {
            normalized = "";
            Match m = Regex.Match((text == null ? "" : text.Trim()), "^(\\d{1,2}):(\\d{2})$");
            if (!m.Success) return false;
            int h, mi;
            if (!int.TryParse(m.Groups[1].Value, out h) || !int.TryParse(m.Groups[2].Value, out mi)) return false;
            if (h < 0 || h > 23 || mi < 0 || mi > 59) return false;
            normalized = h.ToString("00", CultureInfo.InvariantCulture) + ":" + mi.ToString("00", CultureInfo.InvariantCulture);
            return true;
        }

        private void LoadTimerConfig()
        {
            timerOn = false;
            timerMorning = "06:30";
            timerEvening = "18:00";
            timerLastM = "";
            timerLastE = "";
            try
            {
                if (File.Exists(TimerPath))
                {
                    string json = File.ReadAllText(TimerPath, Encoding.UTF8);
                    timerOn = JsonBoolField(json, "on");
                    string m = JsonScalar(json, "morning");
                    string e = JsonScalar(json, "evening");
                    if (m.Length > 0) timerMorning = m;
                    if (e.Length > 0) timerEvening = e;
                    timerLastM = JsonScalar(json, "last_m");
                    timerLastE = JsonScalar(json, "last_e");
                }
            }
            catch { }
            chkTimer.Checked = timerOn;
            txtMorning.Text = timerMorning;
            txtEvening.Text = timerEvening;
            UpdateTimerLabel();
        }

        private void SaveTimerConfig()
        {
            try
            {
                Directory.CreateDirectory(CxlpDir);
                StringBuilder sb = new StringBuilder();
                sb.Append("{\r\n");
                sb.Append("  \"on\": ").Append(timerOn ? "true" : "false").Append(",\r\n");
                sb.Append("  \"morning\": ").Append(JsonEscape(timerMorning)).Append(",\r\n");
                sb.Append("  \"evening\": ").Append(JsonEscape(timerEvening)).Append(",\r\n");
                sb.Append("  \"last_m\": ").Append(JsonEscape(timerLastM)).Append(",\r\n");
                sb.Append("  \"last_e\": ").Append(JsonEscape(timerLastE)).Append("\r\n");
                sb.Append("}\r\n");
                File.WriteAllText(TimerPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                AppendLog("保存定时失败：" + ex.Message);
            }
        }

        private void UpdateTimerLabel()
        {
            if (!timerOn)
            {
                lblTimerInfo.Text = "未启用";
                lblTimerInfo.ForeColor = Color.DimGray;
                return;
            }
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            string m = timerLastM == today ? "已完成" : "未执行";
            string e = timerLastE == today ? "已完成" : "未执行";
            lblTimerInfo.Text = "已启用：早 " + timerMorning + "（" + m + "），晚 " + timerEvening + "（" + e + "）";
            lblTimerInfo.ForeColor = Color.DarkSlateBlue;
        }

        private void btnSaveTimer_Click(object sender, EventArgs e)
        {
            string mNorm, eNorm;
            if (!TryNormalizeTime(txtMorning.Text, out mNorm) || !TryNormalizeTime(txtEvening.Text, out eNorm))
            {
                MessageBox.Show(this, "时间格式请用 HH:MM，例如 06:30、18:00。", "时间格式错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            timerOn = chkTimer.Checked;
            timerMorning = mNorm;
            timerEvening = eNorm;
            txtMorning.Text = mNorm;
            txtEvening.Text = eNorm;
            SaveTimerConfig();
            UpdateTimerLabel();
            AppendLog("定时已保存：" + (timerOn ? "启用" : "关闭"));
            if (timerOn) ShowMessageOnUi("定时已启用", "请保持本窗口打开；到点后会自动按当前设置执行一次。", MessageBoxIcon.Information);
        }

        private void uiTimer_Tick(object sender, EventArgs e)
        {
            if (closing || !timerOn) return;
            DateTime now = DateTime.Now;
            string today = now.ToString("yyyy-MM-dd");
            int nowMin = now.Hour * 60 + now.Minute;
            string[] slots = new string[] { timerMorning, timerEvening };
            for (int i = 0; i < slots.Length; i++)
            {
                string target = slots[i];
                if (target.Length == 0) continue;
                if (i == 0 && timerLastM == today) continue;
                if (i == 1 && timerLastE == today) continue;
                string norm;
                if (!TryNormalizeTime(target, out norm)) continue;
                string[] parts = norm.Split(':');
                int tgtMin = int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
                int delta = nowMin - tgtMin;
                if (delta < 0 || delta > 2) continue;
                if (busy) return;
                if (!loggedIn)
                {
                    lblTimerInfo.Text = "定时到点但未登录，已跳过 " + norm;
                    lblTimerInfo.ForeColor = Color.Firebrick;
                    continue;
                }
                if (i == 0) timerLastM = today; else timerLastE = today;
                SaveTimerConfig();
                UpdateTimerLabel();
                AppendLog("定时触发：" + norm + " 开始自动跑步");
                StartRunFromUi(true);
                return;
            }
        }

        private void CxlpForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (timerOn && e.CloseReason == CloseReason.UserClosing)
            {
                if (MessageBox.Show(this, "本机定时已启用，关闭此窗口后定时将停止。仍要关闭吗？", "定时已启用", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            closing = true;
            try { uiTimer.Stop(); } catch { }
            if (runProc != null)
            {
                try { runProc.Kill(); } catch { }
            }
        }
    }

    internal sealed class CxlpLoginDialog : Form
    {
        private TextBox txtJson;
        private TextBox txtUid;
        private TextBox txtToken;
        public string LoginText { get; private set; }
        public string Uid { get; private set; }
        public string Token { get; private set; }

        public CxlpLoginDialog()
        {
            this.Text = "录入登录态";
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MinimizeBox = false;
            this.MaximizeBox = false;
            this.ClientSize = new Size(680, 520);
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.AutoScaleMode = AutoScaleMode.Dpi;

            Label l1 = new Label();
            l1.Text = "方式一：粘贴 loginData / storage.user 的整段 JSON（推荐）";
            l1.Location = new Point(16, 14);
            l1.AutoSize = true;
            this.Controls.Add(l1);

            Label l2 = new Label();
            l2.Text = "在小程序「我的」页用调试工具复制 storage 的 user 或 loginData，粘贴到下面。";
            l2.Location = new Point(16, 38);
            l2.Size = new Size(648, 22);
            l2.ForeColor = Color.FromArgb(70, 70, 70);
            this.Controls.Add(l2);

            txtJson = new TextBox();
            txtJson.Location = new Point(16, 66);
            txtJson.Size = new Size(648, 230);
            txtJson.Multiline = true;
            txtJson.ScrollBars = ScrollBars.Vertical;
            txtJson.Font = new Font("Consolas", 9F);
            this.Controls.Add(txtJson);

            Label l3 = new Label();
            l3.Text = "方式二：没有整段 JSON 时，手动填写 uid 和 access_token";
            l3.Location = new Point(16, 308);
            l3.AutoSize = true;
            this.Controls.Add(l3);

            Label l4 = new Label();
            l4.Text = "uid";
            l4.Location = new Point(16, 342);
            l4.AutoSize = true;
            this.Controls.Add(l4);
            txtUid = new TextBox();
            txtUid.Location = new Point(60, 338);
            txtUid.Size = new Size(200, 24);
            this.Controls.Add(txtUid);

            Label l5 = new Label();
            l5.Text = "token";
            l5.Location = new Point(280, 342);
            l5.AutoSize = true;
            this.Controls.Add(l5);
            txtToken = new TextBox();
            txtToken.Location = new Point(332, 338);
            txtToken.Size = new Size(332, 24);
            txtToken.UseSystemPasswordChar = true;
            this.Controls.Add(txtToken);

            Label l6 = new Label();
            l6.Text = "登录态会明文保存在程序目录 runtime\\cxlp\\accounts.json，请勿分享给他人。";
            l6.Location = new Point(16, 380);
            l6.Size = new Size(648, 22);
            l6.ForeColor = Color.FromArgb(110, 110, 110);
            this.Controls.Add(l6);

            Button btnOk = new Button();
            btnOk.Text = "保存并验证";
            btnOk.Location = new Point(484, 452);
            btnOk.Size = new Size(110, 34);
            btnOk.Click += new EventHandler(delegate
            {
                string text = txtJson.Text.Trim();
                string uid = txtUid.Text.Trim();
                string token = txtToken.Text.Trim();
                if (text.Length == 0 && (uid.Length == 0 || token.Length == 0))
                {
                    MessageBox.Show(this, "请粘贴 JSON，或同时填写 uid 和 token。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                LoginText = text;
                Uid = uid;
                Token = token;
                this.DialogResult = DialogResult.OK;
                this.Close();
            });
            this.Controls.Add(btnOk);

            Button btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Location = new Point(600, 452);
            btnCancel.Size = new Size(64, 34);
            btnCancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(btnCancel);
            this.AcceptButton = btnOk;
            this.CancelButton = btnCancel;
        }
    }
}
