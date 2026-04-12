#!/usr/bin/env bash
set -euo pipefail

HOST="${1:-101.35.20.156}"
USER_NAME="${2:-ubuntu}"
REMOTE_ROOT="${REMOTE_ROOT:-/opt/desktop-ai/app}"
SERVICE_NAME="${SERVICE_NAME:-desktop-ai-backend}"
SKIP_RESTART="${SKIP_RESTART:-0}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

FILES=(
  "Python/backend_server.py"
  "Python/tts_service.py"
  "Python/autodl_gptsovits_api.py"
  "Python/runtime_context.py"
  "Python/runtime_store.py"
  "Python/role_skills.py"
  "Python/voice_profiles.json"
  "Python/character_profiles.json"
  "Python/task_profiles.json"
  "Python/bundles.json"
)

DIRECTORIES=(
  "codex-skills/elysia-skill"
)

echo "Uploading backend files to ${USER_NAME}@${HOST} ..."
ssh "${USER_NAME}@${HOST}" "mkdir -p '${REMOTE_ROOT}/Python' '${REMOTE_ROOT}/codex-skills'"
for relative_path in "${FILES[@]}"; do
  local_path="${SCRIPT_DIR}/${relative_path}"
  if [[ ! -f "${local_path}" ]]; then
    echo "Missing local file: ${relative_path}" >&2
    exit 1
  fi

  echo "  -> ${relative_path}"
  scp "${local_path}" "${USER_NAME}@${HOST}:${REMOTE_ROOT}/${relative_path}"
done

for relative_path in "${DIRECTORIES[@]}"; do
  local_path="${SCRIPT_DIR}/${relative_path}"
  if [[ ! -d "${local_path}" ]]; then
    echo "Missing local directory: ${relative_path}" >&2
    exit 1
  fi

  parent_path="$(dirname "${relative_path}")"
  echo "  -> ${relative_path}/"
  scp -r "${local_path}" "${USER_NAME}@${HOST}:${REMOTE_ROOT}/${parent_path}/"
done

if [[ "${SKIP_RESTART}" == "1" ]]; then
  restart_command="echo 'Skip service restart by request.'"
else
  restart_command="sudo systemctl restart ${SERVICE_NAME}"
fi

read -r -d '' REMOTE_COMMAND <<EOF || true
set -e
cd ${REMOTE_ROOT}
source .venv/bin/activate
python3 -m py_compile Python/backend_server.py Python/tts_service.py Python/autodl_gptsovits_api.py Python/runtime_context.py Python/runtime_store.py Python/role_skills.py
${restart_command}
sleep 2
curl -fsS http://127.0.0.1:9876/health
curl -fsS http://127.0.0.1:9876/runtime/capabilities
curl -fsS http://127.0.0.1:9876/character/profiles
curl -fsS http://127.0.0.1:9876/role/skills
curl -fsS http://127.0.0.1:9876/task/profiles
curl -fsS http://127.0.0.1:9876/bundles
EOF

echo "Running remote validation on ${HOST} ..."
ssh -t "${USER_NAME}@${HOST}" "bash -lc '${REMOTE_COMMAND}'"

echo
echo "Backend update finished."
echo "If /tts still fails, check the AutoDL GPT-SoVITS API and gptsovits settings."
