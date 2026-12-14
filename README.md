<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/assets/banner-dark.png">
  <source media="(prefers-color-scheme: light)" srcset=".github/assets/banner-light.png">
  <img alt="NineChord：一位指挥，多位 AI 成员，同时开工" src=".github/assets/banner-dark.png" width="100%">
</picture>

<p><b>NineChord（九弦）· 指挥一落，九弦齐鸣</b><br>
在一个 Windows 桌面窗口里，让 Codex、Claude、Antigravity 分工合作</p>

<p>
  <a href="../../releases/latest"><img alt="下载" src="https://img.shields.io/badge/下载-v0.1.0-3DDC97?style=flat-square&labelColor=0D1714"></a>
  <img alt="平台" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-22B8CF?style=flat-square&labelColor=0D1714">
  <img alt="运行时" src="https://img.shields.io/badge/.NET%209-已内置-F5C451?style=flat-square&labelColor=0D1714">
</p>

<p>
  <a href="#快速上手">快速上手</a> ·
  <a href="#核心体验">核心体验</a> ·
  <a href="#一次协作是怎样进行的">协作流程</a> ·
  <a href="docs/user-guide.md">用户指南</a> ·
  <a href="docs/release-notes.md">发行说明</a>
</p>

</div>

---

NineChord 是一个本地运行的多模型协作工作台。你只需要说清楚想要什么：消息先交给**指挥**，指挥拆分任务、指定负责的成员和思考档位；**没有依赖的成员同时开工**，有依赖的成员只等自己的前置任务。成员在工作中可以登记负责的文件、互相提问，最后由指挥做交接检查，还可以打开**独立验收**。

它调用的是你本机已经安装并登录的命令行客户端。NineChord 不提供中转服务，提示和附件由你选择的 CLI 发往它自己配置的模型服务。

<p align="center">
  <img alt="NineChord 协作工作台界面示意：指挥分工、成员并行、互相问答与待发送队列" src=".github/assets/preview-studio.png" width="100%">
  <br><sub>界面示意图，内容均为虚构演示数据</sub>
</p>

## 核心体验

<table>
<tr>
<td width="50%" valign="top">

**🎯 指挥分工**<br>
未点名时，消息先交给指挥（固定 High 档位）。简单问题直接回答，复杂任务拆成多份分工，每份写明负责模块和验收标准。

</td>
<td width="50%" valign="top">

**⚡ 依赖并行**<br>
没有依赖的成员同一时刻启动；有依赖的成员只等自己的前置任务。多人要改同一个文件时，可以切换成「顺序接力」。

</td>
</tr>
<tr>
<td valign="top">

**📁 文件登记，互相问答**<br>
每个文件只登记一位负责人，其他成员只提建议，不另开副本。成员之间可以提问和答复，进度面板实时显示谁在执行、谁在等前置、谁在等回答。

</td>
<td valign="top">

**✅ 交接检查与验收**<br>
关键交接由指挥只读核对，发现偏差就退回原负责人返工，每人每轮最多一次。打开「验收」后，验收模型按你的原始要求逐项核对。

</td>
</tr>
<tr>
<td valign="top">

**📥 排队，不打断**<br>
团队工作时输入框照常可用：<kbd>Enter</kbd> 把消息加入待发送队列，本轮结束后按顺序发出；<kbd>Ctrl</kbd> + <kbd>Enter</kbd> 直接交给指挥，只调整相关成员。

</td>
<td valign="top">

**🔒 权限分档，本机加密**<br>
默认只读，可按会话切换「请求批准」「直接执行」「完全访问权限」。会话记录用 Windows DPAPI 按当前用户加密保存在本机。

</td>
</tr>
</table>

还有这些：用 `@` 点名某个模型直接聊、多会话同时运行、一条消息最多附 20 张图片、可以只停一位成员，也可以更换壁纸和成员头像。

## 一次协作是怎样进行的

```mermaid
flowchart LR
    U([你的消息]) --> L{{指挥<br>拆分任务}}
    subgraph P [同时开工]
        A[成员 1<br>页面样式]
        B[成员 2<br>校验逻辑]
    end
    L --> A & B
    B -->|交付后| C[成员 3<br>单元测试]
    A & C --> H{{指挥<br>交接检查}}
    H --> V([独立验收<br>可选])
```

成员在工作中可以随时互相提问；交接检查发现偏差时，任务会退回原负责人返工。

## 快速上手

**环境要求**：Windows 10 / 11（x64）。发行包已内置 .NET 9 桌面运行时，不需要另外安装 .NET 或 Python。

1. **准备至少一个 CLI**：在本机安装并登录下面任意一个，装得越多，能分工的成员越多。

   | 成员 | 可执行文件 | 可选型号 |
   | :-- | :-- | :-- |
   | Codex | `codex.exe` | GPT-6.3 Astra、GPT-6.2 Sol |
   | Claude | `claude.exe` | Claude-Opus 5.5、Sonnet 5.5、Haiku 5.5 |
   | Antigravity | `agy.exe` | Gemini-Neon、Gemini-Hydrogen |

2. **下载并解压**：从 [Releases](../../releases/latest) 下载 `NineChord-v0.1.0-win-x64.zip`，**完整解压**到任意目录后双击 `NineChord.exe`。不要在压缩软件的预览窗口里直接运行。

3. **配置 CLI**：首次启动会生成 `%LOCALAPPDATA%\NineChord\clients.json`。点右上角「配置 CLI」，选择已登录客户端的 `.exe` 文件即可，至少选一个。为了安全，这里不接受 `.cmd`、`.bat`、`.ps1` 等脚本。

然后在输入框里写下任务，按 <kbd>Enter</kbd> 发送。需要成员改文件时，先在顶栏「选择项目」。

> [!TIP]
> 只配置一个 CLI 也能用，可以单人对话或点名协作。配置两个及以上，才能完整体验指挥分工和多成员并行。

## 常用快捷键

| 按键 | 作用 |
| :-- | :-- |
| <kbd>Enter</kbd> | 空闲时发送；团队工作中加入待发送队列 |
| <kbd>Ctrl</kbd> + <kbd>Enter</kbd> | 团队工作中直接交给指挥 |
| <kbd>Shift</kbd> + <kbd>Enter</kbd> | 换行 |
| <kbd>Ctrl</kbd> + <kbd>N</kbd> / <kbd>K</kbd> / <kbd>B</kbd> | 新会话 / 搜索会话 / 收起侧栏 |
| `@` | 点名模型，可带档位，例如 `@GPT-6.3 Astra-High` |

## 数据与安全

- **全部在本机**：配置在 `%LOCALAPPDATA%\NineChord\`，会话按当前 Windows 用户加密，复制到其他电脑或其他用户下无法解密。
- **账号由 CLI 自己管**：NineChord 不保存账号或令牌，也不提供中转服务。登录状态、网络环境以及提示和附件发往哪个模型服务，都由各 CLI 客户端自己的配置决定。
- **默认只读**：权限按会话单独保存，新会话不会继承旧会话的授权；开启「完全访问权限」也不会获取管理员权限。
- **中断不会回滚**：成员已经写入磁盘的文件不会自动撤销，建议在 Git 仓库里使用。

## 从源码构建

需要 .NET 9 SDK 和 PowerShell 7，在仓库根目录运行：

```powershell
pwsh -File .\Build-NineChord.ps1
```

## 文档

- [用户指南](docs/user-guide.md)：安装、CLI 配置、权限、协作流程和常见问题
- [v0.1.0 发行说明](docs/release-notes.md)

---

<div align="center">
<img src=".github/assets/logo.svg" width="48" alt="NineChord 标志"><br>
<sub>Codex、Claude、Antigravity、Gemini 是各自所有者的商标。NineChord 是独立项目，与这些公司没有关联。</sub>
</div>
