# 保持唤醒（KeepAwake）桌面版

一个 Windows 托盘小程序：拨一下开关，电脑就**不休眠、不关显示器、不被自动锁屏**；关掉开关立即恢复正常电源行为。

![关闭状态](docs/preview-off.png)

![开启状态](docs/preview-on.png)

不依赖 DeepSeek Harness，也不需要 .NET SDK 或安装包：`publish\KeepAwake.exe` 可直接运行，
使用 Windows 10/11 自带的 .NET Framework 4.8。

## 界面

主窗口只有两个控件，没有任何说明性文字：

- **iOS 风格的开关**（开 = 绿色，关 = 灰色）——开关状态就是唯一的状态指示；
- **自动停止下拉框**（不自动关闭 / 30 分钟 / 1 小时 / 2 小时 / 4 小时）。

运行状态（开始时间、剩余时间、托盘状态）只出现在托盘图标的悬停提示里。

- **关闭窗口**：托盘可用时最小化到托盘；从托盘菜单"退出"才真正结束。
  托盘不可用（例如被低完整性限制）时，关闭窗口会直接退出，避免留下找不到的进程。
- **右键托盘图标**的菜单：
  - 打开窗口
  - 开始 / 停止保持唤醒（跟随当前状态）
  - **阻止自动锁屏**（勾选项；开启时每 N 秒把鼠标移动 1 像素再移回，重置屏保/策略性空闲锁屏）
  - **开机自动启动**（勾选项；写入 HKCU 的 Run 键，以 `--tray` 方式静默启动）
  - **托盘图标诊断…**（托盘注册失败或看不到图标时，点它重试并查看原因）
  - 退出

窗口、任务栏和 exe 文件都带同一个图标（月牙 + 暖色圆点）。

## 命令行

`publish\KeepAwakeCli.exe` 是控制台版，能正确等待并返回退出码：

| 命令 | 作用 |
|---|---|
| `KeepAwakeCli.exe` | 打开窗口（未运行则启动托盘程序并显示） |
| `KeepAwakeCli.exe --tray` | 只启动到托盘 |
| `KeepAwakeCli.exe --on [分钟]` | 开始保持唤醒；未运行时会先启动托盘程序 |
| `KeepAwakeCli.exe --off` | 停止 |
| `KeepAwakeCli.exe --toggle` | 切换 |
| `KeepAwakeCli.exe --status` | 打印 `ON|...` / `OFF|...`，退出码 0 |
| `KeepAwakeCli.exe --jiggle on\|off` | 开关"阻止自动锁屏" |
| `KeepAwakeCli.exe --autostart on\|off` | 开关开机自启 |
| `KeepAwakeCli.exe --show` / `--hide` | 显示 / 隐藏窗口 |
| `KeepAwakeCli.exe --exit` | 退出整个程序 |
| `KeepAwakeCli.exe --selftest` | 无界面自检：持有唤醒状态 3.5 秒，检查微动，然后退出 |

命令通过本机命名管道发给正在运行的实例，所以窗口、托盘、命令行共享同一个整机状态。

> 图形版 `KeepAwake.exe` 是 GUI 子系统程序，在 PowerShell 里直接 `& .\KeepAwake.exe --status`
> 不会被等待、也不一定回显输出；脚本请用 `KeepAwakeCli.exe`，或 `Start-Process -Wait -RedirectStandardOutput`。

## 设置

设置文件按以下顺序选第一个可写的位置：

1. 环境变量 `KEEPAWAKE_HOME` 指定的目录（便携用法）；
2. `%APPDATA%\KeepAwake\settings.txt`（正常双击运行时的位置）；
3. exe 所在目录（前两处不可写时的回退）。

内容示例：

```
duration=30        # 自动停止分钟数，0 = 不自动关闭
jiggle=1           # 1 = 阻止自动锁屏（鼠标微动）
jiggleSeconds=60   # 微动间隔
autoStart=1        # 1 = 开机自启
```

删除该文件即恢复默认值。写入失败时程序仍可正常使用，只是不记忆选项。

## SmartScreen 提示"Windows 已保护你的电脑"

这是 **Microsoft Defender SmartScreen 对"未签名 / 没有下载信誉"的程序** 的标准拦截，不是病毒告警，
也不是这个程序的缺陷。按下面任一方式处理：

1. **单次放行**：在对话框里点 **"更多信息"** → **"仍要运行"**。本机之后通常不再拦截。
2. **去掉下载标记**：右键 exe → 属性 → 常规 → 勾选 **"解除锁定"** → 确定；
   或运行 `KeepAwakeCli.exe --unblock`（移除两个 exe 的 `Zone.Identifier`，即 MOTW）。
   SmartScreen 只检查带下载标记的文件，去掉后本机不会再因"下载文件"被拦。
   程序窗口里的诊断对话框和 `--diag` 会显示当前 exe 是否带下载标记。
3. **本机去"未签名"**：用 `tools\sign.ps1` 生成自签名证书并签名、把证书加入当前用户的
   `Root` 与 `TrustedPublisher`（见下方《自签名证书》）。这样本机不再是"未签名"，但自签名
   **不产生 SmartScreen 下载信誉**，仍可能提示"无法识别的应用"。
4. **长期方案（发布给别人时）**：使用 **代码签名证书**（OV/EV Code Signing）给 exe 签名，
   或做成 MSIX/商店应用；也可以把文件提交给 Microsoft 建立信誉。
5. **本机开发环境**：把程序目录加入 Microsoft Defender 的排除项可以避免误报干扰，
   但不会让 SmartScreen 弹窗消失。

如果你要把它发给其他人，第 4 条才是根因解决方案。程序本身不联网、不收集数据、只读写设置文件与开机自启项。

## 托盘图标找不到？

主窗口不显示任何诊断文字。托盘注册失败或看不到图标时：

1. 右键托盘图标 → **托盘图标诊断…**（图标没出现时用不了，见第 2 步）；
2. 运行 `KeepAwakeCli.exe --diag` 查看本进程完整性、父进程、Explorer 完整性和下载标记；
3. 每次注册失败都会写入设置目录下的 `tray.log`（默认 `%APPDATA%\KeepAwake\tray.log`）。

Windows 11 默认把新图标放进 **^ 折叠区**：点任务栏右下角的 **^**，找到"保持唤醒"并**把它拖到任务栏**；
或打开 设置 > 个性化 > 任务栏 > 其他系统托盘图标，把 KeepAwake 打开。

### 错误 5 / 低完整性（Low）限制

Windows 的 UIPI 安全机制**禁止低完整性级别（Low IL）的进程向任务栏注册托盘图标**，
`Shell_NotifyIcon` 会返回 `ACCESS_DENIED`（错误码 5）。

**本项目的实际原因**：DSH 的工作区目录
`C:\Users\zhouyujia\Documents\deepseek-harness\default-workspace` 带有 **Low 完整性标签**
（`Mandatory Label\Low Mandatory Level`，可继承）。在这里编译出的 exe 会**继承该标签**，
而 Windows 对带有 Low 标签的映像会**以 Low 完整性启动**——即使你从文件资源管理器双击也一样，
所以之前的托盘注册一直失败。

诊断方法：

```powershell
icacls ".\publish\KeepAwake.exe"          # 出现 Mandatory Label\Low Mandatory Level 即中招
KeepAwakeCli.exe --diag                    # 显示本进程完整性、父进程、Explorer 完整性
```

**解决办法（推荐）**：把程序安装到普通目录，去掉继承来的标签：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\install.ps1
```

它会：

- 把 `publish\KeepAwake.exe`、`KeepAwakeCli.exe` 复制到 `%LOCALAPPDATA%\KeepAwake`（复制后不再带 Low 标签）；
- 在桌面创建 `KeepAwake.lnk` 快捷方式；
- 打印两个文件的完整性标签供核对。

之后**从桌面快捷方式或 `%LOCALAPPDATA%\KeepAwake\KeepAwake.exe` 启动**即可，
进程以 Medium 完整性运行，托盘图标正常注册。已在实测中确认：注册成功后图标出现在任务栏
`^` 折叠区（拖到任务栏即可常驻），主窗口不再显示任何状态文字。

其他办法：

- 以管理员身份给 exe 去掉标签（针对单个文件）：
  `icacls "<exe路径>" /setintegritylevel Medium`；重新编译后会再次继承 Low，需要重复。
- 不要直接在 DSH 工作区里运行构建产物；每次重新编译后重新执行一次 `install.ps1`。

**注意**：即使 Explorer 的完整性是 High（以管理员运行），普通 Medium 进程也无法注册托盘图标，
这时需要以管理员身份运行本程序。`--diag` 会显示 Explorer 的完整性级别。

程序在启动后 0.3 秒注册图标，并在 2 秒、8 秒、20 秒各重试一次（登录时任务栏可能还没准备好），
Explorer 重启后也会自动重新注册。**托盘图标注册失败时，关闭主窗口会直接退出程序**，
不会留下一个既没有窗口、也没有托盘的进程。

## 构建

不需要 .NET SDK、Visual Studio 或网络，用 Windows 自带的 C# 5 编译器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1          # 只编译
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Sign    # 编译并签名
```

- 源码：`src\KeepAwake.cs`（引擎、设置、命令面）、`src\KeepAwakeApp.cs`（开关控件、窗口、托盘、图标）、
  `src\TrayIcon.cs`（原生托盘图标）、`src\Diagnostics.cs`（运行环境诊断）。
- 图标：`assets\app.ico` 由 `tools\make-icon.ps1` 生成；`build.ps1` 通过 `/win32icon` 嵌入 exe，
  缺失时会自动生成。
- 产物：`publish\KeepAwake.exe`（图形/托盘）、`publish\KeepAwakeCli.exe`（控制台）。
- 签名：`-Sign` 会调用 `tools\sign.ps1`，用本地自签名证书给两个 exe 签名（见下节）。

## 自签名证书（本机去除"未签名"）

`tools\sign.ps1` 会创建（或复用）一个**本地自签名代码签名证书**，给两个 exe 签名并打时间戳，
然后把公钥证书加入**当前用户**的 `Root` 和 `TrustedPublisher` 证书存储：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\sign.ps1
```

产物：

| 文件 | 用途 |
|---|---|
| `certs\keep-awake.pfx` | 含私钥，用于签名（密码默认 `KeepAwake-Local`，可改；**不要外发**） |
| `certs\keep-awake.cer` | 公钥证书，给其他机器导入信任 |
| `certs\thumbprint.txt` | 证书指纹，脚本据此复用 |

验证：

```powershell
Get-AuthenticodeSignature .\publish\KeepAwake.exe   # Status 应为 Valid
```

### 它能做什么、不能做什么

- **本机**：签名链已受信任，文件不再是"未签名"；UAC/属性页会显示发布者
  `KeepAwake Local Self-Signed` 而不是"未知发布者"。若之前因未签名被 SmartScreen 拦，
  现在点"仍要运行"时也能看到发布者信息。
- **其他机器**：默认**不信任**你的自签名证书，效果与未签名一样。需要在每台机器上以管理员身份执行：

  ```powershell
  certutil -addstore -f Root "<路径>\keep-awake.cer"
  certutil -addstore -f TrustedPublisher "<路径>\keep-awake.cer"
  ```

- **SmartScreen 信誉**：自签名**不产生下载信誉**。程序每次重新编译哈希都会变，SmartScreen 仍可能
  对"无法识别的应用"提示；真正的分发方案是购买 **OV/EV 代码签名证书**（EV 能较快建立信誉）、
  做成 MSIX，或提交 Microsoft 建立信誉。
- 本机这条 SmartScreen 提示出现的另一个常见原因是**文件被复制/下载后带上了 Mark of the Web**；
  在文件属性里勾选"解除锁定"即可去掉（本地编译的文件通常没有这个标记）。
- 私钥安全：`certs\keep-awake.pfx` 等同于"发布者身份"，泄露后别人可以冒充这个签名；
  仅用于本机自用，不要提交到公开仓库。

## 限制

- **仅 Windows**，需要已解锁的交互式桌面会话；锁屏后不会自动解锁。
- `Win+L` 仍然立即锁屏；域策略强制锁屏、合盖、物理休眠不在覆盖范围。
- 默认的 1 像素微动会**真实移动系统指针**，可能打断选字、全屏演示/游戏或远程画面；
  把它关掉（`--jiggle off`）就只阻止休眠和关屏。
- 退出程序会立即释放唤醒状态；程序崩溃时系统也随之恢复。
- 开机自启记录的是当前 exe 路径，移动 exe 后需要在托盘菜单重新勾选一次。

## 与 DSH 插件的关系

工作区里还留着早先的 DSH 插件版（`..\keep-awake`，已在 profile 中启用）。两者功能独立；
桌面版不需要 Harness 在运行。不再用插件版时，可以在 **Plugins** 页停用或卸载它。
