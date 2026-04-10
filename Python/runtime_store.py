from __future__ import annotations

import json
import re
import sqlite3
import threading
import uuid
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional


SCHEMA_VERSION = 3
WAKEWORD_NORMALIZE_REGEX = re.compile(r"\s+")
PREVIEW_WHITESPACE_REGEX = re.compile(r"\s+")
WAKEWORD_KIND_PRIORITY = {
    "blocked": 0,
    "canonical": 1,
    "guide": 2,
    "observed": 3,
}

SCHEMA_SQL = """
CREATE TABLE IF NOT EXISTS runtime_meta (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS sessions (
    thread_id TEXT PRIMARY KEY,
    user_id TEXT,
    client_type TEXT NOT NULL,
    transport TEXT NOT NULL,
    last_model_id TEXT,
    metadata_json TEXT NOT NULL DEFAULT '{}',
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS messages (
    message_id TEXT PRIMARY KEY,
    thread_id TEXT NOT NULL,
    user_id TEXT,
    role TEXT NOT NULL,
    content TEXT NOT NULL,
    model_id TEXT,
    source TEXT NOT NULL,
    created_at TEXT NOT NULL,
    FOREIGN KEY(thread_id) REFERENCES sessions(thread_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS idx_messages_thread_created
ON messages(thread_id, created_at);

CREATE TABLE IF NOT EXISTS tasks (
    task_id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    summary TEXT NOT NULL,
    type TEXT NOT NULL,
    risk_level TEXT NOT NULL,
    status TEXT NOT NULL,
    requires_confirmation INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL,
    expires_at TEXT,
    result TEXT
);

CREATE TABLE IF NOT EXISTS memory_entries (
    memory_id TEXT PRIMARY KEY,
    scope TEXT NOT NULL,
    memory_key TEXT NOT NULL,
    value_json TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS idx_memory_scope_key
ON memory_entries(scope, memory_key);

CREATE TABLE IF NOT EXISTS device_bindings (
    device_id TEXT PRIMARY KEY,
    platform TEXT NOT NULL,
    display_name TEXT NOT NULL,
    metadata_json TEXT NOT NULL DEFAULT '{}',
    linked_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS executor_devices (
    device_id TEXT PRIMARY KEY,
    display_name TEXT NOT NULL,
    platform TEXT NOT NULL,
    token_hash TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'active',
    capabilities_json TEXT NOT NULL DEFAULT '[]',
    metadata_json TEXT NOT NULL DEFAULT '{}',
    created_at TEXT NOT NULL,
    last_seen_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_executor_devices_last_seen
ON executor_devices(last_seen_at DESC, updated_at DESC);

CREATE TABLE IF NOT EXISTS executor_tasks (
    request_id TEXT PRIMARY KEY,
    device_id TEXT NOT NULL,
    action_type TEXT NOT NULL,
    value TEXT NOT NULL,
    payload_json TEXT NOT NULL DEFAULT '{}',
    status TEXT NOT NULL,
    requested_by TEXT,
    thread_id TEXT,
    claimed_by_device_id TEXT,
    created_at TEXT NOT NULL,
    claimed_at TEXT,
    completed_at TEXT,
    result_json TEXT NOT NULL DEFAULT '{}',
    FOREIGN KEY(device_id) REFERENCES executor_devices(device_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS idx_executor_tasks_device_status_created
ON executor_tasks(device_id, status, created_at);

CREATE TABLE IF NOT EXISTS wakeword_lexicon (
    entry_id TEXT PRIMARY KEY,
    scope TEXT NOT NULL,
    phrase TEXT NOT NULL,
    normalized_phrase TEXT NOT NULL,
    kind TEXT NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    source TEXT NOT NULL,
    priority INTEGER NOT NULL DEFAULT 0,
    hit_count INTEGER NOT NULL DEFAULT 0,
    false_positive_count INTEGER NOT NULL DEFAULT 0,
    last_seen_at TEXT,
    updated_at TEXT NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS idx_wakeword_lexicon_scope_phrase_kind
ON wakeword_lexicon(scope, normalized_phrase, kind);

CREATE INDEX IF NOT EXISTS idx_wakeword_lexicon_scope_kind_enabled_priority
ON wakeword_lexicon(scope, kind, enabled, priority DESC, updated_at DESC);
"""


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def normalize_wakeword_phrase(value: Optional[str]) -> str:
    return WAKEWORD_NORMALIZE_REGEX.sub("", str(value or "")).strip().lower()


@dataclass(frozen=True)
class RuntimeStoreStatus:
    ready: bool
    path: str
    schema_version: int
    last_error: str = ""

    def to_dict(self) -> Dict[str, Any]:
        return {
            "ready": self.ready,
            "path": self.path,
            "schema_version": self.schema_version,
            "last_error": self.last_error,
        }


@dataclass(frozen=True)
class WakeWordLexiconEntry:
    entry_id: str
    scope: str
    phrase: str
    normalized_phrase: str
    kind: str
    enabled: bool
    source: str
    priority: int
    hit_count: int
    false_positive_count: int
    last_seen_at: str = ""
    updated_at: str = ""

    def to_dict(self) -> Dict[str, Any]:
        return {
            "entry_id": self.entry_id,
            "scope": self.scope,
            "phrase": self.phrase,
            "normalized_phrase": self.normalized_phrase,
            "kind": self.kind,
            "enabled": self.enabled,
            "source": self.source,
            "priority": self.priority,
            "hit_count": self.hit_count,
            "false_positive_count": self.false_positive_count,
            "last_seen_at": self.last_seen_at,
            "updated_at": self.updated_at,
        }


@dataclass(frozen=True)
class ConversationSessionSummary:
    thread_id: str
    created_at: str
    updated_at: str
    message_count: int
    last_model_id: str = ""
    last_message_role: str = ""
    last_message_preview: str = ""
    display_title: str = ""
    mode: str = "chat"
    is_current: bool = False
    avatar_preset_id: str = ""
    character_profile_id: str = ""
    task_profile_id: str = ""
    bundle_id: str = ""
    voice_profile_id: str = ""
    session_model_overrides: Dict[str, str] = field(default_factory=dict)

    def to_dict(self) -> Dict[str, Any]:
        return {
            "thread_id": self.thread_id,
            "created_at": self.created_at,
            "updated_at": self.updated_at,
            "message_count": self.message_count,
            "last_model_id": self.last_model_id,
            "last_message_role": self.last_message_role,
            "last_message_preview": self.last_message_preview,
            "display_title": self.display_title,
            "mode": self.mode,
            "is_current": self.is_current,
            "avatar_preset_id": self.avatar_preset_id,
            "character_profile_id": self.character_profile_id,
            "task_profile_id": self.task_profile_id,
            "bundle_id": self.bundle_id,
            "voice_profile_id": self.voice_profile_id,
            "session_model_overrides": dict(self.session_model_overrides),
        }


@dataclass(frozen=True)
class ConversationHistoryMessage:
    message_id: str
    thread_id: str
    role: str
    content: str
    model_id: str = ""
    source: str = ""
    created_at: str = ""

    def to_dict(self) -> Dict[str, Any]:
        return {
            "message_id": self.message_id,
            "thread_id": self.thread_id,
            "role": self.role,
            "content": self.content,
            "model_id": self.model_id,
            "source": self.source,
            "created_at": self.created_at,
        }


@dataclass(frozen=True)
class ExecutorDevice:
    device_id: str
    display_name: str
    platform: str
    token_hash: str
    status: str
    created_at: str
    last_seen_at: str
    updated_at: str
    capabilities: List[str] = field(default_factory=list)
    metadata: Dict[str, Any] = field(default_factory=dict)

    def to_dict(self, include_token_hash: bool = False) -> Dict[str, Any]:
        payload = {
            "device_id": self.device_id,
            "display_name": self.display_name,
            "platform": self.platform,
            "status": self.status,
            "created_at": self.created_at,
            "last_seen_at": self.last_seen_at,
            "updated_at": self.updated_at,
            "capabilities": list(self.capabilities),
            "metadata": dict(self.metadata),
        }
        if include_token_hash:
            payload["token_hash"] = self.token_hash
        return payload


@dataclass(frozen=True)
class ExecutorTask:
    request_id: str
    device_id: str
    action_type: str
    value: str
    status: str
    created_at: str
    payload: Dict[str, Any] = field(default_factory=dict)
    requested_by: str = ""
    thread_id: str = ""
    claimed_by_device_id: str = ""
    claimed_at: str = ""
    completed_at: str = ""
    result: Dict[str, Any] = field(default_factory=dict)

    def to_dict(self) -> Dict[str, Any]:
        return {
            "request_id": self.request_id,
            "device_id": self.device_id,
            "action_type": self.action_type,
            "value": self.value,
            "status": self.status,
            "created_at": self.created_at,
            "payload": dict(self.payload),
            "requested_by": self.requested_by,
            "thread_id": self.thread_id,
            "claimed_by_device_id": self.claimed_by_device_id,
            "claimed_at": self.claimed_at,
            "completed_at": self.completed_at,
            "result": dict(self.result),
        }


def build_message_preview(content: Optional[str], max_chars: int = 88) -> str:
    normalized = PREVIEW_WHITESPACE_REGEX.sub(" ", str(content or "")).strip()
    if not normalized or max_chars <= 0 or len(normalized) <= max_chars:
        return normalized

    trimmed = normalized[: max(1, max_chars - 1)].rstrip(" \t\r\n,.;:!?，。；：！？、")
    return f"{trimmed}…"


class RuntimeStore:
    def __init__(self, db_path: Path) -> None:
        self.db_path = Path(db_path)
        self._lock = threading.Lock()
        self._ready = False
        self._last_error = ""

    def initialize(self) -> RuntimeStoreStatus:
        with self._lock:
            try:
                self.db_path.parent.mkdir(parents=True, exist_ok=True)
                with self._connect() as connection:
                    connection.executescript(SCHEMA_SQL)
                    self._upsert_meta(connection, "schema_version", str(SCHEMA_VERSION))
                    self._upsert_meta(connection, "initialized_at", utc_now_iso(), update_existing=False)
                    connection.commit()
                self._ready = True
                self._last_error = ""
            except Exception as exception:
                self._ready = False
                self._last_error = str(exception)

        return self.status()

    def status(self) -> RuntimeStoreStatus:
        return RuntimeStoreStatus(
            ready=self._ready,
            path=str(self.db_path),
            schema_version=SCHEMA_VERSION,
            last_error=self._last_error,
        )

    def ensure_session(
        self,
        thread_id: str,
        user_id: Optional[str] = None,
        client_type: str = "desktop_unity",
        transport: str = "http",
        model_id: Optional[str] = None,
        metadata: Optional[Dict[str, Any]] = None,
    ) -> None:
        if not thread_id:
            return

        self._ensure_ready()
        now = utc_now_iso()
        merged_metadata = None
        if metadata is not None:
            merged_metadata = self.get_session_metadata(thread_id)
            merged_metadata.update(metadata)
        payload = json.dumps(merged_metadata, ensure_ascii=False) if merged_metadata is not None else "{}"
        metadata_provided = 1 if metadata is not None else 0
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    INSERT INTO sessions (
                        thread_id, user_id, client_type, transport, last_model_id, metadata_json, created_at, updated_at
                    )
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT(thread_id) DO UPDATE SET
                        user_id = COALESCE(excluded.user_id, sessions.user_id),
                        client_type = excluded.client_type,
                        transport = excluded.transport,
                        last_model_id = COALESCE(excluded.last_model_id, sessions.last_model_id),
                        metadata_json = CASE
                            WHEN ? = 1 THEN excluded.metadata_json
                            ELSE sessions.metadata_json
                        END,
                        updated_at = excluded.updated_at
                    """,
                    (thread_id, user_id, client_type, transport, model_id, payload, now, now, metadata_provided),
                )
                connection.commit()

    def get_session_metadata(self, thread_id: str) -> Dict[str, Any]:
        normalized_thread_id = str(thread_id or "").strip()
        if not normalized_thread_id:
            return {}

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute(
                    """
                    SELECT metadata_json
                    FROM sessions
                    WHERE thread_id = ?
                    LIMIT 1
                    """,
                    (normalized_thread_id,),
                ).fetchone()
        return self._json_dict(row["metadata_json"]) if row is not None else {}

    def update_session_metadata(
        self,
        thread_id: str,
        metadata: Optional[Dict[str, Any]],
        replace: bool = False,
    ) -> Dict[str, Any]:
        normalized_thread_id = str(thread_id or "").strip()
        if not normalized_thread_id:
            return {}

        next_metadata = dict(metadata or {}) if replace else self.get_session_metadata(normalized_thread_id)
        if not replace:
            next_metadata.update(metadata or {})

        self.ensure_session(normalized_thread_id, metadata=next_metadata)
        return next_metadata

    def clear_current_session_flags(self) -> None:
        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                rows = connection.execute(
                    """
                    SELECT thread_id, metadata_json
                    FROM sessions
                    """
                ).fetchall()

                for row in rows:
                    metadata = self._json_dict(row["metadata_json"])
                    if not metadata.get("is_current", False):
                        continue

                    metadata["is_current"] = False
                    connection.execute(
                        """
                        UPDATE sessions
                        SET metadata_json = ?, updated_at = ?
                        WHERE thread_id = ?
                        """,
                        (json.dumps(metadata, ensure_ascii=False), utc_now_iso(), str(row["thread_id"] or "")),
                    )

                connection.commit()

    def get_session_summary(self, thread_id: str) -> Optional[ConversationSessionSummary]:
        normalized_thread_id = str(thread_id or "").strip()
        if not normalized_thread_id:
            return None

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute(
                    """
                    SELECT
                        s.thread_id,
                        s.created_at,
                        s.updated_at,
                        COALESCE(stats.message_count, 0) AS message_count,
                        COALESCE(s.last_model_id, '') AS last_model_id,
                        COALESCE(s.metadata_json, '{}') AS metadata_json,
                        COALESCE(last_message.role, '') AS last_message_role,
                        COALESCE(last_message.content, '') AS last_message_content
                    FROM sessions AS s
                    LEFT JOIN (
                        SELECT thread_id, COUNT(*) AS message_count
                        FROM messages
                        GROUP BY thread_id
                    ) AS stats
                        ON stats.thread_id = s.thread_id
                    LEFT JOIN messages AS last_message
                        ON last_message.message_id = (
                            SELECT nested.message_id
                            FROM messages AS nested
                            WHERE nested.thread_id = s.thread_id
                            ORDER BY nested.created_at DESC, nested.message_id DESC
                            LIMIT 1
                        )
                    WHERE s.thread_id = ?
                    LIMIT 1
                    """,
                    (normalized_thread_id,),
                ).fetchone()

        return self._conversation_session_from_row(row) if row is not None else None

    def put_memory_entry(self, scope: str, memory_key: str, value: Dict[str, Any]) -> Dict[str, Any]:
        normalized_scope = str(scope or "").strip()
        normalized_key = str(memory_key or "").strip()
        if not normalized_scope or not normalized_key:
            return {}

        payload = dict(value or {})
        now = utc_now_iso()
        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    INSERT INTO memory_entries (
                        memory_id,
                        scope,
                        memory_key,
                        value_json,
                        updated_at
                    )
                    VALUES (?, ?, ?, ?, ?)
                    ON CONFLICT(scope, memory_key) DO UPDATE SET
                        value_json = excluded.value_json,
                        updated_at = excluded.updated_at
                    """,
                    (
                        uuid.uuid4().hex,
                        normalized_scope,
                        normalized_key,
                        json.dumps(payload, ensure_ascii=False),
                        now,
                    ),
                )
                connection.commit()

        return payload

    def get_memory_entry(self, scope: str, memory_key: str) -> Dict[str, Any]:
        normalized_scope = str(scope or "").strip()
        normalized_key = str(memory_key or "").strip()
        if not normalized_scope or not normalized_key:
            return {}

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute(
                    """
                    SELECT value_json
                    FROM memory_entries
                    WHERE scope = ? AND memory_key = ?
                    LIMIT 1
                    """,
                    (normalized_scope, normalized_key),
                ).fetchone()
        return self._json_dict(row["value_json"]) if row is not None else {}

    def append_message(
        self,
        thread_id: str,
        role: str,
        content: str,
        user_id: Optional[str] = None,
        model_id: Optional[str] = None,
        source: str = "chat",
    ) -> Optional[str]:
        normalized_content = str(content or "").strip()
        if not thread_id or not normalized_content:
            return None

        self._ensure_ready()
        self.ensure_session(thread_id, user_id=user_id, model_id=model_id)

        message_id = uuid.uuid4().hex
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    INSERT INTO messages (
                        message_id, thread_id, user_id, role, content, model_id, source, created_at
                    )
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    (message_id, thread_id, user_id, role, normalized_content, model_id, source, utc_now_iso()),
                )
                connection.commit()

        return message_id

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
        if not thread_id:
            return

        self.ensure_session(thread_id, user_id=user_id, model_id=model_id, metadata=metadata)
        self.append_message(thread_id, "user", user_message, user_id=user_id, model_id=model_id, source=source)
        self.append_message(thread_id, "assistant", assistant_message, user_id=user_id, model_id=model_id, source=source)

    def count_conversation_sessions(self) -> int:
        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute("SELECT COUNT(*) AS total FROM sessions").fetchone()
        return int(row["total"] or 0) if row is not None else 0

    def count_thread_messages(self, thread_id: str) -> int:
        normalized_thread_id = str(thread_id or "").strip()
        if not normalized_thread_id:
            return 0

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute(
                    """
                    SELECT COUNT(*) AS total
                    FROM messages
                    WHERE thread_id = ?
                    """,
                    (normalized_thread_id,),
                ).fetchone()
        return int(row["total"] or 0) if row is not None else 0

    def list_conversation_sessions(
        self,
        limit: int = 30,
        offset: int = 0,
    ) -> List[ConversationSessionSummary]:
        normalized_limit = max(0, int(limit or 0))
        normalized_offset = max(0, int(offset or 0))

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                rows = connection.execute(
                    """
                    SELECT
                        s.thread_id,
                        s.created_at,
                        s.updated_at,
                        COALESCE(stats.message_count, 0) AS message_count,
                        COALESCE(s.last_model_id, '') AS last_model_id,
                        COALESCE(s.metadata_json, '{}') AS metadata_json,
                        COALESCE(last_message.role, '') AS last_message_role,
                        COALESCE(last_message.content, '') AS last_message_content
                    FROM sessions AS s
                    LEFT JOIN (
                        SELECT thread_id, COUNT(*) AS message_count
                        FROM messages
                        GROUP BY thread_id
                    ) AS stats
                        ON stats.thread_id = s.thread_id
                    LEFT JOIN messages AS last_message
                        ON last_message.message_id = (
                            SELECT nested.message_id
                            FROM messages AS nested
                            WHERE nested.thread_id = s.thread_id
                            ORDER BY nested.created_at DESC, nested.message_id DESC
                            LIMIT 1
                        )
                    ORDER BY
                        COALESCE(last_message.created_at, s.updated_at) DESC,
                        s.updated_at DESC,
                        s.thread_id DESC
                    LIMIT ?
                    OFFSET ?
                    """,
                    (normalized_limit, normalized_offset),
                ).fetchall()

        return [self._conversation_session_from_row(row) for row in rows]

    def list_conversation_messages(
        self,
        thread_id: str,
        limit: int = 0,
    ) -> List[ConversationHistoryMessage]:
        normalized_thread_id = str(thread_id or "").strip()
        normalized_limit = max(0, int(limit or 0))
        if not normalized_thread_id:
            return []

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                if normalized_limit > 0:
                    rows = connection.execute(
                        """
                        SELECT
                            message_id,
                            thread_id,
                            role,
                            content,
                            COALESCE(model_id, '') AS model_id,
                            COALESCE(source, '') AS source,
                            created_at
                        FROM (
                            SELECT
                                message_id,
                                thread_id,
                                role,
                                content,
                                model_id,
                                source,
                                created_at
                            FROM messages
                            WHERE thread_id = ?
                            ORDER BY created_at DESC, message_id DESC
                            LIMIT ?
                        ) AS recent_messages
                        ORDER BY created_at ASC, message_id ASC
                        """,
                        (normalized_thread_id, normalized_limit),
                    ).fetchall()
                else:
                    rows = connection.execute(
                        """
                        SELECT
                            message_id,
                            thread_id,
                            role,
                            content,
                            COALESCE(model_id, '') AS model_id,
                            COALESCE(source, '') AS source,
                            created_at
                        FROM messages
                        WHERE thread_id = ?
                        ORDER BY created_at ASC, message_id ASC
                        """,
                        (normalized_thread_id,),
                    ).fetchall()

        return [self._conversation_history_message_from_row(row) for row in rows]

    def register_executor_device(
        self,
        device_id: str,
        display_name: str,
        platform: str,
        token_hash: str,
        capabilities: Optional[List[str]] = None,
        metadata: Optional[Dict[str, Any]] = None,
    ) -> Optional[ExecutorDevice]:
        normalized_device_id = str(device_id or "").strip()
        normalized_display_name = str(display_name or "").strip()
        normalized_platform = str(platform or "").strip()
        normalized_token_hash = str(token_hash or "").strip()
        if not normalized_device_id or not normalized_display_name or not normalized_platform or not normalized_token_hash:
            return None

        self._ensure_ready()
        now = utc_now_iso()
        capabilities_json = json.dumps(capabilities or [], ensure_ascii=False)
        metadata_json = json.dumps(metadata or {}, ensure_ascii=False)
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    INSERT INTO executor_devices (
                        device_id,
                        display_name,
                        platform,
                        token_hash,
                        status,
                        capabilities_json,
                        metadata_json,
                        created_at,
                        last_seen_at,
                        updated_at
                    )
                    VALUES (?, ?, ?, ?, 'active', ?, ?, ?, ?, ?)
                    ON CONFLICT(device_id) DO UPDATE SET
                        display_name = excluded.display_name,
                        platform = excluded.platform,
                        token_hash = excluded.token_hash,
                        status = 'active',
                        capabilities_json = excluded.capabilities_json,
                        metadata_json = excluded.metadata_json,
                        last_seen_at = excluded.last_seen_at,
                        updated_at = excluded.updated_at
                    """,
                    (
                        normalized_device_id,
                        normalized_display_name,
                        normalized_platform,
                        normalized_token_hash,
                        capabilities_json,
                        metadata_json,
                        now,
                        now,
                        now,
                    ),
                )
                row = connection.execute(
                    """
                    SELECT
                        device_id,
                        display_name,
                        platform,
                        token_hash,
                        status,
                        capabilities_json,
                        metadata_json,
                        created_at,
                        last_seen_at,
                        updated_at
                    FROM executor_devices
                    WHERE device_id = ?
                    """,
                    (normalized_device_id,),
                ).fetchone()
                connection.commit()

        return self._executor_device_from_row(row) if row is not None else None

    def get_executor_device(self, device_id: str) -> Optional[ExecutorDevice]:
        normalized_device_id = str(device_id or "").strip()
        if not normalized_device_id:
            return None

        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                row = connection.execute(
                    """
                    SELECT
                        device_id,
                        display_name,
                        platform,
                        token_hash,
                        status,
                        capabilities_json,
                        metadata_json,
                        created_at,
                        last_seen_at,
                        updated_at
                    FROM executor_devices
                    WHERE device_id = ?
                    LIMIT 1
                    """,
                    (normalized_device_id,),
                ).fetchone()

        return self._executor_device_from_row(row) if row is not None else None

    def list_executor_devices(self, limit: int = 20) -> List[ExecutorDevice]:
        normalized_limit = max(1, int(limit or 20))
        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                rows = connection.execute(
                    """
                    SELECT
                        device_id,
                        display_name,
                        platform,
                        token_hash,
                        status,
                        capabilities_json,
                        metadata_json,
                        created_at,
                        last_seen_at,
                        updated_at
                    FROM executor_devices
                    ORDER BY last_seen_at DESC, updated_at DESC, device_id ASC
                    LIMIT ?
                    """,
                    (normalized_limit,),
                ).fetchall()

        return [self._executor_device_from_row(row) for row in rows]

    def touch_executor_device(self, device_id: str) -> Optional[ExecutorDevice]:
        normalized_device_id = str(device_id or "").strip()
        if not normalized_device_id:
            return None

        self._ensure_ready()
        now = utc_now_iso()
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    UPDATE executor_devices
                    SET last_seen_at = ?,
                        updated_at = ?
                    WHERE device_id = ?
                    """,
                    (now, now, normalized_device_id),
                )
                row = connection.execute(
                    """
                    SELECT
                        device_id,
                        display_name,
                        platform,
                        token_hash,
                        status,
                        capabilities_json,
                        metadata_json,
                        created_at,
                        last_seen_at,
                        updated_at
                    FROM executor_devices
                    WHERE device_id = ?
                    LIMIT 1
                    """,
                    (normalized_device_id,),
                ).fetchone()
                connection.commit()

        return self._executor_device_from_row(row) if row is not None else None

    def enqueue_executor_task(
        self,
        device_id: str,
        action_type: str,
        value: str,
        payload: Optional[Dict[str, Any]] = None,
        requested_by: Optional[str] = None,
        thread_id: Optional[str] = None,
    ) -> Optional[ExecutorTask]:
        normalized_device_id = str(device_id or "").strip()
        normalized_action_type = str(action_type or "").strip().lower()
        normalized_value = str(value or "").strip()
        if not normalized_device_id or not normalized_action_type or not normalized_value:
            return None

        self._ensure_ready()
        request_id = uuid.uuid4().hex
        now = utc_now_iso()
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    INSERT INTO executor_tasks (
                        request_id,
                        device_id,
                        action_type,
                        value,
                        payload_json,
                        status,
                        requested_by,
                        thread_id,
                        claimed_by_device_id,
                        created_at,
                        claimed_at,
                        completed_at,
                        result_json
                    )
                    VALUES (?, ?, ?, ?, ?, 'pending', ?, ?, '', ?, NULL, NULL, '{}')
                    """,
                    (
                        request_id,
                        normalized_device_id,
                        normalized_action_type,
                        normalized_value,
                        json.dumps(payload or {}, ensure_ascii=False),
                        str(requested_by or "").strip(),
                        str(thread_id or "").strip(),
                        now,
                    ),
                )
                row = connection.execute(
                    """
                    SELECT
                        request_id,
                        device_id,
                        action_type,
                        value,
                        status,
                        payload_json,
                        requested_by,
                        thread_id,
                        claimed_by_device_id,
                        created_at,
                        COALESCE(claimed_at, '') AS claimed_at,
                        COALESCE(completed_at, '') AS completed_at,
                        result_json
                    FROM executor_tasks
                    WHERE request_id = ?
                    LIMIT 1
                    """,
                    (request_id,),
                ).fetchone()
                connection.commit()

        return self._executor_task_from_row(row) if row is not None else None

    def claim_executor_tasks(
        self,
        device_id: str,
        limit: int = 10,
        lease_seconds: int = 300,
    ) -> List[ExecutorTask]:
        normalized_device_id = str(device_id or "").strip()
        normalized_limit = max(1, int(limit or 10))
        normalized_lease_seconds = max(30, int(lease_seconds or 300))
        if not normalized_device_id:
            return []

        self._ensure_ready()
        now = utc_now_iso()
        stale_before = (datetime.now(timezone.utc) - timedelta(seconds=normalized_lease_seconds)).isoformat()
        claimed_request_ids: List[str] = []
        with self._lock:
            with self._connect() as connection:
                rows = connection.execute(
                    """
                    SELECT request_id
                    FROM executor_tasks
                    WHERE device_id = ?
                      AND (
                            status = 'pending'
                            OR (status = 'claimed' AND COALESCE(claimed_at, '') <> '' AND claimed_at <= ?)
                      )
                    ORDER BY created_at ASC, request_id ASC
                    LIMIT ?
                    """,
                    (normalized_device_id, stale_before, normalized_limit),
                ).fetchall()
                claimed_request_ids = [str(row["request_id"]) for row in rows]
                for request_id in claimed_request_ids:
                    connection.execute(
                        """
                        UPDATE executor_tasks
                        SET status = 'claimed',
                            claimed_by_device_id = ?,
                            claimed_at = ?
                        WHERE request_id = ?
                        """,
                        (normalized_device_id, now, request_id),
                    )

                self._touch_executor_device_with_connection(connection, normalized_device_id, now)
                connection.commit()

                if not claimed_request_ids:
                    return []

                placeholders = ", ".join(["?"] * len(claimed_request_ids))
                rows = connection.execute(
                    f"""
                    SELECT
                        request_id,
                        device_id,
                        action_type,
                        value,
                        status,
                        payload_json,
                        requested_by,
                        thread_id,
                        claimed_by_device_id,
                        created_at,
                        COALESCE(claimed_at, '') AS claimed_at,
                        COALESCE(completed_at, '') AS completed_at,
                        result_json
                    FROM executor_tasks
                    WHERE request_id IN ({placeholders})
                    ORDER BY created_at ASC, request_id ASC
                    """,
                    claimed_request_ids,
                ).fetchall()

        return [self._executor_task_from_row(row) for row in rows]

    def complete_executor_task(
        self,
        request_id: str,
        device_id: str,
        success: bool,
        output: str,
        result: Optional[Dict[str, Any]] = None,
    ) -> Optional[ExecutorTask]:
        normalized_request_id = str(request_id or "").strip()
        normalized_device_id = str(device_id or "").strip()
        if not normalized_request_id or not normalized_device_id:
            return None

        self._ensure_ready()
        now = utc_now_iso()
        status = "completed" if success else "failed"
        result_payload = dict(result or {})
        result_payload.setdefault("success", bool(success))
        result_payload.setdefault("output", str(output or "").strip())
        with self._lock:
            with self._connect() as connection:
                connection.execute(
                    """
                    UPDATE executor_tasks
                    SET status = ?,
                        claimed_by_device_id = COALESCE(NULLIF(claimed_by_device_id, ''), ?),
                        completed_at = ?,
                        result_json = ?
                    WHERE request_id = ?
                      AND device_id = ?
                    """,
                    (
                        status,
                        normalized_device_id,
                        now,
                        json.dumps(result_payload, ensure_ascii=False),
                        normalized_request_id,
                        normalized_device_id,
                    ),
                )
                self._touch_executor_device_with_connection(connection, normalized_device_id, now)
                row = connection.execute(
                    """
                    SELECT
                        request_id,
                        device_id,
                        action_type,
                        value,
                        status,
                        payload_json,
                        requested_by,
                        thread_id,
                        claimed_by_device_id,
                        created_at,
                        COALESCE(claimed_at, '') AS claimed_at,
                        COALESCE(completed_at, '') AS completed_at,
                        result_json
                    FROM executor_tasks
                    WHERE request_id = ?
                      AND device_id = ?
                    LIMIT 1
                    """,
                    (normalized_request_id, normalized_device_id),
                ).fetchone()
                connection.commit()

        return self._executor_task_from_row(row) if row is not None else None

    def count_executor_tasks(self, status: Optional[str] = None, device_id: Optional[str] = None) -> int:
        normalized_status = str(status or "").strip().lower()
        normalized_device_id = str(device_id or "").strip()

        self._ensure_ready()
        query = "SELECT COUNT(*) AS total FROM executor_tasks WHERE 1 = 1"
        parameters: List[Any] = []
        if normalized_status:
            query += " AND status = ?"
            parameters.append(normalized_status)
        if normalized_device_id:
            query += " AND device_id = ?"
            parameters.append(normalized_device_id)

        with self._lock:
            with self._connect() as connection:
                row = connection.execute(query, parameters).fetchone()

        return int(row["total"] or 0) if row is not None else 0

    def seed_wakeword_lexicon(self, entries: List[Dict[str, Any]], scope: str = "global") -> None:
        normalized_scope = str(scope or "global").strip() or "global"
        if not entries:
            return

        self._ensure_ready()
        now = utc_now_iso()
        with self._lock:
            with self._connect() as connection:
                for raw_entry in entries:
                    phrase = str(raw_entry.get("phrase", "") or "").strip()
                    normalized_phrase = normalize_wakeword_phrase(phrase)
                    kind = str(raw_entry.get("kind", "observed") or "observed").strip().lower()
                    if not normalized_phrase or not kind:
                        continue

                    connection.execute(
                        """
                        INSERT INTO wakeword_lexicon (
                            entry_id,
                            scope,
                            phrase,
                            normalized_phrase,
                            kind,
                            enabled,
                            source,
                            priority,
                            hit_count,
                            false_positive_count,
                            last_seen_at,
                            updated_at
                        )
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, 0, 0, NULL, ?)
                        ON CONFLICT(scope, normalized_phrase, kind) DO NOTHING
                        """,
                        (
                            uuid.uuid4().hex,
                            normalized_scope,
                            phrase,
                            normalized_phrase,
                            kind,
                            1 if raw_entry.get("enabled", True) else 0,
                            str(raw_entry.get("source", "seed") or "seed").strip() or "seed",
                            int(raw_entry.get("priority", 0) or 0),
                            now,
                        ),
                    )
                connection.commit()

    def delete_wakeword_lexicon_entries(
        self,
        phrase: str,
        kind: Optional[str] = None,
        scope: str = "global",
        source: Optional[str] = None,
    ) -> int:
        normalized_scope = str(scope or "global").strip() or "global"
        normalized_phrase = normalize_wakeword_phrase(phrase)
        normalized_kind = str(kind or "").strip().lower()
        normalized_source = str(source or "").strip()
        if not normalized_phrase:
            return 0

        self._ensure_ready()
        query = """
            DELETE FROM wakeword_lexicon
            WHERE scope = ? AND normalized_phrase = ?
        """
        parameters: List[Any] = [normalized_scope, normalized_phrase]
        if normalized_kind:
            query += " AND kind = ?"
            parameters.append(normalized_kind)
        if normalized_source:
            query += " AND source = ?"
            parameters.append(normalized_source)

        with self._lock:
            with self._connect() as connection:
                cursor = connection.execute(query, parameters)
                connection.commit()

        return max(int(cursor.rowcount or 0), 0)

    def load_wakeword_lexicon(self, scope: str = "global") -> List[WakeWordLexiconEntry]:
        normalized_scope = str(scope or "global").strip() or "global"
        self._ensure_ready()
        with self._lock:
            with self._connect() as connection:
                rows = connection.execute(
                    """
                    SELECT
                        entry_id,
                        scope,
                        phrase,
                        normalized_phrase,
                        kind,
                        enabled,
                        source,
                        priority,
                        hit_count,
                        false_positive_count,
                        COALESCE(last_seen_at, '') AS last_seen_at,
                        updated_at
                    FROM wakeword_lexicon
                    WHERE scope = ?
                    ORDER BY
                        CASE kind
                            WHEN 'canonical' THEN 0
                            WHEN 'guide' THEN 1
                            WHEN 'blocked' THEN 2
                            ELSE 3
                        END,
                        priority DESC,
                        updated_at DESC
                    """,
                    (normalized_scope,),
                ).fetchall()

        return [self._wakeword_entry_from_row(row) for row in rows]

    def record_wakeword_observation(
        self,
        phrase: str,
        accepted: bool,
        scope: str = "global",
        resolved_phrase: Optional[str] = None,
        resolved_kind: Optional[str] = None,
    ) -> Optional[WakeWordLexiconEntry]:
        raw_phrase = str(phrase or "").strip()
        tracked_phrase = str(resolved_phrase or raw_phrase).strip()
        normalized_phrase = normalize_wakeword_phrase(tracked_phrase)
        normalized_kind = str(resolved_kind or "").strip().lower()
        normalized_scope = str(scope or "global").strip() or "global"
        if not normalized_phrase:
            return None

        self._ensure_ready()
        now = utc_now_iso()
        with self._lock:
            with self._connect() as connection:
                if normalized_kind:
                    target_row = connection.execute(
                        """
                        SELECT
                            entry_id,
                            scope,
                            phrase,
                            normalized_phrase,
                            kind,
                            enabled,
                            source,
                            priority,
                            hit_count,
                            false_positive_count,
                            COALESCE(last_seen_at, '') AS last_seen_at,
                            updated_at
                        FROM wakeword_lexicon
                        WHERE scope = ? AND normalized_phrase = ? AND kind = ?
                        LIMIT 1
                        """,
                        (normalized_scope, normalized_phrase, normalized_kind),
                    ).fetchone()
                else:
                    target_row = connection.execute(
                        """
                        SELECT
                            entry_id,
                            scope,
                            phrase,
                            normalized_phrase,
                            kind,
                            enabled,
                            source,
                            priority,
                            hit_count,
                            false_positive_count,
                            COALESCE(last_seen_at, '') AS last_seen_at,
                            updated_at
                        FROM wakeword_lexicon
                        WHERE scope = ? AND normalized_phrase = ?
                        ORDER BY
                            CASE kind
                                WHEN 'blocked' THEN 0
                                WHEN 'canonical' THEN 1
                                WHEN 'guide' THEN 2
                                ELSE 3
                            END,
                            priority DESC,
                            updated_at DESC
                        LIMIT 1
                        """,
                        (normalized_scope, normalized_phrase),
                    ).fetchone()

                if target_row is None:
                    entry_id = uuid.uuid4().hex
                    entry_kind = normalized_kind or "observed"
                    connection.execute(
                        """
                        INSERT INTO wakeword_lexicon (
                            entry_id,
                            scope,
                            phrase,
                            normalized_phrase,
                            kind,
                            enabled,
                            source,
                            priority,
                            hit_count,
                            false_positive_count,
                            last_seen_at,
                            updated_at
                        )
                        VALUES (?, ?, ?, ?, ?, 1, 'auto_observed', 0, 0, 0, ?, ?)
                        """,
                        (
                            entry_id,
                            normalized_scope,
                            tracked_phrase,
                            normalized_phrase,
                            entry_kind,
                            now,
                            now,
                        ),
                    )
                else:
                    entry_id = str(target_row["entry_id"])

                if accepted:
                    connection.execute(
                        """
                        UPDATE wakeword_lexicon
                        SET hit_count = hit_count + 1,
                            last_seen_at = ?,
                            updated_at = ?
                        WHERE entry_id = ?
                        """,
                        (now, now, entry_id),
                    )
                else:
                    connection.execute(
                        """
                        UPDATE wakeword_lexicon
                        SET false_positive_count = false_positive_count + 1,
                            last_seen_at = ?,
                            updated_at = ?
                        WHERE entry_id = ?
                        """,
                        (now, now, entry_id),
                    )

                updated_row = connection.execute(
                    """
                    SELECT
                        entry_id,
                        scope,
                        phrase,
                        normalized_phrase,
                        kind,
                        enabled,
                        source,
                        priority,
                        hit_count,
                        false_positive_count,
                        COALESCE(last_seen_at, '') AS last_seen_at,
                        updated_at
                    FROM wakeword_lexicon
                    WHERE entry_id = ?
                    """,
                    (entry_id,),
                ).fetchone()
                connection.commit()

        return self._wakeword_entry_from_row(updated_row) if updated_row is not None else None

    def _touch_executor_device_with_connection(
        self,
        connection: sqlite3.Connection,
        device_id: str,
        timestamp: Optional[str] = None,
    ) -> None:
        normalized_device_id = str(device_id or "").strip()
        if not normalized_device_id:
            return

        now = str(timestamp or utc_now_iso())
        connection.execute(
            """
            UPDATE executor_devices
            SET last_seen_at = ?,
                updated_at = ?
            WHERE device_id = ?
            """,
            (now, now, normalized_device_id),
        )

    def _connect(self) -> sqlite3.Connection:
        connection = sqlite3.connect(self.db_path)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA journal_mode=WAL;")
        connection.execute("PRAGMA foreign_keys=ON;")
        return connection

    def _ensure_ready(self) -> None:
        if self._ready:
            return

        status = self.initialize()
        if not status.ready:
            raise RuntimeError(status.last_error or "RuntimeStore failed to initialize.")

    def _upsert_meta(
        self,
        connection: sqlite3.Connection,
        key: str,
        value: str,
        update_existing: bool = True,
    ) -> None:
        now = utc_now_iso()
        if update_existing:
            connection.execute(
                """
                INSERT INTO runtime_meta (key, value, updated_at)
                VALUES (?, ?, ?)
                ON CONFLICT(key) DO UPDATE SET
                    value = excluded.value,
                    updated_at = excluded.updated_at
                """,
                (key, value, now),
            )
            return

        connection.execute(
            """
            INSERT INTO runtime_meta (key, value, updated_at)
            VALUES (?, ?, ?)
            ON CONFLICT(key) DO NOTHING
            """,
            (key, value, now),
        )

    def _wakeword_entry_from_row(self, row: sqlite3.Row) -> WakeWordLexiconEntry:
        return WakeWordLexiconEntry(
            entry_id=str(row["entry_id"]),
            scope=str(row["scope"]),
            phrase=str(row["phrase"]),
            normalized_phrase=str(row["normalized_phrase"]),
            kind=str(row["kind"]),
            enabled=bool(row["enabled"]),
            source=str(row["source"]),
            priority=int(row["priority"] or 0),
            hit_count=int(row["hit_count"] or 0),
            false_positive_count=int(row["false_positive_count"] or 0),
            last_seen_at=str(row["last_seen_at"] or ""),
            updated_at=str(row["updated_at"] or ""),
        )

    def _conversation_session_from_row(self, row: sqlite3.Row) -> ConversationSessionSummary:
        metadata = self._json_dict(row["metadata_json"])
        display_title = str(metadata.get("display_title", "") or "").strip()
        mode = str(metadata.get("mode", "chat") or "chat").strip().lower() or "chat"
        avatar_preset_id = str(metadata.get("avatar_preset_id", "") or "").strip()
        character_profile_id = str(metadata.get("character_profile_id", "") or "").strip()
        task_profile_id = str(metadata.get("task_profile_id", "") or "").strip()
        bundle_id = str(metadata.get("bundle_id", "") or "").strip()
        voice_profile_id = str(metadata.get("voice_profile_id", "") or "").strip()
        session_model_overrides = metadata.get("session_model_overrides")
        if not isinstance(session_model_overrides, dict):
            session_model_overrides = {}
        is_current = bool(metadata.get("is_current", False))
        last_preview = build_message_preview(row["last_message_content"])
        if not display_title:
            display_title = last_preview or f"会话 {str(row['thread_id'] or '')[:8]}"

        return ConversationSessionSummary(
            thread_id=str(row["thread_id"] or ""),
            created_at=str(row["created_at"] or ""),
            updated_at=str(row["updated_at"] or ""),
            message_count=int(row["message_count"] or 0),
            last_model_id=str(row["last_model_id"] or ""),
            last_message_role=str(row["last_message_role"] or ""),
            last_message_preview=last_preview,
            display_title=display_title,
            mode=mode,
            is_current=is_current,
            avatar_preset_id=avatar_preset_id,
            character_profile_id=character_profile_id,
            task_profile_id=task_profile_id,
            bundle_id=bundle_id,
            voice_profile_id=voice_profile_id,
            session_model_overrides={
                str(key or "").strip(): str(value or "").strip()
                for key, value in session_model_overrides.items()
                if str(key or "").strip()
            },
        )

    def _conversation_history_message_from_row(self, row: sqlite3.Row) -> ConversationHistoryMessage:
        return ConversationHistoryMessage(
            message_id=str(row["message_id"] or ""),
            thread_id=str(row["thread_id"] or ""),
            role=str(row["role"] or ""),
            content=str(row["content"] or ""),
            model_id=str(row["model_id"] or ""),
            source=str(row["source"] or ""),
            created_at=str(row["created_at"] or ""),
        )

    def _executor_device_from_row(self, row: sqlite3.Row) -> ExecutorDevice:
        return ExecutorDevice(
            device_id=str(row["device_id"] or ""),
            display_name=str(row["display_name"] or ""),
            platform=str(row["platform"] or ""),
            token_hash=str(row["token_hash"] or ""),
            status=str(row["status"] or ""),
            created_at=str(row["created_at"] or ""),
            last_seen_at=str(row["last_seen_at"] or ""),
            updated_at=str(row["updated_at"] or ""),
            capabilities=self._json_list(row["capabilities_json"]),
            metadata=self._json_dict(row["metadata_json"]),
        )

    def _executor_task_from_row(self, row: sqlite3.Row) -> ExecutorTask:
        return ExecutorTask(
            request_id=str(row["request_id"] or ""),
            device_id=str(row["device_id"] or ""),
            action_type=str(row["action_type"] or ""),
            value=str(row["value"] or ""),
            status=str(row["status"] or ""),
            created_at=str(row["created_at"] or ""),
            payload=self._json_dict(row["payload_json"]),
            requested_by=str(row["requested_by"] or ""),
            thread_id=str(row["thread_id"] or ""),
            claimed_by_device_id=str(row["claimed_by_device_id"] or ""),
            claimed_at=str(row["claimed_at"] or ""),
            completed_at=str(row["completed_at"] or ""),
            result=self._json_dict(row["result_json"]),
        )

    def _json_dict(self, value: Any) -> Dict[str, Any]:
        if isinstance(value, dict):
            return dict(value)
        try:
            parsed = json.loads(str(value or "{}"))
        except Exception:
            return {}
        return dict(parsed) if isinstance(parsed, dict) else {}

    def _json_list(self, value: Any) -> List[str]:
        if isinstance(value, list):
            return [str(item).strip() for item in value if str(item).strip()]
        try:
            parsed = json.loads(str(value or "[]"))
        except Exception:
            return []
        if not isinstance(parsed, list):
            return []
        return [str(item).strip() for item in parsed if str(item).strip()]
