# Tencent Cloud Lighthouse Deployment

This repository contains only the Python runtime files required to deploy the
cloud backend.

## Included components

- `Python/backend_server.py`
- `Python/runtime_context.py`
- `Python/runtime_store.py`
- `Python/tts_service.py`
- `Python/agent_confirmations.py`
- `Python/agent_runtime.py`
- `Python/agent_tools.py`
- `Python/backend.env.example`
- `Python/backend_config.example.json`
- `Python/voice_profiles.json`

The Unity project, Windows executor client, local config files, logs, and test
files are intentionally excluded from this deployment repository.

## Target environment

- Tencent Cloud Lighthouse
- 2 vCPU / 4 GiB
- Ubuntu 22.04 LTS

## Server setup

```bash
sudo apt update
sudo apt upgrade -y
sudo apt install -y python3 python3-venv python3-pip git nginx
```

```bash
sudo mkdir -p /opt/desktop-ai
sudo chown $USER:$USER /opt/desktop-ai
cd /opt/desktop-ai
git clone https://github.com/xuwaji/DesktopAIAssistant.git app
cd app
python3 -m venv .venv
source .venv/bin/activate
pip install -r Python/requirements-web.txt
pip install -r Python/requirements-agent.txt
```

## Runtime configuration

Create `Python/backend.env` on the server and fill in the real values:

```bash
cp Python/backend.env.example Python/backend.env
```

At minimum, set:

- `DESKTOP_AI_DASHSCOPE_API_KEY`
- `DESKTOP_AI_TTS_VOICE=aili-main`
- `DESKTOP_AI_INDEXTTS_API_URL`
- `DESKTOP_AI_INDEXTTS_API_KEY`
- `DESKTOP_AI_EXECUTOR_REGISTRATION_TOKEN`
- `DESKTOP_AI_EXECUTOR_CLIENT_TOKEN`

If you are using the mixed deployment topology, set `DESKTOP_AI_INDEXTTS_API_URL`
to the CloudStudio-hosted wrapper endpoint such as
`https://YOUR-CLOUDSTUDIO-TTS-ENDPOINT/tts` instead of a local service on the
backend server.

Do not commit `Python/backend.env` or `Python/backend_config.json`.

## Start the backend

```bash
cd /opt/desktop-ai/app
source .venv/bin/activate
cd Python
set -a
source backend.env
set +a
python backend_server.py
```

The backend listens on `127.0.0.1:9876` by default and should be exposed
through Nginx instead of opening port `9876` to the public internet.

## Mixed deployment with CloudStudio TTS

Recommended topology for the current project:

- Main backend on Lighthouse
- Qwen / DashScope chat and STT on the backend
- IndexTTS service kept on CloudStudio
- Unity connected only to the Lighthouse backend URL

After filling `backend.env`, also update `Python/voice_profiles.json` on the
server so `aili-main` points at the CloudStudio-side prompt audio, for example:

```json
{
  "aili-main": {
    "name": "Aili Main",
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

## Nginx reverse proxy

Create `/etc/nginx/sites-available/desktop-ai`:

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

Then enable it:

```bash
sudo ln -sf /etc/nginx/sites-available/desktop-ai /etc/nginx/sites-enabled/desktop-ai
sudo nginx -t
sudo systemctl restart nginx
```

## Health check

```bash
curl http://127.0.0.1:9876/health
```

After Nginx is enabled:

```bash
curl http://YOUR_SERVER_PUBLIC_IP/health
```

## Suggested verification order

1. `curl http://127.0.0.1:9876/health`
2. `curl http://127.0.0.1:9876/runtime/capabilities`
3. `python3 Python/probe_remote_runtime.py --base-url http://127.0.0.1:9876`
4. If needed, run one-shot validation with a prerecorded WAV file:

```bash
python3 Python/probe_remote_runtime.py \
  --base-url http://127.0.0.1:9876 \
  --audio-file /path/to/sample.wav
```
