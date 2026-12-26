using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace WeChatLocation
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class MainForm : Form
    {
        private const string DefaultLat = "39.9042";
        private const string DefaultLon = "116.4074";
        private const string DefaultAlt = "50";
        private const string DefaultAcc = "10";

        private static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string RuntimeDir = Path.Combine(BaseDir, "runtime");
        private static readonly string NodeExe = Path.Combine(RuntimeDir, "node.exe");
        private static readonly string WmpfDir = Path.Combine(RuntimeDir, "wmpfdebugger");
        private static readonly string TsxPreflight = Path.Combine(WmpfDir, "node_modules", "tsx", "dist", "preflight.cjs");
        private static readonly string TsxLoader = Path.Combine(WmpfDir, "node_modules", "tsx", "dist", "loader.mjs");
        private static readonly string WmpfIndex = Path.Combine(WmpfDir, "src", "index.ts");
        private static readonly string PluginPath = Path.Combine(RuntimeDir, "plugin", "wx-location-plugin.mjs");
        private static readonly string ConfigDir = Path.Combine(RuntimeDir, "config");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "override-config.json");
        private static readonly string StatusPath = Path.Combine(ConfigDir, "status.json");
        private static readonly string HomeDir = Path.Combine(RuntimeDir, "home");
        private static readonly string TempDir = Path.Combine(RuntimeDir, "tmp");
        private static readonly string SettingsPath = Path.Combine(BaseDir, "settings.ini");
        private static readonly string AppLogPath = Path.Combine(RuntimeDir, "app.log");
        private static readonly string MapDir = Path.Combine(RuntimeDir, "map");

        private readonly string[] presetNames = new string[]
        {
            "北京", "上海", "广州", "深圳", "杭州", "成都", "西安", "武汉", "南京", "重庆", "天津", "苏州", "自定义"
        };
        private readonly double[] presetLat = new double[]
        {
            39.9042, 31.2304, 23.1291, 22.5431, 30.2741, 30.5728, 34.3416, 30.5928, 32.0603, 29.5630, 39.0842, 31.2990
        };
        private readonly double[] presetLon = new double[]
        {
            116.4074, 121.4737, 113.2644, 114.0579, 120.1551, 104.0668, 108.9398, 114.3055, 118.7969, 106.5516, 117.2009, 120.5853
        };

        private ComboBox cboPreset;
        private TextBox txtLat;
        private TextBox txtLon;
        private TextBox txtAlt;
        private TextBox txtAcc;
        private CheckBox chkEnable;
        private Button btnApply;
        private Button btnRestore;
        private Button btnMapPick;
        private Button btnOpenWeChat;
        private Button btnStart;
        private Button btnStop;
        private Label lblStatus;
        private Label lblDetail;
        private TextBox txtLog;
        private System.Windows.Forms.Timer uiTimer;
        private Process dbgProc;
        private bool loading;
        private bool closing;
        private double lastLat = 39.9042;
        private double lastLon = 116.4074;
        private double lastAlt = 50;
        private double lastAcc = 10;
        private readonly Queue<string> logLines = new Queue<string>();
        private readonly Queue<string> pendingLog = new Queue<string>();
        private readonly object logLock = new object();
        private TcpListener mapListener;
        private volatile bool mapServerRunning;
        private int mapPort;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        public MainForm()
        {
            InitializeUi();
            LoadSettings();
            UpdateUi();
        }

        private void InitializeUi()
        {
            this.Text = "微信小程序定位修改器";
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.ClientSize = new Size(620, 680);
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.IsMdiContainer = false;

            Label hint = new Label();
            hint.Text = "使用方法：先登录新版电脑版微信，再点「启动服务」。\r\n服务启动后，在微信中打开一个小程序；输入坐标或点「地图选点」，选好后点「应用定位」。";
            hint.Location = new Point(16, 12);
            hint.Size = new Size(588, 42);
            hint.ForeColor = Color.FromArgb(70, 70, 70);
            this.Controls.Add(hint);

            GroupBox grpLoc = new GroupBox();
            grpLoc.Text = "模拟位置";
            grpLoc.Location = new Point(16, 62);
            grpLoc.Size = new Size(588, 196);
            this.Controls.Add(grpLoc);

            Label lblPreset = new Label();
            lblPreset.Text = "预设城市";
            lblPreset.Location = new Point(16, 30);
            lblPreset.AutoSize = true;
            grpLoc.Controls.Add(lblPreset);

            cboPreset = new ComboBox();
            cboPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            cboPreset.Location = new Point(96, 26);
            cboPreset.Size = new Size(160, 24);
            cboPreset.Items.AddRange(presetNames);
            cboPreset.SelectedIndex = 0;
            cboPreset.SelectedIndexChanged += delegate(object sender, EventArgs e)
            {
                if (loading) return;
                int idx = cboPreset.SelectedIndex;
                if (idx >= 0 && idx < presetLat.Length)
                {
                    loading = true;
                    txtLat.Text = presetLat[idx].ToString("0.####", CultureInfo.InvariantCulture);
                    txtLon.Text = presetLon[idx].ToString("0.####", CultureInfo.InvariantCulture);
                    loading = false;
                }
            };
            grpLoc.Controls.Add(cboPreset);

            chkEnable = new CheckBox();
            chkEnable.Text = "启用定位修改";
            chkEnable.Location = new Point(300, 26);
            chkEnable.AutoSize = true;
            chkEnable.Checked = true;
            grpLoc.Controls.Add(chkEnable);

            Label lblLat = new Label();
            lblLat.Text = "纬度";
            lblLat.Location = new Point(16, 68);
            lblLat.AutoSize = true;
            grpLoc.Controls.Add(lblLat);
            txtLat = new TextBox();
            txtLat.Location = new Point(96, 64);
            txtLat.Size = new Size(150, 24);
            grpLoc.Controls.Add(txtLat);

            Label lblLon = new Label();
            lblLon.Text = "经度";
            lblLon.Location = new Point(300, 68);
            lblLon.AutoSize = true;
            grpLoc.Controls.Add(lblLon);
            txtLon = new TextBox();
            txtLon.Location = new Point(380, 64);
            txtLon.Size = new Size(150, 24);
            grpLoc.Controls.Add(txtLon);

            Label lblAlt = new Label();
            lblAlt.Text = "海拔(米)";
            lblAlt.Location = new Point(16, 108);
            lblAlt.AutoSize = true;
            grpLoc.Controls.Add(lblAlt);
            txtAlt = new TextBox();
            txtAlt.Location = new Point(96, 104);
            txtAlt.Size = new Size(150, 24);
            grpLoc.Controls.Add(txtAlt);

            Label lblAcc = new Label();
            lblAcc.Text = "精度(米)";
            lblAcc.Location = new Point(300, 108);
            lblAcc.AutoSize = true;
            grpLoc.Controls.Add(lblAcc);
            txtAcc = new TextBox();
            txtAcc.Location = new Point(380, 104);
            txtAcc.Size = new Size(150, 24);
            grpLoc.Controls.Add(txtAcc);

            btnApply = new Button();
            btnApply.Text = "应用定位";
            btnApply.Location = new Point(16, 146);
            btnApply.Size = new Size(120, 34);
            btnApply.Click += new EventHandler(btnApply_Click);
            grpLoc.Controls.Add(btnApply);

            btnRestore = new Button();
            btnRestore.Text = "恢复原定位";
            btnRestore.Location = new Point(148, 146);
            btnRestore.Size = new Size(130, 34);
            btnRestore.Click += new EventHandler(btnRestore_Click);
            grpLoc.Controls.Add(btnRestore);

            btnMapPick = new Button();
            btnMapPick.Text = "地图选点";
            btnMapPick.Location = new Point(286, 146);
            btnMapPick.Size = new Size(140, 34);
            btnMapPick.Click += new EventHandler(btnMapPick_Click);
            grpLoc.Controls.Add(btnMapPick);

            btnOpenWeChat = new Button();
            btnOpenWeChat.Text = "打开微信";
            btnOpenWeChat.Location = new Point(440, 146);
            btnOpenWeChat.Size = new Size(100, 34);
            btnOpenWeChat.Click += new EventHandler(btnOpenWeChat_Click);
            grpLoc.Controls.Add(btnOpenWeChat);

            GroupBox grpService = new GroupBox();
            grpService.Text = "服务";
            grpService.Location = new Point(16, 270);
            grpService.Size = new Size(588, 112);
            this.Controls.Add(grpService);

            btnStart = new Button();
            btnStart.Text = "启动服务";
            btnStart.Location = new Point(16, 28);
            btnStart.Size = new Size(130, 36);
            btnStart.Click += new EventHandler(btnStart_Click);
            grpService.Controls.Add(btnStart);

            btnStop = new Button();
            btnStop.Text = "停止服务";
            btnStop.Location = new Point(156, 28);
            btnStop.Size = new Size(130, 36);
            btnStop.Click += new EventHandler(btnStop_Click);
            grpService.Controls.Add(btnStop);

            lblStatus = new Label();
            lblStatus.Text = "服务未启动";
            lblStatus.Location = new Point(310, 36);
            lblStatus.Size = new Size(260, 24);
            lblStatus.Font = new Font(this.Font.FontFamily, 10F, FontStyle.Bold);
            lblStatus.ForeColor = Color.DimGray;
            grpService.Controls.Add(lblStatus);

            lblDetail = new Label();
            lblDetail.Text = "";
            lblDetail.Location = new Point(16, 76);
            lblDetail.Size = new Size(560, 28);
            lblDetail.ForeColor = Color.FromArgb(70, 70, 70);
            grpService.Controls.Add(lblDetail);

            GroupBox grpLog = new GroupBox();
            grpLog.Text = "运行日志";
            grpLog.Location = new Point(16, 392);
            grpLog.Size = new Size(588, 272);
            this.Controls.Add(grpLog);

            txtLog = new TextBox();
            txtLog.Location = new Point(12, 26);
            txtLog.Size = new Size(564, 232);
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BackColor = Color.FromArgb(250, 250, 250);
            txtLog.Font = new Font("Consolas", 8.5F);
            grpLog.Controls.Add(txtLog);

            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 500;
            uiTimer.Tick += new EventHandler(uiTimer_Tick);
            uiTimer.Start();

            this.FormClosing += new FormClosingEventHandler(MainForm_FormClosing);
        }

        private static string Q(string s)
        {
            return "\"" + s.Replace("\"", "\\\"") + "\"";
        }

        private static string JsonString(string s)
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

        private void WriteConfig(bool enabled, double lat, double lon, double alt, double acc)
        {
            Directory.CreateDirectory(ConfigDir);
            string city = "";
            try { city = cboPreset.SelectedItem != null ? cboPreset.SelectedItem.ToString() : ""; } catch { }
            string json = "{\r\n" +
                "  \"enabled\": " + (enabled ? "true" : "false") + ",\r\n" +
                "  \"latitude\": " + lat.ToString("R", CultureInfo.InvariantCulture) + ",\r\n" +
                "  \"longitude\": " + lon.ToString("R", CultureInfo.InvariantCulture) + ",\r\n" +
                "  \"altitude\": " + alt.ToString("R", CultureInfo.InvariantCulture) + ",\r\n" +
                "  \"accuracy\": " + acc.ToString("R", CultureInfo.InvariantCulture) + ",\r\n" +
                "  \"speed\": 0,\r\n" +
                "  \"name\": " + JsonString(city.Length > 0 && city != "自定义" ? city : "自定义位置") + ",\r\n" +
                "  \"address\": \"\"\r\n" +
                "}";
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(ConfigPath))
            {
                try
                {
                    File.Replace(tmp, ConfigPath, null);
                }
                catch
                {
                    File.Delete(ConfigPath);
                    File.Move(tmp, ConfigPath);
                }
            }
            else
            {
                File.Move(tmp, ConfigPath);
            }
        }

        private bool TryReadCoords(out double lat, out double lon, out double alt, out double acc)
        {
            lat = lon = alt = acc = 0;
            if (!double.TryParse(txtLat.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lat))
            {
                MessageBox.Show(this, "纬度不是有效数字。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtLat.Focus();
                return false;
            }
            if (lat < -90 || lat > 90)
            {
                MessageBox.Show(this, "纬度必须在 -90 到 90 之间。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtLat.Focus();
                return false;
            }
            if (!double.TryParse(txtLon.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
            {
                MessageBox.Show(this, "经度不是有效数字。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtLon.Focus();
                return false;
            }
            if (lon < -180 || lon > 180)
            {
                MessageBox.Show(this, "经度必须在 -180 到 180 之间。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtLon.Focus();
                return false;
            }
            if (!double.TryParse(txtAlt.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out alt) || double.IsNaN(alt) || double.IsInfinity(alt))
            {
                MessageBox.Show(this, "海拔不是有效数字。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtAlt.Focus();
                return false;
            }
            if (!double.TryParse(txtAcc.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out acc) || double.IsNaN(acc) || double.IsInfinity(acc) || acc <= 0)
            {
                MessageBox.Show(this, "精度必须是大于 0 的数字。", "输入错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtAcc.Focus();
                return false;
            }
            return true;
        }

        private void SaveSettings(double lat, double lon, double alt, double acc)
        {
            lastLat = lat;
            lastLon = lon;
            lastAlt = alt;
            lastAcc = acc;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("lat=" + lat.ToString("R", CultureInfo.InvariantCulture));
                sb.AppendLine("lon=" + lon.ToString("R", CultureInfo.InvariantCulture));
                sb.AppendLine("alt=" + alt.ToString("R", CultureInfo.InvariantCulture));
                sb.AppendLine("acc=" + acc.ToString("R", CultureInfo.InvariantCulture));
                File.WriteAllText(SettingsPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                AppendLog("保存设置失败: " + ex.Message);
            }
        }

        private void LoadSettings()
        {
            loading = true;
            txtLat.Text = DefaultLat;
            txtLon.Text = DefaultLon;
            txtAlt.Text = DefaultAlt;
            txtAcc.Text = DefaultAcc;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    foreach (string line in File.ReadAllLines(SettingsPath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (k == "lat") txtLat.Text = v;
                        else if (k == "lon") txtLon.Text = v;
                        else if (k == "alt") txtAlt.Text = v;
                        else if (k == "acc") txtAcc.Text = v;
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog("读取设置失败: " + ex.Message);
            }
            double lat, lon, alt, acc;
            if (TryParseNoDialog(txtLat.Text, DefaultLat, -90, 90, out lat) &&
                TryParseNoDialog(txtLon.Text, DefaultLon, -180, 180, out lon) &&
                TryParseNoDialog(txtAlt.Text, DefaultAlt, -100000, 100000, out alt) &&
                TryParseNoDialog(txtAcc.Text, DefaultAcc, 0.01, 100000, out acc))
            {
                lastLat = lat;
                lastLon = lon;
                lastAlt = alt;
                lastAcc = acc;
            }
            else
            {
                txtLat.Text = DefaultLat;
                txtLon.Text = DefaultLon;
                txtAlt.Text = DefaultAlt;
                txtAcc.Text = DefaultAcc;
                lastLat = double.Parse(DefaultLat, CultureInfo.InvariantCulture);
                lastLon = double.Parse(DefaultLon, CultureInfo.InvariantCulture);
                lastAlt = double.Parse(DefaultAlt, CultureInfo.InvariantCulture);
                lastAcc = double.Parse(DefaultAcc, CultureInfo.InvariantCulture);
            }
            loading = false;
        }

        private static bool TryParseNoDialog(string text, string fallback, double min, double max, out double value)
        {
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                if (!double.TryParse(fallback, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            }
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max) return false;
            return true;
        }

        private bool IsDebuggerRunning()
        {
            try { return dbgProc != null && !dbgProc.HasExited; }
            catch { return false; }
        }

        private static IntPtr FindWeixinWindow()
        {
            try
            {
                IntPtr h = FindWindow(null, "微信");
                if (h == IntPtr.Zero) h = FindWindow(null, "Weixin");
                return h;
            }
            catch { return IntPtr.Zero; }
        }

        private static bool IsWeixinRunning()
        {
            try
            {
                if (Process.GetProcessesByName("Weixin").Length > 0) return true;
            }
            catch { }
            return FindWeixinWindow() != IntPtr.Zero;
        }

        private static string FindWeixinExe()
        {
            string[] candidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Tencent\Weixin\Weixin.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Tencent\Weixin\Weixin.exe"),
                @"C:\Program Files\Tencent\Weixin\Weixin.exe",
                @"C:\Program Files (x86)\Tencent\Weixin\Weixin.exe",
            };
            foreach (string p in candidates)
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            }
            return null;
        }

        private static string FindBrowserExe()
        {
            string[] rels = new string[]
            {
                @"Microsoft\Edge\Application\msedge.exe",
                @"Google\Chrome\Application\chrome.exe"
            };
            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                foreach (string rel in rels)
                {
                    string p = Path.Combine(root, rel);
                    if (File.Exists(p)) return p;
                }
            }
            return null;
        }

        private void btnMapPick_Click(object sender, EventArgs e)
        {
            try
            {
                double lat, lon, alt, acc;
                if (!TryReadCoordsSilent(out lat, out lon, out alt, out acc))
                {
                    lat = lastLat;
                    lon = lastLon;
                }
                int port = EnsureMapServer();
                string url = string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/?lat={1:0.######}&lon={2:0.######}", new object[] { port, lat, lon });
                string browser = FindBrowserExe();
                bool opened = false;
                if (browser != null)
                {
                    try
                    {
                        Directory.CreateDirectory(TempDir);
                        string profileDir = Path.Combine(TempDir, "map-browser-profile");
                        Directory.CreateDirectory(profileDir);
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = browser;
                        psi.Arguments = "--app=\"" + url + "\" --window-size=1100,760 --new-window --no-first-run --no-default-browser-check --disable-sync --disable-features=msEdgeFirstRunExperience,msEdgeSyncPromo,EdgeSyncPromo,msEdgeSyncConfirmation --no-sandbox --user-data-dir=\"" + profileDir + "\"";
                        psi.UseShellExecute = false;
                        Process.Start(psi);
                        opened = true;
                    }
                    catch { }
                }
                if (!opened)
                {
                    Process.Start(url);
                    opened = true;
                }
                if (opened) AppendLog("已打开地图选点窗口。");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开地图界面失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private int EnsureMapServer()
        {
            if (mapServerRunning && mapListener != null) return mapPort;
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            mapListener = listener;
            mapPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            mapServerRunning = true;
            Thread t = new Thread(MapServerLoop);
            t.IsBackground = true;
            t.Start();
            return mapPort;
        }

        private void MapServerLoop()
        {
            while (mapServerRunning)
            {
                TcpClient client = null;
                try
                {
                    client = mapListener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!mapServerRunning) break;
                    Thread.Sleep(50);
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (!mapServerRunning) break;
                    Thread.Sleep(50);
                    continue;
                }
                try
                {
                    ThreadPool.QueueUserWorkItem(delegate(object state) { HandleMapClient((TcpClient)state); }, client);
                }
                catch
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            }
            return -1;
        }

        private void HandleMapClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    NetworkStream stream = client.GetStream();
                    MemoryStream ms = new MemoryStream();
                    byte[] buf = new byte[4096];
                    int headerEnd = -1;
                    while (headerEnd < 0 && ms.Length < 65536)
                    {
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) return;
                        ms.Write(buf, 0, n);
                        headerEnd = FindHeaderEnd(ms.ToArray());
                    }
                    if (headerEnd < 0) return;
                    byte[] all = ms.ToArray();
                    string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
                    string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] req = lines[0].Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (req.Length < 2) return;
                    string method = req[0];
                    string path = req[1];
                    int contentLength = 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon <= 0) continue;
                        if (string.Equals(lines[i].Substring(0, colon).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(lines[i].Substring(colon + 1).Trim(), out contentLength);
                        }
                    }
                    if (contentLength < 0) contentLength = 0;
                    if (contentLength > 65536) contentLength = 0;
                    byte[] body = new byte[contentLength];
                    int already = all.Length - (headerEnd + 4);
                    int copied = 0;
                    if (already > 0)
                    {
                        copied = Math.Min(already, contentLength);
                        Array.Copy(all, headerEnd + 4, body, 0, copied);
                    }
                    while (copied < contentLength)
                    {
                        int n = stream.Read(body, copied, contentLength - copied);
                        if (n <= 0) break;
                        copied += n;
                    }
                    if (method == "GET")
                    {
                        HandleMapGet(stream, path);
                    }
                    else if (method == "POST" && path.StartsWith("/select", StringComparison.Ordinal))
                    {
                        HandleMapSelect(stream, Encoding.UTF8.GetString(body, 0, copied));
                    }
                    else
                    {
                        WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    }
                }
            }
            catch { }
        }

        private void HandleMapGet(NetworkStream stream, string path)
        {
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);
            if (path == "/" || path == "/index.html" || path == "/map.html")
            {
                ServeMapFile(stream, Path.Combine(MapDir, "map.html"));
                return;
            }
            if (path == "/favicon.ico")
            {
                WriteHttpResponse(stream, 204, "No Content", "text/plain", new byte[0]);
                return;
            }
            if (path.StartsWith("/map/", StringComparison.Ordinal))
            {
                string rel = path.Substring(5);
                try { rel = Uri.UnescapeDataString(rel); } catch { }
                string full = Path.GetFullPath(Path.Combine(MapDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                string rootFull = Path.GetFullPath(MapDir) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                {
                    WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    return;
                }
                ServeMapFile(stream, full);
                return;
            }
            WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
        }

        private static string GetContentType(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext == ".html" || ext == ".htm") return "text/html; charset=utf-8";
            if (ext == ".css") return "text/css; charset=utf-8";
            if (ext == ".js") return "application/javascript; charset=utf-8";
            if (ext == ".png") return "image/png";
            if (ext == ".svg") return "image/svg+xml";
            if (ext == ".json") return "application/json; charset=utf-8";
            if (ext == ".ico") return "image/x-icon";
            return "application/octet-stream";
        }

        private static void ServeMapFile(NetworkStream stream, string fullPath)
        {
            try
            {
                if (!File.Exists(fullPath))
                {
                    WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    return;
                }
                byte[] content = File.ReadAllBytes(fullPath);
                WriteHttpResponse(stream, 200, "OK", GetContentType(fullPath), content);
            }
            catch
            {
                try { WriteHttpResponse(stream, 500, "Internal Server Error", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Internal Server Error")); } catch { }
            }
        }

        private static void WriteHttpResponse(NetworkStream stream, int status, string reason, string contentType, byte[] body)
        {
            string header = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                "Content-Type: " + contentType + "\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(header);
            stream.Write(hb, 0, hb.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static bool TryParseFormDouble(string body, string name, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(body)) return false;
            foreach (string part in body.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = Uri.UnescapeDataString(part.Substring(0, eq).Replace('+', ' '));
                if (k != name) continue;
                string v = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                    !double.IsNaN(value) && !double.IsInfinity(value);
            }
            return false;
        }

        private void HandleMapSelect(NetworkStream stream, string body)
        {
            double lat = 0;
            double lon = 0;
            bool ok = TryParseFormDouble(body, "lat", out lat);
            if (ok) ok = TryParseFormDouble(body, "lon", out lon);
            if (ok) ok = lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;
            if (!ok)
            {
                WriteHttpResponse(stream, 400, "Bad Request", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"bad coordinates\"}"));
                return;
            }
            try
            {
                if (!closing && IsHandleCreated)
                {
                    BeginInvoke(new Action<double, double>(ApplyMapSelection), new object[] { lat, lon });
                }
            }
            catch { }
            WriteHttpResponse(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"));
        }

        private void ApplyMapSelection(double lat, double lon)
        {
            if (closing || IsDisposed) return;
            double alt, acc;
            if (!TryParseNoDialog(txtAlt.Text, DefaultAlt, -100000, 100000, out alt)) alt = lastAlt;
            if (!TryParseNoDialog(txtAcc.Text, DefaultAcc, 0.01, 100000, out acc)) acc = lastAcc;
            loading = true;
            txtLat.Text = lat.ToString("0.######", CultureInfo.InvariantCulture);
            txtLon.Text = lon.ToString("0.######", CultureInfo.InvariantCulture);
            try { cboPreset.SelectedIndex = presetNames.Length - 1; } catch { }
            loading = false;
            SaveSettings(lat, lon, alt, acc);
            try
            {
                WriteConfig(chkEnable.Checked, lat, lon, alt, acc);
                AppendLog("地图选点已写入配置: " + lat.ToString("0.######", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.######", CultureInfo.InvariantCulture) + "，启用=" + chkEnable.Checked);
                UpdateUi();
            }
            catch (Exception ex)
            {
                AppendLog("地图选点写入配置失败: " + ex.Message);
            }
        }

        private void btnOpenWeChat_Click(object sender, EventArgs e)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Weixin");
                if (procs.Length > 0)
                {
                    foreach (Process p in procs)
                    {
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            ShowWindow(p.MainWindowHandle, 9);
                            SetForegroundWindow(p.MainWindowHandle);
                            break;
                        }
                    }
                    AppendLog("微信已在运行。");
                    return;
                }
                IntPtr existing = FindWeixinWindow();
                if (existing != IntPtr.Zero)
                {
                    ShowWindow(existing, 9);
                    SetForegroundWindow(existing);
                    AppendLog("微信已在运行。");
                    return;
                }
                string exe = FindWeixinExe();
                if (exe == null)
                {
                    MessageBox.Show(this, "未找到新版电脑版微信(Weixin.exe)。请手动启动微信并登录。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(exe);
                AppendLog("已启动微信: " + exe);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法启动微信: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void btnStart_Click(object sender, EventArgs e)
        {
            if (IsDebuggerRunning())
            {
                MessageBox.Show(this, "服务已经在运行。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            double lat, lon, alt, acc;
            if (!TryReadCoords(out lat, out lon, out alt, out acc)) return;
            SaveSettings(lat, lon, alt, acc);

            if (!File.Exists(NodeExe) || !File.Exists(TsxPreflight) || !File.Exists(TsxLoader) || !File.Exists(WmpfIndex) || !File.Exists(PluginPath))
            {
                MessageBox.Show(this, "程序文件不完整。请确认 WeChatLocation.exe 旁边的 runtime 文件夹完整。\r\n缺少文件: " + NodeExe + " 或 WMPFDebugger 文件。", "文件缺失", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (!IsWeixinRunning())
            {
                AppendLog("提示：未检测到正在运行的微信窗口；仍尝试启动服务。");
            }

            try
            {
                WriteConfig(chkEnable.Checked, lat, lon, alt, acc);
                Directory.CreateDirectory(ConfigDir);
                Directory.CreateDirectory(HomeDir);
                Directory.CreateDirectory(TempDir);
                try { if (File.Exists(StatusPath)) File.Delete(StatusPath); } catch { }

                ClearLog();
                AppendLog("=== 启动定位服务 ===");
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = NodeExe;
                psi.Arguments = "--require " + Q(TsxPreflight) + " --import " + Q(new Uri(TsxLoader).AbsoluteUri) + " " + Q(WmpfIndex) + " --no-plugins --plugin " + Q(PluginPath);
                psi.WorkingDirectory = WmpfDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.EnvironmentVariables["USERPROFILE"] = HomeDir;
                psi.EnvironmentVariables["HOME"] = HomeDir;
                psi.EnvironmentVariables["WX_LOC_CONFIG"] = ConfigPath;
                psi.EnvironmentVariables["WX_LOC_STATUS"] = StatusPath;
                psi.EnvironmentVariables["TEMP"] = TempDir;
                psi.EnvironmentVariables["TMP"] = TempDir;
                psi.EnvironmentVariables["NODE_NO_WARNINGS"] = "1";

                Process p = new Process();
                p.StartInfo = psi;
                p.OutputDataReceived += new DataReceivedEventHandler(delegate(object s, DataReceivedEventArgs a)
                {
                    if (a.Data != null) AppendLog(a.Data);
                });
                p.ErrorDataReceived += new DataReceivedEventHandler(delegate(object s, DataReceivedEventArgs a)
                {
                    if (a.Data != null) AppendLog(a.Data);
                });
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                dbgProc = p;
                AppendLog("服务进程已启动，等待插件就绪...");
                UpdateUi();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "启动服务失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                AppendLog("启动服务失败: " + ex);
            }
        }

        private void StopDebugger(bool showMessage)
        {
            bool wasRunning = IsDebuggerRunning();
            if (wasRunning)
            {
                try
                {
                    if (File.Exists(ConfigPath))
                    {
                        double lat, lon, alt, acc;
                        if (TryReadCoordsSilent(out lat, out lon, out alt, out acc))
                        {
                            WriteConfig(false, lat, lon, alt, acc);
                            Thread.Sleep(350);
                        }
                    }
                }
                catch { }
                try
                {
                    dbgProc.Kill();
                    dbgProc.WaitForExit(2500);
                }
                catch { }
                try { dbgProc.Dispose(); } catch { }
                dbgProc = null;
                AppendLog("=== 定位服务已停止 ===");
            }
            UpdateUi();
            if (showMessage)
            {
                MessageBox.Show(this, "服务已停止。已打开的小程序如果仍显示修改后的位置，请重新进入小程序。", "已停止", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private bool TryReadCoordsSilent(out double lat, out double lon, out double alt, out double acc)
        {
            lat = lastLat; lon = lastLon; alt = lastAlt; acc = lastAcc;
            double l, o, a, c;
            if (double.TryParse(txtLat.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out l) &&
                double.TryParse(txtLon.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out o) &&
                double.TryParse(txtAlt.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                double.TryParse(txtAcc.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out c) &&
                l >= -90 && l <= 90 && o >= -180 && o <= 180 && c > 0)
            {
                lat = l; lon = o; alt = a; acc = c;
                return true;
            }
            return false;
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            StopDebugger(true);
        }

        private void btnApply_Click(object sender, EventArgs e)
        {
            double lat, lon, alt, acc;
            if (!TryReadCoords(out lat, out lon, out alt, out acc)) return;
            SaveSettings(lat, lon, alt, acc);
            try
            {
                WriteConfig(chkEnable.Checked, lat, lon, alt, acc);
                AppendLog("位置已写入配置文件: " + lat.ToString("0.########", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.########", CultureInfo.InvariantCulture) + "，启用=" + chkEnable.Checked);
                if (!IsDebuggerRunning())
                {
                    MessageBox.Show(this, "位置已保存。请先启动服务，然后在微信中打开或重新打开小程序。", "已保存", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "应用失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void btnRestore_Click(object sender, EventArgs e)
        {
            double lat, lon, alt, acc;
            if (!TryReadCoordsSilent(out lat, out lon, out alt, out acc))
            {
                lat = lastLat; lon = lastLon; alt = lastAlt; acc = lastAcc;
            }
            chkEnable.Checked = false;
            try
            {
                WriteConfig(false, lat, lon, alt, acc);
                AppendLog("已写入恢复指令。");
                if (!IsDebuggerRunning())
                {
                    MessageBox.Show(this, "已恢复。服务当前未启动。", "已恢复", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "恢复失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private sealed class StatusSnapshot
        {
            public bool Found;
            public string State = "";
            public bool Enabled;
            public int Miniapps;
            public int Contexts;
            public int Patched;
            public string AppIds = "";
            public int Wmpf;
            public string Error = "";
        }

        private StatusSnapshot ReadStatus()
        {
            StatusSnapshot s = new StatusSnapshot();
            try
            {
                if (!File.Exists(StatusPath)) return s;
                string text = File.ReadAllText(StatusPath, Encoding.UTF8);
                if (string.IsNullOrEmpty(text)) return s;
                s.State = GetStringField(text, "state");
                s.Enabled = GetBoolField(text, "enabled");
                s.Miniapps = GetIntField(text, "miniapps");
                s.Contexts = GetIntField(text, "contexts");
                s.Patched = GetIntField(text, "patched");
                s.AppIds = GetStringField(text, "appids");
                s.Wmpf = GetIntField(text, "wmpf");
                s.Error = GetStringField(text, "error");
                s.Found = true;
            }
            catch { }
            return s;
        }

        private static string GetStringField(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!m.Success) return "";
            try { return Regex.Unescape(m.Groups[1].Value); } catch { return m.Groups[1].Value; }
        }

        private static bool GetBoolField(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(true|false)");
            return m.Success && m.Groups[1].Value == "true";
        }

        private static int GetIntField(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(\\d+)");
            int n;
            if (m.Success && int.TryParse(m.Groups[1].Value, out n)) return n;
            return 0;
        }

        private void uiTimer_Tick(object sender, EventArgs e)
        {
            FlushLog();
            UpdateUi();
        }

        private void UpdateUi()
        {
            bool running = IsDebuggerRunning();
            btnStart.Enabled = !running;
            btnStop.Enabled = running;

            if (!running)
            {
                if (dbgProc != null)
                {
                    int code = -1;
                    try { code = dbgProc.ExitCode; } catch { }
                    lblStatus.Text = "服务已退出";
                    lblStatus.ForeColor = Color.Firebrick;
                    lblDetail.Text = "退出码 " + code + "。请查看下方日志；常见原因：微信未运行、微信版本不匹配或被安全软件拦截。";
                }
                else
                {
                    lblStatus.Text = "服务未启动";
                    lblStatus.ForeColor = Color.DimGray;
                    lblDetail.Text = "先登录新版电脑版微信，再点「启动服务」。";
                }
                return;
            }

            StatusSnapshot s = ReadStatus();
            if (!s.Found || s.State.Length == 0)
            {
                lblStatus.Text = "服务启动中...";
                lblStatus.ForeColor = Color.DarkOrange;
                lblDetail.Text = "正在等待调试器和定位插件就绪。";
                return;
            }
            if (s.State == "connected")
            {
                if (!s.Enabled)
                {
                    lblStatus.Text = "已连接（修改未启用）";
                    lblStatus.ForeColor = Color.DimGray;
                    lblDetail.Text = "小程序 " + s.AppIds + "；已恢复原定位接口。";
                }
                else if (s.Patched > 0)
                {
                    lblStatus.Text = "已连接，定位已注入";
                    lblStatus.ForeColor = Color.ForestGreen;
                    lblDetail.Text = "小程序 " + s.AppIds + "；已注入 " + s.Patched + " 个页面上下文。若小程序仍显示旧位置，请重新进入相关页面或重开小程序。";
                }
                else
                {
                    lblStatus.Text = "已连接，等待注入";
                    lblStatus.ForeColor = Color.DarkOrange;
                    lblDetail.Text = "小程序 " + s.AppIds + "；页面上下文尚未就绪，请稍候或重新进入小程序。";
                }
            }
            else if (s.State == "waiting")
            {
                lblStatus.Text = "等待小程序连接";
                lblStatus.ForeColor = Color.DarkOrange;
                lblDetail.Text = "请在微信中打开或重新打开一个小程序（如果已打开，请关闭窗口后重新进入）。";
            }
            else
            {
                lblStatus.Text = "服务状态: " + s.State;
                lblStatus.ForeColor = Color.DarkSlateBlue;
                lblDetail.Text = s.Error;
            }
        }

        private void AppendLog(string line)
        {
            if (closing || line == null) return;
            try
            {
                if (line.Length > 1000)
                {
                    line = line.Substring(0, 1000) + " ...";
                }
                lock (logLock)
                {
                    try
                    {
                        Directory.CreateDirectory(RuntimeDir);
                        File.AppendAllText(AppLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine, Encoding.UTF8);
                    }
                    catch { }
                    if (pendingLog.Count < 500) pendingLog.Enqueue(line);
                }
            }
            catch { }
        }

        private void ClearLog()
        {
            lock (logLock)
            {
                pendingLog.Clear();
            }
            logLines.Clear();
            txtLog.Text = "";
        }

        private void FlushLog()
        {
            List<string> batch = new List<string>();
            lock (logLock)
            {
                while (pendingLog.Count > 0 && batch.Count < 100)
                {
                    batch.Add(pendingLog.Dequeue());
                }
            }
            if (batch.Count == 0) return;
            foreach (string line in batch)
            {
                logLines.Enqueue(line);
            }
            while (logLines.Count > 250) logLines.Dequeue();
            txtLog.Text = string.Join("\r\n", logLines.ToArray());
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            closing = true;
            try { uiTimer.Stop(); } catch { }
            mapServerRunning = false;
            try { if (mapListener != null) mapListener.Stop(); } catch { }
            if (IsDebuggerRunning())
            {
                try
                {
                    double lat, lon, alt, acc;
                    if (!TryReadCoordsSilent(out lat, out lon, out alt, out acc))
                    {
                        lat = lastLat; lon = lastLon; alt = lastAlt; acc = lastAcc;
                    }
                    WriteConfig(false, lat, lon, alt, acc);
                    Thread.Sleep(350);
                }
                catch { }
                try { dbgProc.Kill(); dbgProc.WaitForExit(2000); } catch { }
            }
        }
    }
}
