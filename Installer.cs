using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("ACEThrottle Setup")]
[assembly: AssemblyDescription("ACEThrottle v1.1 图形化安装包")]
[assembly: AssemblyProduct("ACEThrottle")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace ACEThrottleSetup
{
    internal static class SetupProgram
    {
        private const string EmbeddedPayloadName = "ACEThrottle.exe";

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }

        internal static string ExtractPayloadToTemp()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(EmbeddedPayloadName))
            {
                if (s == null)
                {
                    throw new InvalidOperationException("安装包内缺少嵌入的 ACEThrottle.exe 资源。");
                }
                string tempDir = Path.Combine(Path.GetTempPath(), "ACEThrottle_Setup_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tempDir);
                string exePath = Path.Combine(tempDir, "ACEThrottle.exe");
                using (FileStream fs = new FileStream(exePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[8192];
                    int read;
                    while ((read = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        fs.Write(buf, 0, read);
                    }
                }
                return exePath;
            }
        }

        internal static void CleanupTempPayload(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(exePath);
                if (File.Exists(exePath)) File.Delete(exePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch { }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly int _totalCores;
        private readonly Label _lblStatusBadge;
        private readonly Label _lblSysInfo;
        private readonly CheckBox _chkGameBoost;
        private readonly RadioButton _rbLastCore;
        private readonly RadioButton _rbLastTwo;
        private readonly RadioButton _rbNoAffinity;
        private readonly RadioButton _rbCustom;
        private readonly TextBox _txtCustomCores;
        private readonly Button _btnInstall;
        private readonly Button _btnStatus;
        private readonly Button _btnUninstall;
        private readonly TextBox _txtLog;
        private bool _busy;

        public SetupForm()
        {
            _totalCores = Environment.ProcessorCount;

            Text = "ACEThrottle v1.1 安装向导";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 540);
            BackColor = Color.FromArgb(245, 247, 250);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);

            // 顶部横幅
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 76;
            header.BackColor = Color.FromArgb(24, 34, 48);

            Label lblTitle = new Label();
            lblTitle.Text = "ACEThrottle v1.1";
            lblTitle.ForeColor = Color.White;
            lblTitle.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(20, 14);

            Label lblSub = new Label();
            lblSub.Text = "一次性部署的 ACE 反作弊资源限制工具  ·  免驻留托盘  ·  零联网";
            lblSub.ForeColor = Color.FromArgb(180, 196, 214);
            lblSub.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            lblSub.AutoSize = true;
            lblSub.Location = new Point(22, 46);

            header.Controls.Add(lblTitle);
            header.Controls.Add(lblSub);
            Controls.Add(header);

            // 状态条
            Panel statusBar = new Panel();
            statusBar.Location = new Point(20, 90);
            statusBar.Size = new Size(520, 38);
            statusBar.BackColor = Color.White;
            statusBar.BorderStyle = BorderStyle.FixedSingle;

            _lblSysInfo = new Label();
            _lblSysInfo.Text = string.Format("本机 CPU：{0} 逻辑核心  |  安装目录：C:\\Program Files\\ACEThrottle", _totalCores);
            _lblSysInfo.ForeColor = Color.FromArgb(60, 70, 82);
            _lblSysInfo.AutoSize = true;
            _lblSysInfo.Location = new Point(12, 10);

            _lblStatusBadge = new Label();
            _lblStatusBadge.Text = "检测中...";
            _lblStatusBadge.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            _lblStatusBadge.ForeColor = Color.FromArgb(100, 110, 120);
            _lblStatusBadge.TextAlign = ContentAlignment.MiddleRight;
            _lblStatusBadge.Size = new Size(100, 20);
            _lblStatusBadge.Location = new Point(408, 8);

            statusBar.Controls.Add(_lblSysInfo);
            statusBar.Controls.Add(_lblStatusBadge);
            Controls.Add(statusBar);

            // 选项区
            GroupBox grpOptions = new GroupBox();
            grpOptions.Text = "安装选项";
            grpOptions.Location = new Point(20, 140);
            grpOptions.Size = new Size(520, 166);
            grpOptions.BackColor = Color.White;

            _chkGameBoost = new CheckBox();
            _chkGameBoost.Text = "提升 18 个常见 ACE 游戏进程优先级（CPU=High, I/O=High，同 FuckACE）";
            _chkGameBoost.Checked = true;
            _chkGameBoost.AutoSize = true;
            _chkGameBoost.Location = new Point(16, 26);

            Label lblAff = new Label();
            lblAff.Text = "ACE 核心亲和性（绑核）策略：";
            lblAff.ForeColor = Color.FromArgb(70, 80, 92);
            lblAff.AutoSize = true;
            lblAff.Location = new Point(16, 56);

            int lastCore = Math.Max(0, _totalCores - 1);
            _rbLastCore = new RadioButton();
            _rbLastCore.Text = string.Format("绑定最后一个逻辑核心（核心 {0}，推荐）", lastCore);
            _rbLastCore.Checked = true;
            _rbLastCore.AutoSize = true;
            _rbLastCore.Location = new Point(20, 80);

            _rbLastTwo = new RadioButton();
            _rbLastTwo.Text = _totalCores >= 4
                ? string.Format("绑定最后 2 个逻辑核心（核心 {0},{1}，防单核压力过大）", _totalCores - 2, _totalCores - 1)
                : "绑定最后 2 个逻辑核心（需 ≥4 核）";
            _rbLastTwo.Enabled = _totalCores >= 4;
            _rbLastTwo.AutoSize = true;
            _rbLastTwo.Location = new Point(20, 104);

            _rbNoAffinity = new RadioButton();
            _rbNoAffinity.Text = "不绑核（仅限制 Idle / 效率模式 / 极低 IO 与内存）";
            _rbNoAffinity.AutoSize = true;
            _rbNoAffinity.Location = new Point(20, 128);

            _rbCustom = new RadioButton();
            _rbCustom.Text = "自定义：";
            _rbCustom.AutoSize = true;
            _rbCustom.Location = new Point(352, 80);
            _rbCustom.CheckedChanged += delegate { _txtCustomCores.Enabled = _rbCustom.Checked; };

            _txtCustomCores = new TextBox();
            _txtCustomCores.Location = new Point(422, 78);
            _txtCustomCores.Size = new Size(80, 23);
            _txtCustomCores.Text = _totalCores >= 4 ? string.Format("{0},{1}", _totalCores - 2, _totalCores - 1) : lastCore.ToString();
            _txtCustomCores.Enabled = false;

            grpOptions.Controls.Add(_chkGameBoost);
            grpOptions.Controls.Add(lblAff);
            grpOptions.Controls.Add(_rbLastCore);
            grpOptions.Controls.Add(_rbLastTwo);
            grpOptions.Controls.Add(_rbNoAffinity);
            grpOptions.Controls.Add(_rbCustom);
            grpOptions.Controls.Add(_txtCustomCores);
            Controls.Add(grpOptions);

            // 按钮行
            _btnInstall = new Button();
            _btnInstall.Text = "一键安装 / 更新";
            _btnInstall.Location = new Point(20, 318);
            _btnInstall.Size = new Size(180, 38);
            _btnInstall.BackColor = Color.FromArgb(37, 99, 235);
            _btnInstall.ForeColor = Color.White;
            _btnInstall.FlatStyle = FlatStyle.Flat;
            _btnInstall.FlatAppearance.BorderSize = 0;
            _btnInstall.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            _btnInstall.Cursor = Cursors.Hand;
            _btnInstall.Click += OnInstallClick;

            _btnStatus = new Button();
            _btnStatus.Text = "刷新当前状态";
            _btnStatus.Location = new Point(214, 318);
            _btnStatus.Size = new Size(150, 38);
            _btnStatus.BackColor = Color.White;
            _btnStatus.ForeColor = Color.FromArgb(40, 50, 62);
            _btnStatus.FlatStyle = FlatStyle.Flat;
            _btnStatus.FlatAppearance.BorderColor = Color.FromArgb(200, 210, 222);
            _btnStatus.Cursor = Cursors.Hand;
            _btnStatus.Click += delegate { RunPayloadAsync("status", false, false); };

            _btnUninstall = new Button();
            _btnUninstall.Text = "完全卸载并恢复";
            _btnUninstall.Location = new Point(378, 318);
            _btnUninstall.Size = new Size(162, 38);
            _btnUninstall.BackColor = Color.White;
            _btnUninstall.ForeColor = Color.FromArgb(185, 28, 28);
            _btnUninstall.FlatStyle = FlatStyle.Flat;
            _btnUninstall.FlatAppearance.BorderColor = Color.FromArgb(235, 190, 190);
            _btnUninstall.Cursor = Cursors.Hand;
            _btnUninstall.Click += OnUninstallClick;

            Controls.Add(_btnInstall);
            Controls.Add(_btnStatus);
            Controls.Add(_btnUninstall);

            // 日志输出区
            _txtLog = new TextBox();
            _txtLog.Location = new Point(20, 368);
            _txtLog.Size = new Size(520, 152);
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.BackColor = Color.FromArgb(18, 24, 33);
            _txtLog.ForeColor = Color.FromArgb(224, 232, 240);
            _txtLog.Font = new Font("Consolas", 9F, FontStyle.Regular);
            Controls.Add(_txtLog);

            Shown += delegate { RunPayloadAsync("status", false, false); };
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            if (_busy) return;

            StringBuilder args = new StringBuilder("install");
            if (!_chkGameBoost.Checked)
            {
                args.Append(" --no-game-boost");
            }

            if (_rbLastCore.Checked)
            {
                args.Append(" --cores last");
            }
            else if (_rbLastTwo.Checked && _totalCores >= 4)
            {
                args.AppendFormat(" --cores {0},{1}", _totalCores - 2, _totalCores - 1);
            }
            else if (_rbNoAffinity.Checked)
            {
                args.Append(" --cores off");
            }
            else if (_rbCustom.Checked)
            {
                string custom = _txtCustomCores.Text.Trim();
                if (string.IsNullOrEmpty(custom))
                {
                    MessageBox.Show(this, "请填写自定义逻辑核心编号（例如 14,15）。", "参数提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                args.Append(" --cores ").Append(custom);
            }

            RunPayloadAsync(args.ToString(), true, false);
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            if (_busy) return;
            DialogResult dr = MessageBox.Show(
                this,
                "确定完全卸载 ACEThrottle 吗？\n\n将会删除计划任务、清理 IFEO 注册表、恢复运行中的 ACE 进程并删除安装目录。",
                "确认卸载",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;

            RunPayloadAsync("uninstall", false, true);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnInstall.Enabled = !busy;
            _btnStatus.Enabled = !busy;
            _btnUninstall.Enabled = !busy;
            UseWaitCursor = busy;
        }

        private void RunPayloadAsync(string arguments, bool isInstall, bool isUninstall)
        {
            if (_busy) return;
            SetBusy(true);
            _txtLog.Text = "> ACEThrottle.exe " + arguments + "\r\n";

            ThreadPool.QueueUserWorkItem(delegate
            {
                string tempExe = null;
                int exitCode = -1;
                string output = "";
                try
                {
                    tempExe = SetupProgram.ExtractPayloadToTemp();
                    ProcessStartInfo psi = new ProcessStartInfo(tempExe, arguments);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    psi.StandardOutputEncoding = Encoding.UTF8;
                    psi.StandardErrorEncoding = Encoding.UTF8;

                    using (Process p = Process.Start(psi))
                    {
                        StringBuilder stderr = new StringBuilder();
                        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                        {
                            if (ev.Data != null) stderr.AppendLine(ev.Data);
                        };
                        p.BeginErrorReadLine();
                        string stdout = p.StandardOutput.ReadToEnd();
                        p.WaitForExit();
                        exitCode = p.ExitCode;
                        output = stdout + (stderr.Length > 0 ? ("\r\n" + stderr.ToString()) : "");
                    }
                }
                catch (Exception ex)
                {
                    output = "执行异常: " + ex.Message;
                }
                finally
                {
                    SetupProgram.CleanupTempPayload(tempExe);
                }

                if (!IsDisposed)
                {
                    BeginInvoke((Action)delegate
                    {
                        _txtLog.AppendText(output.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                        UpdateBadgeFromOutput(arguments, output, exitCode);
                        SetBusy(false);

                        if (isInstall && exitCode == 0)
                        {
                            MessageBox.Show(
                                this,
                                "ACEThrottle v1.1 已安装并启动！\n\n以后开机自动在后台运行，无需再次打开本安装包。\n随时可在 Windows「设置 → 应用」或本安装包中一键卸载。",
                                "安装完成",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else if (isUninstall && exitCode == 0)
                        {
                            MessageBox.Show(
                                this,
                                "ACEThrottle 已完全卸载，系统注册表与运行中的 ACE 进程已恢复默认。",
                                "卸载完成",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                    });
                }
            });
        }

        private void UpdateBadgeFromOutput(string arguments, string output, int exitCode)
        {
            if (arguments.StartsWith("install") && exitCode == 0)
            {
                _lblStatusBadge.Text = "● 运行中";
                _lblStatusBadge.ForeColor = Color.FromArgb(22, 163, 74);
            }
            else if (arguments.StartsWith("uninstall") && exitCode == 0)
            {
                _lblStatusBadge.Text = "○ 未安装";
                _lblStatusBadge.ForeColor = Color.FromArgb(100, 116, 139);
            }
            else if (arguments.StartsWith("status"))
            {
                if (output.Contains("后台进程: 运行中"))
                {
                    _lblStatusBadge.Text = "● 运行中";
                    _lblStatusBadge.ForeColor = Color.FromArgb(22, 163, 74);
                }
                else if (output.Contains("ACEThrottle") && !output.Contains("未注册"))
                {
                    _lblStatusBadge.Text = "● 已注册(未运行)";
                    _lblStatusBadge.ForeColor = Color.FromArgb(217, 119, 6);
                }
                else
                {
                    _lblStatusBadge.Text = "○ 未安装";
                    _lblStatusBadge.ForeColor = Color.FromArgb(100, 116, 139);
                }
            }
        }
    }
}
