from __future__ import annotations

import json
import re
import shutil
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple


ROLE_SKILL_ENTRY_FILE = "SKILL.md"
ROLE_SKILL_REGISTRY_FILE = "role_skills.json"
ROLE_SKILL_REFERENCE_FILES = (
    "references/identity.md",
    "references/voice.md",
    "references/scenario-modes.md",
    "references/knowledge-sources.md",
)


class RoleSkillError(Exception):
    """Raised when a role skill cannot be imported, parsed, or applied."""


def sanitize_role_skill_id(value: Any, fallback: str = "role-skill") -> str:
    normalized = re.sub(r"[^a-zA-Z0-9_-]+", "-", str(value or "").strip()).strip("-").lower()
    fallback_normalized = re.sub(r"[^a-zA-Z0-9_-]+", "-", str(fallback or "").strip()).strip("-").lower()
    return normalized or fallback_normalized or "role-skill"


def _utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _read_json(path: Path) -> Dict[str, Any]:
    if not path.exists():
        return {}
    try:
        payload = json.loads(path.read_text(encoding="utf-8"))
    except Exception:
        return {}
    return payload if isinstance(payload, dict) else {}


def _write_json(path: Path, payload: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")


def _normalize_existing_skill(raw_skill: Any) -> Optional[Dict[str, Any]]:
    if not isinstance(raw_skill, dict):
        return None
    skill_id = sanitize_role_skill_id(raw_skill.get("id"), "")
    if not skill_id:
        return None
    return {
        "id": skill_id,
        "name": str(raw_skill.get("name", skill_id) or skill_id).strip() or skill_id,
        "description": str(raw_skill.get("description", "") or "").strip(),
        "display_name": str(raw_skill.get("display_name", raw_skill.get("name", skill_id)) or skill_id).strip() or skill_id,
        "installed_path": str(raw_skill.get("installed_path", "") or "").strip(),
        "entry_file": str(raw_skill.get("entry_file", "") or "").strip(),
        "validation_status": str(raw_skill.get("validation_status", "unknown") or "unknown").strip(),
        "validation_message": str(raw_skill.get("validation_message", "") or "").strip(),
        "last_loaded_at": str(raw_skill.get("last_loaded_at", "") or "").strip(),
    }


def _load_raw_registry(registry_path: Path) -> Dict[str, Any]:
    payload = _read_json(registry_path)
    raw_skills = payload.get("skills") if isinstance(payload.get("skills"), list) else []
    skills: List[Dict[str, Any]] = []
    seen_ids = set()
    for raw_skill in raw_skills:
        skill = _normalize_existing_skill(raw_skill)
        if skill is None or skill["id"] in seen_ids:
            continue
        seen_ids.add(skill["id"])
        skills.append(skill)
    current_id = sanitize_role_skill_id(payload.get("current_role_skill_id"), "")
    if current_id and current_id not in seen_ids:
        current_id = ""
    return {"current_role_skill_id": current_id, "skills": skills}


def _parse_frontmatter(text: str) -> Tuple[Dict[str, str], str]:
    if not text.startswith("---"):
        return {}, text

    lines = text.splitlines()
    if not lines or lines[0].strip() != "---":
        return {}, text

    closing_index = -1
    for index in range(1, len(lines)):
        if lines[index].strip() == "---":
            closing_index = index
            break

    if closing_index < 0:
        return {}, text

    metadata: Dict[str, str] = {}
    for line in lines[1:closing_index]:
        if ":" not in line:
            continue
        key, value = line.split(":", 1)
        normalized_key = str(key or "").strip().lower()
        normalized_value = str(value or "").strip().strip("'\"")
        if normalized_key:
            metadata[normalized_key] = normalized_value

    body = "\n".join(lines[closing_index + 1 :]).strip()
    return metadata, body


def _resolve_skill_root(source_path: Any) -> Path:
    source = Path(str(source_path or "")).expanduser()
    if not source.exists():
        raise RoleSkillError(f"角色 skill 路径不存在: {source}")

    if source.is_file():
        if source.name.lower() != ROLE_SKILL_ENTRY_FILE.lower():
            raise RoleSkillError("请选择角色 skill 文件夹，或直接选择 SKILL.md。")
        return source.parent.resolve()

    return source.resolve()


def parse_role_skill(skill_root: Path) -> Dict[str, Any]:
    root = Path(skill_root).resolve()
    entry_file = root / ROLE_SKILL_ENTRY_FILE
    if not entry_file.exists():
        raise RoleSkillError(f"角色 skill 缺少 {ROLE_SKILL_ENTRY_FILE}: {root}")

    try:
        raw_text = entry_file.read_text(encoding="utf-8")
    except Exception as exception:
        raise RoleSkillError(f"无法读取角色 skill: {exception}") from exception

    metadata, body = _parse_frontmatter(raw_text)
    name = str(metadata.get("name", "") or "").strip()
    if not name:
        raise RoleSkillError("角色 skill 的 SKILL.md frontmatter 必须包含 name。")

    skill_id = sanitize_role_skill_id(name, root.name)
    description = str(metadata.get("description", "") or "").strip()
    display_name = name

    return {
        "id": skill_id,
        "name": name,
        "description": description,
        "display_name": display_name,
        "installed_path": str(root),
        "entry_file": str(entry_file),
        "validation_status": "valid",
        "validation_message": "",
        "last_loaded_at": _utc_now_iso(),
        "_body": body,
    }


def _public_skill_payload(skill: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "id": str(skill.get("id", "") or "").strip(),
        "name": str(skill.get("name", "") or "").strip(),
        "description": str(skill.get("description", "") or "").strip(),
        "display_name": str(skill.get("display_name", skill.get("name", "")) or "").strip(),
        "installed_path": str(skill.get("installed_path", "") or "").strip(),
        "entry_file": str(skill.get("entry_file", "") or "").strip(),
        "validation_status": str(skill.get("validation_status", "") or "").strip(),
        "validation_message": str(skill.get("validation_message", "") or "").strip(),
        "last_loaded_at": str(skill.get("last_loaded_at", "") or "").strip(),
    }


def _save_registry(registry_path: Path, state: Dict[str, Any]) -> Dict[str, Any]:
    normalized_state = {
        "current_role_skill_id": sanitize_role_skill_id(state.get("current_role_skill_id"), ""),
        "skills": [_public_skill_payload(skill) for skill in state.get("skills", []) if isinstance(skill, dict)],
    }
    valid_ids = {skill["id"] for skill in normalized_state["skills"] if skill.get("validation_status") == "valid"}
    if normalized_state["current_role_skill_id"] not in valid_ids:
        normalized_state["current_role_skill_id"] = next(iter(valid_ids), "")
    _write_json(registry_path, normalized_state)
    return normalized_state


def load_role_skill_registry(skills_root: Any, registry_path: Any) -> Dict[str, Any]:
    root = Path(skills_root)
    path = Path(registry_path)
    if root.exists() or not path.exists():
        return scan_installed_role_skills(root, path)
    return _load_raw_registry(path)


def scan_installed_role_skills(skills_root: Any, registry_path: Any) -> Dict[str, Any]:
    root = Path(skills_root)
    root.mkdir(parents=True, exist_ok=True)
    registry = _load_raw_registry(Path(registry_path))
    existing_by_id = {skill["id"]: skill for skill in registry.get("skills", [])}

    scanned: List[Dict[str, Any]] = []
    seen_ids = set()
    for candidate in sorted(root.iterdir(), key=lambda item: item.name.lower()):
        if not candidate.is_dir() or not (candidate / ROLE_SKILL_ENTRY_FILE).exists():
            continue
        try:
            skill = parse_role_skill(candidate)
        except RoleSkillError as exception:
            fallback_id = sanitize_role_skill_id(candidate.name, "invalid-skill")
            skill = {
                "id": fallback_id,
                "name": candidate.name,
                "description": "",
                "display_name": candidate.name,
                "installed_path": str(candidate.resolve()),
                "entry_file": str((candidate / ROLE_SKILL_ENTRY_FILE).resolve()),
                "validation_status": "invalid",
                "validation_message": str(exception),
                "last_loaded_at": _utc_now_iso(),
            }

        skill_id = skill["id"]
        if skill_id in seen_ids:
            continue
        seen_ids.add(skill_id)
        previous = existing_by_id.get(skill_id, {})
        if previous and not skill.get("last_loaded_at"):
            skill["last_loaded_at"] = previous.get("last_loaded_at", "")
        scanned.append(_public_skill_payload(skill))

    current_id = registry.get("current_role_skill_id", "")
    valid_ids = {skill["id"] for skill in scanned if skill.get("validation_status") == "valid"}
    if current_id not in valid_ids:
        current_id = next(iter(valid_ids), "")
    return _save_registry(Path(registry_path), {"current_role_skill_id": current_id, "skills": scanned})


def import_role_skill(
    source_path: Any,
    *,
    skills_root: Any,
    registry_path: Any,
    set_as_current: bool = False,
) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    source_root = _resolve_skill_root(source_path)
    parsed = parse_role_skill(source_root)
    root = Path(skills_root)
    root.mkdir(parents=True, exist_ok=True)
    registry = scan_installed_role_skills(root, registry_path)
    skill_id = parsed["id"]
    target_root = (root / skill_id).resolve()
    source_is_target = source_root == target_root

    if any(skill.get("id") == skill_id for skill in registry.get("skills", [])) and not source_is_target:
        raise RoleSkillError(f"角色 skill id 已存在: {skill_id}")

    if not source_is_target:
        if target_root.exists():
            raise RoleSkillError(f"目标角色 skill 文件夹已存在: {target_root}")
        ignore = shutil.ignore_patterns(".git", "__pycache__", "*.pyc", ".DS_Store")
        shutil.copytree(source_root, target_root, ignore=ignore)

    imported = parse_role_skill(target_root)
    existing = [skill for skill in registry.get("skills", []) if skill.get("id") != imported["id"]]
    current_id = imported["id"] if set_as_current or not registry.get("current_role_skill_id") else registry.get("current_role_skill_id", "")
    state = _save_registry(Path(registry_path), {"current_role_skill_id": current_id, "skills": existing + [_public_skill_payload(imported)]})
    return _public_skill_payload(imported), state


def find_role_skill(skill_id: Any, state: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    normalized_id = sanitize_role_skill_id(skill_id, "")
    for skill in state.get("skills", []):
        if str(skill.get("id", "") or "").strip() == normalized_id:
            return skill
    return None


def _read_reference(skill_root: Path, relative_path: str) -> str:
    reference_path = (skill_root / relative_path).resolve()
    try:
        reference_path.relative_to(skill_root.resolve())
    except ValueError:
        return ""
    if not reference_path.exists() or not reference_path.is_file():
        return ""
    try:
        return reference_path.read_text(encoding="utf-8").strip()
    except Exception:
        return ""


def build_role_skill_system_messages(skill_id: Any, state: Dict[str, Any]) -> List[str]:
    skill = find_role_skill(skill_id, state)
    if not skill or skill.get("validation_status") != "valid":
        return []

    skill_root = Path(str(skill.get("installed_path", "") or "")).resolve()
    if not skill_root.exists():
        return []

    try:
        parsed = parse_role_skill(skill_root)
    except RoleSkillError:
        return []

    messages: List[str] = []
    description = str(parsed.get("description", "") or "").strip()
    if description:
        messages.append(f"当前角色 Skill：{parsed['name']}。{description}")

    body = str(parsed.get("_body", "") or "").strip()
    if body:
        messages.append(
            "角色 Skill 主规则：\n"
            + body
            + "\n屏幕上的编程回答必须保持准确、完整、可执行；不要让角色语气进入代码块、命令或关键错误信息。"
        )

    for relative_path in ROLE_SKILL_REFERENCE_FILES:
        content = _read_reference(skill_root, relative_path)
        if content:
            messages.append(f"角色 Skill 参考文件 {relative_path}：\n{content}")

    return messages
