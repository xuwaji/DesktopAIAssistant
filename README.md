# DesktopAIAssistant

DesktopAIAssistant 是一个完整的桌面 AI 助手工程，当前仓库同时包含：

- Unity 3D 前端与角色交互逻辑
- Python FastAPI Runtime
- SQLite 运行时存储
- LangChain / LangGraph Agent 工具链
- 语音唤醒、STT、TTS 与口型联动
- 可选的 WPF `ControlHost` 控制台
- 云端部署与混合 TTS 拓扑文档

当前仓库已经不是“仅后端部署仓库”。Unity 工程、Python Runtime、ControlHost 工程和部署文档都在同一个仓库中。

## 核心能力

- Unity 桌面角色展示：包含气泡对话、待机/聆听/思考/回应状态动画、口型同步、桌宠交互。
- 语音交互链路：支持唤醒词监听、录音、语音识别、连续对话与文字回退展示。
- Python Runtime：提供 `/health`、`/chat`、`/stt`、`/tts`、`/one_shot`、`/panel/*`、`/history/*` 等接口。
- Agent 能力：基于 LangChain / LangGraph 封装桌面工具，可执行打开应用、打开网页、搜索文件、命令确认等操作。
- 会话与任务持久化：基于 SQLite 存储 session、message、task、memory、executor 设备与任务数据。
- TTS 可扩展：当前支持 IndexTTS 接入与分句流式播报能力，便于本地/云端混合部署。
- 原生控制面板：`ControlHost` 提供历史会话、模式切换、模型管理、角色预设等入口。

## 架构概览

项目目前采用三层边界：

1. Unity 展示层  
   负责角色渲染、动画、口型、气泡、桌宠交互和用户输入承接。
2. Python Runtime  
   负责 STT、Chat、Agent、TTS、控制面板状态、执行器调度和接口编排。
3. SQLite 存储层  
   负责会话历史、消息、任务、记忆、设备绑定和执行任务持久化。

更详细的边界说明见 [docs/runtime-architecture.md](docs/runtime-architecture.md)。

## 目录结构

```text
DesktopAIAssistant/
  Assets/                 Unity 场景、脚本、模型、动画、字体与资源
  ControlHost/            可选 WPF 控制台（net8.0-windows）
  docs/                   部署文档与架构说明
  Python/                 FastAPI 后端、Agent、TTS、执行器与配置模板
  ProjectSettings/        Unity 工程设置
  settings.json           桌面端运行配置
  start.ps1               一键启动后端与 Unity
  build.ps1               Unity Windows 构建脚本
  SetupGuide.md           Unity 项目搭建说明
```

## 主要技术栈

- 前端：Unity 2022.3 LTS、C#
- 后端：Python、FastAPI、aiohttp
- Agent：LangChain、LangGraph、langchain-openai
- 存储：SQLite
- 语音：Whisper / DashScope STT、IndexTTS
- 控制台：WPF、.NET 8

## 环境要求

- Unity Editor `2022.3.62f3c1`
- Python 3
- Windows 开发环境
- 可选：`.NET 8 SDK`，用于构建 `ControlHost`

## 本地启动

### 1. 安装 Python 依赖

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r Python\requirements-web.txt
pip install -r Python\requirements-agent.txt
```

### 2. 配置后端

- 参考 `Python/backend_config.example.json` 检查或更新 `Python/backend_config.json`
- 如果使用环境变量方式，参考 `Python/backend.env.example`
- 当前常见配置组合是：
  - Chat / STT：DashScope / Qwen
  - TTS：CloudStudio 托管的 IndexTTS

### 3. 确认桌面端连接方式

`settings.json` 会决定 Unity 连接本地后端还是远程后端：

- 本地调试建议：
  - `backend.mode = "embedded"`，让 Unity 自动拉起 `Python/backend_server.py`
  - 或将 `backend.url` 指向 `http://127.0.0.1:9876`
- 当前仓库里的 `settings.json` 可能保留远程联调地址，首次本地运行前请先检查

### 4. 启动项目

直接使用启动脚本：

```powershell
powershell -ExecutionPolicy Bypass -File .\start.ps1
```

这个脚本会：

- 检查并启动 Python 后端
- 自动探测 Unity Editor
- 以当前工程目录启动 Unity

如果你只想单独启动后端：

```powershell
python Python\backend_server.py
```

默认本地后端地址为 `http://127.0.0.1:9876`。

## 构建

### Unity Windows 构建

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

默认输出到：

```text
Build/DesktopAIAssistant.exe
```

### ControlHost 构建

```powershell
dotnet build .\ControlHost\DesktopAIAssistant.ControlHost.csproj
```

说明：

- `ControlHost` 目标框架为 `net8.0-windows`
- 单独运行 `ControlHost` 时，请确认它的 Runtime API 地址与实际后端端口一致
- 远端后端优先推荐通过 `--base-url`、`DESKTOP_AI_CONTROLHOST_BASE_URL` 或 `ControlHost/runtime_client.json` 配置连接地址

## Python Runtime 说明

`Python/` 目录目前包含：

- FastAPI 服务入口 `backend_server.py`
- Agent Runtime 与工具封装
- TTS 服务与 CloudStudio IndexTTS 包装层
- 执行器客户端与探针脚本
- 配置模板与语音配置文件

常用依赖文件：

- `Python/requirements-web.txt`
- `Python/requirements-agent.txt`
- `Python/backend_config.example.json`
- `Python/backend.env.example`
- `Python/voice_profiles.json`

## 部署文档

当前仓库仍然保留云端部署与混合拓扑文档：

- [docs/tencent-light-deploy.md](docs/tencent-light-deploy.md)
- [docs/aliyun-ecs-indextts-deployment.md](docs/aliyun-ecs-indextts-deployment.md)
- [docs/cloudstudio-tts-hybrid-deploy.md](docs/cloudstudio-tts-hybrid-deploy.md)
- [docs/cloudstudio-nosleep.md](docs/cloudstudio-nosleep.md)

这些文档主要描述“后端部署子集”，用于服务器部署和 TTS 混合拓扑，不代表仓库只包含后端代码。

## 相关说明

- Unity 项目搭建说明见 [SetupGuide.md](SetupGuide.md)。
- 如果需要查看控制台职责说明，可参考 [ControlHost/README.md](ControlHost/README.md)。
- 如果需要更细的运行边界说明，可参考 [docs/runtime-architecture.md](docs/runtime-architecture.md)。
