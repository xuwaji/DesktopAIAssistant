# DesktopAIAssistant Server Deploy Repo

This repository is a minimal deployment repository for the cloud Python runtime.
It is not the full Unity project.

## What is included

- FastAPI backend entrypoint
- Runtime orchestration and SQLite storage modules
- Agent integration modules
- IndexTTS integration module
- CloudStudio IndexTTS API wrapper
- Example environment and config templates
- Tencent Cloud Lighthouse deployment guide
- CloudStudio TTS hybrid deployment guide
- CloudStudio `nosleep` keep-awake helper

## What is intentionally excluded

- Unity project files
- Windows desktop executor client
- Mobile planning documents
- Local logs, caches, generated files, and secret config files

## Repository layout

```text
DesktopAIAssistant/
  README.md
  nosleep
  docs/
    cloudstudio-tts-hybrid-deploy.md
    cloudstudio-nosleep.md
    tencent-light-deploy.md
  Python/
    agent_confirmations.py
    agent_runtime.py
    agent_tools.py
    backend.env.example
    backend_config.example.json
    backend_server.py
    cloudstudio_indextts_api.py
    probe_remote_runtime.py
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
- CloudStudio-hosted IndexTTS for TTS

## Quick start

```bash
git clone https://github.com/xuwaji/DesktopAIAssistant.git
cd DesktopAIAssistant
python3 -m venv .venv
source .venv/bin/activate
pip install -r Python/requirements-web.txt
pip install -r Python/requirements-agent.txt
```

## Recommended mixed deployment

- Run the main FastAPI backend on a public cloud server.
- Keep the IndexTTS service on CloudStudio and expose it through `Python/cloudstudio_indextts_api.py`.
- Set `DESKTOP_AI_INDEXTTS_API_URL` to the CloudStudio wrapper endpoint, for example `https://YOUR-CLOUDSTUDIO-ENDPOINT/tts`.
- Point the Unity client only at the main backend URL; do not connect Unity directly to CloudStudio.

See [docs/tencent-light-deploy.md](docs/tencent-light-deploy.md) for the full server setup flow.

For the mixed CloudStudio TTS topology, see [docs/cloudstudio-tts-hybrid-deploy.md](docs/cloudstudio-tts-hybrid-deploy.md).

For CloudStudio long-running tasks, see [docs/cloudstudio-nosleep.md](docs/cloudstudio-nosleep.md).
