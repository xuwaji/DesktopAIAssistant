# DesktopAIAssistant Control Host

这个目录承载独立的 WPF 原生中间层。

职责：

- 完整历史与消息详情
- 模式切换与当前会话控制
- Agent / 任务入口
- 模型配置管理
- Unity 人物预设换皮

建议构建输出：

- `ControlHost\\bin\\Debug\\net8.0-windows\\DesktopAIAssistant.ControlHost.exe`
- 或发布到 `ControlHost\\DesktopAIAssistant.ControlHost.exe`

当前机器缺少 `.NET SDK`，所以这次已把工程骨架落到仓库，但未在本机完成 WPF 编译。

## 连接远端 Runtime

`ControlHost` 不再强制绑定本机 `127.0.0.1`，现在支持三种连接来源，优先级从高到低如下：

- 启动参数：`--base-url https://your-backend.example.com`
- 环境变量：`DESKTOP_AI_CONTROLHOST_BASE_URL`
- 本地配置文件：`ControlHost/runtime_client.json`

可选认证也支持一起传入：

- 启动参数：`--auth-token ... --auth-header Authorization --auth-scheme Bearer`
- 环境变量：`DESKTOP_AI_CONTROLHOST_AUTH_TOKEN`
- 配置文件字段：`auth_token`、`auth_header`、`auth_scheme`

建议做法：

- 把真实服务器地址写进本地 `ControlHost/runtime_client.json`
- 以 [runtime_client.example.json](/C:/Users/asus/DesktopAIAssistant/ControlHost/runtime_client.example.json) 为模板复制
- `runtime_client.json` 已加入忽略列表，不会进入版本控制
