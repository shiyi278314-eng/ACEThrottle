<div align="center">

# ACEThrottle

**仅 43 KB 的开源免驻留工具 · 一键限制腾讯 ACE 反作弊（SGuard64）CPU / 硬盘 I/O / 内存占用**

缓解《三角洲行动》《无畏契约》《英雄联盟》《暗区突围：无限》《鸣潮》《DNF》《CFHD》等全部 ACE 游戏的卡顿、掉帧与扫盘问题

[![Release](https://img.shields.io/github/v/release/shiyi278314-eng/ACEThrottle?color=1d4ed8&label=最新版本)](https://github.com/shiyi278314-eng/ACEThrottle/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](./LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0f172a.svg)](#快速开始)
[![Size](https://img.shields.io/badge/安装包体积-43%20KB-15803d.svg)](https://github.com/shiyi278314-eng/ACEThrottle/releases/latest)
[![Network](https://img.shields.io/badge/网络行为-零联网%20|%20纯本地-15803d.svg)](#安全与开源透明)

**如果对你的游戏帧数有帮助，请顺手点个右上角 ⭐ Star，让更多被 SGuard64 折磨的玩家看到！**

[立即下载安装包](https://github.com/shiyi278314-eng/ACEThrottle/releases/latest) · [网页版使用教程](./使用教程.html) · [反馈问题 / 提建议](https://github.com/shiyi278314-eng/ACEThrottle/issues/new) · [致谢原项目 FuckACE](#二创说明与致谢)

</div>

---

> [!IMPORTANT]
> ### 二创说明与致谢
> 本项目是基于开源项目 **[shshouse/FuckACE](https://github.com/shshouse/FuckACE)** 核心资源限制机制精简重构的**轻量二创版本**，同样基于 **GPL-3.0** 协议开源。
>
> 非常感谢原作者 **[shshouse](https://github.com/shshouse)** 整理并验证了针对 ACE 反作弊的完整系统调度方案与游戏适配名单！如果你需要实时曲线监控、托盘面板、内存清理等完整图形化功能，强烈推荐使用原版 [FuckACE](https://github.com/shshouse/FuckACE)。

---

## 为什么做这个二创版本？（与原版 FuckACE 对比）

很多玩家只想**“装一次就忘掉它，以后每次开机自动压住 SGuard64，不要常驻托盘、不要吃内存”**。ACEThrottle 去掉了全部 GUI 常驻界面、托盘、监控面板与附加功能，只把「限制 ACE 占用」这一件事做到极致轻量：

| 对比维度 | 原版 FuckACE (v1.3.4) | 本项目 ACEThrottle (v1.1) |
|---|---|---|
| **定位** | 功能齐全的桌面监控与优化套件 | **一次安装、开机静默生效的极简工具** |
| **体积 / 技术栈** | ~12.9 MB（Tauri + Rust + React） | **43 KB 安装包 / 29 KB 核心**（纯 C# .NET 4.0 系统自带） |
| **日常使用** | 需保持托盘软件运行 | **装完即可关掉**，开机由计划任务以 `SYSTEM` 自动运行 |
| **跨进程调用频率** | 周期轮询 | **先查后写 + 差异触发**：仅状态漂移或超时 30s 才写入，极大降低调用频次 |
| **绑核策略** | 默认末核 / 支持自定义 | 图形化向导可选：**末核 / 末 2 核 / 自定义 / 不绑核** |
| **部署与卸载** | 绿色运行 | 部署至受保护的 `C:\Program Files\ACEThrottle`，支持 **Windows 控制面板标准一键卸载**，卸载自动恢复运行中的 ACE 进程 |

---

## 快速开始（30 秒搞定）

### 1. 下载
前往 **[Releases 页面](https://github.com/shiyi278314-eng/ACEThrottle/releases/latest)** 下载：
- **`ACEThrottle_Setup_v1.1.exe`**（单文件图形化安装包，推荐）
- 或 **`ACEThrottle_Setup_v1.1.zip`**（含安装包 + 离线交互式网页教程 `使用教程.html`）

### 2. 一键安装
1. 双击运行 **`ACEThrottle_Setup_v1.1.exe`**（如遇 Windows SmartScreen 蓝色提示“未知发布者”，点击 **「更多信息 → 仍要运行」**；UAC 弹窗点 **「是」**）。
2. 按需选择选项（不懂直接默认即可）：
   - **提升 18 款常见 ACE 游戏优先级**（默认勾选，CPU/IO High；如同时开直播/语音卡顿可取消勾选）
   - **绑核策略**：默认绑定最后一个逻辑核心（Intel 12~15 代大小核即小核）；4~6 核 CPU 建议选「绑定最后 2 个逻辑核心」。
3. 点击 **「一键安装 / 更新」**，看到顶部变绿 **● 运行中** 后直接关闭窗口即可！

### 3. 完整卸载
- **方式 A**：重新打开安装包，点击 **「完全卸载并恢复」**。
- **方式 B**：在 Windows **设置 → 应用 → 安装的应用**（或控制面板「卸载程序」）中找到 **ACEThrottle** 直接卸载。

> 卸载会自动移除开机任务、清理全部 IFEO 注册表项、将当前运行中的 ACE 进程恢复为默认优先级/全核，并自动删除安装目录。

---

## 核心机制与适配范围

### 1. 注册表被动限制（IFEO `PerfOptions`，无需进程、出生即生效）
- **限制 4 个 ACE 核心进程**：`SGuard64.exe`、`SGuardSvc64.exe`、`ACE-Tray.exe`、`ACE-Service64.exe` → 启动瞬间即设为 `CPU=Idle (1)`、`I/O=Very Low (0)`。
- **提权 18 款常见 ACE 游戏**（可选，沿用 FuckACE 名单）：`CPU=High (3)`、`I/O=High (3)`，涵盖：
  - 《三角洲行动》（`DeltaForceClient-Win64-Shipping.exe`）
  - 《无畏契约》（`VALORANT-Win64-Shipping.exe`）
  - 《英雄联盟》（`League of Legends.exe`）
  - 《暗区突围：无限》（`ABInfinite-Win64-Shipping.exe`）
  - 《THE FINALS》（`discovery.exe`）
  - 《逆战：未来》（`NZFuture-Win64-Shipping.exe`）
  - 《穿越火线 / CFHD》（`crossfire.exe`、`CFHD.exe`、`CFHD-The10thZone.exe`）
  - 《地下城与勇士 DNF》（`DNF.exe`）
  - 《洛克王国：世界》（`NRC-Win64-Shipping.exe`）
  - 《鸣潮》（`Client-Win64-Shipping.exe`）
  - 《流放之路 1 / 2》（`PathOfExile.exe`、`PathOfExileSteam.exe`）
  - 《全境封锁 2》（`TheDivision2.exe`）
  - 《明日方舟：终末地》（`Endfield.exe`）
  - 《卡拉彼丘》（`Calabiyau-Win64-Shipping.exe`）
  - 《NBA2K Online 2》（`NBA2KOL2.exe`）

### 2. 后台主动限制（`SYSTEM` 权限，先查后写）
开机 5 秒后由 Windows 计划任务启动极简守护进程，通过 `Toolhelp32` 快照发现 ACE 进程，先只读检查是否发生状态漂移，仅在必要时一次性施加 5 项限制：
1. `SetPriorityClass` → **Idle（低优先级）**
2. `SetProcessAffinityMask` → **最后一个逻辑核心**（或自定义核心）
3. `SetProcessInformation(ProcessPowerThrottling)` → **效率模式**（Win11 启用 `0x5`，Win10 自动降级 `0x1`）
4. `NtSetInformationProcess(33)` → **I/O 优先级 Very Low（极低）**
5. `SetProcessInformation(ProcessMemoryPriority)` → **内存优先级 Very Low（极低）**

---

## 安全与开源透明

- **全量源码就 2 个 C# 文件**：[`ACEThrottle.cs`](./ACEThrottle.cs)（核心本体）+ [`Installer.cs`](./Installer.cs)（图形化向导），零第三方库、零混淆，几分钟即可逐行审计完。
- **你可以自己从源码编译**（使用 Windows 系统自带 `csc.exe`，无需装 Visual Studio）：
  ```powershell
  # 1. 编译核心本体
  C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /warn:4 /warnaserror+ /optimize+ /target:exe /platform:x64 /codepage:65001 /win32manifest:manifest.xml /out:ACEThrottle.exe ACEThrottle.cs

  # 2. 编译单文件图形化安装包（嵌入 ACEThrottle.exe）
  C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /warn:4 /warnaserror+ /optimize+ /target:winexe /platform:x64 /codepage:65001 /win32manifest:manifest.xml /resource:ACEThrottle.exe,ACEThrottle.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:ACEThrottle_Setup_v1.1.exe Installer.cs
  ```
- **发布包哈希校验**：见 [`SHA256SUMS.txt`](./SHA256SUMS.txt)。

---

## 常见问题（FAQ）

<details>
<summary><b>1. 会不会封号？</b></summary>

本工具**不是外挂**，不会关闭或绕过 ACE，不读写游戏内存、不修改游戏文件、不注入 DLL，所有操作均基于 Windows 公开调度 API 与注册表 `PerfOptions`（与在任务管理器手动调优先级原理一致）。但反作弊规则由游戏厂商单方面决定，仍无法承诺 100% 零风险，请低调使用并自行评估风险。
</details>

<details>
<summary><b>2. 装完后偶发掉线或反作弊超时怎么办？</b></summary>

4~6 核 CPU 锁死单核可能导致部分游戏反作弊心跳超时。重新打开安装包，将绑核策略改为 **「绑定最后 2 个逻辑核心」** 或 **「不绑核」**，再点一次「一键安装 / 更新」覆盖即可。
</details>

<details>
<summary><b>3. 开游戏时语音软件（KOOK/YY/Discord）或直播推流变卡？</b></summary>

重新打开安装包，**取消勾选**「提升 18 个常见 ACE 游戏进程优先级」，再点一次「一键安装 / 更新」即可。
</details>

<details>
<summary><b>4. 如何确认已经生效？</b></summary>

开游戏后打开安装包点「刷新当前状态」，或在任务管理器「详细信息」里查看 `SGuard64.exe` 是否已处于「低优先级 / 效率模式 / 单核相关性」，也可查看日志 `C:\Program Files\ACEThrottle\watcher.log`。
</details>

---

## 请作者喝杯咖啡

本工具永久免费开源、无广告、无捆绑。如果它帮你的游戏稳住了帧数、治好了 SGuard64 扫盘卡顿，欢迎随缘扫码请 **十一** 喝杯咖啡，也别忘了去给原项目 [shshouse/FuckACE](https://github.com/shshouse/FuckACE) 点个 Star！

<div align="center">
<table>
  <tr>
    <td align="center">
      <img src="./assets/donate-wechat.jpg" width="220" alt="微信打赏码" /><br />
      <b>微信赞赏</b>
    </td>
    <td align="center">
      <img src="./assets/donate-alipay.jpg" width="220" alt="支付宝打赏码" /><br />
      <b>支付宝赞赏</b>
    </td>
  </tr>
</table>
</div>

---

## 免责声明

- 本项目基于 [GPL-3.0](./LICENSE) 协议开源，仅供技术研究与学习交流使用。
- 使用本软件调整反作弊进程系统资源调度可能违反部分游戏的用户协议（EULA），因使用本软件产生的任何直接或间接后果（包括但不限于账号异常、系统兼容问题等），均由使用者自行承担。
- 严禁将本软件用于任何违反法律法规或破坏游戏公平性的用途。
