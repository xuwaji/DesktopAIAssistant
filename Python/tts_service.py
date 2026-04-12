from __future__ import annotations

import base64
import binascii
import json
import logging
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional, Tuple

import aiohttp


PLACEHOLDER_TTS_VALUES = {
    "",
    "YOUR_INDEXTTS_API_KEY",
    "YOUR_INDEXTTS_MODEL_ID",
    "YOUR_INDEXTTS_VOICE_ID",
    "YOUR_INDEXTTS_API_URL",
    "YOUR_GPTSOVITS_API_KEY",
    "YOUR_GPTSOVITS_API_URL",
    "YOUR_AUTODL_GPTSOVITS_API_URL",
    "YOUR_AUTODL_TTS_ENDPOINT",
    "YOUR_VOICE_ID",
    "YOUR_MODEL_ID",
    "YOUR_API_KEY",
    "REPLACE_ME",
    "CHANGE_ME",
}

PROMPT_AUDIO_PROFILE_FIELDS = (
    "spk_audio_prompt",
    "prompt_audio_path",
    "speaker_audio_path",
    "speaker_audio_prompt",
    "speaker_prompt_path",
    "reference_audio_path",
    "reference_audio",
)


class TTSServiceUnavailableError(RuntimeError):
    pass


@dataclass(frozen=True)
class TTSResult:
    text: str
    audio_bytes: bytes
    audio_format: str = "wav"
    duration_seconds: Optional[float] = None
    lip_sync: Optional[str] = None
    lip_sync_format: Optional[str] = None

    def to_payload(self) -> Dict[str, Any]:
        return {
            "text": self.text,
            "audio_base64": base64.b64encode(self.audio_bytes).decode("ascii"),
            "audio_format": self.audio_format,
            "duration_seconds": self.duration_seconds,
            "lip_sync": self.lip_sync,
            "lip_sync_format": self.lip_sync_format,
        }


@dataclass(frozen=True)
class VoiceProfile:
    voice_id: str
    name: str
    api_url: str = ""
    model_id: str = ""
    speaker_id: str = ""
    output_format: str = "wav"
    speed: Optional[float] = None
    emotion: str = ""
    text_lang: str = ""
    prompt_lang: str = ""
    extra_body: Dict[str, Any] = field(default_factory=dict)

    def to_dict(self) -> Dict[str, Any]:
        return {
            "voice_id": self.voice_id,
            "name": self.name,
            "api_url": self.api_url,
            "model_id": self.model_id,
            "speaker_id": self.speaker_id,
            "output_format": self.output_format,
            "speed": self.speed,
            "emotion": self.emotion,
            "text_lang": self.text_lang,
            "prompt_lang": self.prompt_lang,
            "extra_body": dict(self.extra_body),
        }


def _coerce_float(value: Any) -> Optional[float]:
    try:
        if value is None or value == "":
            return None
        return float(value)
    except (TypeError, ValueError):
        return None


def _looks_like_placeholder(value: Any) -> bool:
    normalized = str(value or "").strip()
    if normalized in PLACEHOLDER_TTS_VALUES:
        return True

    upper = normalized.upper()
    if "YOUR_" in upper or "YOUR-" in upper:
        return True

    return upper.startswith("YOUR_") and (
        upper.endswith("_API_KEY")
        or upper.endswith("_API_URL")
        or upper.endswith("_VOICE_ID")
        or upper.endswith("_MODEL_ID")
    )


def _normalize_output_format(value: Optional[str], fallback: str = "wav") -> str:
    normalized = str(value or "").strip().lower()
    if normalized in {"wav", "mp3", "ogg", "aac", "flac"}:
        return normalized
    return fallback


PRIMARY_STREAM_SEGMENT_PATTERN = re.compile(r'.+?(?:[。！？!?；;]+["”’」』）)\]]*|[\r\n]+|$)', re.S)
SECONDARY_STREAM_SEGMENT_PATTERN = re.compile(r'.+?(?:[，,、：:]+["”’」』）)\]]*|$)', re.S)
MAX_STREAM_SEGMENT_CHARACTERS = 80


def split_text_for_streaming(text: str) -> List[str]:
    normalized = str(text or "").replace("\r\n", "\n").replace("\r", "\n").strip()
    if not normalized:
        return []

    primary_segments = _split_segments_with_pattern(normalized, PRIMARY_STREAM_SEGMENT_PATTERN)
    if not primary_segments:
        primary_segments = [normalized]

    resolved_segments: List[str] = []
    for segment in primary_segments:
        if len(segment) <= MAX_STREAM_SEGMENT_CHARACTERS:
            resolved_segments.append(segment)
            continue

        secondary_segments = _split_segments_with_pattern(segment, SECONDARY_STREAM_SEGMENT_PATTERN)
        if not secondary_segments:
            secondary_segments = [segment]

        for secondary_segment in secondary_segments:
            if len(secondary_segment) <= MAX_STREAM_SEGMENT_CHARACTERS:
                resolved_segments.append(secondary_segment)
                continue

            resolved_segments.extend(_split_long_stream_segment(secondary_segment, MAX_STREAM_SEGMENT_CHARACTERS))

    return [segment for segment in (value.strip() for value in resolved_segments) if segment]


def _split_segments_with_pattern(text: str, pattern: re.Pattern[str]) -> List[str]:
    segments: List[str] = []
    for match in pattern.finditer(text):
        value = str(match.group(0) or "").strip()
        if value:
            segments.append(value)
    return segments


def _split_long_stream_segment(text: str, max_characters: int) -> List[str]:
    normalized = str(text or "").strip()
    if not normalized:
        return []

    segments: List[str] = []
    remaining = normalized
    while len(remaining) > max_characters:
        split_index = _find_stream_split_index(remaining, max_characters)
        current = remaining[:split_index].strip()
        if current:
            segments.append(current)
        remaining = remaining[split_index:].strip()

    if remaining:
        segments.append(remaining)
    return segments


def _find_stream_split_index(text: str, max_characters: int) -> int:
    candidate_window = text[:max_characters]
    for delimiter in ("，", ",", "、", "：", ":", " "):
        delimiter_index = candidate_window.rfind(delimiter)
        if delimiter_index >= max_characters // 2:
            return delimiter_index + 1
    return max_characters


def _guess_audio_format(content_type: str, fallback: str = "wav") -> str:
    normalized = str(content_type or "").strip().lower()
    if "/" not in normalized:
        return _normalize_output_format(fallback)

    subtype = normalized.split("/", 1)[1].split(";", 1)[0].strip()
    if subtype in {"wav", "x-wav"}:
        return "wav"
    if subtype in {"mpeg", "mp3"}:
        return "mp3"
    if subtype in {"ogg", "opus"}:
        return "ogg"
    if subtype in {"aac"}:
        return "aac"
    if subtype in {"flac"}:
        return "flac"
    return _normalize_output_format(fallback)


def _read_json_file(path: Path) -> Dict[str, Any]:
    if not path.exists():
        return {}

    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except Exception:
        logging.exception("[TTS] Failed to parse JSON file %s", path)
        return {}


def _walk_json_values(value: Any) -> Iterable[Any]:
    yield value
    if isinstance(value, dict):
        for nested_value in value.values():
            yield from _walk_json_values(nested_value)
    elif isinstance(value, list):
        for nested_value in value:
            yield from _walk_json_values(nested_value)


def _find_first_field(payload: Any, field_names: Iterable[str]) -> Any:
    normalized_names = {str(name).strip().lower() for name in field_names if str(name).strip()}
    if not normalized_names:
        return None

    for candidate in _walk_json_values(payload):
        if not isinstance(candidate, dict):
            continue
        for key, value in candidate.items():
            if str(key).strip().lower() in normalized_names and value not in {None, ""}:
                return value
    return None


def _decode_data_uri(value: str) -> Tuple[bytes, str]:
    header, encoded = value.split(",", 1)
    media_type = header.split(":", 1)[1].split(";", 1)[0].strip().lower() if ":" in header else ""
    return base64.b64decode(encoded), _guess_audio_format(media_type, "wav")


def _decode_audio_value(value: Any, fallback_format: str) -> Tuple[bytes, str]:
    if isinstance(value, (bytes, bytearray)):
        return bytes(value), _normalize_output_format(fallback_format)

    normalized = str(value or "").strip()
    if not normalized:
        return b"", _normalize_output_format(fallback_format)

    if normalized.startswith("data:audio/") and ";base64," in normalized:
        return _decode_data_uri(normalized)

    try:
        decoded = base64.b64decode(normalized, validate=True)
        if decoded:
            return decoded, _normalize_output_format(fallback_format)
    except (ValueError, binascii.Error):
        pass

    return b"", _normalize_output_format(fallback_format)


def build_tts_service(root_dir: Path, config: Dict[str, Any]):
    provider = str(config.get("tts_provider", "none") or "none").strip().lower() or "none"
    if provider == "indextts":
        return IndexTTSService(root_dir=root_dir, config=config)
    if provider in {"gptsovits", "gpt-sovits", "gpt_sovits"}:
        return GptSoVitsService(root_dir=root_dir, config=config)

    return PlaceholderTTSService(
        provider=provider,
        output_format=config.get("tts_output_format", "wav"),
        default_voice=config.get("tts_voice", "aili"),
    )


class PlaceholderTTSService:
    def __init__(self, provider: str = "none", output_format: str = "wav", default_voice: str = "aili") -> None:
        self.provider = str(provider or "none").strip().lower() or "none"
        self.output_format = _normalize_output_format(output_format)
        self.default_voice = str(default_voice or "aili").strip() or "aili"

    def capabilities(self) -> Dict[str, Any]:
        return {
            "available": False,
            "provider": self.provider,
            "default_voice": self.default_voice,
            "output_format": self.output_format,
            "supports_audio_payload": True,
            "supports_lip_sync_payload": True,
            "supports_sentence_streaming": False,
            "status": "reserved",
            "response_fields": [
                "audio_base64",
                "audio_format",
                "duration_seconds",
                "lip_sync",
                "lip_sync_format",
            ],
        }

    async def synthesize(
        self,
        text: str,
        voice: Optional[str] = None,
        thread_id: Optional[str] = None,
        user_id: Optional[str] = None,
        options: Optional[Dict[str, Any]] = None,
    ) -> TTSResult:
        _ = voice
        _ = thread_id
        _ = user_id
        _ = options
        normalized_text = str(text or "").strip()
        if not normalized_text:
            raise TTSServiceUnavailableError("text is required")

        raise TTSServiceUnavailableError(
            "TTS provider is not configured yet. "
            "The /tts route and Unity audio/lip-sync envelope are reserved for the upcoming real TTS pipeline."
        )


class IndexTTSService:
    def __init__(self, root_dir: Path, config: Dict[str, Any]) -> None:
        self.root_dir = Path(root_dir)
        self.config = dict(config)
        self.provider = "indextts"
        self.default_voice = str(self.config.get("tts_voice", "aili-main") or "aili-main").strip() or "aili-main"
        self.output_format = _normalize_output_format(self.config.get("tts_output_format", "wav"))
        self.api_url = str(self.config.get("indextts_api_url", "") or "").strip()
        self.api_key = str(self.config.get("indextts_api_key", "") or "").strip()
        self.timeout_seconds = max(10, int(self.config.get("indextts_timeout_seconds", 90) or 90))
        self.auth_scheme = str(self.config.get("indextts_auth_scheme", "bearer") or "bearer").strip().lower() or "bearer"
        self.voice_profiles_path = self._resolve_voice_profiles_path(self.config.get("voice_profiles_path", "voice_profiles.json"))
        self.voice_profiles = self._load_voice_profiles()

    def capabilities(self) -> Dict[str, Any]:
        configured = bool(self.api_url) and not _looks_like_placeholder(self.api_url)
        usable_key = bool(self.api_key) and not _looks_like_placeholder(self.api_key)
        default_profile = self.voice_profiles.get(self.default_voice)
        voice_ready = default_profile is not None and not self._profile_has_placeholders(default_profile)
        available = configured and usable_key and voice_ready
        return {
            "available": available,
            "provider": self.provider,
            "default_voice": self.default_voice,
            "default_voice_mode": self._describe_voice_profile_mode(default_profile),
            "output_format": self.output_format,
            "status": "ready" if available else "configuration_required",
            "voice_profiles_path": str(self.voice_profiles_path),
            "voice_profile_count": len(self.voice_profiles),
            "configured": configured,
            "api_key_configured": usable_key,
            "default_voice_ready": voice_ready,
            "supports_audio_payload": True,
            "supports_lip_sync_payload": True,
            "supports_sentence_streaming": True,
            "response_fields": [
                "audio_base64",
                "audio_format",
                "duration_seconds",
                "lip_sync",
                "lip_sync_format",
            ],
        }

    async def synthesize(
        self,
        text: str,
        voice: Optional[str] = None,
        thread_id: Optional[str] = None,
        user_id: Optional[str] = None,
        options: Optional[Dict[str, Any]] = None,
    ) -> TTSResult:
        normalized_text = str(text or "").strip()
        if not normalized_text:
            raise TTSServiceUnavailableError("text is required")

        if not self.api_url or _looks_like_placeholder(self.api_url):
            raise TTSServiceUnavailableError("IndexTTS API URL is not configured.")
        if not self.api_key or _looks_like_placeholder(self.api_key):
            raise TTSServiceUnavailableError("IndexTTS API key is not configured.")

        voice_profile = self._resolve_voice_profile(voice)
        request_options = dict(options or {})
        payload = self._build_payload(normalized_text, voice_profile, thread_id, user_id, request_options)
        headers = self._build_headers()

        timeout = aiohttp.ClientTimeout(total=self.timeout_seconds)
        async with aiohttp.ClientSession(timeout=timeout) as session:
            async with session.post(self.api_url, headers=headers, json=payload) as response:
                response_bytes = await response.read()
                content_type = str(response.headers.get("Content-Type", "")).strip().lower()
                if response.status >= 400:
                    error_body = response_bytes.decode("utf-8", errors="replace").strip()
                    raise TTSServiceUnavailableError(
                        f"IndexTTS request failed with HTTP {response.status}: {error_body or 'empty response body'}"
                    )

                if content_type.startswith("audio/"):
                    return TTSResult(
                        text=normalized_text,
                        audio_bytes=response_bytes,
                        audio_format=_guess_audio_format(content_type, voice_profile.output_format or self.output_format),
                        duration_seconds=None,
                    )

                try:
                    response_payload = json.loads(response_bytes.decode("utf-8"))
                except Exception as exception:
                    raise TTSServiceUnavailableError(
                        f"IndexTTS returned an unsupported response body: {exception}"
                    ) from exception

            audio_bytes, audio_format = await self._extract_audio(session, response_payload, voice_profile.output_format)
            if not audio_bytes:
                raise TTSServiceUnavailableError("IndexTTS did not return usable audio data.")

            duration_seconds = _coerce_float(
                _find_first_field(
                    response_payload,
                    ("duration_seconds", "duration", "audio_duration", "audioDuration"),
                )
            )
            lip_sync = _find_first_field(response_payload, ("lip_sync", "lipSync"))
            lip_sync_format = _find_first_field(response_payload, ("lip_sync_format", "lipSyncFormat"))

            return TTSResult(
                text=normalized_text,
                audio_bytes=audio_bytes,
                audio_format=audio_format,
                duration_seconds=duration_seconds,
                lip_sync=str(lip_sync).strip() if isinstance(lip_sync, str) and lip_sync.strip() else None,
                lip_sync_format=str(lip_sync_format).strip() if isinstance(lip_sync_format, str) and lip_sync_format.strip() else None,
            )

    def _resolve_voice_profiles_path(self, configured_path: Any) -> Path:
        candidate = Path(str(configured_path or "voice_profiles.json").strip() or "voice_profiles.json")
        if candidate.is_absolute():
            return candidate
        return (self.root_dir / candidate).resolve()

    def _load_voice_profiles(self) -> Dict[str, VoiceProfile]:
        raw_profiles = _read_json_file(self.voice_profiles_path)
        profiles: Dict[str, VoiceProfile] = {}
        for voice_id, raw_profile in raw_profiles.items():
            if not isinstance(raw_profile, dict):
                continue

            normalized_voice_id = str(voice_id or "").strip()
            if not normalized_voice_id:
                continue

            extra_body = raw_profile.get("extra_body")
            profiles[normalized_voice_id] = VoiceProfile(
                voice_id=normalized_voice_id,
                name=str(raw_profile.get("name", normalized_voice_id) or normalized_voice_id).strip() or normalized_voice_id,
                api_url=str(raw_profile.get("api_url", "") or "").strip(),
                model_id=str(raw_profile.get("model_id", "") or "").strip(),
                speaker_id=str(raw_profile.get("speaker_id", raw_profile.get("voice_id", "")) or "").strip(),
                output_format=_normalize_output_format(raw_profile.get("output_format", self.output_format), self.output_format),
                speed=_coerce_float(raw_profile.get("speed")),
                emotion=str(raw_profile.get("emotion", "") or "").strip(),
                text_lang=str(raw_profile.get("text_lang", "") or "").strip(),
                prompt_lang=str(raw_profile.get("prompt_lang", "") or "").strip(),
                extra_body=dict(extra_body) if isinstance(extra_body, dict) else {},
            )
        return profiles

    def _resolve_voice_profile(self, requested_voice: Optional[str]) -> VoiceProfile:
        resolved_voice_id = str(requested_voice or self.default_voice).strip() or self.default_voice
        profile = self.voice_profiles.get(resolved_voice_id)
        if profile is None:
            raise TTSServiceUnavailableError(
                f"Voice profile '{resolved_voice_id}' was not found in {self.voice_profiles_path.name}."
            )
        if self._profile_has_placeholders(profile):
            raise TTSServiceUnavailableError(
                f"Voice profile '{resolved_voice_id}' is incomplete. Configure either model_id/voice_id "
                f"or a prompt-audio reference inside extra_body."
            )
        return profile

    def _profile_has_placeholders(self, profile: VoiceProfile) -> bool:
        if self._profile_uses_prompt_audio(profile):
            return False
        return _looks_like_placeholder(profile.model_id) or _looks_like_placeholder(profile.speaker_id)

    def _profile_uses_prompt_audio(self, profile: VoiceProfile) -> bool:
        for field_name in PROMPT_AUDIO_PROFILE_FIELDS:
            candidate = profile.extra_body.get(field_name)
            if isinstance(candidate, str) and candidate.strip() and not _looks_like_placeholder(candidate):
                return True
        return False

    def _describe_voice_profile_mode(self, profile: Optional[VoiceProfile]) -> str:
        if profile is None:
            return "missing"
        if self._profile_uses_prompt_audio(profile):
            return "prompt_audio"
        return "model_voice_id"

    def _build_headers(self) -> Dict[str, str]:
        headers = {
            "Accept": "application/json, audio/*",
            "Content-Type": "application/json",
        }
        if self.auth_scheme == "bearer":
            headers["Authorization"] = f"Bearer {self.api_key}"
        elif self.auth_scheme == "x-api-key":
            headers["X-API-Key"] = self.api_key
        elif self.auth_scheme == "authorization":
            headers["Authorization"] = self.api_key
        return headers

    def _build_payload(
        self,
        text: str,
        voice_profile: VoiceProfile,
        thread_id: Optional[str],
        user_id: Optional[str],
        options: Dict[str, Any],
    ) -> Dict[str, Any]:
        requested_speed = _coerce_float(options.get("speed"))
        requested_format = _normalize_output_format(
            options.get("audio_format") or options.get("format"),
            voice_profile.output_format or self.output_format,
        )
        payload: Dict[str, Any] = {
            "text": text,
            "voice": voice_profile.voice_id,
            "output_format": requested_format,
            "stream": False,
            "metadata": {
                "thread_id": str(thread_id or "").strip(),
                "user_id": str(user_id or "").strip(),
            },
        }

        if voice_profile.model_id and not _looks_like_placeholder(voice_profile.model_id):
            payload["model_id"] = voice_profile.model_id
        if voice_profile.speaker_id and not _looks_like_placeholder(voice_profile.speaker_id):
            payload["voice_id"] = voice_profile.speaker_id

        if requested_speed is not None:
            payload["speed"] = requested_speed
        elif voice_profile.speed is not None:
            payload["speed"] = voice_profile.speed

        requested_emotion = str(options.get("emotion", "") or "").strip()
        if requested_emotion:
            payload["emotion"] = requested_emotion
        elif voice_profile.emotion:
            payload["emotion"] = voice_profile.emotion

        for key, value in voice_profile.extra_body.items():
            if key not in payload and value is not None:
                payload[key] = value

        return payload

    async def _extract_audio(
        self,
        session: aiohttp.ClientSession,
        payload: Dict[str, Any],
        fallback_format: str,
    ) -> Tuple[bytes, str]:
        audio_value = _find_first_field(
            payload,
            (
                "audio_base64",
                "audio",
                "audio_data",
                "audioData",
                "wav_base64",
                "wav",
            ),
        )
        if audio_value is not None:
            audio_bytes, detected_format = _decode_audio_value(audio_value, fallback_format)
            if audio_bytes:
                return audio_bytes, detected_format

        audio_url = _find_first_field(payload, ("audio_url", "audioUrl", "download_url", "downloadUrl", "url"))
        if isinstance(audio_url, str) and audio_url.strip().startswith(("http://", "https://")):
            async with session.get(audio_url.strip(), headers=self._build_headers()) as response:
                response_bytes = await response.read()
                if response.status >= 400:
                    raise TTSServiceUnavailableError(
                        f"IndexTTS audio download failed with HTTP {response.status}."
                    )
                return response_bytes, _guess_audio_format(response.headers.get("Content-Type", ""), fallback_format)

        return b"", _normalize_output_format(fallback_format)


class GptSoVitsService:
    def __init__(self, root_dir: Path, config: Dict[str, Any]) -> None:
        self.root_dir = Path(root_dir)
        self.config = dict(config)
        self.provider = "gptsovits"
        self.default_voice = str(self.config.get("tts_voice", "aili-main") or "aili-main").strip() or "aili-main"
        self.output_format = _normalize_output_format(self.config.get("tts_output_format", "wav"))
        self.api_key = str(self.config.get("gptsovits_api_key", "") or "").strip()
        self.timeout_seconds = max(10, int(self.config.get("gptsovits_timeout_seconds", 90) or 90))
        self.auth_scheme = str(self.config.get("gptsovits_auth_scheme", "bearer") or "bearer").strip().lower() or "bearer"
        self.voice_profiles_path = self._resolve_voice_profiles_path(self.config.get("voice_profiles_path", "voice_profiles.json"))
        self.voice_profiles = self._load_voice_profiles()

    def capabilities(self) -> Dict[str, Any]:
        default_profile = self.voice_profiles.get(self.default_voice)
        api_key_configured = bool(self.api_key) and not _looks_like_placeholder(self.api_key)
        default_voice_ready = default_profile is not None and not self._profile_has_placeholders(default_profile)
        available = api_key_configured and default_voice_ready
        return {
            "available": available,
            "provider": self.provider,
            "default_voice": self.default_voice,
            "default_voice_mode": "remote_api",
            "output_format": self.output_format,
            "status": "ready" if available else "configuration_required",
            "voice_profiles_path": str(self.voice_profiles_path),
            "voice_profile_count": len(self.voice_profiles),
            "api_key_configured": api_key_configured,
            "default_voice_ready": default_voice_ready,
            "supports_audio_payload": True,
            "supports_lip_sync_payload": True,
            "supports_sentence_streaming": True,
            "response_fields": [
                "audio_base64",
                "audio_format",
                "duration_seconds",
                "lip_sync",
                "lip_sync_format",
            ],
        }

    async def synthesize(
        self,
        text: str,
        voice: Optional[str] = None,
        thread_id: Optional[str] = None,
        user_id: Optional[str] = None,
        options: Optional[Dict[str, Any]] = None,
    ) -> TTSResult:
        normalized_text = str(text or "").strip()
        if not normalized_text:
            raise TTSServiceUnavailableError("text is required")

        if not self.api_key or _looks_like_placeholder(self.api_key):
            raise TTSServiceUnavailableError("GPT-SoVITS API key is not configured.")

        voice_profile = self._resolve_voice_profile(voice)
        request_options = dict(options or {})
        payload = self._build_payload(normalized_text, voice_profile, thread_id, user_id, request_options)
        headers = self._build_headers()

        timeout = aiohttp.ClientTimeout(total=self.timeout_seconds)
        async with aiohttp.ClientSession(timeout=timeout) as session:
            async with session.post(voice_profile.api_url, headers=headers, json=payload) as response:
                response_bytes = await response.read()
                content_type = str(response.headers.get("Content-Type", "")).strip().lower()
                if response.status >= 400:
                    error_body = response_bytes.decode("utf-8", errors="replace").strip()
                    raise TTSServiceUnavailableError(
                        f"GPT-SoVITS request failed with HTTP {response.status}: {error_body or 'empty response body'}"
                    )

                if content_type.startswith("audio/"):
                    return TTSResult(
                        text=normalized_text,
                        audio_bytes=response_bytes,
                        audio_format=_guess_audio_format(content_type, voice_profile.output_format or self.output_format),
                        duration_seconds=None,
                    )

                try:
                    response_payload = json.loads(response_bytes.decode("utf-8"))
                except Exception as exception:
                    raise TTSServiceUnavailableError(
                        f"GPT-SoVITS returned an unsupported response body: {exception}"
                    ) from exception

            success_value = response_payload.get("success") if isinstance(response_payload, dict) else None
            if success_value is False:
                error_message = _find_first_field(response_payload, ("error", "message", "detail"))
                raise TTSServiceUnavailableError(str(error_message or "GPT-SoVITS synthesis failed."))

            fallback_format = _normalize_output_format(
                _find_first_field(response_payload, ("audio_format", "format", "media_type")),
                voice_profile.output_format or self.output_format,
            )
            audio_bytes, audio_format = await self._extract_audio(session, response_payload, fallback_format)
            if not audio_bytes:
                raise TTSServiceUnavailableError("GPT-SoVITS did not return usable audio data.")

            duration_seconds = _coerce_float(
                _find_first_field(
                    response_payload,
                    ("duration_seconds", "duration", "audio_duration", "audioDuration"),
                )
            )
            lip_sync = _find_first_field(response_payload, ("lip_sync", "lipSync"))
            lip_sync_format = _find_first_field(response_payload, ("lip_sync_format", "lipSyncFormat"))

            return TTSResult(
                text=normalized_text,
                audio_bytes=audio_bytes,
                audio_format=audio_format,
                duration_seconds=duration_seconds,
                lip_sync=str(lip_sync).strip() if isinstance(lip_sync, str) and lip_sync.strip() else None,
                lip_sync_format=str(lip_sync_format).strip() if isinstance(lip_sync_format, str) and lip_sync_format.strip() else None,
            )

    def _resolve_voice_profiles_path(self, configured_path: Any) -> Path:
        candidate = Path(str(configured_path or "voice_profiles.json").strip() or "voice_profiles.json")
        if candidate.is_absolute():
            return candidate
        return (self.root_dir / candidate).resolve()

    def _load_voice_profiles(self) -> Dict[str, VoiceProfile]:
        raw_profiles = _read_json_file(self.voice_profiles_path)
        profiles: Dict[str, VoiceProfile] = {}
        for voice_id, raw_profile in raw_profiles.items():
            if not isinstance(raw_profile, dict):
                continue

            normalized_voice_id = str(voice_id or "").strip()
            if not normalized_voice_id:
                continue

            extra_body = raw_profile.get("extra_body")
            profiles[normalized_voice_id] = VoiceProfile(
                voice_id=normalized_voice_id,
                name=str(raw_profile.get("name", normalized_voice_id) or normalized_voice_id).strip() or normalized_voice_id,
                api_url=str(raw_profile.get("api_url", "") or "").strip(),
                model_id=str(raw_profile.get("model_id", "") or "").strip(),
                speaker_id=str(raw_profile.get("speaker_id", raw_profile.get("voice_id", "")) or "").strip(),
                output_format=_normalize_output_format(raw_profile.get("output_format", self.output_format), self.output_format),
                speed=_coerce_float(raw_profile.get("speed")),
                emotion=str(raw_profile.get("emotion", "") or "").strip(),
                text_lang=str(raw_profile.get("text_lang", "zh") or "zh").strip() or "zh",
                prompt_lang=str(raw_profile.get("prompt_lang", "zh") or "zh").strip() or "zh",
                extra_body=dict(extra_body) if isinstance(extra_body, dict) else {},
            )
        return profiles

    def _resolve_voice_profile(self, requested_voice: Optional[str]) -> VoiceProfile:
        resolved_voice_id = str(requested_voice or self.default_voice).strip() or self.default_voice
        profile = self.voice_profiles.get(resolved_voice_id)
        if profile is None:
            raise TTSServiceUnavailableError(
                f"Voice profile '{resolved_voice_id}' was not found in {self.voice_profiles_path.name}."
            )
        if self._profile_has_placeholders(profile):
            raise TTSServiceUnavailableError(
                f"Voice profile '{resolved_voice_id}' is incomplete. Configure api_url for the AutoDL GPT-SoVITS /tts endpoint."
            )
        return profile

    def _profile_has_placeholders(self, profile: VoiceProfile) -> bool:
        return not profile.api_url or _looks_like_placeholder(profile.api_url)

    def _build_headers(self) -> Dict[str, str]:
        headers = {
            "Accept": "application/json, audio/*",
            "Content-Type": "application/json",
        }
        if self.auth_scheme == "bearer":
            headers["Authorization"] = f"Bearer {self.api_key}"
        elif self.auth_scheme == "x-api-key":
            headers["X-API-Key"] = self.api_key
        elif self.auth_scheme == "authorization":
            headers["Authorization"] = self.api_key
        return headers

    def _build_payload(
        self,
        text: str,
        voice_profile: VoiceProfile,
        thread_id: Optional[str],
        user_id: Optional[str],
        options: Dict[str, Any],
    ) -> Dict[str, Any]:
        requested_speed = _coerce_float(options.get("speed"))
        requested_format = _normalize_output_format(
            options.get("audio_format") or options.get("format"),
            voice_profile.output_format or self.output_format,
        )
        payload: Dict[str, Any] = {
            "text": text,
            "voice": voice_profile.voice_id,
            "output_format": requested_format,
            "text_lang": str(options.get("text_lang") or voice_profile.text_lang or "zh").strip() or "zh",
            "prompt_lang": str(options.get("prompt_lang") or voice_profile.prompt_lang or "zh").strip() or "zh",
            "stream": False,
            "metadata": {
                "thread_id": str(thread_id or "").strip(),
                "user_id": str(user_id or "").strip(),
            },
        }

        if requested_speed is not None:
            payload["speed"] = requested_speed
        elif voice_profile.speed is not None:
            payload["speed"] = voice_profile.speed

        requested_emotion = str(options.get("emotion", "") or "").strip()
        if requested_emotion:
            payload["emotion"] = requested_emotion
        elif voice_profile.emotion:
            payload["emotion"] = voice_profile.emotion

        for key, value in voice_profile.extra_body.items():
            if key not in payload and value is not None:
                payload[key] = value

        return payload

    async def _extract_audio(
        self,
        session: aiohttp.ClientSession,
        payload: Dict[str, Any],
        fallback_format: str,
    ) -> Tuple[bytes, str]:
        audio_value = _find_first_field(
            payload,
            (
                "audio_base64",
                "audio",
                "audio_data",
                "audioData",
                "wav_base64",
                "wav",
            ),
        )
        if audio_value is not None:
            audio_bytes, detected_format = _decode_audio_value(audio_value, fallback_format)
            if audio_bytes:
                return audio_bytes, detected_format

        audio_url = _find_first_field(payload, ("audio_url", "audioUrl", "download_url", "downloadUrl", "url"))
        if isinstance(audio_url, str) and audio_url.strip().startswith(("http://", "https://")):
            async with session.get(audio_url.strip(), headers=self._build_headers()) as response:
                response_bytes = await response.read()
                if response.status >= 400:
                    raise TTSServiceUnavailableError(
                        f"GPT-SoVITS audio download failed with HTTP {response.status}."
                    )
                return response_bytes, _guess_audio_format(response.headers.get("Content-Type", ""), fallback_format)

        return b"", _normalize_output_format(fallback_format)
