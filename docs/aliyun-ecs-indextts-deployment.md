# 阿里云 ECS + 百炼 + CloudStudio IndexTTS 混合部署指南

这份文档对应当前仓库已经实现的云端方案：

- Python 主后端部署在阿里云 ECS
- IndexTTS 服务继续部署在 CloudStudio
- 聊天与语音识别走阿里云百炼
- `/tts` 从主后端转发到 CloudStudio 上的 IndexTTS 服务
- Windows 电脑运行 `Python/desktop_executor.py`，负责真实桌面执行
- Unity、后续 iPhone/iPad、后续 macOS 客户端统一连接 ECS

## 1. 购买清单

### 阿里云必买

1. `ECS` 1 台
   - 地域：`华东2（上海）`
   - 镜像：`Alibaba Cloud Linux 3`
   - 规格：`2 vCPU / 4 GiB`
   - 系统盘：`ESSD Entry 80 GiB`
   - 公网带宽：`5 Mbps` 起步，预算允许直接 `10 Mbps`
   - 购买方式：`包年包月 1 年`

2. `阿里云百炼 Model Studio`
   - 创建 `API Key`
   - 模型建议：
   - 普通聊天：`qwen-flash`
   - 复杂问答 / Agent：`qwen-plus`
   - 语音识别：`qwen3-asr-flash`

3. `自动快照`
   - ECS 开 `每日快照`
   - 保留 `7 天`

### 现在先不用买

- GPU ECS
- RDS
- ACK / Kubernetes
- Redis
- OSS
- CDN
- SLB

### IndexTTS

- 在 CloudStudio 上部署并运行开源版 IndexTTS
- 用仓库里的 `nosleep` 保持服务长期在线
- 用 `Python/cloudstudio_indextts_api.py` 给开源版 IndexTTS 包一层 `/tts` JSON API
- 主后端只连这个 CloudStudio API，不直接连 WebUI

## 2. 服务器初始化

登录 ECS 后执行：

```bash
sudo dnf update -y
sudo dnf install -y python3 python3-pip git nginx
python3 --version
```

建议创建独立目录：

```bash
sudo mkdir -p /opt/desktop-ai
sudo chown $USER:$USER /opt/desktop-ai
cd /opt/desktop-ai
git clone <your-repo-url> app
cd app
python3 -m venv .venv
source .venv/bin/activate
pip install aiohttp
pip install -r Python/requirements-agent.txt
```

如果不用 Agent，可只装 `aiohttp` 和你运行时缺少的基础依赖。

## 3. 安全组

阿里云安全组只放行：

- `22`：仅你的固定公网 IP
- `80`：放行
- `443`：放行

不要直接对公网放行：

- `9876`
- 任何调试端口

## 4. 后端环境变量

在 ECS 上创建 `/opt/desktop-ai/app/Python/backend.env`：

```bash
DESKTOP_AI_HOST=0.0.0.0
DESKTOP_AI_PORT=9876
DESKTOP_AI_DASHSCOPE_API_KEY=YOUR_DASHSCOPE_API_KEY
DESKTOP_AI_DEFAULT_CHAT_PROFILE=qwen-flash
DESKTOP_AI_DEFAULT_AGENT_CHAT_PROFILE=qwen-plus
DESKTOP_AI_EXECUTOR_ENABLED=true
DESKTOP_AI_EXECUTOR_DEFAULT_DEVICE_ID=desktop-main
DESKTOP_AI_EXECUTOR_REGISTRATION_TOKEN=CHANGE_ME_EXECUTOR_REGISTRATION_TOKEN
DESKTOP_AI_EXECUTOR_CLIENT_TOKEN=CHANGE_ME_EXECUTOR_CLIENT_TOKEN
DESKTOP_AI_TTS_PROVIDER=indextts
DESKTOP_AI_TTS_VOICE=aili-main
DESKTOP_AI_INDEXTTS_API_URL=https://YOUR-CLOUDSTUDIO-TTS-ENDPOINT/tts
DESKTOP_AI_INDEXTTS_API_KEY=YOUR_CLOUDSTUDIO_TTS_API_KEY
DESKTOP_AI_INDEXTTS_AUTH_SCHEME=bearer
DESKTOP_AI_VOICE_PROFILES_PATH=voice_profiles.json
```

注意：

- 不要把真实密钥再写回 `Python/backend_config.json`
- 当前仓库里的 `Python/backend_config.json` 已改成占位模板，真实值应全部走环境变量

## 5. 配置音色

编辑 `Python/voice_profiles.json` 对应的服务器副本：

```json
{
  "aili-main": {
    "name": "爱丽 Main",
    "output_format": "wav",
    "speed": 1.0,
    "emotion": "gentle",
    "extra_body": {
      "spk_audio_prompt": "/workspace/index-tts/examples/voice_01.wav",
      "emo_alpha": 0.65,
      "stream": false
    }
  }
}
```

这里的 `spk_audio_prompt` 是 CloudStudio 上的本地音色参考音频，主后端只负责把这个路径转发给 CloudStudio 的 API。

## 6. systemd 启动

创建 `/etc/systemd/system/desktop-ai-backend.service`：

```ini
[Unit]
Description=Desktop AI Backend
After=network.target

[Service]
Type=simple
User=YOUR_LINUX_USER
WorkingDirectory=/opt/desktop-ai/app/Python
EnvironmentFile=/opt/desktop-ai/app/Python/backend.env
ExecStart=/opt/desktop-ai/app/.venv/bin/python backend_server.py
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
```

启动：

```bash
sudo systemctl daemon-reload
sudo systemctl enable desktop-ai-backend
sudo systemctl start desktop-ai-backend
sudo systemctl status desktop-ai-backend
```

## 7. Nginx 反向代理

创建 `/etc/nginx/conf.d/desktop-ai.conf`：

```nginx
server {
    listen 80;
    server_name _;

    client_max_body_size 25m;

    location / {
        proxy_pass http://127.0.0.1:9876;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

生效：

```bash
sudo nginx -t
sudo systemctl enable nginx
sudo systemctl restart nginx
```

## 8. Windows 执行器

把仓库同步到你的 Windows 主机后：

1. 复制 `Python/executor_client.example.json` 为 `Python/executor_client.json`
2. 填入：
   - `server_url`
   - `device_id`
   - `device_token`
   - `registration_token`
3. 启动：

```powershell
cd C:\Users\asus\DesktopAIAssistant\Python
python desktop_executor.py
```

建议后续用“任务计划程序”做成开机自启，而不是普通 Windows Service。因为它需要真正操作当前登录用户的桌面。

## 9. Unity 客户端

当前仓库里的 `settings.json` 已改成远程模式模板，你需要把：

- `backend.url`
- `backend.clientToken`

改成你自己的主后端地址和客户端令牌。Unity 不需要直接连接 CloudStudio。

## 10. 验证步骤

### 服务器

```bash
curl http://127.0.0.1/health
curl http://127.0.0.1/runtime/capabilities
```

确认：

- `chat_configured=true`
- `tts_provider=indextts`
- `executor_enabled=true`

### 执行器注册

执行器启动后，再看：

```bash
curl -H "X-Executor-Client-Token: CHANGE_ME_EXECUTOR_CLIENT_TOKEN" \
  http://127.0.0.1/executor/devices
```

确认能看到 `desktop-main`。

### TTS

```bash
curl -X POST http://127.0.0.1/tts \
  -H "Content-Type: application/json" \
  -d "{\"text\":\"你好，我是爱莉希雅\",\"voice\":\"aili-main\"}"
```

确认返回 `audio_base64`。

### 混合部署探针

```bash
python3 Python/probe_remote_runtime.py --base-url http://127.0.0.1:9876
```

如果你手里有一段测试录音，再补一轮：

```bash
python3 Python/probe_remote_runtime.py \
  --base-url http://127.0.0.1:9876 \
  --audio-file /path/to/sample.wav
```

### 远程执行

```bash
curl -X POST http://127.0.0.1/open \
  -H "Content-Type: application/json" \
  -H "X-Executor-Client-Token: CHANGE_ME_EXECUTOR_CLIENT_TOKEN" \
  -d "{\"app\":\"notepad\",\"deviceId\":\"desktop-main\"}"
```

确认你的 Windows 主机真正打开记事本。

## 11. 现阶段已实现的关键文件

- `Python/backend_server.py`
- `Python/tts_service.py`
- `Python/runtime_store.py`
- `Python/runtime_context.py`
- `Python/desktop_executor.py`
- `Python/voice_profiles.json`

## 12. 上线前必做

- 旋转所有旧的 API Key
- 把 `CHANGE_ME_*` 全部替换成真实随机值
- 给 Nginx 配 HTTPS
- 正式长期对中国内地公网使用时，补域名和备案
