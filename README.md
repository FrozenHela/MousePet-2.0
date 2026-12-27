<p align="center"><img src="Assets/AppIcon.png" width="128" alt="MousePet 图标"></p>
<h1 align="center">MousePet</h1>
<p align="center">一只追着鼠标跑的小猫桌面宠物（Windows）。单文件、免安装、不写额外文件夹。</p>

## 功能

- **9 个角色**：黑猫、橘猫、三花猫、布偶猫、狸花猫、暹罗猫、阿比西尼亚猫、小蓝咪、翻翻鹅，各有小/中/大三档尺寸，动作和模型全部继承自猫猫动作库，只换配色与涂色层。
- **指针样式**：动画小鱼（默认)、猫爪、原来的红点指针包（1.5.4.4 指针素材，直接从 exe 内存加载，不落盘）、系统箭头；托盘菜单还有「还原系统指针（修复光标）」。
- **跟随速度**：很慢 / 慢（默认）/ 适中 / 快 / 极快 五档，每个档位都是从慢逐渐加速到该档最大速度（约 1.1 秒提速到位），档位只决定速度上限。
- **距离鼠标**：1～6 档。
- **拖动毛线球**：按住鼠标拖动时小猫会抓住一颗 3D 旋转毛线球，松手后带着惯性滚出去并拖出线尾；可选「拖动文件时隐藏（推荐）」「始终显示」「关闭毛线球（仅伸爪推动）」。
- **帧率上限**：自动高刷（按显示器真实刷新率，最高 240Hz）/ 60 FPS（低占用）/ 30 FPS（极省电）。
- **其他**：全屏时全部隐藏（可关）、截图/录屏时隐藏（可关）、开机自启、自定义猫名、致谢与许可弹窗（「更多 → 致谢与许可…」）。
- **指针安全**：程序会临时替换系统常用指针槽位，退出、崩溃或按「还原系统指针」都会恢复原方案；守护进程用同一个 exe 以 `--guard` 参数运行，退出时自动还原。
- **干净**：设置保存在注册表 `HKCU\Software\MousePet`，WebView2 缓存放在 `%TEMP%\MousePet-WV2` 并在退出时删除；正常使用不会在 exe 目录或 `%LOCALAPPDATA%` 下生成任何文件夹。

## 系统要求

- Windows 10 2004 或更新版本 / Windows 11，x64。
- Microsoft Edge WebView2 Runtime（Windows 11 自带；Win10 多数已装，没有的话安装官方 Evergreen 运行时即可）。
- 单文件版已自带 .NET 8 运行时，无需另外安装 .NET；文件约 70 MB。
- 可执行文件未签名，首次运行如果出现 Windows SmartScreen 提示，点「更多信息 → 仍要运行」即可。

## 使用

1. 从 Releases 下载 `MousePet.exe` 或发布压缩包，放到任意目录后双击运行。
2. 托盘出现猫咪图标后，右键即可切换角色、尺寸、跟随速度、距离鼠标、帧率上限、指针样式、拖动毛线球方式，以及暂停/恢复、还原系统指针、退出。
3. 双击托盘图标可暂停或继续；悬停托盘图标可看到实时帧率。
4. `致谢表.txt` 如果和 exe 放在同一目录会优先显示其内容，否则使用内嵌的致谢表。

### 指针没恢复怎么办

- 托盘菜单：「还原系统指针（修复光标）」。
- 或命令行运行 `MousePet.exe --restore`。
- 极端情况（主程序和守护进程都被强杀）：Win + R 输入 `main.cpl`，在「指针」选项卡重新应用一次方案。

### 命令行参数

| 参数 | 作用 |
| --- | --- |
| `--restore` | 重新加载当前用户的系统指针方案 |
| `--autostart on / off / status` | 切换或查询开机自启 |
| `--self-test` | 自检（不修改系统指针），退出码 0 表示通过，报告写到数据目录 |
| `--guard <pid>` | 内部使用：守护进程，等待主进程退出后恢复指针 |

环境变量：`CATCURSOR_DATA` 可指定测试用数据目录；`CATCURSOR_DIAG=1` 才会写 `diag.log`。

## 从源码构建

需要 .NET 8 SDK 和 WebView2 运行时。在仓库根目录运行：

```powershell
.\Windows\build.ps1
```

脚本会发布到 `dist/windows/MousePet.exe`，并打包 `dist/MousePet-Windows-x64.zip` 后输出其 SHA-256。

自测（不会动系统指针，日志写到 `%LOCALAPPDATA%\CatCursor\test.log`，可配合 `CATCURSOR_DATA` 指定隔离目录）：

```powershell
(Start-Process .\dist\windows\MousePet.exe -ArgumentList '--self-test' -Wait -PassThru).ExitCode
```

## 项目结构

```
├─ Assets/            图标资源
├─ Resources/         内嵌 JS：猫/鹅骨架与动作、配色涂鸦层、毛线球、桌面交互
├─ Windows/           C# 主程序（WPF + WebView2 宿主、WinForms 托盘与弹窗）
│  ├─ Program.cs      托盘菜单、指针替换/还原、弹窗、自检
│  ├─ Laser.cs        系统指针槽位管理与指针包
│  ├─ FishCursor.cs   动画小鱼分层窗口指针
│  ├─ FishArt.cs      小鱼与猫爪指针帧绘制
│  ├─ cursors/        1.5.4.4 指针素材（.cur/.ani，内嵌进 exe）
│  └─ 致谢表.txt      致谢文案（内嵌，可被 exe 同目录文件覆盖）
├─ LICENSE            MIT 许可
└─ README.md
```

## 致谢与许可

- 本项目基于 [SpaceX-Vision/CatCursor](https://github.com/SpaceX-Vision/CatCursor)（MIT）继续开发，并参考了 CatCursor Native 1.1.5 的指针包、毛线球、帧率与猫的绘制配色。
- 感谢：原作者 X @bitan_builds、开源作者 小黑盒 @F-16C、猫咪与优化参考 小黑盒 @砂狼白子、软件统合与优化 bilibili/抖音 @拾一粒豌豆 与 小黑盒 @哪里有翻翻鹅。
- 本项目采用 MIT 许可，详见 [LICENSE](LICENSE)。