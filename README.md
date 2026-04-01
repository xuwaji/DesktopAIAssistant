# DesktopAIAssistant Server Deploy Repo

This repository is a minimal deployment repository for the cloud Python runtime.
It is not the full Unity project.

## What is included

- FastAPI backend entrypoint
- Runtime orchestration and SQLite storage modules
- Agent integration modules
- IndexTTS integration module
- Example environment and config templates
- Tencent Cloud Lighthouse deployment guide

## What is intentionally excluded

- Unity project files
- Windows desktop executor client
- Mobile planning documents
- Local logs, caches, generated files, and secret config files

## Repository layout

```text
DesktopAIAssistant/
  README.md
  docs/
    tencent-light-deploy.md
  Python/
    agent_confirmations.py
    agent_runtime.py
    agent_tools.py
    backend.env.example
    backend_config.example.json
    backend_server.py
    requirements-agent.txt
    requirements-web.txt
    runtime_context.py
    runtime_store.py
    tts_service.py
    voice_profiles.json
```

## Deployment target

- Tencent Cloud Lighthouse
- Ubuntu 22.04 LTS
- Qwen / DashScope for chat and STT
- IndexTTS for TTS

## Quick start

```bash
git clone https://github.com/xuwaji/DesktopAIAssistant.git
cd DesktopAIAssistant
python3 -m venv .venv
source .venv/bin/activate
pip install -r Python/requirements-web.txt
pip install -r Python/requirements-agent.txt
```

See [docs/tencent-light-deploy.md](docs/tencent-light-deploy.md) for the full server setup flow.
