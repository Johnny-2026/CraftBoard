# CraftBoard

奇异搞笑 vibecoding 我的世界计分板。

Minecraft 风格的 Windows 桌面计分板。C# / .NET 10 / WPF / Win32。

## 运行

解压 `CraftBoard-win-x64.zip`，双击 `CraftBoard.exe`。支持 Windows 10/11 x64（推荐 Windows 10 22H2 或 Windows 11），发布包已包含 .NET 运行时，无需安装，无需管理员权限。单文件首次运行会在用户临时目录解压原生运行库。

关闭设置窗口后程序仍在托盘运行。双击托盘图标或按 **Ctrl+Alt+S** 打开设置；托盘右键菜单可退出。

## 使用

- **拖动与缩放**：解锁后拖动计分板移动位置，拖动右下角调整宽高。外观页面也能直接设置尺寸与位置，支持长条和竖版。
- **游戏时显示**：选“置顶”并锁定。计分板不主动抢焦点，锁定后鼠标穿透，按 **Ctrl+Alt+L** 解锁。快捷键冲突时请使用托盘。
- **仅在桌面**：仅当前台为 Windows 桌面时显示，打开其他应用时自动隐藏。
- **透明度**：背景透明度只改变背景；整体透明度同时改变文字和背景。
- **标题和内容**：设置中直接编辑。每行末尾可写 `| 数字` 作为分数，空行用于留白。分数列可整体隐藏。
- **实时预览**：所有设置自动应用并保存，无需编辑配置文件。
- **开机自启动**：在“显示与交互 → 开机启动”中切换。默认关闭；开启后在当前用户登录 Windows 时后台启动，只显示计分板，不弹出设置窗口，无需管理员权限。

示例：

```text
&7日期 &f{date}
&7时间 &e{time}

&b钻石 &f已收集 | 64
&a等级 | 30
&7{city} &f{weather} {temperature}
```

## 颜色与格式

支持 `&0`–`&f`（也支持 `§`）、`&l` 粗体、`&o` 斜体、`&n` 下划线、`&m` 删除线、`&k` 随机字符、`&r` 重置、`&#55FFAA` 十六进制颜色。`&&` 显示一个字面量 `&`。

输入 `&6金色 &e黄色 &a绿色` 即可得到对应颜色。切换颜色会按 Minecraft 规则清除粗体等格式；需要保留粗体时使用 `&6&l文字`。界面提供颜色和格式插入按钮。

## 占位符和天气

| 写法 | 内容 |
| --- | --- |
| `{date}` / `{data}` | 本地日期 |
| `{time}` | 本地时间，每秒更新 |
| `{datetime}` | 日期与时间 |
| `{weekday}` | 中文星期 |
| `{username}` | Windows 用户名 |
| `{city}` | GUI 中选择的城市 |
| `{weather}` | 天气状况 |
| `{temperature}` | 气温 |

也支持 `%date%`、`%time%` 等写法。未识别的占位符保留原文。

天气默认关闭。在天气页面搜索并选择城市后启用，城市搜索和天气请求使用 **Open-Meteo**，无需 API 密钥。只发送搜索城市或已选择城市的经纬度，不读取系统定位。天气约每 15 分钟刷新；请求失败时保留同一城市上次结果并自动重试。离线时计分板其余功能正常使用。

天气数据由 [Open-Meteo](https://open-meteo.com/) 提供，数据遵循 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。

## 窗口行为

计分板与设置窗口独立。只有用户主动打开设置时，设置窗口才获取焦点；计分板自身不激活。置顶适用于桌面应用、窗口化或无边框游戏，普通桌面窗口无法保证覆盖独占全屏游戏、系统安全桌面或所有其他置顶窗口。

这是独立的桌面显示小组件，分数由用户编辑，不读取 Minecraft 服务器或游戏内数据。中文使用系统字体回退，未捆绑 Minecraft 商业字体。

设置自动保存在 `%LOCALAPPDATA%\CraftBoard\settings.json`。文件损坏时保留 `.broken` 备份并恢复默认值；保存采用原子替换。上述路径仅供备份或排错，日常操作全部通过 GUI 完成。

如果设置因临时占用或访问错误而无法读取，写入默认值前会先保留 `.unread` 原文件备份；原文件无法保留时停止保存，避免覆盖已有设置。

自启动只会在你操作开关时写入或删除当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 中的 `cn.johnny.CraftBoard` 项。请先将免安装程序放到固定目录再开启；移动程序后，关闭再开启一次可更新启动路径。开关读取 Windows 中的实际注册项，不依赖 JSON 配置。若曾在 Windows 的“启动应用”或任务管理器中单独禁用此项，需要在那里重新允许。自启动使用默认配置目录。

## 从源码构建

安装 .NET 10 SDK，在项目目录运行：

```powershell
dotnet run --project src/CraftBoard
dotnet run --project tests/CraftBoard.Tests -c Release
dotnet run --project tests/CraftBoard.WeatherTests -c Release
.\build.ps1
```

发布产物在 `artifacts/CraftBoard-win-x64/` 和 `artifacts/CraftBoard-win-x64.zip`。程序不会默认开启自启动，不修改游戏配置。

构建脚本默认只编译打包；如你自行需要运行附带的测试，可执行 `./build.ps1 -RunTests`。

原生窗口实现依据：[扩展窗口样式](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles)、[透明窗口鼠标透传](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)、[SetWindowPos](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)。
