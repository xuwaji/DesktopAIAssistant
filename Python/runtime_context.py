from __future__ import annotations

import logging
from pathlib import Path
from typing import Any, Dict, List, Optional

from runtime_store import (
    ConversationHistoryMessage,
    ConversationSessionSummary,
    ExecutorDevice,
    ExecutorTask,
    RuntimeStore,
    WakeWordLexiconEntry,
    utc_now_iso,
)
from tts_service import build_tts_service

DEFAULT_WAKEWORD_SCOPE = "global"
CONTROL_PANEL_SCOPE = "control_panel"
CONTROL_PANEL_STATE_KEY = "state"
DEFAULT_WAKEWORD_LEXICON: List[Dict[str, Any]] = [
    {"phrase": "爱莉", "kind": "canonical", "enabled": True, "source": "seed", "priority": 100},
    {"phrase": "爱丽", "kind": "canonical", "enabled": True, "source": "seed", "priority": 95},
    {"phrase": "爱莉希雅", "kind": "canonical", "enabled": True, "source": "seed", "priority": 90},
    {"phrase": "爱丽希雅", "kind": "canonical", "enabled": True, "source": "seed", "priority": 85},
    {"phrase": "爱莉在吗", "kind": "guide", "enabled": True, "source": "seed", "priority": 70},
    {"phrase": "爱丽在吗", "kind": "guide", "enabled": True, "source": "seed", "priority": 68},
    {"phrase": "喂爱莉在吗", "kind": "guide", "enabled": True, "source": "seed", "priority": 60},
    {"phrase": "喂爱丽在吗", "kind": "guide", "enabled": True, "source": "seed", "priority": 58},
    {"phrase": "艾丽", "kind": "blocked", "enabled": True, "source": "seed", "priority": 90},
]


class DesktopRuntimeContext:
    def __init__(self, root_dir: Path, config: Dict[str, Any]) -> None:
        self.root_dir = Path(root_dir)
        self.config = dict(config)
        self.store = RuntimeStore(self._resolve_runtime_db_path(self.config))
        self.wakeword_scope = DEFAULT_WAKEWORD_SCOPE
        self.wakeword_lexicon_snapshot = self._build_wakeword_lexicon_snapshot([], scope=self.wakeword_scope, loaded=False)
        self.tts_service = build_tts_service(root_dir=self.root_dir, config=self.config)
        self.store.initialize()
        self.ensure_default_wakeword_lexicon(self.wakeword_scope)
        self.load_wakeword_lexicon(self.wakeword_scope)

    def capabilities_snapshot(self) -> Dict[str, Any]:
        executor_devices = self.list_executor_devices(limit=10)
        return {
            "layers": {
                "unity": "character rendering, animation, lip sync, speech bubble, desktop interaction",
                "python_runtime": "session orchestration, STT, Chat, Agent, TTS, task routing, executor bridge",
                "sqlite": "sessions, messages, tasks, memory, device bindings, wakeword lexicon, executor queue",
            },
            "transport": {
                "http": {"enabled": True, "role": "request-response"},
                "websocket": {"enabled": True, "status": "active", "role": "panel/avatar realtime events"},
            },
            "storage": self.store.status().to_dict(),
            "wakeword_lexicon": {
                "scope": self.wakeword_lexicon_snapshot["scope"],
                "loaded": self.wakeword_lexicon_snapshot["loaded"],
                "loaded_at": self.wakeword_lexicon_snapshot["loaded_at"],
                "counts": self.wakeword_lexicon_snapshot["counts"],
            },
            "tts": self.tts_service.capabilities(),
            "executor": {
                "enabled": bool(self.config.get("executor_enabled", False)),
                "default_device_id": str(self.config.get("executor_default_device_id", "") or "").strip(),
                "registered_devices": executor_devices,
                "pending_count": self.count_executor_tasks(status="pending"),
                "claimed_count": self.count_executor_tasks(status="claimed"),
            },
            "performance_profile": {
                "mode": "desktop_local_first",
                "target": "favor local GPU/CPU utilization and reusable runtime services on capable PCs",
            },
        }

    def ensure_store_ready(self) -> Dict[str, Any]:
        return self.store.initialize().to_dict()

    def record_chat_turn(
        self,
        thread_id: str,
        user_message: str,
        assistant_message: str,
        user_id: Optional[str] = None,
        model_id: Optional[str] = None,
        source: str = "chat",
        metadata: Optional[Dict[str, Any]] = None,
    ) -> None:
        try:
            self.store.record_chat_turn(
                thread_id=thread_id,
                user_message=user_message,
                assistant_message=assistant_message,
                user_id=user_id,
                model_id=model_id,
                source=source,
                metadata=metadata,
            )
        except Exception:
            logging.exception("[Runtime] Failed to persist chat turn for thread %s", thread_id)

    def list_conversation_sessions(self, limit: int = 30, offset: int = 0) -> List[Dict[str, Any]]:
        try:
            summaries = self.store.list_conversation_sessions(limit=limit, offset=offset)
            return [summary.to_dict() if isinstance(summary, ConversationSessionSummary) else dict(summary) for summary in summaries]
        except Exception:
            logging.exception("[Runtime] Failed to load conversation sessions")
            return []

    def get_conversation_session(self, thread_id: str) -> Optional[Dict[str, Any]]:
        try:
            summary = self.store.get_session_summary(thread_id=thread_id)
            if summary is None:
                return None
            return summary.to_dict() if isinstance(summary, ConversationSessionSummary) else dict(summary)
        except Exception:
            logging.exception("[Runtime] Failed to load conversation session %s", thread_id)
            return None

    def list_conversation_messages(self, thread_id: str, limit: int = 0) -> List[Dict[str, Any]]:
        try:
            messages = self.store.list_conversation_messages(thread_id=thread_id, limit=limit)
            return [message.to_dict() if isinstance(message, ConversationHistoryMessage) else dict(message) for message in messages]
        except Exception:
            logging.exception("[Runtime] Failed to load conversation messages for thread %s", thread_id)
            return []

    def count_conversation_sessions(self) -> int:
        try:
            return self.store.count_conversation_sessions()
        except Exception:
            logging.exception("[Runtime] Failed to count conversation sessions")
            return 0

    def count_thread_messages(self, thread_id: str) -> int:
        try:
            return self.store.count_thread_messages(thread_id=thread_id)
        except Exception:
            logging.exception("[Runtime] Failed to count messages for thread %s", thread_id)
            return 0

    def get_control_panel_state(self) -> Dict[str, Any]:
        default_state = {
            "current_thread_id": "",
            "current_mode": "chat",
            "current_avatar_preset_id": "",
            "current_character_profile_id": "",
            "current_role_skill_id": "",
            "current_task_profile_id": "",
            "current_bundle_id": "",
            "current_voice_profile_id": "",
            "active_panel": "conversation",
            "selected_settings_section": "",
            "expanded_task_id": "",
        }
        try:
            stored = self.store.get_memory_entry(CONTROL_PANEL_SCOPE, CONTROL_PANEL_STATE_KEY)
            if stored:
                default_state.update({key: value for key, value in stored.items() if value is not None})
            return default_state
        except Exception:
            logging.exception("[Runtime] Failed to load control panel state")
            return default_state

    def update_control_panel_state(self, updates: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
        next_state = self.get_control_panel_state()
        next_state.update({key: value for key, value in (updates or {}).items() if value is not None})
        try:
            return self.store.put_memory_entry(CONTROL_PANEL_SCOPE, CONTROL_PANEL_STATE_KEY, next_state)
        except Exception:
            logging.exception("[Runtime] Failed to persist control panel state")
            return next_state

    def update_session_metadata(
        self,
        thread_id: str,
        metadata: Optional[Dict[str, Any]],
        replace: bool = False,
    ) -> Dict[str, Any]:
        try:
            return self.store.update_session_metadata(thread_id=thread_id, metadata=metadata, replace=replace)
        except Exception:
            logging.exception("[Runtime] Failed to update metadata for thread %s", thread_id)
            return {}

    def mark_current_session(
        self,
        thread_id: str,
        mode: Optional[str] = None,
        avatar_preset_id: Optional[str] = None,
        display_title: Optional[str] = None,
        character_profile_id: Optional[str] = None,
        task_profile_id: Optional[str] = None,
        bundle_id: Optional[str] = None,
        voice_profile_id: Optional[str] = None,
        session_model_overrides: Optional[Dict[str, Any]] = None,
    ) -> Optional[Dict[str, Any]]:
        normalized_thread_id = str(thread_id or "").strip()
        if not normalized_thread_id:
            return None

        try:
            self.store.clear_current_session_flags()
            metadata_updates: Dict[str, Any] = {"is_current": True}
            if mode is not None:
                metadata_updates["mode"] = str(mode or "chat").strip().lower() or "chat"
            if avatar_preset_id is not None:
                metadata_updates["avatar_preset_id"] = str(avatar_preset_id or "").strip()
            if display_title is not None:
                metadata_updates["display_title"] = str(display_title or "").strip()
            if character_profile_id is not None:
                metadata_updates["character_profile_id"] = str(character_profile_id or "").strip()
            if task_profile_id is not None:
                metadata_updates["task_profile_id"] = str(task_profile_id or "").strip()
            if bundle_id is not None:
                metadata_updates["bundle_id"] = str(bundle_id or "").strip()
            if voice_profile_id is not None:
                metadata_updates["voice_profile_id"] = str(voice_profile_id or "").strip()
            if session_model_overrides is not None:
                metadata_updates["session_model_overrides"] = {
                    str(key or "").strip(): str(value or "").strip()
                    for key, value in dict(session_model_overrides).items()
                    if str(key or "").strip()
                }

            self.store.ensure_session(normalized_thread_id, metadata=metadata_updates)
            self.store.update_session_metadata(normalized_thread_id, metadata_updates)

            state_updates = {"current_thread_id": normalized_thread_id}
            if mode is not None:
                state_updates["current_mode"] = metadata_updates["mode"]
            if avatar_preset_id is not None:
                state_updates["current_avatar_preset_id"] = metadata_updates["avatar_preset_id"]
            if character_profile_id is not None:
                state_updates["current_character_profile_id"] = metadata_updates["character_profile_id"]
            if task_profile_id is not None:
                state_updates["current_task_profile_id"] = metadata_updates["task_profile_id"]
            if bundle_id is not None:
                state_updates["current_bundle_id"] = metadata_updates["bundle_id"]
            if voice_profile_id is not None:
                state_updates["current_voice_profile_id"] = metadata_updates["voice_profile_id"]
            self.update_control_panel_state(state_updates)
            return self.get_conversation_session(normalized_thread_id)
        except Exception:
            logging.exception("[Runtime] Failed to mark current session %s", normalized_thread_id)
            return None

    def register_executor_device(
        self,
        device_id: str,
        display_name: str,
        platform: str,
        token_hash: str,
        capabilities: Optional[List[str]] = None,
        metadata: Optional[Dict[str, Any]] = None,
    ) -> Optional[Dict[str, Any]]:
        try:
            device = self.store.register_executor_device(
                device_id=device_id,
                display_name=display_name,
                platform=platform,
                token_hash=token_hash,
                capabilities=capabilities,
                metadata=metadata,
            )
            return device.to_dict() if isinstance(device, ExecutorDevice) else None
        except Exception:
            logging.exception("[Runtime] Failed to register executor device %s", device_id)
            return None

    def get_executor_device(self, device_id: str, include_token_hash: bool = False) -> Optional[Dict[str, Any]]:
        try:
            device = self.store.get_executor_device(device_id)
            return device.to_dict(include_token_hash=include_token_hash) if isinstance(device, ExecutorDevice) else None
        except Exception:
            logging.exception("[Runtime] Failed to load executor device %s", device_id)
            return None

    def list_executor_devices(self, limit: int = 20) -> List[Dict[str, Any]]:
        try:
            devices = self.store.list_executor_devices(limit=limit)
            return [device.to_dict() if isinstance(device, ExecutorDevice) else dict(device) for device in devices]
        except Exception:
            logging.exception("[Runtime] Failed to list executor devices")
            return []

    def touch_executor_device(self, device_id: str) -> Optional[Dict[str, Any]]:
        try:
            device = self.store.touch_executor_device(device_id)
            return device.to_dict() if isinstance(device, ExecutorDevice) else None
        except Exception:
            logging.exception("[Runtime] Failed to update executor heartbeat for %s", device_id)
            return None

    def enqueue_executor_task(
        self,
        device_id: str,
        action_type: str,
        value: str,
        payload: Optional[Dict[str, Any]] = None,
        requested_by: Optional[str] = None,
        thread_id: Optional[str] = None,
    ) -> Optional[Dict[str, Any]]:
        try:
            task = self.store.enqueue_executor_task(
                device_id=device_id,
                action_type=action_type,
                value=value,
                payload=payload,
                requested_by=requested_by,
                thread_id=thread_id,
            )
            return task.to_dict() if isinstance(task, ExecutorTask) else None
        except Exception:
            logging.exception("[Runtime] Failed to enqueue executor task for %s", device_id)
            return None

    def claim_executor_tasks(self, device_id: str, limit: int = 10, lease_seconds: int = 300) -> List[Dict[str, Any]]:
        try:
            tasks = self.store.claim_executor_tasks(device_id=device_id, limit=limit, lease_seconds=lease_seconds)
            return [task.to_dict() if isinstance(task, ExecutorTask) else dict(task) for task in tasks]
        except Exception:
            logging.exception("[Runtime] Failed to claim executor tasks for %s", device_id)
            return []

    def complete_executor_task(
        self,
        request_id: str,
        device_id: str,
        success: bool,
        output: str,
        result: Optional[Dict[str, Any]] = None,
    ) -> Optional[Dict[str, Any]]:
        try:
            task = self.store.complete_executor_task(
                request_id=request_id,
                device_id=device_id,
                success=success,
                output=output,
                result=result,
            )
            return task.to_dict() if isinstance(task, ExecutorTask) else None
        except Exception:
            logging.exception("[Runtime] Failed to complete executor task %s", request_id)
            return None

    def count_executor_tasks(self, status: Optional[str] = None, device_id: Optional[str] = None) -> int:
        try:
            return self.store.count_executor_tasks(status=status, device_id=device_id)
        except Exception:
            logging.exception("[Runtime] Failed to count executor tasks")
            return 0

    def ensure_default_wakeword_lexicon(self, scope: str = DEFAULT_WAKEWORD_SCOPE) -> Dict[str, Any]:
        try:
            repaired_count = self.store.delete_wakeword_lexicon_entries(
                "爱丽",
                kind="blocked",
                scope=scope,
                source="seed",
            )
            if repaired_count:
                logging.info(
                    "[Runtime] Removed %s legacy wakeword seed entries for scope %s",
                    repaired_count,
                    scope,
                )
            self.store.seed_wakeword_lexicon(DEFAULT_WAKEWORD_LEXICON, scope=scope)
            return self.load_wakeword_lexicon(scope=scope)
        except Exception:
            logging.exception("[Runtime] Failed to seed wakeword lexicon for scope %s", scope)
            fallback = self._build_wakeword_lexicon_snapshot(DEFAULT_WAKEWORD_LEXICON, scope=scope, loaded=False)
            self.wakeword_lexicon_snapshot = fallback
            return fallback

    def load_wakeword_lexicon(self, scope: str = DEFAULT_WAKEWORD_SCOPE) -> Dict[str, Any]:
        try:
            entries = self.store.load_wakeword_lexicon(scope=scope)
            snapshot = self._build_wakeword_lexicon_snapshot(entries, scope=scope, loaded=True)
            self.wakeword_lexicon_snapshot = snapshot
            return snapshot
        except Exception:
            logging.exception("[Runtime] Failed to load wakeword lexicon for scope %s", scope)
            fallback = self._build_wakeword_lexicon_snapshot(DEFAULT_WAKEWORD_LEXICON, scope=scope, loaded=False)
            self.wakeword_lexicon_snapshot = fallback
            return fallback

    def get_wakeword_lexicon_snapshot(self, scope: str = DEFAULT_WAKEWORD_SCOPE) -> Dict[str, Any]:
        normalized_scope = str(scope or DEFAULT_WAKEWORD_SCOPE).strip() or DEFAULT_WAKEWORD_SCOPE
        if self.wakeword_lexicon_snapshot.get("scope") != normalized_scope:
            return self.load_wakeword_lexicon(scope=normalized_scope)
        return dict(self.wakeword_lexicon_snapshot)

    def record_wakeword_observation(
        self,
        phrase: str,
        accepted: bool,
        scope: str = DEFAULT_WAKEWORD_SCOPE,
        resolved_phrase: Optional[str] = None,
        resolved_kind: Optional[str] = None,
    ) -> Optional[Dict[str, Any]]:
        normalized_phrase = str(phrase or "").strip()
        if not normalized_phrase:
            return None

        try:
            entry = self.store.record_wakeword_observation(
                phrase=normalized_phrase,
                accepted=accepted,
                scope=scope,
                resolved_phrase=resolved_phrase,
                resolved_kind=resolved_kind,
            )
            self.load_wakeword_lexicon(scope=scope)
            return entry.to_dict() if entry is not None else None
        except Exception:
            logging.exception("[Runtime] Failed to record wakeword observation for phrase %s", normalized_phrase)
            return None

    def _resolve_runtime_db_path(self, config: Dict[str, Any]) -> Path:
        configured_path = str(config.get("runtime_db_path", "runtime_data/desktop_ai_runtime.db") or "").strip()
        if not configured_path:
            configured_path = "runtime_data/desktop_ai_runtime.db"

        candidate = Path(configured_path)
        if candidate.is_absolute():
            return candidate

        return (self.root_dir / candidate).resolve()

    def _build_wakeword_lexicon_snapshot(
        self,
        entries: List[Any],
        scope: str,
        loaded: bool,
    ) -> Dict[str, Any]:
        canonical_phrases: List[str] = []
        guide_phrases: List[str] = []
        observed_phrases: List[str] = []
        blocked_phrases: List[str] = []

        def add_unique(target: List[str], value: str) -> None:
            normalized_value = str(value or "").strip()
            if normalized_value and normalized_value not in target:
                target.append(normalized_value)

        for entry in entries:
            if isinstance(entry, WakeWordLexiconEntry):
                if not entry.enabled:
                    continue
                phrase = entry.phrase
                kind = entry.kind
            else:
                if not bool(entry.get("enabled", True)):
                    continue
                phrase = str(entry.get("phrase", "") or "").strip()
                kind = str(entry.get("kind", "observed") or "observed").strip().lower()

            if kind == "canonical":
                add_unique(canonical_phrases, phrase)
            elif kind == "guide":
                add_unique(guide_phrases, phrase)
            elif kind == "blocked":
                add_unique(blocked_phrases, phrase)
            else:
                add_unique(observed_phrases, phrase)

        return {
            "scope": str(scope or DEFAULT_WAKEWORD_SCOPE).strip() or DEFAULT_WAKEWORD_SCOPE,
            "loaded": bool(loaded),
            "loaded_at": utc_now_iso(),
            "canonical_phrases": canonical_phrases,
            "guide_phrases": guide_phrases,
            "observed_phrases": observed_phrases,
            "blocked_phrases": blocked_phrases,
            "counts": {
                "canonical": len(canonical_phrases),
                "guide": len(guide_phrases),
                "observed": len(observed_phrases),
                "blocked": len(blocked_phrases),
            },
        }
