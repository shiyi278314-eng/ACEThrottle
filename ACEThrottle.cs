using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("ACEThrottle")]
[assembly: AssemblyDescription("ACE anti-cheat resource throttle")]
[assembly: AssemblyProduct("ACEThrottle")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace ACEThrottle
{
    internal static class Program
    {
        private const string IfeoBase = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ACEThrottle";
        private const string TaskName = "ACEThrottle";
        private const string TaskXmlName = "ACEThrottle.task.xml";
        private const string LogName = "watcher.log";
        private const string DaemonMutexName = @"Global\ACEThrottle_Daemon_Mutex";

        // 保底全量复检间隔（毫秒）：仅在状态漂移或超时后才发起跨进程写调用
        private const int ReapplyFallbackMs = 30000;

        // ACE 反作弊精确名单（统一小写、不含 .exe）
        private static readonly string[] AceExactNoExt = new[]
        {
            "sguard64",
            "sguardsvc64",
            "ace-tray",
            "ace-service64",
        };

        // 写入 IFEO 的 ACE 进程（CPU=Idle(1), IO=VeryLow(0)）
        private static readonly string[] AceExesForIfeo = new[]
        {
            "SGuard64.exe",
            "SGuardSvc64.exe",
            "ACE-Tray.exe",
            "ACE-Service64.exe",
        };

        // 游戏进程（与 FuckACE v1.3.4 名单一致）：写入 CPU=High(3), IO=High(3)
        private static readonly string[] GameExes = new[]
        {
            "DeltaForceClient-Win64-Shipping.exe",
            "VALORANT-Win64-Shipping.exe",
            "League of Legends.exe",
            "ABInfinite-Win64-Shipping.exe",
            "discovery.exe",
            "NZFuture-Win64-Shipping.exe",
            "crossfire.exe",
            "DNF.exe",
            "NRC-Win64-Shipping.exe",
            "Client-Win64-Shipping.exe",
            "PathOfExile.exe",
            "PathOfExileSteam.exe",
            "TheDivision2.exe",
            "Endfield.exe",
            "Calabiyau-Win64-Shipping.exe",
            "NBA2KOL2.exe",
            "CFHD.exe",
            "CFHD-The10thZone.exe",
        };

        // 部署到 Program Files（仅 SYSTEM / Administrators 可写，防止低权限用户替换 exe 提权）
        private static string DeployDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ACEThrottle");
            }
        }

        // 旧版 v1.0 部署目录（卸载或升级时顺手清理）
        private static string LegacyDeployDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ACEThrottle");
            }
        }

        private static string DeployedExe { get { return Path.Combine(DeployDir, "ACEThrottle.exe"); } }
        private static string LogPath { get { return Path.Combine(DeployDir, LogName); } }

        private sealed class PidTrack
        {
            public long LastApplyTick;
            public string LastState;
        }

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            string mode = "install";
            int startIdx = 0;
            if (args.Length > 0 && !args[0].StartsWith("--cores", StringComparison.OrdinalIgnoreCase) &&
                !args[0].Equals("--no-game-boost", StringComparison.OrdinalIgnoreCase))
            {
                mode = args[0].ToLowerInvariant();
                startIdx = 1;
            }

            bool noGameBoost = false;
            string coresSpec = null;

            for (int i = startIdx; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--no-game-boost", StringComparison.OrdinalIgnoreCase))
                {
                    noGameBoost = true;
                }
                else if (a.Equals("--cores", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.WriteLine("参数错误: --cores 缺少核心列表（例如 --cores 14,15 或 --cores last）");
                        return 1;
                    }
                    coresSpec = args[++i];
                }
                else if (a.StartsWith("--cores=", StringComparison.OrdinalIgnoreCase))
                {
                    coresSpec = a.Substring("--cores=".Length);
                }
                else
                {
                    Console.WriteLine("未知参数: " + a);
                    PrintUsage();
                    return 1;
                }
            }

            switch (mode)
            {
                case "install":
                case "--install":
                case "-i":
                    return Install(noGameBoost, coresSpec);
                case "uninstall":
                case "--uninstall":
                case "-u":
                    return Uninstall();
                case "status":
                case "--status":
                case "-s":
                    return Status();
                case "daemon":
                case "--daemon":
                    return Daemon(coresSpec);
                case "help":
                case "--help":
                case "-h":
                case "/?":
                    PrintUsage();
                    return 0;
                default:
                    PrintUsage();
                    return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("ACEThrottle v1.1 - 一次性部署的 ACE 反作弊资源限制工具");
            Console.WriteLine("用法:");
            Console.WriteLine("  ACEThrottle.exe [install] [--no-game-boost] [--cores 14,15|last]");
            Console.WriteLine("  ACEThrottle.exe status");
            Console.WriteLine("  ACEThrottle.exe uninstall");
            Console.WriteLine();
            Console.WriteLine("选项:");
            Console.WriteLine("  --no-game-boost     仅限制 ACE 进程，不修改 18 个游戏的 IFEO 优先级");
            Console.WriteLine("  --cores <列表>      指定 ACE 绑定的逻辑核心（如 14,15；默认 last 即最后逻辑核心）");
        }

        // ---------------- 核心掩码解析 ----------------

        private static bool TryResolveAffinityMask(string coresSpec, int totalCores, out UIntPtr mask, out string desc, out string error)
        {
            mask = UIntPtr.Zero;
            desc = "off";
            error = null;

            if (totalCores <= 1)
            {
                desc = "off(single-core)";
                return true;
            }

            if (string.IsNullOrEmpty(coresSpec) || coresSpec.Equals("last", StringComparison.OrdinalIgnoreCase))
            {
                if (totalCores > 64)
                {
                    desc = "off(>64cores)";
                    return true;
                }
                int last = totalCores - 1;
                mask = new UIntPtr(1UL << last);
                desc = "core" + last;
                return true;
            }

            if (coresSpec.Equals("none", StringComparison.OrdinalIgnoreCase) || coresSpec.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                desc = "off";
                return true;
            }

            string[] parts = coresSpec.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                error = "核心列表为空";
                return false;
            }

            ulong bits = 0;
            List<int> parsed = new List<int>();
            foreach (string raw in parts)
            {
                int idx;
                if (!int.TryParse(raw.Trim(), out idx) || idx < 0 || idx >= totalCores || idx >= 64)
                {
                    error = string.Format("无效核心编号 '{0}'（当前逻辑核心范围 0-{1}，上限 63）", raw.Trim(), Math.Min(totalCores - 1, 63));
                    return false;
                }
                ulong bit = 1UL << idx;
                if ((bits & bit) == 0)
                {
                    bits |= bit;
                    parsed.Add(idx);
                }
            }

            parsed.Sort();
            mask = new UIntPtr(bits);
            StringBuilder sb = new StringBuilder("cores:");
            for (int i = 0; i < parsed.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(parsed[i]);
            }
            desc = sb.ToString();
            return true;
        }

        // ---------------- 安装 / 卸载 / 状态 ----------------

        private static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static int Install(bool noGameBoost, string coresSpec)
        {
            if (!IsAdmin())
            {
                Console.WriteLine("需要管理员权限。请右键以管理员身份运行。");
                return 2;
            }

            int totalCores = GetCoreCount();
            UIntPtr testMask;
            string affDesc, affErr;
            if (!TryResolveAffinityMask(coresSpec, totalCores, out testMask, out affDesc, out affErr))
            {
                Console.WriteLine("参数错误: " + affErr);
                return 1;
            }

            Console.WriteLine("== 1/4 写入注册表优先级 (IFEO PerfOptions) ==");
            foreach (string exe in AceExesForIfeo)
            {
                string err = SetPerfOptions(exe, 1, 0);
                Console.WriteLine("  {0}: CPU=Idle(1), IO=VeryLow(0){1}", exe, err == null ? "" : "  [失败: " + err + "]");
            }
            if (!noGameBoost)
            {
                foreach (string exe in GameExes)
                {
                    string err = SetPerfOptions(exe, 3, 3);
                    Console.WriteLine("  {0}: CPU=High(3), IO=High(3){1}", exe, err == null ? "" : "  [失败: " + err + "]");
                }
            }
            else
            {
                Console.WriteLine("  已跳过游戏进程优先级提升 (--no-game-boost)");
            }

            Console.WriteLine("== 2/4 部署后台程序 ==");
            try
            {
                Directory.CreateDirectory(DeployDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("  创建目录失败: " + ex.Message);
                return 3;
            }

            try
            {
                try { Run("schtasks.exe", "/end /tn \"" + TaskName + "\""); } catch { }
                KillDaemons();
                CleanupLegacyDeployDir();

                string self = Process.GetCurrentProcess().MainModule.FileName;
                string target = Path.GetFullPath(DeployedExe);
                if (!string.Equals(Path.GetFullPath(self), target, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(target))
                    {
                        try { File.Delete(target); } catch { }
                    }
                    File.Copy(self, target, true);
                }
                Console.WriteLine("  " + target);
            }
            catch (Exception ex)
            {
                Console.WriteLine("  复制程序失败: " + ex.Message);
                return 4;
            }

            Console.WriteLine("== 3/4 注册开机任务 (SYSTEM / 开机自动运行) ==");
            try
            {
                string xmlPath = Path.Combine(DeployDir, TaskXmlName);
                string taskArgs = "--daemon" + (string.IsNullOrEmpty(coresSpec) ? "" : (" --cores " + coresSpec));
                string xml = BuildTaskXml(taskArgs);
                File.WriteAllText(xmlPath, xml, new UnicodeEncoding(false, true));
                Run("schtasks.exe", "/create /tn \"" + TaskName + "\" /xml \"" + xmlPath + "\" /f");
                RegisterUninstallEntry();
                Console.WriteLine("  任务已注册: " + TaskName + " (" + affDesc + ")");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  注册任务失败: " + ex.Message);
                return 5;
            }

            Console.WriteLine("== 4/4 立即启动 ==");
            try
            {
                Run("schtasks.exe", "/run /tn \"" + TaskName + "\"");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  启动任务失败: " + ex.Message);
            }

            Console.WriteLine();
            Console.WriteLine("完成。以后开机自动运行，无需再次打开本程序。");
            Console.WriteLine("ACE 进程会被自动限制: 亲和性(" + affDesc + ") / Idle 优先级 / 效率模式 / I/O 极低 / 内存极低");
            Console.WriteLine("查看状态: ACEThrottle.exe status");
            Console.WriteLine("卸载:     ACEThrottle.exe uninstall");
            return 0;
        }

        private static int Uninstall()
        {
            if (!IsAdmin())
            {
                Console.WriteLine("需要管理员权限。请右键以管理员身份运行。");
                return 2;
            }

            Console.WriteLine("== 1/4 移除开机任务 ==");
            try { Run("schtasks.exe", "/end /tn \"" + TaskName + "\""); } catch { }
            try
            {
                Run("schtasks.exe", "/delete /tn \"" + TaskName + "\" /f");
                Console.WriteLine("  已删除任务 " + TaskName);
            }
            catch (Exception ex) { Console.WriteLine("  " + ex.Message); }

            KillDaemons();

            Console.WriteLine("== 2/4 恢复注册表默认值 ==");
            foreach (string exe in AceExesForIfeo) RemovePerfOptions(exe);
            foreach (string exe in GameExes) RemovePerfOptions(exe);
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, false); } catch { }
            Console.WriteLine("  PerfOptions 与卸载项已清理");

            Console.WriteLine("== 3/4 恢复当前运行中的 ACE 进程 ==");
            EnableDebugPrivilege();
            int restored = RestoreRunningAceProcesses();
            Console.WriteLine(restored > 0 ? ("  已恢复 " + restored + " 个 ACE 进程调度属性") : "  当前无运行中的 ACE 进程");

            Console.WriteLine("== 4/4 清理部署文件 ==");
            try
            {
                string self = Process.GetCurrentProcess().MainModule.FileName;
                if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(DeployedExe), StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(DeployedExe)) File.Delete(DeployedExe);
                    if (Directory.Exists(DeployDir)) Directory.Delete(DeployDir, true);
                    Console.WriteLine("  已删除部署目录: " + DeployDir);
                }
                else
                {
                    if (File.Exists(LogPath)) File.Delete(LogPath);
                    string xmlPath = Path.Combine(DeployDir, TaskXmlName);
                    if (File.Exists(xmlPath)) File.Delete(xmlPath);
                    ScheduleSelfDelete(DeployedExe, DeployDir);
                    Console.WriteLine("  已清理配置与日志，程序退出后将自动删除部署目录");
                }
                CleanupLegacyDeployDir();
            }
            catch (Exception ex) { Console.WriteLine("  清理文件: " + ex.Message); }

            Console.WriteLine("已卸载。");
            return 0;
        }

        private static void ScheduleSelfDelete(string exePath, string dirPath)
        {
            try
            {
                string cmd = string.Format("/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{0}\" >nul 2>&1 & rmdir /s /q \"{1}\" >nul 2>&1",
                    exePath, dirPath);
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmd);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
            }
            catch { }
        }

        private static void RegisterUninstallEntry()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(UninstallRegPath))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "ACEThrottle (ACE 反作弊资源限制)", RegistryValueKind.String);
                    key.SetValue("DisplayVersion", "1.1.0", RegistryValueKind.String);
                    key.SetValue("Publisher", "ACEThrottle", RegistryValueKind.String);
                    key.SetValue("InstallLocation", DeployDir, RegistryValueKind.String);
                    key.SetValue("UninstallString", "\"" + DeployedExe + "\" uninstall", RegistryValueKind.String);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("EstimatedSize", 64, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static void CleanupLegacyDeployDir()
        {
            try
            {
                if (!Directory.Exists(LegacyDeployDir)) return;
                string[] knownFiles = new[] { "ACEThrottle.exe", TaskXmlName, LogName };
                foreach (string f in knownFiles)
                {
                    string p = Path.Combine(LegacyDeployDir, f);
                    if (File.Exists(p))
                    {
                        try { File.Delete(p); } catch { }
                    }
                }
                if (Directory.GetFileSystemEntries(LegacyDeployDir).Length == 0)
                {
                    Directory.Delete(LegacyDeployDir, false);
                }
            }
            catch { }
        }

        private static int Status()
        {
            Console.WriteLine("== IFEO PerfOptions (ACE) ==");
            foreach (string exe in AceExesForIfeo)
            {
                string cpu, io;
                ReadPerfOptions(exe, out cpu, out io);
                Console.WriteLine("  {0}: CpuPriorityClass={1} IoPriority={2}", exe, cpu, io);
            }

            Console.WriteLine("== 计划任务 ==");
            try
            {
                Console.WriteLine("  " + Run("schtasks.exe", "/query /tn \"" + TaskName + "\" /fo list").Replace("\r\n", " ").Trim());
            }
            catch (Exception ex)
            {
                Console.WriteLine("  未注册: " + ex.Message);
            }

            bool daemonAlive = IsDaemonRunning();
            Console.WriteLine("== 后台进程: {0} ==", daemonAlive ? "运行中" : "未运行");

            Console.WriteLine("== 当前 ACE 进程 ==");
            List<KeyValuePair<int, string>> procs = new List<KeyValuePair<int, string>>(256);
            EnumerateProcesses(procs);
            bool found = false;
            for (int i = 0; i < procs.Count; i++)
            {
                int pid = procs[i].Key;
                string name = procs[i].Value;
                if (!IsAceName(name)) continue;
                found = true;

                string extra = "";
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        uint pri = GetPriorityClass(h);
                        UIntPtr procMask, sysMask;
                        bool affOk = GetProcessAffinityMask(h, out procMask, out sysMask);
                        extra = string.Format(" 优先级={0} 亲和性={1}",
                            FormatPriorityClass(pri),
                            affOk ? ("0x" + procMask.ToUInt64().ToString("X")) : "未知");
                    }
                    finally
                    {
                        CloseHandle(h);
                    }
                }
                Console.WriteLine("  {0} (PID {1}){2}", name, pid, extra);
            }
            if (!found) Console.WriteLine("  (无)");
            return 0;
        }

        private static bool IsDaemonRunning()
        {
            try
            {
                Mutex existing;
                if (Mutex.TryOpenExisting(DaemonMutexName, out existing))
                {
                    existing.Close();
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // SYSTEM 创建的全局互斥体对非提权进程返回拒绝访问，说明守护进程正在运行
                return true;
            }
            catch { }

            try
            {
                int selfPid = Process.GetCurrentProcess().Id;
                foreach (Process p in Process.GetProcessesByName("ACEThrottle"))
                {
                    using (p)
                    {
                        if (p.Id != selfPid) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static string FormatPriorityClass(uint pri)
        {
            switch (pri)
            {
                case IDLE_PRIORITY_CLASS: return "Idle";
                case BELOW_NORMAL_PRIORITY_CLASS: return "BelowNormal";
                case NORMAL_PRIORITY_CLASS: return "Normal";
                case ABOVE_NORMAL_PRIORITY_CLASS: return "AboveNormal";
                case HIGH_PRIORITY_CLASS: return "High";
                case REALTIME_PRIORITY_CLASS: return "RealTime";
                default: return pri == 0 ? "未知" : ("0x" + pri.ToString("X"));
            }
        }

        private static string BuildTaskXml(string arguments)
        {
            string exe = EscapeXml(DeployedExe);
            string argsXml = EscapeXml(arguments);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                   "<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                   "  <RegistrationInfo>\r\n" +
                   "    <Description>ACE anti-cheat resource throttle</Description>\r\n" +
                   "  </RegistrationInfo>\r\n" +
                   "  <Triggers>\r\n" +
                   "    <BootTrigger>\r\n" +
                   "      <Enabled>true</Enabled>\r\n" +
                   "      <Delay>PT5S</Delay>\r\n" +
                   "    </BootTrigger>\r\n" +
                   "  </Triggers>\r\n" +
                   "  <Principals>\r\n" +
                   "    <Principal id=\"Author\">\r\n" +
                   "      <UserId>S-1-5-18</UserId>\r\n" +
                   "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                   "    </Principal>\r\n" +
                   "  </Principals>\r\n" +
                   "  <Settings>\r\n" +
                   "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                   "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                   "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                   "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                   "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                   "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                   "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                   "    <Enabled>true</Enabled>\r\n" +
                   "    <Hidden>true</Hidden>\r\n" +
                   "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                   "    <WakeToRun>false</WakeToRun>\r\n" +
                   "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                   "    <Priority>7</Priority>\r\n" +
                   "    <RestartOnFailure>\r\n" +
                   "      <Interval>PT1M</Interval>\r\n" +
                   "      <Count>999</Count>\r\n" +
                   "    </RestartOnFailure>\r\n" +
                   "  </Settings>\r\n" +
                   "  <Actions Context=\"Author\">\r\n" +
                   "    <Exec>\r\n" +
                   "      <Command>" + exe + "</Command>\r\n" +
                   "      <Arguments>" + argsXml + "</Arguments>\r\n" +
                   "    </Exec>\r\n" +
                   "  </Actions>\r\n" +
                   "</Task>\r\n";
        }

        private static string EscapeXml(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private static string Run(string file, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.Default;
            psi.StandardErrorEncoding = Encoding.Default;
            using (Process p = Process.Start(psi))
            {
                StringBuilder stderr = new StringBuilder();
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) stderr.AppendLine(e.Data);
                };
                p.BeginErrorReadLine();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    throw new Exception(file + " 返回 " + p.ExitCode + ": " + (stderr.ToString() + stdout).Trim());
                }
                return stdout;
            }
        }

        private static void KillDaemons()
        {
            int selfPid = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName("ACEThrottle"))
            {
                using (p)
                {
                    if (p.Id == selfPid) continue;
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                }
            }
        }

        private static string SetPerfOptions(string exeName, int cpu, int io)
        {
            try
            {
                using (RegistryKey baseKey = Registry.LocalMachine.CreateSubKey(IfeoBase + "\\" + exeName + "\\PerfOptions"))
                {
                    baseKey.SetValue("CpuPriorityClass", cpu, RegistryValueKind.DWord);
                    baseKey.SetValue("IoPriority", io, RegistryValueKind.DWord);
                }
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static void ReadPerfOptions(string exeName, out string cpu, out string io)
        {
            cpu = "-";
            io = "-";
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(IfeoBase + "\\" + exeName + "\\PerfOptions"))
                {
                    if (key == null) return;
                    object v = key.GetValue("CpuPriorityClass");
                    if (v != null) cpu = v.ToString();
                    v = key.GetValue("IoPriority");
                    if (v != null) io = v.ToString();
                }
            }
            catch { }
        }

        private static void RemovePerfOptions(string exeName)
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(IfeoBase + "\\" + exeName, true))
                {
                    if (key == null) return;
                    key.DeleteSubKeyTree("PerfOptions", false);
                }
            }
            catch { }
        }

        // ---------------- 进程名归一化与匹配 ----------------

        private static string NormalizeProcName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string lower = name.ToLowerInvariant();
            if (lower.EndsWith(".exe", StringComparison.Ordinal))
            {
                lower = lower.Substring(0, lower.Length - 4);
            }
            return lower;
        }

        private static bool IsAceName(string procName)
        {
            string norm = NormalizeProcName(procName);
            if (norm.Length == 0) return false;
            if (Array.IndexOf(AceExactNoExt, norm) >= 0) return true;
            // 仅保留极窄的 sguard 前缀以兼容未知子进程，不再使用宽泛的 ace- 前缀避免误伤无关软件
            if (norm.StartsWith("sguard", StringComparison.Ordinal)) return true;
            return false;
        }

        // ---------------- 后台守护 ----------------

        private static int Daemon(string coresSpec)
        {
            try { Directory.CreateDirectory(DeployDir); } catch { }

            bool createdNew;
            using (Mutex singleInstance = new Mutex(true, DaemonMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    Log("duplicate daemon detected, exiting pid=" + Process.GetCurrentProcess().Id);
                    return 0;
                }

                bool debugPriv = EnableDebugPrivilege();

                int cores = GetCoreCount();
                UIntPtr targetMask;
                string affDesc, affErr;
                if (!TryResolveAffinityMask(coresSpec, cores, out targetMask, out affDesc, out affErr))
                {
                    Log("invalid --cores '" + coresSpec + "' (" + affErr + "), fallback to last core");
                    TryResolveAffinityMask("last", cores, out targetMask, out affDesc, out affErr);
                }

                Log("start v1.1 pid=" + Process.GetCurrentProcess().Id +
                    " cores=" + cores + " affinity=" + affDesc +
                    " debugPriv=" + (debugPriv ? "ok" : "fail"));

                Dictionary<int, PidTrack> tracked = new Dictionary<int, PidTrack>();
                List<KeyValuePair<int, string>> procs = new List<KeyValuePair<int, string>>(256);
                HashSet<int> alive = new HashSet<int>();

                while (true)
                {
                    long now = Environment.TickCount & 0x7FFFFFFF;
                    alive.Clear();
                    procs.Clear();
                    EnumerateProcesses(procs);

                    bool anyNewOrDrifted = false;

                    for (int i = 0; i < procs.Count; i++)
                    {
                        int pid = procs[i].Key;
                        string name = procs[i].Value;
                        if (!IsAceName(name)) continue;

                        alive.Add(pid);

                        PidTrack info;
                        bool isNew = !tracked.TryGetValue(pid, out info);
                        bool needApply = isNew;

                        if (!needApply)
                        {
                            long elapsed = (now - info.LastApplyTick) & 0x7FFFFFFF;
                            if (elapsed >= ReapplyFallbackMs || IsDrifted(pid, targetMask))
                            {
                                needApply = true;
                            }
                        }

                        if (!needApply) continue;

                        anyNewOrDrifted = true;
                        string state = ApplyAll(pid, targetMask);
                        if (isNew)
                        {
                            info = new PidTrack();
                            tracked[pid] = info;
                        }
                        info.LastApplyTick = now;

                        if (info.LastState != state)
                        {
                            info.LastState = state;
                            Log("pid=" + pid + " name=" + name + " " + state);
                        }
                    }

                    // 清理已退出 PID
                    if (tracked.Count > 0)
                    {
                        List<int> stale = null;
                        foreach (int pid in tracked.Keys)
                        {
                            if (!alive.Contains(pid))
                            {
                                if (stale == null) stale = new List<int>();
                                stale.Add(pid);
                            }
                        }
                        if (stale != null)
                        {
                            foreach (int pid in stale) tracked.Remove(pid);
                        }
                    }

                    // 刚出现或刚发生漂移时 1s 复检，平稳期与无 ACE 时均保持 2s 低开销轮询
                    Thread.Sleep(anyNewOrDrifted ? 1000 : 2000);
                }
            }
        }

        // 只读检查进程是否偏离 Idle 优先级或目标核心掩码，未偏离则不发起任何跨进程写调用
        private static bool IsDrifted(int pid, UIntPtr targetMask)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                uint pri = GetPriorityClass(h);
                if (pri != 0 && pri != IDLE_PRIORITY_CLASS) return true;

                if (targetMask != UIntPtr.Zero)
                {
                    UIntPtr procMask, sysMask;
                    if (GetProcessAffinityMask(h, out procMask, out sysMask))
                    {
                        if (procMask != targetMask) return true;
                    }
                }
                return false;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        private static int RestoreRunningAceProcesses()
        {
            List<KeyValuePair<int, string>> procs = new List<KeyValuePair<int, string>>(256);
            EnumerateProcesses(procs);
            int count = 0;
            for (int i = 0; i < procs.Count; i++)
            {
                int pid = procs[i].Key;
                string name = procs[i].Value;
                if (!IsAceName(name)) continue;

                IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    SetPriorityClass(h, NORMAL_PRIORITY_CLASS);

                    UIntPtr procMask, sysMask;
                    if (GetProcessAffinityMask(h, out procMask, out sysMask) && sysMask != UIntPtr.Zero)
                    {
                        SetProcessAffinityMask(h, sysMask);
                    }

                    SetEfficiency(h, false);

                    uint ioNormal = PROCESS_IO_PRIORITY_NORMAL;
                    NtSetInformationProcess(h, PROCESS_IO_PRIORITY_INFO_CLASS, ref ioNormal, 4);

                    SetMemoryPriority(h, MEMORY_PRIORITY_NORMAL);
                    count++;
                }
                finally
                {
                    CloseHandle(h);
                }
            }
            return count;
        }

        // 用 Toolhelp 快照枚举进程名/PID，单次约 0.2ms
        private static void EnumerateProcesses(List<KeyValuePair<int, string>> output)
        {
            IntPtr snap = CreateToolhelp32Snapshot(0x00000002, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return;
            try
            {
                PROCESSENTRY32W entry = new PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        if (!string.IsNullOrEmpty(entry.szExeFile))
                        {
                            output.Add(new KeyValuePair<int, string>((int)entry.th32ProcessID, entry.szExeFile));
                        }
                    }
                    while (Process32NextW(snap, ref entry));
                }
            }
            finally
            {
                CloseHandle(snap);
            }
        }

        private static int GetCoreCount()
        {
            try
            {
                int n = Environment.ProcessorCount;
                return n > 0 ? n : 1;
            }
            catch { return 1; }
        }

        private static void Log(string line)
        {
            try
            {
                string path = LogPath;
                long len = 0;
                try { FileInfo fi = new FileInfo(path); if (fi.Exists) len = fi.Length; } catch { }
                if (len > 512 * 1024)
                {
                    try { File.Delete(path); } catch { }
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        // ---------------- Win32 ----------------

        private const uint PROCESS_SET_INFORMATION = 0x0200;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private const uint NORMAL_PRIORITY_CLASS = 0x00000020;
        private const uint IDLE_PRIORITY_CLASS = 0x00000040;
        private const uint HIGH_PRIORITY_CLASS = 0x00000080;
        private const uint REALTIME_PRIORITY_CLASS = 0x00000100;
        private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
        private const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;

        private const int ProcessMemoryPriority = 0;
        private const int ProcessPowerThrottling = 4;
        private const uint MEMORY_PRIORITY_VERY_LOW = 1;
        private const uint MEMORY_PRIORITY_NORMAL = 5;
        private const uint EXECUTION_SPEED = 0x1;
        private const uint IGNORE_TIMER_RESOLUTION = 0x4;
        private const int PROCESS_IO_PRIORITY_INFO_CLASS = 33;
        private const uint PROCESS_IO_PRIORITY_VERY_LOW = 0;
        private const uint PROCESS_IO_PRIORITY_NORMAL = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_PRIORITY_INFORMATION
        {
            public uint MemoryPriority;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES { public LUID Luid; public uint Attributes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privilege; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetPriorityClass(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetPriorityClass(IntPtr h, uint priorityClass);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessAffinityMask(IntPtr h, out UIntPtr processAffinityMask, out UIntPtr systemAffinityMask);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessAffinityMask(IntPtr h, UIntPtr mask);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr h, int cls, IntPtr info, uint len);

        [DllImport("ntdll.dll")]
        private static extern int NtSetInformationProcess(IntPtr h, int cls, ref uint info, int len);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string systemName, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr prevState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        private static bool EnableDebugPrivilege()
        {
            try
            {
                IntPtr token;
                if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out token)) return false;
                try
                {
                    LUID luid;
                    if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out luid)) return false;
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.PrivilegeCount = 1;
                    tp.Privilege.Luid = luid;
                    tp.Privilege.Attributes = 0x2;
                    if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                    return Marshal.GetLastWin32Error() == 0;
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            catch { return false; }
        }

        private static string ApplyAll(int pid, UIntPtr targetMask)
        {
            IntPtr h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
            {
                return "open=FAIL(" + Marshal.GetLastWin32Error() + ")";
            }

            StringBuilder sb = new StringBuilder();
            try
            {
                bool pri = SetPriorityClass(h, IDLE_PRIORITY_CLASS);
                sb.Append("pri=").Append(pri ? "ok" : ("FAIL(" + Marshal.GetLastWin32Error() + ")"));
                sb.Append(' ');

                if (targetMask != UIntPtr.Zero)
                {
                    bool aff = SetProcessAffinityMask(h, targetMask);
                    sb.Append("aff=").Append(aff ? "ok" : ("FAIL(" + Marshal.GetLastWin32Error() + ")"));
                    sb.Append(' ');
                }

                sb.Append("eff=").Append(SetEfficiency(h, true) ? "ok" : "FAIL");
                sb.Append(' ');

                uint io = PROCESS_IO_PRIORITY_VERY_LOW;
                int st = NtSetInformationProcess(h, PROCESS_IO_PRIORITY_INFO_CLASS, ref io, 4);
                sb.Append("io=").Append(st == 0 ? "ok" : ("FAIL(0x" + st.ToString("X") + ")"));
                sb.Append(' ');

                sb.Append("mem=").Append(SetMemoryPriority(h, MEMORY_PRIORITY_VERY_LOW) ? "ok" : "FAIL");
            }
            finally
            {
                CloseHandle(h);
            }
            return sb.ToString();
        }

        private static bool SetEfficiency(IntPtr h, bool enable)
        {
            PROCESS_POWER_THROTTLING_STATE full = new PROCESS_POWER_THROTTLING_STATE();
            full.Version = 1;
            full.ControlMask = EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION;
            full.StateMask = enable ? full.ControlMask : 0;

            if (SetProcessInformationStruct(h, ProcessPowerThrottling, full))
                return true;

            PROCESS_POWER_THROTTLING_STATE speedOnly = new PROCESS_POWER_THROTTLING_STATE();
            speedOnly.Version = 1;
            speedOnly.ControlMask = EXECUTION_SPEED;
            speedOnly.StateMask = enable ? EXECUTION_SPEED : 0;
            return SetProcessInformationStruct(h, ProcessPowerThrottling, speedOnly);
        }

        private static bool SetProcessInformationStruct<T>(IntPtr h, int cls, T value) where T : struct
        {
            int size = Marshal.SizeOf(typeof(T));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(value, buf, false);
                return SetProcessInformation(h, cls, buf, (uint)size);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static bool SetMemoryPriority(IntPtr h, uint level)
        {
            MEMORY_PRIORITY_INFORMATION info = new MEMORY_PRIORITY_INFORMATION();
            info.MemoryPriority = level;
            return SetProcessInformationStruct(h, ProcessMemoryPriority, info);
        }
    }
}
