# 瞬搜 SwiftFind

一款轻量、便携、开箱即用的 Windows 桌面文件极速搜索启动器。基于 **Everything IPC v2** 与 **WinForms + WebView2** 构建，免安装、免编译，支持在严格企业安全环境下无误报运行。

## 核心特性

- **毫秒级全盘检索**：直连 Everything IPC v2，百万级文件实时响应，支持自动等待索引初始化。
- **内置多格式预览**：支持文本/代码（含「复制全部文本」）、图片、PDF、音视频、压缩包、文件夹内容预览，支持拖拽调整分栏宽度。
- **文件直接拖出**：按住结果行拖出窗口边界即可触发 Windows 原生文件拖拽（拖回窗口内自动取消）。
- **搜索范围与快捷槽位**：顶部一键切换全盘 / 盘符 / 常用目录 / 自定义目录，工具栏内置 3 个自定义范围快捷方式。
- **分类页签与正则表达式**：支持文件分类筛选、拖拽调整页签顺序，以及「范围 + 分类 + 正则」组合检索。
- **浅色/深色主题与状态记忆**：自动记忆窗口位置、大小、图钉置顶、预览栏状态与搜索偏好，零启动白屏。
- **安全删除**：列表行内一键删除并二次弹窗确认，安全移入 Windows 回收站。

## 快速开始

1. 在 [Releases](../../releases) 下载最新的 `SwiftFind-v1.0.0-win-x64.zip` 并解压到任意目录。
2. 如直接拉取源码运行，请从 [voidtools 官网](https://www.voidtools.com/) 下载官方 `Everything.exe` 放入 `engine/` 目录（或确保本机已运行 Everything）。
3. 双击 `双击启动_瞬搜.bat` 即可启动。

## 常用快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Alt + Space` | 全局呼出 / 隐藏窗口 |
| `Tab` / `Shift + Tab` / `←` / `→` | 切换文件分类页签 |
| `Enter` | 打开选中文件 |
| `Ctrl + Enter` | 在资源管理器中定位文件 |
| `Esc` | 隐藏窗口 |

## 运行环境

- Windows 10 / Windows 11 (x64)
- .NET Framework 4.8（Windows 10/11 系统内置）
- Microsoft Edge WebView2 Runtime（Windows 11 默认内置）

## 致谢与声明

- 底层高速索引引擎由 [voidtools Everything](https://www.voidtools.com/) 提供（Everything 为 voidtools 免费软件，非本开源协议涵盖部分）。
- 界面渲染基于 Microsoft Edge WebView2。
- <img width="902" height="509" alt="image" src="https://github.com/user-attachments/assets/0ff8e589-e287-4a9f-aded-813c40160aa4" />


## 开源协议

本项目原创源码基于 [MIT License](./LICENSE) 开源。
