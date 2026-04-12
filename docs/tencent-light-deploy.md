# Tencent Cloud Lighthouse Deployment

This repository contains only the Python runtime files required to deploy the
cloud backend.

## Included components

- `Python/backend_server.py`
- `Python/tts_service.py`
- `Python/autodl_gptsovits_api.py`
- `Python/runtime_context.py`
- `Python/runtime_store.py`
- `Python/voice_profiles.json`
- `Python/character_profiles.json`
- `Python/task_profiles.json`
- `Python/bundles.json`
- `Python/tts_service.py`
- `Python/agent_confirmations.py`
- `Python/agent_runtime.py`
- `Python/agent_tools.py`
- `Python/backend.env.example`
- `Python/backend_config.example.json`

The Unity project, Windows executor client, local config files, logs, and test
files are intentionally excluded from this deployment repository.

## Current public endpoint check

For the current Tencent Cloud server shown in this project discussion:

- Public IP: `101.35.20.156`
- Confirmed public backend entry: `http://101.35.20.156`
- `GET /health` works on port `80`
- `GET /panel/bootstrap` works on port `80`
- `GET /character/profiles`, `GET /task/profiles`, `GET /bundles` currently return `404`

That means the server is reachable, but it is still running the older backend
build and has not picked up the new ControlHost v6 profile routes yet.

Also note:

- `POST /tts` depends on the AutoDL GPT-SoVITS API staying online.
- If `/runtime/capabilities` reports an unexpected TTS provider, restart the backend after updating `Python/backend_config.json`.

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
- `DESKTOP_AI_TTS_PROVIDER=gptsovits`
- `DESKTOP_AI_GPTSOVITS_API_KEY`
- `DESKTOP_AI_EXECUTOR_REGISTRATION_TOKEN`
- `DESKTOP_AI_EXECUTOR_CLIENT_TOKEN`

If you are using the mixed deployment topology, set `Python/voice_profiles.json`
so `aili-main.api_url` points at the AutoDL GPT-SoVITS endpoint, for example
`https://YOUR-AUTODL-6008-ENDPOINT/tts`.

Do not commit `Python/backend.env` or `Python/backend_config.json`.

If you are upgrading an existing live server, also copy these files:

- `Python/character_profiles.json`
- `Python/task_profiles.json`
- `Python/bundles.json`

These power the new `人物 / 任务 / 一键配套` split used by the upgraded
ControlHost.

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

## Mixed Deployment With AutoDL GPT-SoVITS

Recommended topology for the current project:

- Main backend on Lighthouse
- Qwen / DashScope chat and STT on the backend
- GPT-SoVITS service kept on AutoDL
- Unity connected only to the Lighthouse backend URL

After filling `backend.env`, also update `Python/voice_profiles.json` on the
server so `aili-main` points at the AutoDL `/tts` API, for example:

```json
{
  "aili-main": {
    "name": "爱莉希雅",
    "api_url": "https://YOUR-AUTODL-6008-ENDPOINT/tts",
    "output_format": "wav",
    "text_lang": "zh",
    "prompt_lang": "zh",
    "speed": 1.0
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

## Upgrade an existing live server

If the machine is already serving the old API and you only want to push the new
ControlHost v6 backend changes, use the local helper script in this repository.
Run it on your own computer in the repo root, not inside the Tencent Cloud
server shell.

```powershell
.\deploy_tencent_backend_update.ps1 -Host 101.35.20.156 -User ubuntu
```

If you prefer Bash, Git Bash, WSL, or a Linux local terminal:

```bash
./deploy_tencent_backend_update.sh 101.35.20.156 ubuntu
```

The script uploads:

- `Python/backend_server.py`
- `Python/tts_service.py`
- `Python/autodl_gptsovits_api.py`
- `Python/runtime_context.py`
- `Python/runtime_store.py`
- `Python/voice_profiles.json`
- `Python/character_profiles.json`
- `Python/task_profiles.json`
- `Python/bundles.json`

Then it runs:

- `python3 -m py_compile ...`
- `sudo systemctl restart desktop-ai-backend`
- `curl http://127.0.0.1:9876/health`
- `curl http://127.0.0.1:9876/runtime/capabilities`
- `curl http://127.0.0.1:9876/character/profiles`
- `curl http://127.0.0.1:9876/task/profiles`
- `curl http://127.0.0.1:9876/bundles`

If your service name or Linux username is different, override `-ServiceName`
or `-User`.

If you only want to upload files and validate Python syntax without restarting
the service:

```powershell
.\deploy_tencent_backend_update.ps1 -Host 101.35.20.156 -User ubuntu -SkipRestart
```

Or in Bash:

```bash
SKIP_RESTART=1 ./deploy_tencent_backend_update.sh 101.35.20.156 ubuntu
```

If you are already logged into the server and only want to restart and verify
the backend after files are in place, run these commands on the server:

```bash
cd /opt/desktop-ai/app
source .venv/bin/activate
python3 -m py_compile Python/backend_server.py Python/tts_service.py Python/autodl_gptsovits_api.py Python/runtime_context.py Python/runtime_store.py
sudo systemctl restart desktop-ai-backend
sleep 2
curl -fsS http://127.0.0.1:9876/health
curl -fsS http://127.0.0.1:9876/runtime/capabilities
curl -fsS http://127.0.0.1:9876/character/profiles
curl -fsS http://127.0.0.1:9876/task/profiles
curl -fsS http://127.0.0.1:9876/bundles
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
