from __future__ import annotations

import base64
import binascii
import io
import json
import logging
import math
import re
import unicodedata
import wave
from array import array
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional, Sequence, Tuple

import aiohttp


PLACEHOLDER_TTS_VALUES = {
    "",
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
PROMPT_TEXT_PROFILE_FIELDS = ("prompt_text",)
REFERENCE_PROFILES_FIELD = "reference_profiles"
REFERENCE_PROFILE_AUDIO_FIELDS = (
    "ref_audio_path",
    "reference_audio_path",
    "prompt_audio_path",
    "speaker_audio_path",
    "remote_path",
)
REFERENCE_PROFILE_PROMPT_TEXT_FIELDS = ("prompt_text", "text")
REFERENCE_PROFILE_KEY_ALIASES = {
    "正常陈述": "normal",
    "普通": "normal",
    "疑问": "question",
    "问句": "question",
    "感叹": "exclaim",
    "开心": "happy",
    "长句说明": "long",
    "长句": "long",
    "轻声收尾": "soft_tail",
    "收尾": "soft_tail",
    "弱起音": "soft_start",
    "起音": "soft_start",
}
REFERENCE_SELECTOR_LONG_CJK_CHARACTERS = 28
REFERENCE_SELECTOR_LONG_TOTAL_CHARACTERS = 44
REFERENCE_SELECTOR_QUESTION_SUFFIXES = ("吗", "嘛", "么", "是不是", "对吗", "好吗")
REFERENCE_SELECTOR_SOFT_START_PREFIXES = ("嗯", "唔", "啊", "哎呀", "那个", "这个", "来嘛", "怎么样")
REFERENCE_SELECTOR_SOFT_TAIL_SUFFIXES = ("呢", "哦", "呀", "啦", "哟", "喔", "嘛")
REFERENCE_SELECTOR_HAPPY_MARKERS = ("开心", "高兴", "喜欢", "满足", "可爱", "太好了", "好耶", "真好")
DEFAULT_REFERENCE_PROFILE_ALIASES = {"default", "voice_default", "profile_default", "base"}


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
    reference_profiles: Dict[str, Dict[str, Any]] = field(default_factory=dict)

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
            "reference_profiles": {key: dict(value) for key, value in self.reference_profiles.items()},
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


def normalize_tts_audio_result(result: Optional[TTSResult]) -> Optional[TTSResult]:
    if result is None or _normalize_output_format(result.audio_format) != "wav":
        return result

    normalized_audio = _normalize_wav_headroom(result.audio_bytes, result.audio_format)
    if normalized_audio == result.audio_bytes:
        return result

    return replace(result, audio_bytes=normalized_audio)


def append_wav_silence_to_result(result: TTSResult, silence_seconds: float) -> TTSResult:
    if result is None or silence_seconds <= 0.0 or _normalize_output_format(result.audio_format) != "wav":
        return result

    appended_audio, added_duration, total_duration = _append_wav_silence(result.audio_bytes, silence_seconds)
    if appended_audio is result.audio_bytes:
        return result

    duration_seconds = result.duration_seconds
    if duration_seconds is not None:
        duration_seconds += added_duration
    elif total_duration > 0.0:
        duration_seconds = total_duration

    return replace(result, audio_bytes=appended_audio, duration_seconds=duration_seconds)


def _append_wav_silence(audio_bytes: bytes, silence_seconds: float) -> Tuple[bytes, float, float]:
    if not audio_bytes or silence_seconds <= 0.0:
        return audio_bytes, 0.0, 0.0

    try:
        with wave.open(io.BytesIO(audio_bytes), "rb") as source:
            params = source.getparams()
            sample_rate = source.getframerate()
            channels = source.getnchannels()
            sample_width = source.getsampwidth()
            if sample_rate <= 0 or channels <= 0 or sample_width <= 0 or source.getcomptype() != "NONE":
                return audio_bytes, 0.0, 0.0
            source_frames = source.getnframes()
            frames = source.readframes(source_frames)
    except Exception:
        return audio_bytes, 0.0, 0.0

    silence_frames = max(1, int(round(sample_rate * silence_seconds)))
    silence_bytes = b"\x00" * silence_frames * channels * sample_width
    output = io.BytesIO()
    try:
        with wave.open(output, "wb") as target:
            target.setparams(params)
            target.writeframes(frames)
            target.writeframes(silence_bytes)
    except Exception:
        return audio_bytes, 0.0, 0.0

    added_duration = silence_frames / float(sample_rate)
    total_duration = (source_frames + silence_frames) / float(sample_rate)
    return output.getvalue(), added_duration, total_duration


def _is_cjk_character(value: str) -> bool:
    if not value:
        return False

    code_point = ord(value)
    return (
        0x3400 <= code_point <= 0x4DBF
        or 0x4E00 <= code_point <= 0x9FFF
        or 0xF900 <= code_point <= 0xFAFF
    )


def _looks_like_chinese_text_lang(value: str) -> bool:
    normalized = str(value or "").strip().lower()
    return normalized in {"zh", "zh-cn", "zh_cn", "zh-hans", "all_zh"}


def _resolve_text_lang_for_input(text: str, configured_text_lang: str) -> str:
    normalized_configured_lang = str(configured_text_lang or "").strip().lower() or "zh"
    if not _looks_like_chinese_text_lang(normalized_configured_lang):
        return normalized_configured_lang

    normalized_text = str(text or "").strip()
    if not normalized_text:
        return normalized_configured_lang

    latin_letter_count = sum(1 for character in normalized_text if character.isascii() and character.isalpha())
    cjk_character_count = sum(1 for character in normalized_text if _is_cjk_character(character))
    english_words = re.findall(r"[A-Za-z]{2,}", normalized_text)
    if cjk_character_count == 0 and latin_letter_count >= 6 and len(english_words) >= 2:
        return "en"

    return normalized_configured_lang


def _normalize_text_for_tts_provider(text: str) -> str:
    normalized = str(text or "").strip()
    if not normalized:
        return ""

    pieces: List[str] = []
    previous_was_space = False
    for character in normalized:
        if character.isspace() or unicodedata.category(character).startswith("P"):
            if not previous_was_space:
                pieces.append(" ")
                previous_was_space = True
            continue

        pieces.append(character)
        previous_was_space = False

    return "".join(pieces).strip()


PRIMARY_STREAM_SEGMENT_PATTERN = re.compile(r'.+?(?:[。！？!?；;]+["”’」』）)\]]*|[\r\n]+|$)', re.S)
# Clause-level punctuation is a poor streaming boundary because each chunk is synthesized
# and played as a fresh clip. Sentence-ending punctuation remains a boundary, but the
# punctuation itself is stripped before provider synthesis.
MAX_STREAM_SEGMENT_CHARACTERS = 140
TTS_AUDIO_HEADROOM_PEAK = 0.92
WAV_DECLIP_THRESHOLD = 0.999
WAV_NOISE_GATE_FRAME_SECONDS = 0.01
WAV_NOISE_GATE_ACTIVATION_RATIO = 0.28
WAV_NOISE_GATE_MIN_RMS = 0.003
WAV_NOISE_GATE_MIN_THRESHOLD = 56
WAV_NOISE_GATE_MAX_THRESHOLD = 240
WAV_NOISE_GATE_PEAK_RATIO = 0.006
WAV_NOISE_GATE_SOFT_KNEE_MULTIPLIER = 2.6
WAV_NOISE_GATE_FLOOR_GAIN = 0.0
WAV_HIGHPASS_CUTOFF_HZ = 75.0
WAV_DEBUZZ_LOWPASS_CUTOFF_HZ = 7200.0
WAV_QUIET_GAP_MIN_SPEECH_RMS = 0.02
WAV_QUIET_GAP_THRESHOLD_RATIO = 0.14
WAV_QUIET_GAP_MAX_THRESHOLD = 0.03
WAV_QUIET_GAP_FADE_SECONDS = 0.004
WAV_TRAILING_BUZZ_MAX_SECONDS = 0.018
WAV_TRAILING_BUZZ_MIN_SAMPLES = 12
# Sentence-ending electrical tails can be noticeably louder than the quiet gap/static
# artifacts we suppress elsewhere because the model may emit a short release burst
# right after voiced speech. Keep this bounded, but allow enough headroom to catch
# the obviously synthetic tail the user still hears at sentence ends, including the
# very short double-tap "zizi" clicks that can trail the final syllable.
WAV_TRAILING_BUZZ_MAX_RMS_RATIO = 0.5
WAV_TRAILING_BUZZ_MAX_PEAK_RATIO = 0.18
WAV_TRAILING_BUZZ_MIN_ZERO_CROSSING_RATIO = 0.22
WAV_TRAILING_BUZZ_MIN_DC_RATIO = 0.65
WAV_TRAILING_BUZZ_FADE_SECONDS = 0.0025
WAV_LEADING_STATIC_MAX_SECONDS = 0.22
WAV_LEADING_STATIC_MIN_SPEECH_RMS = 0.018
WAV_LEADING_STATIC_FADE_SECONDS = 0.004
WAV_LEADING_SUBFRAME_STATIC_MAX_SECONDS = 0.012
WAV_LEADING_SUBFRAME_STATIC_MIN_SAMPLES = 12
WAV_LEADING_SUBFRAME_STATIC_CONTEXT_SECONDS = 0.008
WAV_LEADING_SUBFRAME_STATIC_MAX_RELATIVE_RMS = 0.18
WAV_LEADING_SUBFRAME_STATIC_MAX_RELATIVE_PEAK = 0.24
WAV_LEADING_SUBFRAME_STATIC_STEP_SAMPLES = 4
WAV_LEADING_LOUD_BUZZ_SCAN_SECONDS = 0.34
WAV_LEADING_LOUD_BUZZ_MAX_SECONDS = 0.12
WAV_LEADING_LOUD_BUZZ_CONTEXT_SECONDS = 0.04
WAV_LEADING_LOUD_BUZZ_MIN_SECONDS = 0.004
WAV_LEADING_LOUD_BUZZ_STEP_SECONDS = 0.002
WAV_LEADING_LOUD_BUZZ_MIN_RMS = 0.045
WAV_LEADING_LOUD_BUZZ_MIN_PEAK = 12000
WAV_LEADING_LOUD_BUZZ_CLIPPED_PEAK = 30000
WAV_LEADING_LOUD_BUZZ_CLIPPED_MIN_RMS = 0.08
WAV_LEADING_LOUD_BUZZ_MIN_ZERO_CROSSING_RATIO = 0.18
WAV_LEADING_LOUD_BUZZ_MAX_CONTEXT_ZERO_CROSSING_RATIO = 0.18
WAV_LEADING_LOUD_BUZZ_FADE_SECONDS = 0.004
WAV_SPEECHLIKE_SPAN_MIN_RMS = 0.006
WAV_SPEECHLIKE_SPAN_MIN_PEAK = 220
WAV_SPEECHLIKE_SPAN_MAX_ZERO_CROSSING_RATIO = 0.12
WAV_SPEECHLIKE_SPAN_MIN_RELATIVE_RMS = 0.08
WAV_BOUNDARY_BUZZ_MAX_SECONDS = 0.008
WAV_BOUNDARY_BUZZ_MIN_SAMPLES = 24
WAV_BOUNDARY_BUZZ_CONTEXT_SECONDS = 0.008
WAV_BOUNDARY_BUZZ_STEP_SECONDS = 0.00075
WAV_BOUNDARY_BUZZ_FADE_SECONDS = 0.0015
WAV_BOUNDARY_BUZZ_MIN_ZERO_CROSSING_RATIO = 0.22
WAV_BOUNDARY_BUZZ_MAX_RELATIVE_RMS = 0.9
WAV_BOUNDARY_BUZZ_MAX_RELATIVE_PEAK = 0.92
WAV_BOUNDARY_BUZZ_CONTEXT_MAX_ZERO_CROSSING_RATIO = 0.18
WAV_BOUNDARY_BUZZ_EXTENSION_MIN_ZERO_CROSSING_RATIO = 0.9
WAV_BOUNDARY_BUZZ_EXTENSION_MAX_PEAK_RATIO = 1.12
WAV_BOUNDARY_IMPULSE_ACTIVITY_THRESHOLD = 180
WAV_BOUNDARY_IMPULSE_MAX_ACTIVE_RATIO = 0.42
WAV_BOUNDARY_IMPULSE_MIN_RUNS = 2
WAV_BOUNDARY_IMPULSE_MIN_CONTEXT_RMS = 0.035
WAV_BOUNDARY_IMPULSE_MIN_PEAK = 1200
WAV_BOUNDARY_IMPULSE_MIN_RELATIVE_PEAK = 1.35
WAV_BOUNDARY_IMPULSE_MAX_ZERO_CROSSING_RATIO = 0.12
WAV_PRE_PAUSE_TAIL_BUZZ_MIN_GAP_SECONDS = 0.006
WAV_INTERNAL_BOUNDARY_ARTIFACT_ACTIVE_THRESHOLD = 180
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_PRE_GAP_SECONDS = 0.012
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_POST_GAP_SECONDS = 0.012
WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_INTERNAL_GAP_SECONDS = 0.065
WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_REGION_SECONDS = 0.22
WAV_INTERNAL_BOUNDARY_ARTIFACT_SHORT_REGION_SECONDS = 0.09
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_SECONDS = 0.08
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_RMS = 0.03
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_PEAK = 900
WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_RELATIVE_RMS = 0.55
WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_DIFF_ENERGY_RATIO = 0.45
WAV_INTERNAL_BOUNDARY_TINY_CLICK_MAX_SECONDS = 0.0006
WAV_INTERNAL_BOUNDARY_TINY_CLICK_MIN_LEFT_CONTEXT_SECONDS = 0.018
WAV_INTERNAL_BOUNDARY_TINY_CLICK_MIN_PEAK = 12000
WAV_DELAYED_TRAILING_ARTIFACT_ACTIVE_THRESHOLD = 180
WAV_DELAYED_TRAILING_ARTIFACT_MIN_PRE_GAP_SECONDS = 0.012
WAV_DELAYED_TRAILING_ARTIFACT_MAX_INTERNAL_GAP_SECONDS = 0.04
WAV_DELAYED_TRAILING_ARTIFACT_MIN_PADDING_SECONDS = 0.08
WAV_DELAYED_TRAILING_ARTIFACT_MAX_REGION_SECONDS = 0.12
WAV_DELAYED_TRAILING_ARTIFACT_MAX_ACTIVE_SECONDS = 0.06
WAV_DELAYED_TRAILING_ARTIFACT_MAX_EXTENDED_ACTIVE_SECONDS = 0.10
WAV_DELAYED_TRAILING_ARTIFACT_MIN_CONTEXT_RMS = 0.018
WAV_DELAYED_TRAILING_ARTIFACT_MIN_PEAK = 900
WAV_DELAYED_TRAILING_ARTIFACT_MIN_DIFF_ENERGY_RATIO = 0.30
WAV_ACTIVE_SPEECH_SPAN_MIN_SAMPLES = 32
WAV_ACTIVE_SPEECH_SPAN_GAP_SAMPLES = 12
WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD = 48
WAV_ACTIVE_SPEECH_SPAN_MIN_RMS = 0.01
WAV_HIGHPASS_ACTIVE_SPAN_MIN_SECONDS = 0.012


def split_text_for_streaming(text: str) -> List[str]:
    normalized = str(text or "").replace("\r\n", "\n").replace("\r", "\n").strip()
    if not normalized:
        return []

    resolved_segments: List[str] = []
    paragraphs = [paragraph.strip() for paragraph in normalized.split("\n") if paragraph.strip()]
    if not paragraphs:
        paragraphs = [normalized]

    for paragraph in paragraphs:
        primary_segments = _split_segments_with_pattern(paragraph, PRIMARY_STREAM_SEGMENT_PATTERN)
        if not primary_segments:
            primary_segments = [paragraph]

        for segment in primary_segments:
            if len(segment) <= MAX_STREAM_SEGMENT_CHARACTERS:
                resolved_segments.append(segment)
                continue

            resolved_segments.extend(_split_long_stream_segment(segment, MAX_STREAM_SEGMENT_CHARACTERS))

    return [segment for segment in (value.strip() for value in resolved_segments) if segment]


def _split_segments_with_pattern(text: str, pattern: re.Pattern[str]) -> List[str]:
    segments: List[str] = []
    for match in pattern.finditer(text):
        value = str(match.group(0) or "").strip()
        if value:
            segments.append(value)
    return segments


def _pack_short_stream_segments(segments: Sequence[str], max_characters: int) -> List[str]:
    packed_segments: List[str] = []
    current = ""

    for raw_segment in segments:
        segment = str(raw_segment or "").strip()
        if not segment:
            continue

        if not current:
            current = segment
            continue

        candidate = _join_stream_segments(current, segment)
        if len(candidate) <= max_characters:
            current = candidate
            continue

        packed_segments.append(current)
        current = segment

    if current:
        packed_segments.append(current)

    return packed_segments


def _join_stream_segments(left: str, right: str) -> str:
    if not left:
        return right
    if not right:
        return left

    last_character = left[-1]
    first_character = right[0]
    if last_character.isspace() or first_character.isspace():
        return left + right

    if _is_cjk_character(last_character) or _is_cjk_character(first_character):
        return left + right

    return left + " " + right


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
    for delimiter in (" ", "\t"):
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


def _normalize_reference_profile_key(value: Any) -> str:
    normalized = str(value or "").strip()
    if not normalized:
        return ""
    return REFERENCE_PROFILE_KEY_ALIASES.get(normalized, normalized.lower().replace("-", "_").replace(" ", "_"))


def _normalize_reference_profile_entry(value: Any) -> Dict[str, Any]:
    if not isinstance(value, dict):
        return {}

    normalized_entry: Dict[str, Any] = {}
    for raw_key, raw_value in value.items():
        normalized_key = str(raw_key or "").strip()
        if not normalized_key or raw_value is None:
            continue
        if isinstance(raw_value, str):
            normalized_value = raw_value.strip()
            if normalized_value:
                normalized_entry[normalized_key] = normalized_value
        else:
            normalized_entry[normalized_key] = raw_value

    return normalized_entry


def _normalize_reference_profiles(value: Any) -> Dict[str, Dict[str, Any]]:
    if not isinstance(value, dict):
        return {}

    reference_profiles: Dict[str, Dict[str, Any]] = {}
    for raw_key, raw_entry in value.items():
        normalized_key = _normalize_reference_profile_key(raw_key)
        if not normalized_key:
            continue
        normalized_entry = _normalize_reference_profile_entry(raw_entry)
        if normalized_entry:
            reference_profiles[normalized_key] = normalized_entry
    return reference_profiles


def _cjk_character_count(text: str) -> int:
    return sum(1 for character in text if _is_cjk_character(character))


def _sentence_boundary_count(text: str) -> int:
    return sum(1 for character in text if character in "。！？!?；;")


def _trim_sentence_end_punctuation(text: str) -> str:
    return str(text or "").strip().rstrip("。！？!?；;，,、. ")


def _pick_available_reference_profile(
    reference_profiles: Dict[str, Dict[str, Any]],
    *candidates: str,
) -> str:
    for candidate in candidates:
        normalized_candidate = _normalize_reference_profile_key(candidate)
        if normalized_candidate in reference_profiles:
            return normalized_candidate
    return ""


def _select_reference_profile_key(
    text: str,
    reference_profiles: Dict[str, Dict[str, Any]],
    requested_profile: str = "",
) -> str:
    if not reference_profiles:
        return ""

    forced_profile = _normalize_reference_profile_key(requested_profile)
    if forced_profile in reference_profiles:
        return forced_profile

    normalized_text = str(text or "").strip()
    text_without_punctuation = _trim_sentence_end_punctuation(normalized_text)
    if not normalized_text:
        return _pick_available_reference_profile(reference_profiles, "normal")

    if "？" in normalized_text or "?" in normalized_text:
        return _pick_available_reference_profile(reference_profiles, "question", "normal")

    if any(text_without_punctuation.endswith(suffix) for suffix in REFERENCE_SELECTOR_QUESTION_SUFFIXES):
        return _pick_available_reference_profile(reference_profiles, "question", "normal")

    if "！" in normalized_text or "!" in normalized_text:
        return _pick_available_reference_profile(reference_profiles, "exclaim", "happy", "normal")

    if any(normalized_text.startswith(prefix) for prefix in REFERENCE_SELECTOR_SOFT_START_PREFIXES):
        return _pick_available_reference_profile(reference_profiles, "soft_start", "soft_tail", "normal")

    if (
        _cjk_character_count(normalized_text) >= REFERENCE_SELECTOR_LONG_CJK_CHARACTERS
        or len(normalized_text) >= REFERENCE_SELECTOR_LONG_TOTAL_CHARACTERS
        or _sentence_boundary_count(normalized_text) >= 2
    ):
        return _pick_available_reference_profile(reference_profiles, "long", "normal")

    if any(text_without_punctuation.endswith(suffix) for suffix in REFERENCE_SELECTOR_SOFT_TAIL_SUFFIXES):
        return _pick_available_reference_profile(reference_profiles, "soft_tail", "soft_start", "normal")

    if any(marker in normalized_text for marker in REFERENCE_SELECTOR_HAPPY_MARKERS):
        return _pick_available_reference_profile(reference_profiles, "happy", "exclaim", "normal")

    return _pick_available_reference_profile(
        reference_profiles,
        "normal",
        "happy",
        "long",
        "question",
        "exclaim",
        "soft_tail",
        "soft_start",
    )


def _should_use_default_reference_profile(requested_profile: str) -> bool:
    normalized = str(requested_profile or "").strip().lower().replace("-", "_").replace(" ", "_")
    return normalized in DEFAULT_REFERENCE_PROFILE_ALIASES


def _find_reference_profile_value(entry: Dict[str, Any], field_names: Iterable[str]) -> Any:
    normalized_names = {str(name).strip().lower() for name in field_names if str(name).strip()}
    for raw_key, raw_value in entry.items():
        if str(raw_key or "").strip().lower() in normalized_names and raw_value not in {None, ""}:
            return raw_value
    return None


def _apply_reference_profile_to_payload(payload: Dict[str, Any], reference_profile: Dict[str, Any]) -> None:
    ref_audio_path = _find_reference_profile_value(reference_profile, REFERENCE_PROFILE_AUDIO_FIELDS)
    if ref_audio_path:
        payload["ref_audio_path"] = ref_audio_path

    prompt_text = _find_reference_profile_value(reference_profile, REFERENCE_PROFILE_PROMPT_TEXT_FIELDS)
    if prompt_text:
        payload["prompt_text"] = prompt_text

    prompt_lang = reference_profile.get("prompt_lang")
    if isinstance(prompt_lang, str) and prompt_lang.strip():
        payload["prompt_lang"] = prompt_lang.strip()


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


def _normalize_wav_headroom(audio_bytes: bytes, audio_format: str) -> bytes:
    if _normalize_output_format(audio_format) != "wav" or not audio_bytes:
        return audio_bytes

    try:
        with wave.open(io.BytesIO(audio_bytes), "rb") as source:
            params = source.getparams()
            sample_rate = source.getframerate()
            if source.getsampwidth() != 2 or source.getcomptype() != "NONE":
                return audio_bytes
            frames = source.readframes(source.getnframes())
    except Exception:
        return audio_bytes

    pcm = array("h")
    pcm.frombytes(frames)
    loud_leading_buzz_changed = _suppress_loud_leading_buzz_pcm(pcm, sample_rate)
    declip_changed = _declip_flat_topped_pcm_runs(pcm)
    dc_changed = _remove_dc_offset_pcm(pcm)
    leading_static_changed = _suppress_leading_static_pcm(pcm, sample_rate)
    noise_gate_changed = _suppress_noise_floor_pcm(pcm, sample_rate)
    quiet_gap_changed = _suppress_quiet_gap_artifacts_pcm(pcm, sample_rate)
    pre_pause_tail_buzz_changed = _suppress_pre_pause_tail_buzz_pcm(pcm, sample_rate)
    tiny_boundary_click_changed = False
    for _ in range(4):
        if not _suppress_tiny_internal_boundary_clicks_pcm(pcm, sample_rate):
            break
        tiny_boundary_click_changed = True
    internal_boundary_artifact_changed = False
    for _ in range(4):
        if not _suppress_internal_boundary_artifacts_pcm(pcm, sample_rate):
            break
        internal_boundary_artifact_changed = True
    delayed_trailing_artifact_changed = False
    for _ in range(4):
        if not _suppress_delayed_trailing_artifacts_pcm(pcm, sample_rate):
            break
        delayed_trailing_artifact_changed = True
    trailing_buzz_changed = _suppress_short_trailing_buzz_pcm(pcm, sample_rate)
    highpass_changed = _highpass_active_speech_spans_pcm(pcm, sample_rate, WAV_HIGHPASS_CUTOFF_HZ)
    lowpass_changed = _lowpass_active_speech_spans_pcm(pcm, sample_rate, WAV_DEBUZZ_LOWPASS_CUTOFF_HZ)
    peak = max((abs(sample) for sample in pcm), default=0)
    if peak <= 0:
        return audio_bytes

    target_peak = int(round(32767 * TTS_AUDIO_HEADROOM_PEAK))
    if peak <= target_peak and not (
        declip_changed or
        dc_changed or
        highpass_changed or
        lowpass_changed or
        loud_leading_buzz_changed or
        leading_static_changed or
        noise_gate_changed or
        quiet_gap_changed or
        tiny_boundary_click_changed or
        internal_boundary_artifact_changed or
        pre_pause_tail_buzz_changed or
        delayed_trailing_artifact_changed or
        trailing_buzz_changed
    ):
        return audio_bytes

    normalized_pcm = pcm
    if peak > target_peak:
        scale = target_peak / float(peak)
        normalized_pcm = array("h", (int(round(sample * scale)) for sample in pcm))
    output = io.BytesIO()
    with wave.open(output, "wb") as target:
        target.setparams(params)
        target.writeframes(normalized_pcm.tobytes())
    return output.getvalue()


def _remove_dc_offset_pcm(pcm: array) -> bool:
    total = len(pcm)
    if total <= 0:
        return False

    active_samples = [sample for sample in pcm if abs(sample) > WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD]
    if not active_samples:
        return False

    dc_offset = int(round(sum(active_samples) / float(len(active_samples))))
    if abs(dc_offset) <= 1:
        return False

    changed = False
    for index, sample in enumerate(pcm):
        if abs(sample) <= WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD:
            continue
        corrected = max(-32768, min(32767, sample - dc_offset))
        if corrected != sample:
            pcm[index] = corrected
            changed = True
    return changed


def _highpass_pcm16(pcm: array, sample_rate: int, cutoff_hz: float) -> bool:
    if len(pcm) < 3 or sample_rate <= 0 or cutoff_hz <= 0:
        return False

    dt = 1.0 / float(sample_rate)
    rc = 1.0 / (2.0 * math.pi * cutoff_hz)
    alpha = rc / (rc + dt)
    if not (0.0 < alpha < 1.0):
        return False

    previous_x = float(pcm[0])
    previous_y = float(pcm[0])
    changed = False
    for index in range(1, len(pcm)):
        x = float(pcm[index])
        y = alpha * (previous_y + x - previous_x)
        filtered = max(-32768, min(32767, int(round(y))))
        if filtered != pcm[index]:
            pcm[index] = filtered
            changed = True
        previous_x = x
        previous_y = y
    return changed


def _lowpass_pcm16(pcm: array, sample_rate: int, cutoff_hz: float) -> bool:
    if len(pcm) < 3 or sample_rate <= 0 or cutoff_hz <= 0:
        return False

    nyquist = sample_rate / 2.0
    resolved_cutoff = min(float(cutoff_hz), nyquist * 0.82)
    if resolved_cutoff <= 0.0 or resolved_cutoff >= nyquist:
        return False

    omega = 2.0 * math.pi * resolved_cutoff / float(sample_rate)
    sin_omega = math.sin(omega)
    cos_omega = math.cos(omega)
    q = math.sqrt(0.5)
    alpha = sin_omega / (2.0 * q)
    a0 = 1.0 + alpha
    if a0 == 0.0:
        return False

    b0 = ((1.0 - cos_omega) / 2.0) / a0
    b1 = (1.0 - cos_omega) / a0
    b2 = b0
    a1 = (-2.0 * cos_omega) / a0
    a2 = (1.0 - alpha) / a0

    x1 = x2 = y1 = y2 = 0.0
    changed = False
    for index, sample in enumerate(pcm):
        x0 = float(sample)
        y0 = b0 * x0 + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        filtered = max(-32768, min(32767, int(round(y0))))
        if filtered != sample:
            pcm[index] = filtered
            changed = True
        x2 = x1
        x1 = x0
        y2 = y1
        y1 = y0
    return changed


def _measure_pcm_span(segment: Sequence[int]) -> Tuple[float, int, float]:
    segment_length = len(segment)
    if segment_length <= 0:
        return 0.0, 0, 0.0

    peak = 0
    energy = 0.0
    previous_sign = 0
    zero_crossings = 0
    for sample in segment:
        magnitude = abs(sample)
        if magnitude > peak:
            peak = magnitude

        normalized = sample / 32768.0
        energy += normalized * normalized

        sign = -1 if sample < 0 else (1 if sample > 0 else 0)
        if sign == 0:
            continue
        if previous_sign != 0 and sign != previous_sign:
            zero_crossings += 1
        previous_sign = sign

    rms = (energy / float(segment_length)) ** 0.5
    zero_crossing_ratio = zero_crossings / float(max(1, segment_length - 1))
    return rms, peak, zero_crossing_ratio


def _measure_pcm_difference_energy_ratio(segment: Sequence[int]) -> float:
    segment_length = len(segment)
    if segment_length < 2:
        return 0.0

    energy = 0.0
    difference_energy = 0.0
    previous = segment[0] / 32768.0
    energy += previous * previous
    for sample in segment[1:]:
        normalized = sample / 32768.0
        energy += normalized * normalized
        difference = normalized - previous
        difference_energy += difference * difference
        previous = normalized

    if energy <= 0.0:
        return 0.0

    return difference_energy / energy


def _looks_like_speechlike_low_energy_span(segment: Sequence[int]) -> bool:
    rms, peak, zero_crossing_ratio = _measure_pcm_span(segment)
    if rms < WAV_SPEECHLIKE_SPAN_MIN_RMS or peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
        return False

    return zero_crossing_ratio <= WAV_SPEECHLIKE_SPAN_MAX_ZERO_CROSSING_RATIO


def _should_preserve_speechlike_span(segment: Sequence[int], reference_rms: float) -> bool:
    if not _looks_like_speechlike_low_energy_span(segment):
        return False

    span_rms, _span_peak, _span_zero_crossing_ratio = _measure_pcm_span(segment)
    required_rms = max(WAV_SPEECHLIKE_SPAN_MIN_RMS, float(reference_rms) * WAV_SPEECHLIKE_SPAN_MIN_RELATIVE_RMS)
    return span_rms >= required_rms


def _suppress_loud_leading_buzz_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 3 or sample_rate <= 0:
        return False

    scan_end = min(total, max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_SCAN_SECONDS))))
    active_threshold = max(WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD, WAV_DELAYED_TRAILING_ARTIFACT_ACTIVE_THRESHOLD)
    first_active = -1
    for sample_index in range(scan_end):
        if abs(pcm[sample_index]) >= active_threshold:
            first_active = sample_index
            break

    if first_active < 0:
        return False

    window_samples = max(
        WAV_BOUNDARY_BUZZ_MIN_SAMPLES,
        int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_MIN_SECONDS)),
    )
    max_candidate_samples = max(
        window_samples,
        int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_MAX_SECONDS)),
    )
    context_samples = max(
        window_samples,
        int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_CONTEXT_SECONDS)),
    )
    step_samples = max(window_samples, int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_STEP_SECONDS)))
    scan_limit = min(total, first_active + max_candidate_samples)

    trim_end = -1
    cursor = first_active
    while cursor + window_samples <= scan_limit:
        window_end = cursor + window_samples
        window = pcm[cursor:window_end]
        window_rms, window_peak, window_zero_crossing_ratio = _measure_pcm_span(window)
        window_is_loud_buzz = (
            (
                window_rms >= WAV_LEADING_LOUD_BUZZ_MIN_RMS
                and window_peak >= WAV_LEADING_LOUD_BUZZ_MIN_PEAK
                and window_zero_crossing_ratio >= WAV_LEADING_LOUD_BUZZ_MIN_ZERO_CROSSING_RATIO
            )
            or (
                window_rms >= WAV_LEADING_LOUD_BUZZ_CLIPPED_MIN_RMS
                and window_peak >= WAV_LEADING_LOUD_BUZZ_CLIPPED_PEAK
            )
        )
        if window_is_loud_buzz:
            trim_end = window_end
            cursor += step_samples
            continue

        if trim_end >= 0:
            break

        window_is_normal_speech = (
            window_rms >= WAV_SPEECHLIKE_SPAN_MIN_RMS
            and window_peak >= WAV_SPEECHLIKE_SPAN_MIN_PEAK
            and window_peak < WAV_LEADING_LOUD_BUZZ_CLIPPED_PEAK
            and window_zero_crossing_ratio <= WAV_SPEECHLIKE_SPAN_MAX_ZERO_CROSSING_RATIO
        )
        if window_is_normal_speech:
            return False

        cursor += step_samples

    if trim_end < 0:
        return False

    context_end = min(total, trim_end + context_samples)
    if context_end - trim_end < window_samples:
        return False

    context_rms, context_peak, context_zero_crossing_ratio = _measure_pcm_span(pcm[trim_end:context_end])
    if context_rms < WAV_SPEECHLIKE_SPAN_MIN_RMS or context_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
        return False

    if context_zero_crossing_ratio > WAV_LEADING_LOUD_BUZZ_MAX_CONTEXT_ZERO_CROSSING_RATIO:
        context_window = pcm[trim_end:trim_end + window_samples]
        _context_window_rms, context_window_peak, context_window_zero_crossing_ratio = _measure_pcm_span(context_window)
        if (
            context_window_peak >= WAV_LEADING_LOUD_BUZZ_MIN_PEAK
            and context_window_zero_crossing_ratio >= WAV_LEADING_LOUD_BUZZ_MIN_ZERO_CROSSING_RATIO
        ):
            return False

    changed = False
    for sample_index in range(0, trim_end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    fade_samples = max(12, int(round(sample_rate * WAV_LEADING_LOUD_BUZZ_FADE_SECONDS)))
    fade_end = min(total, trim_end + fade_samples)
    fade_length = fade_end - trim_end
    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = trim_end + offset
            gain = (offset + 1) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    return changed


def _looks_like_boundary_buzz(candidate: Sequence[int], context: Sequence[int]) -> bool:
    candidate_rms, candidate_peak, candidate_zero_crossing_ratio = _measure_pcm_span(candidate)
    context_rms, context_peak, context_zero_crossing_ratio = _measure_pcm_span(context)
    if candidate_rms <= 0.0 or context_rms <= 0.0:
        return False

    if candidate_zero_crossing_ratio < WAV_BOUNDARY_BUZZ_MIN_ZERO_CROSSING_RATIO:
        return False

    if context_zero_crossing_ratio > WAV_BOUNDARY_BUZZ_CONTEXT_MAX_ZERO_CROSSING_RATIO:
        return False

    if context_zero_crossing_ratio >= candidate_zero_crossing_ratio * 0.7:
        return False

    if candidate_rms > context_rms * WAV_BOUNDARY_BUZZ_MAX_RELATIVE_RMS:
        return False

    if candidate_peak > max(WAV_SPEECHLIKE_SPAN_MIN_PEAK * 2, context_peak * WAV_BOUNDARY_BUZZ_MAX_RELATIVE_PEAK):
        return False

    return True


def _count_active_sample_runs(segment: Sequence[int], threshold: int) -> int:
    if threshold <= 0:
        threshold = 1

    run_count = 0
    in_run = False
    for sample in segment:
        if abs(sample) >= threshold:
            if not in_run:
                run_count += 1
                in_run = True
            continue

        in_run = False

    return run_count


def _looks_like_boundary_impulse_train(candidate: Sequence[int], context: Sequence[int]) -> bool:
    candidate_length = len(candidate)
    if candidate_length <= 0:
        return False

    candidate_rms, candidate_peak, candidate_zero_crossing_ratio = _measure_pcm_span(candidate)
    context_rms, context_peak, _context_zero_crossing_ratio = _measure_pcm_span(context)
    if candidate_peak <= 0 or context_rms < WAV_BOUNDARY_IMPULSE_MIN_CONTEXT_RMS or context_peak <= 0:
        return False

    peak_threshold = max(
        WAV_BOUNDARY_IMPULSE_MIN_PEAK,
        int(round(context_peak * WAV_BOUNDARY_IMPULSE_MIN_RELATIVE_PEAK)),
    )
    if candidate_peak < peak_threshold:
        return False

    if candidate_zero_crossing_ratio > WAV_BOUNDARY_IMPULSE_MAX_ZERO_CROSSING_RATIO:
        return False

    activity_threshold = max(
        WAV_BOUNDARY_IMPULSE_ACTIVITY_THRESHOLD,
        int(round(context_peak * 0.06)),
    )
    active_samples = sum(1 for sample in candidate if abs(sample) >= activity_threshold)
    active_ratio = active_samples / float(candidate_length)
    if active_ratio > WAV_BOUNDARY_IMPULSE_MAX_ACTIVE_RATIO:
        return False

    active_run_count = _count_active_sample_runs(candidate, activity_threshold)
    if active_run_count < WAV_BOUNDARY_IMPULSE_MIN_RUNS:
        return False

    return candidate_rms >= context_rms * 0.45


def _trim_buzzy_prefix_from_span_pcm(pcm: array, start: int, end: int, sample_rate: int) -> bool:
    span_length = max(0, end - start)
    if span_length < WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 2 or sample_rate <= 0:
        return False

    max_trim_samples = min(
        span_length - WAV_BOUNDARY_BUZZ_MIN_SAMPLES,
        max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_BOUNDARY_BUZZ_MAX_SECONDS))),
    )
    context_samples = max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_BOUNDARY_BUZZ_CONTEXT_SECONDS)))
    step_samples = max(8, int(round(sample_rate * WAV_BOUNDARY_BUZZ_STEP_SECONDS)))
    fade_samples = max(12, int(round(sample_rate * WAV_BOUNDARY_BUZZ_FADE_SECONDS)))

    trim_end = -1
    baseline_peak = 0
    baseline_zero_crossing_ratio = 0.0
    candidate = WAV_BOUNDARY_BUZZ_MIN_SAMPLES
    while candidate <= max_trim_samples:
        context_end = min(end, start + candidate + context_samples)
        if context_end - (start + candidate) < WAV_BOUNDARY_BUZZ_MIN_SAMPLES:
            break

        prefix = pcm[start:start + candidate]
        context = pcm[start + candidate:context_end]
        _prefix_rms, prefix_peak, prefix_zero_crossing_ratio = _measure_pcm_span(prefix)
        looks_like_boundary_artifact = (
            _looks_like_boundary_buzz(prefix, context) or
            _looks_like_boundary_impulse_train(prefix, context)
        )
        if looks_like_boundary_artifact:
            if trim_end >= 0 and (
                prefix_zero_crossing_ratio < baseline_zero_crossing_ratio * WAV_BOUNDARY_BUZZ_EXTENSION_MIN_ZERO_CROSSING_RATIO
                or prefix_peak > baseline_peak * WAV_BOUNDARY_BUZZ_EXTENSION_MAX_PEAK_RATIO
            ):
                break

            if trim_end < 0:
                baseline_peak = max(1, prefix_peak)
                baseline_zero_crossing_ratio = max(prefix_zero_crossing_ratio, 1e-6)
            trim_end = start + candidate
            candidate += step_samples
            continue

        if trim_end >= 0:
            break
        candidate += step_samples

    if trim_end < 0:
        return False

    changed = False
    for sample_index in range(start, trim_end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    fade_end = min(end, trim_end + fade_samples)
    fade_length = fade_end - trim_end
    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = trim_end + offset
            gain = (offset + 1) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    return changed


def _trim_buzzy_suffix_from_span_pcm(pcm: array, start: int, end: int, sample_rate: int) -> bool:
    span_length = max(0, end - start)
    if span_length < WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 2 or sample_rate <= 0:
        return False

    max_trim_samples = min(
        span_length - WAV_BOUNDARY_BUZZ_MIN_SAMPLES,
        max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_BOUNDARY_BUZZ_MAX_SECONDS))),
    )
    context_samples = max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_BOUNDARY_BUZZ_CONTEXT_SECONDS)))
    step_samples = max(8, int(round(sample_rate * WAV_BOUNDARY_BUZZ_STEP_SECONDS)))
    fade_samples = max(12, int(round(sample_rate * WAV_BOUNDARY_BUZZ_FADE_SECONDS)))

    trim_start = -1
    baseline_peak = 0
    baseline_zero_crossing_ratio = 0.0
    candidate = WAV_BOUNDARY_BUZZ_MIN_SAMPLES
    while candidate <= max_trim_samples:
        candidate_start = end - candidate
        context_start = max(start, candidate_start - context_samples)
        if candidate_start - context_start < WAV_BOUNDARY_BUZZ_MIN_SAMPLES:
            break

        suffix = pcm[candidate_start:end]
        context = pcm[context_start:candidate_start]
        _suffix_rms, suffix_peak, suffix_zero_crossing_ratio = _measure_pcm_span(suffix)
        looks_like_boundary_artifact = (
            _looks_like_boundary_buzz(suffix, context) or
            _looks_like_boundary_impulse_train(suffix, context)
        )
        if looks_like_boundary_artifact:
            if trim_start >= 0 and (
                suffix_zero_crossing_ratio < baseline_zero_crossing_ratio * WAV_BOUNDARY_BUZZ_EXTENSION_MIN_ZERO_CROSSING_RATIO
                or suffix_peak > baseline_peak * WAV_BOUNDARY_BUZZ_EXTENSION_MAX_PEAK_RATIO
            ):
                break

            if trim_start < 0:
                baseline_peak = max(1, suffix_peak)
                baseline_zero_crossing_ratio = max(suffix_zero_crossing_ratio, 1e-6)
            trim_start = candidate_start
            candidate += step_samples
            continue

        if trim_start >= 0:
            break
        candidate += step_samples

    if trim_start < 0:
        return False

    changed = False
    fade_start = max(start, trim_start - fade_samples)
    fade_length = trim_start - fade_start
    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = fade_start + offset
            gain = (fade_length - (offset + 1)) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    for sample_index in range(trim_start, end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    return changed


def _trim_zeroed_edges_from_span_bounds(pcm: Sequence[int], start: int, end: int) -> Tuple[int, int]:
    resolved_start = max(0, start)
    resolved_end = max(resolved_start, end)

    while resolved_start < resolved_end and pcm[resolved_start] == 0:
        resolved_start += 1

    while resolved_end > resolved_start and pcm[resolved_end - 1] == 0:
        resolved_end -= 1

    return resolved_start, resolved_end


def _trim_short_leading_non_speech_prefix_pcm(pcm: array, start: int, end: int, sample_rate: int) -> bool:
    span_length = max(0, end - start)
    min_trim_samples = max(8, WAV_LEADING_SUBFRAME_STATIC_MIN_SAMPLES)
    if span_length < min_trim_samples * 2 or sample_rate <= 0:
        return False

    max_trim_samples = min(
        span_length - min_trim_samples,
        max(min_trim_samples, int(round(sample_rate * WAV_LEADING_SUBFRAME_STATIC_MAX_SECONDS))),
    )
    context_samples = max(
        min_trim_samples,
        int(round(sample_rate * WAV_LEADING_SUBFRAME_STATIC_CONTEXT_SECONDS)),
    )
    step_samples = max(2, WAV_LEADING_SUBFRAME_STATIC_STEP_SAMPLES)
    fade_samples = max(12, int(round(sample_rate * WAV_BOUNDARY_BUZZ_FADE_SECONDS)))

    trim_end = -1
    candidate = min_trim_samples
    while candidate <= max_trim_samples:
        context_end = min(end, start + candidate + context_samples)
        if context_end - (start + candidate) < min_trim_samples:
            break

        prefix = pcm[start:start + candidate]
        context = pcm[start + candidate:context_end]
        prefix_rms, prefix_peak, _prefix_zero_crossing_ratio = _measure_pcm_span(prefix)
        context_rms, context_peak, _context_zero_crossing_ratio = _measure_pcm_span(context)
        if context_rms < WAV_LEADING_STATIC_MIN_SPEECH_RMS or context_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
            if trim_end >= 0:
                break
            candidate += step_samples
            continue

        peak_limit = max(WAV_SPEECHLIKE_SPAN_MIN_PEAK, int(round(context_peak * WAV_LEADING_SUBFRAME_STATIC_MAX_RELATIVE_PEAK)))
        if (
            prefix_rms <= context_rms * WAV_LEADING_SUBFRAME_STATIC_MAX_RELATIVE_RMS
            and prefix_peak <= peak_limit
        ):
            trim_end = start + candidate
            candidate += step_samples
            continue

        if trim_end >= 0:
            break
        candidate += step_samples

    if trim_end < 0:
        return False

    changed = False
    for sample_index in range(start, trim_end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    fade_end = min(end, trim_end + fade_samples)
    fade_length = fade_end - trim_end
    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = trim_end + offset
            gain = (offset + 1) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    return changed


def _lowpass_active_speech_spans_pcm(pcm: array, sample_rate: int, cutoff_hz: float) -> bool:
    total = len(pcm)
    if total < WAV_ACTIVE_SPEECH_SPAN_MIN_SAMPLES or sample_rate <= 0 or cutoff_hz <= 0.0:
        return False

    changed = False
    index = 0
    while index < total:
        while index < total and abs(pcm[index]) <= WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD:
            index += 1

        if index >= total:
            break

        span_start = index
        zero_run = 0
        while index < total:
            if abs(pcm[index]) <= WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD:
                zero_run += 1
                if zero_run >= WAV_ACTIVE_SPEECH_SPAN_GAP_SAMPLES:
                    index -= zero_run
                    break
            else:
                zero_run = 0
            index += 1

        span_end = total if index >= total else index + 1
        span_length = span_end - span_start
        if span_length >= WAV_ACTIVE_SPEECH_SPAN_MIN_SAMPLES:
            span = pcm[span_start:span_end]
            span_rms, span_peak, _span_zero_crossing_ratio = _measure_pcm_span(span)
            if span_rms >= WAV_ACTIVE_SPEECH_SPAN_MIN_RMS and span_peak >= WAV_SPEECHLIKE_SPAN_MIN_PEAK:
                filtered_span = array("h", span)
                if _lowpass_pcm16(filtered_span, sample_rate, cutoff_hz):
                    pcm[span_start:span_end] = filtered_span
                    changed = True

        if index == span_start:
            index += 1

    return changed


def _highpass_active_speech_spans_pcm(pcm: array, sample_rate: int, cutoff_hz: float) -> bool:
    total = len(pcm)
    min_span_samples = max(
        WAV_ACTIVE_SPEECH_SPAN_MIN_SAMPLES,
        int(round(sample_rate * WAV_HIGHPASS_ACTIVE_SPAN_MIN_SECONDS)),
    )
    if total < min_span_samples or sample_rate <= 0 or cutoff_hz <= 0.0:
        return False

    changed = False
    index = 0
    while index < total:
        while index < total and abs(pcm[index]) <= WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD:
            index += 1

        if index >= total:
            break

        span_start = index
        zero_run = 0
        while index < total:
            if abs(pcm[index]) <= WAV_ACTIVE_SPEECH_SPAN_SILENCE_THRESHOLD:
                zero_run += 1
                if zero_run >= WAV_ACTIVE_SPEECH_SPAN_GAP_SAMPLES:
                    index -= zero_run
                    break
            else:
                zero_run = 0
            index += 1

        span_end = total if index >= total else index + 1
        span_length = span_end - span_start
        if span_length >= min_span_samples:
            span = pcm[span_start:span_end]
            span_rms, span_peak, _span_zero_crossing_ratio = _measure_pcm_span(span)
            if span_rms >= WAV_ACTIVE_SPEECH_SPAN_MIN_RMS and span_peak >= WAV_SPEECHLIKE_SPAN_MIN_PEAK:
                filtered_span = array("h", span)
                if _highpass_pcm16(filtered_span, sample_rate, cutoff_hz):
                    pcm[span_start:span_end] = filtered_span
                    changed = True

        if index == span_start:
            index += 1

    return changed


def _suppress_leading_static_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 8 or sample_rate <= 0:
        return False

    frame_size = max(1, int(round(sample_rate * WAV_NOISE_GATE_FRAME_SECONDS)))
    frame_rms: List[float] = []
    frame_spans: List[Tuple[int, int]] = []
    for start in range(0, total, frame_size):
        end = min(total, start + frame_size)
        span = end - start
        if span <= 0:
            continue
        energy = 0.0
        for sample in pcm[start:end]:
            normalized = sample / 32768.0
            energy += normalized * normalized
        frame_rms.append((energy / float(span)) ** 0.5)
        frame_spans.append((start, end))

    if not frame_spans:
        return False

    max_frame_rms = max(frame_rms)
    if max_frame_rms < WAV_LEADING_STATIC_MIN_SPEECH_RMS:
        return False

    speech_threshold = max(max_frame_rms * 0.24, WAV_LEADING_STATIC_MIN_SPEECH_RMS)
    first_speech_frame_index = -1
    for frame_index, rms in enumerate(frame_rms):
        if rms >= speech_threshold:
            first_speech_frame_index = frame_index
            break

    if first_speech_frame_index <= 0:
        subframe_scan_end = min(
            total,
            max(
                frame_size * 2,
                int(round(sample_rate * (WAV_LEADING_SUBFRAME_STATIC_MAX_SECONDS + WAV_LEADING_SUBFRAME_STATIC_CONTEXT_SECONDS))),
            ),
        )
        return _trim_short_leading_non_speech_prefix_pcm(pcm, 0, subframe_scan_end, sample_rate)

    leading_end = frame_spans[first_speech_frame_index][0]
    max_leading_samples = int(round(sample_rate * WAV_LEADING_STATIC_MAX_SECONDS))
    if max_leading_samples <= 0:
        return False
    leading_end = min(leading_end, max_leading_samples, total)
    if leading_end <= 0:
        return False

    if _trim_buzzy_prefix_from_span_pcm(pcm, 0, leading_end, sample_rate):
        return True

    onset_scan_end = min(
        total,
        leading_end + max(
            frame_size,
            int(round(sample_rate * (WAV_LEADING_SUBFRAME_STATIC_MAX_SECONDS + WAV_BOUNDARY_BUZZ_CONTEXT_SECONDS))),
        ),
    )
    if onset_scan_end - leading_end >= WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 2:
        if _trim_buzzy_prefix_from_span_pcm(pcm, leading_end, onset_scan_end, sample_rate):
            return True

    if _should_preserve_speechlike_span(pcm[0:leading_end], max_frame_rms):
        return False

    changed = False
    for sample_index in range(0, leading_end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    fade_samples = max(12, int(round(sample_rate * WAV_LEADING_STATIC_FADE_SECONDS)))
    fade_end = min(total, leading_end + fade_samples)
    fade_length = fade_end - leading_end
    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = leading_end + offset
            gain = (offset + 1) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    return changed


def _suppress_noise_floor_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total <= 0 or sample_rate <= 0:
        return False

    peak = max((abs(sample) for sample in pcm), default=0)
    if peak <= 0:
        return False

    frame_size = max(1, int(round(sample_rate * WAV_NOISE_GATE_FRAME_SECONDS)))
    frame_rms: List[float] = []
    frame_spans: List[Tuple[int, int]] = []
    for start in range(0, total, frame_size):
        end = min(total, start + frame_size)
        span = end - start
        if span <= 0:
            continue
        energy = 0.0
        for sample in pcm[start:end]:
            normalized = sample / 32768.0
            energy += normalized * normalized
        frame_rms.append((energy / float(span)) ** 0.5)
        frame_spans.append((start, end))

    if not frame_rms:
        return False

    sorted_rms = sorted(frame_rms)
    median_rms = sorted_rms[len(sorted_rms) // 2]
    activation_rms = max(WAV_NOISE_GATE_MIN_RMS, median_rms * WAV_NOISE_GATE_ACTIVATION_RATIO)
    sample_threshold = int(round(peak * WAV_NOISE_GATE_PEAK_RATIO))
    sample_threshold = max(WAV_NOISE_GATE_MIN_THRESHOLD, min(WAV_NOISE_GATE_MAX_THRESHOLD, sample_threshold))
    soft_knee = max(sample_threshold + 1, int(round(sample_threshold * WAV_NOISE_GATE_SOFT_KNEE_MULTIPLIER)))
    floor_gain = max(0.0, min(1.0, WAV_NOISE_GATE_FLOOR_GAIN))
    if sample_threshold <= 0 or floor_gain >= 1.0:
        return False

    changed = False
    for frame_index, (start, end) in enumerate(frame_spans):
        if frame_rms[frame_index] > activation_rms:
            continue
        for sample_index in range(start, end):
            sample = pcm[sample_index]
            magnitude = abs(sample)
            if magnitude <= sample_threshold:
                adjusted_magnitude = int(round(magnitude * floor_gain))
            elif magnitude < soft_knee:
                blend = (magnitude - sample_threshold) / float(soft_knee - sample_threshold)
                gain = floor_gain + (1.0 - floor_gain) * blend
                adjusted_magnitude = int(round(magnitude * gain))
            else:
                continue

            adjusted_sample = -adjusted_magnitude if sample < 0 else adjusted_magnitude
            if adjusted_sample != sample:
                pcm[sample_index] = adjusted_sample
                changed = True
    return changed


def _suppress_quiet_gap_artifacts_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 8 or sample_rate <= 0:
        return False

    frame_size = max(1, int(round(sample_rate * WAV_NOISE_GATE_FRAME_SECONDS)))
    frame_rms: List[float] = []
    frame_spans: List[Tuple[int, int]] = []
    for start in range(0, total, frame_size):
        end = min(total, start + frame_size)
        span = end - start
        if span <= 0:
            continue
        energy = 0.0
        for sample in pcm[start:end]:
            normalized = sample / 32768.0
            energy += normalized * normalized
        frame_rms.append((energy / float(span)) ** 0.5)
        frame_spans.append((start, end))

    if len(frame_spans) < 3:
        return False

    max_frame_rms = max(frame_rms)
    if max_frame_rms < WAV_QUIET_GAP_MIN_SPEECH_RMS:
        return False

    quiet_threshold = max(
        WAV_NOISE_GATE_MIN_RMS * 1.4,
        min(max_frame_rms * WAV_QUIET_GAP_THRESHOLD_RATIO, WAV_QUIET_GAP_MAX_THRESHOLD),
    )
    speech_threshold = max(max_frame_rms * 0.22, quiet_threshold * 2.5)
    quiet_ranges: List[Tuple[int, int, bool, bool]] = []
    direct_changed = False
    frame_count = len(frame_spans)
    index = 0
    while index < frame_count:
        if frame_rms[index] > quiet_threshold:
            index += 1
            continue

        start_index = index
        while index < frame_count and frame_rms[index] <= quiet_threshold:
            index += 1
        end_index = index

        left_window = frame_rms[max(0, start_index - 2):start_index]
        right_window = frame_rms[end_index:min(frame_count, end_index + 2)]
        left_has_speech = bool(left_window) and max(left_window) >= speech_threshold
        right_has_speech = bool(right_window) and max(right_window) >= speech_threshold
        if not (left_has_speech and right_has_speech):
            continue

        range_start = frame_spans[start_index][0]
        range_end = frame_spans[end_index - 1][1]
        speech_context_rms = max([*left_window, *right_window], default=max_frame_rms)
        if _trim_buzzy_prefix_from_span_pcm(pcm, range_start, range_end, sample_rate):
            direct_changed = True
        if _trim_buzzy_suffix_from_span_pcm(pcm, range_start, range_end, sample_rate):
            direct_changed = True

        core_start, core_end = _trim_zeroed_edges_from_span_bounds(pcm, range_start, range_end)
        if (
            core_end - core_start >= WAV_BOUNDARY_BUZZ_MIN_SAMPLES
            and _should_preserve_speechlike_span(pcm[core_start:core_end], speech_context_rms)
        ):
            continue

        quiet_ranges.append((range_start, range_end, left_has_speech, right_has_speech))

    if not quiet_ranges:
        return direct_changed

    fade_samples = max(
        16,
        min(frame_size // 2, int(round(sample_rate * WAV_QUIET_GAP_FADE_SECONDS))),
    )
    changed = False
    for start, end, left_has_speech, right_has_speech in quiet_ranges:
        if left_has_speech:
            fade_start = max(0, start - fade_samples)
            fade_length = start - fade_start
            if fade_length > 0:
                for offset in range(fade_length):
                    sample_index = fade_start + offset
                    gain = (fade_length - (offset + 1)) / float(fade_length)
                    adjusted = int(round(pcm[sample_index] * gain))
                    if adjusted != pcm[sample_index]:
                        pcm[sample_index] = adjusted
                        changed = True

        for sample_index in range(start, end):
            if pcm[sample_index] != 0:
                pcm[sample_index] = 0
                changed = True

        if right_has_speech:
            fade_end = min(total, end + fade_samples)
            fade_length = fade_end - end
            if fade_length > 0:
                for offset in range(fade_length):
                    sample_index = end + offset
                    gain = (offset + 1) / float(fade_length)
                    adjusted = int(round(pcm[sample_index] * gain))
                    if adjusted != pcm[sample_index]:
                        pcm[sample_index] = adjusted
                        changed = True

    return direct_changed or changed


def _suppress_pre_pause_tail_buzz_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 3 or sample_rate <= 0:
        return False

    active_threshold = max(1, WAV_DELAYED_TRAILING_ARTIFACT_ACTIVE_THRESHOLD)
    active_gap_samples = max(1, WAV_ACTIVE_SPEECH_SPAN_GAP_SAMPLES)
    min_active_samples = max(WAV_BOUNDARY_BUZZ_MIN_SAMPLES, int(round(sample_rate * 0.001)))
    min_pause_samples = max(
        WAV_BOUNDARY_BUZZ_MIN_SAMPLES,
        int(round(sample_rate * WAV_PRE_PAUSE_TAIL_BUZZ_MIN_GAP_SECONDS)),
    )
    active_spans: List[Tuple[int, int]] = []
    span_start = -1
    last_active = -1

    for sample_index, sample in enumerate(pcm):
        if abs(sample) >= active_threshold:
            if span_start < 0:
                span_start = sample_index
            last_active = sample_index
            continue

        if span_start >= 0 and sample_index - last_active > active_gap_samples:
            if last_active - span_start + 1 >= min_active_samples:
                active_spans.append((span_start, last_active + 1))
            span_start = -1
            last_active = -1

    if span_start >= 0 and last_active - span_start + 1 >= min_active_samples:
        active_spans.append((span_start, last_active + 1))

    if len(active_spans) < 2:
        return False

    changed = False
    for span_index in range(len(active_spans) - 1):
        span_start, span_end = active_spans[span_index]
        next_span_start, next_span_end = active_spans[span_index + 1]
        if next_span_start - span_end < min_pause_samples:
            continue

        if span_end - span_start < WAV_BOUNDARY_BUZZ_MIN_SAMPLES * 2:
            continue

        gap_rms, gap_peak, _gap_zero_crossing_ratio = _measure_pcm_span(pcm[span_end:next_span_start])
        _next_rms, next_peak, _next_zero_crossing_ratio = _measure_pcm_span(pcm[next_span_start:next_span_end])
        if gap_rms > WAV_NOISE_GATE_MIN_RMS * 1.4 or gap_peak > WAV_SPEECHLIKE_SPAN_MIN_PEAK:
            continue

        if next_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
            continue

        if _trim_buzzy_suffix_from_span_pcm(pcm, span_start, span_end, sample_rate):
            changed = True

    return changed


def _suppress_tiny_internal_boundary_clicks_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 64 or sample_rate <= 0:
        return False

    active_threshold = max(1, WAV_INTERNAL_BOUNDARY_ARTIFACT_ACTIVE_THRESHOLD)
    active_gap_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_PRE_GAP_SECONDS)))
    min_gap_samples = active_gap_samples
    max_click_samples = max(2, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_TINY_CLICK_MAX_SECONDS)))
    min_left_context_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_TINY_CLICK_MIN_LEFT_CONTEXT_SECONDS)))
    min_right_context_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_SECONDS)))

    active_spans: List[Tuple[int, int]] = []
    span_start = -1
    last_active = -1
    for sample_index, sample in enumerate(pcm):
        if abs(sample) >= active_threshold:
            if span_start < 0:
                span_start = sample_index
            last_active = sample_index
            continue

        if span_start >= 0 and sample_index - last_active > active_gap_samples:
            active_spans.append((span_start, last_active + 1))
            span_start = -1
            last_active = -1

    if span_start >= 0:
        active_spans.append((span_start, last_active + 1))

    if len(active_spans) < 3:
        return False

    for candidate_index in range(1, len(active_spans) - 1):
        candidate_start, candidate_end = active_spans[candidate_index]
        if candidate_end - candidate_start > max_click_samples:
            continue

        candidate = pcm[candidate_start:candidate_end]
        _candidate_rms, candidate_peak, _candidate_zero_crossing_ratio = _measure_pcm_span(candidate)
        if candidate_peak < WAV_INTERNAL_BOUNDARY_TINY_CLICK_MIN_PEAK:
            continue

        left_start, left_end = active_spans[candidate_index - 1]
        right_start, right_end = active_spans[candidate_index + 1]
        if candidate_start - left_end < min_gap_samples or right_start - candidate_end < min_gap_samples:
            continue

        if left_end - left_start < min_left_context_samples or right_end - right_start < min_right_context_samples:
            continue

        left_rms, left_peak, _left_zero_crossing_ratio = _measure_pcm_span(pcm[left_start:left_end])
        right_rms, right_peak, _right_zero_crossing_ratio = _measure_pcm_span(pcm[right_start:right_end])
        if (
            left_rms < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_RMS
            or right_rms < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_RMS
            or left_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK
            or right_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK
        ):
            continue

        changed = False
        for sample_index in range(candidate_start, candidate_end):
            if pcm[sample_index] != 0:
                pcm[sample_index] = 0
                changed = True
        if changed:
            return True

    return False


def _suppress_internal_boundary_artifacts_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 64 or sample_rate <= 0:
        return False

    active_threshold = max(1, WAV_INTERNAL_BOUNDARY_ARTIFACT_ACTIVE_THRESHOLD)
    min_pre_gap_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_PRE_GAP_SECONDS)))
    min_post_gap_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_POST_GAP_SECONDS)))
    active_gap_samples = min_pre_gap_samples
    max_internal_gap_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_INTERNAL_GAP_SECONDS)))
    max_region_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_REGION_SECONDS)))
    short_region_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_SHORT_REGION_SECONDS)))
    min_context_samples = max(1, int(round(sample_rate * WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_SECONDS)))

    active_spans: List[Tuple[int, int]] = []
    span_start = -1
    last_active = -1
    for sample_index, sample in enumerate(pcm):
        if abs(sample) >= active_threshold:
            if span_start < 0:
                span_start = sample_index
            last_active = sample_index
            continue

        if span_start >= 0 and sample_index - last_active > active_gap_samples:
            active_spans.append((span_start, last_active + 1))
            span_start = -1
            last_active = -1

    if span_start >= 0:
        active_spans.append((span_start, last_active + 1))

    if len(active_spans) < 3:
        return False

    for candidate_index in range(1, len(active_spans) - 1):
        left_start, left_end = active_spans[candidate_index - 1]
        if left_end - left_start < min_context_samples:
            continue
        left_context = pcm[left_start:left_end]
        left_rms, left_peak, _left_zero_crossing_ratio = _measure_pcm_span(left_context)
        if left_rms < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_RMS or left_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
            continue

        candidate_start = active_spans[candidate_index][0]
        if candidate_start - left_end < min_pre_gap_samples:
            continue

        for right_context_index in range(candidate_index + 1, len(active_spans)):
            previous_start, previous_end = active_spans[right_context_index - 1]
            if previous_end - candidate_start > max_region_samples:
                break

            if right_context_index > candidate_index + 1:
                internal_gap = previous_start - active_spans[right_context_index - 2][1]
                if internal_gap > max_internal_gap_samples:
                    break

            right_start, right_end = active_spans[right_context_index]
            if right_end - right_start < min_context_samples:
                continue
            if right_start - previous_end < min_post_gap_samples:
                continue

            right_context = pcm[right_start:right_end]
            right_rms, right_peak, _right_zero_crossing_ratio = _measure_pcm_span(right_context)
            if right_rms < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_CONTEXT_RMS or right_peak < WAV_SPEECHLIKE_SPAN_MIN_PEAK:
                continue

            candidate_end = previous_end
            candidate = pcm[candidate_start:candidate_end]
            candidate_rms, candidate_peak, _candidate_zero_crossing_ratio = _measure_pcm_span(candidate)
            if candidate_peak < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_PEAK:
                continue

            if candidate_end - candidate_start > short_region_samples:
                context_rms = min(left_rms, right_rms)
                if context_rms <= 0.0:
                    continue

                if candidate_rms > context_rms * WAV_INTERNAL_BOUNDARY_ARTIFACT_MAX_RELATIVE_RMS:
                    continue

            if _measure_pcm_difference_energy_ratio(candidate) < WAV_INTERNAL_BOUNDARY_ARTIFACT_MIN_DIFF_ENERGY_RATIO:
                continue

            changed = False
            for sample_index in range(candidate_start, candidate_end):
                if pcm[sample_index] != 0:
                    pcm[sample_index] = 0
                    changed = True
            if changed:
                return True

    return False


def _suppress_delayed_trailing_artifacts_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 64 or sample_rate <= 0:
        return False

    active_threshold = max(1, WAV_DELAYED_TRAILING_ARTIFACT_ACTIVE_THRESHOLD)
    active_gap_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MIN_PRE_GAP_SECONDS)))
    min_active_samples = 1
    active_spans: List[Tuple[int, int]] = []
    span_start = -1
    last_active = -1

    for sample_index, sample in enumerate(pcm):
        if abs(sample) >= active_threshold:
            if span_start < 0:
                span_start = sample_index
            last_active = sample_index
            continue

        if span_start >= 0 and sample_index - last_active > active_gap_samples:
            if last_active - span_start + 1 >= min_active_samples:
                active_spans.append((span_start, last_active + 1))
            span_start = -1
            last_active = -1

    if span_start >= 0 and last_active - span_start + 1 >= min_active_samples:
        active_spans.append((span_start, last_active + 1))

    if len(active_spans) < 2:
        return False

    min_padding_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MIN_PADDING_SECONDS)))
    max_internal_gap_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MAX_INTERNAL_GAP_SECONDS)))
    max_region_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MAX_REGION_SECONDS)))
    max_active_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MAX_ACTIVE_SECONDS)))
    max_extended_active_samples = max(
        max_active_samples,
        int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MAX_EXTENDED_ACTIVE_SECONDS)),
    )

    candidate_start, candidate_end = active_spans[-1]
    if total - candidate_end < min_padding_samples:
        return False

    candidate_active_samples = candidate_end - candidate_start
    previous_span_index = len(active_spans) - 2
    while previous_span_index >= 0:
        previous_start, previous_end = active_spans[previous_span_index]
        internal_gap = candidate_start - previous_end
        combined_region_samples = candidate_end - previous_start
        combined_active_samples = candidate_active_samples + (previous_end - previous_start)
        if (
            internal_gap > max_internal_gap_samples
            or combined_region_samples > max_region_samples
            or combined_active_samples > max_extended_active_samples
        ):
            break

        candidate_start = previous_start
        candidate_active_samples = combined_active_samples
        previous_span_index -= 1

    if previous_span_index < 0:
        return False

    min_pre_gap_samples = max(1, int(round(sample_rate * WAV_DELAYED_TRAILING_ARTIFACT_MIN_PRE_GAP_SECONDS)))
    if candidate_end - candidate_start > max_region_samples or candidate_active_samples > max_extended_active_samples:
        return False

    max_ignored_context_residue_samples = max(
        WAV_BOUNDARY_BUZZ_MIN_SAMPLES,
        int(round(sample_rate * 0.002)),
    )
    context_span_index = previous_span_index
    context_rms = 0.0
    while context_span_index >= 0:
        context_start, context_end = active_spans[context_span_index]
        pre_candidate_gap = candidate_start - context_end
        if pre_candidate_gap < min_pre_gap_samples:
            return False

        context = pcm[context_start:context_end]
        context_rms, _context_peak, _context_zero_crossing_ratio = _measure_pcm_span(context)
        if context_rms >= WAV_DELAYED_TRAILING_ARTIFACT_MIN_CONTEXT_RMS:
            break

        if context_end - context_start > max_ignored_context_residue_samples:
            return False

        context_span_index -= 1

    if context_span_index < 0:
        return False

    candidate = pcm[candidate_start:candidate_end]
    _candidate_rms, candidate_peak, _candidate_zero_crossing_ratio = _measure_pcm_span(candidate)
    if candidate_peak < WAV_DELAYED_TRAILING_ARTIFACT_MIN_PEAK:
        return False
    if (
        candidate_active_samples > max_active_samples
        and _measure_pcm_difference_energy_ratio(candidate) < WAV_DELAYED_TRAILING_ARTIFACT_MIN_DIFF_ENERGY_RATIO
    ):
        return False

    changed = False
    for sample_index in range(candidate_start, candidate_end):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    return changed


def _suppress_short_trailing_buzz_pcm(pcm: array, sample_rate: int) -> bool:
    changed = False
    for _ in range(3):
        pass_changed = _suppress_short_trailing_buzz_single_pass_pcm(pcm, sample_rate)
        if not pass_changed:
            break
        changed = True

    return changed


def _suppress_short_trailing_buzz_single_pass_pcm(pcm: array, sample_rate: int) -> bool:
    total = len(pcm)
    if total < 64 or sample_rate <= 0:
        return False

    frame_size = max(1, int(round(sample_rate * WAV_NOISE_GATE_FRAME_SECONDS)))
    frame_rms: List[float] = []
    for start in range(0, total, frame_size):
        end = min(total, start + frame_size)
        span = end - start
        if span <= 0:
            continue
        energy = 0.0
        for sample in pcm[start:end]:
            normalized = sample / 32768.0
            energy += normalized * normalized
        frame_rms.append((energy / float(span)) ** 0.5)

    if not frame_rms:
        return False

    max_frame_rms = max(frame_rms)
    if max_frame_rms < WAV_QUIET_GAP_MIN_SPEECH_RMS:
        return False

    max_tail_samples = min(
        max(WAV_TRAILING_BUZZ_MIN_SAMPLES, int(round(sample_rate * WAV_TRAILING_BUZZ_MAX_SECONDS))),
        total // 3,
    )
    if max_tail_samples < WAV_TRAILING_BUZZ_MIN_SAMPLES:
        return False

    if _trim_buzzy_suffix_from_span_pcm(pcm, max(0, total - max_tail_samples * 2), total, sample_rate):
        return True

    min_tail_samples = min(max_tail_samples, WAV_TRAILING_BUZZ_MIN_SAMPLES)
    search_start = max(0, total - max_tail_samples)
    search_end = total - min_tail_samples
    if search_end < search_start:
        return False

    peak_limit = int(round(32767 * WAV_TRAILING_BUZZ_MAX_PEAK_RATIO))
    rms_limit = max(WAV_NOISE_GATE_MIN_RMS * 1.2, max_frame_rms * WAV_TRAILING_BUZZ_MAX_RMS_RATIO)

    trailing_start = -1
    for start in range(search_end, search_start - 1, -1):
        segment = pcm[start:total]
        segment_length = len(segment)
        if segment_length < min_tail_samples:
            continue

        peak = max(abs(sample) for sample in segment)
        if peak <= 0 or peak > peak_limit:
            continue

        energy = 0.0
        for sample in segment:
            normalized = sample / 32768.0
            energy += normalized * normalized
        rms = (energy / float(segment_length)) ** 0.5
        if rms > rms_limit:
            continue

        previous_sign = 0
        zero_crossings = 0
        for sample in segment:
            sign = -1 if sample < 0 else (1 if sample > 0 else 0)
            if sign == 0:
                continue
            if previous_sign != 0 and sign != previous_sign:
                zero_crossings += 1
            previous_sign = sign
        zero_crossing_ratio = zero_crossings / float(max(1, segment_length - 1))
        mean = sum(segment) / float(segment_length)
        dc_ratio = abs(mean) / float((rms * 32768.0) + 1e-6)
        if (
            zero_crossing_ratio < WAV_TRAILING_BUZZ_MIN_ZERO_CROSSING_RATIO
            and dc_ratio < WAV_TRAILING_BUZZ_MIN_DC_RATIO
        ):
            continue

        trailing_start = start

    if trailing_start < 0:
        return False

    fade_samples = max(12, int(round(sample_rate * WAV_TRAILING_BUZZ_FADE_SECONDS)))
    fade_start = max(0, trailing_start - fade_samples)
    fade_length = trailing_start - fade_start
    changed = False

    if fade_length > 0:
        for offset in range(fade_length):
            sample_index = fade_start + offset
            gain = (fade_length - (offset + 1)) / float(fade_length)
            adjusted = int(round(pcm[sample_index] * gain))
            if adjusted != pcm[sample_index]:
                pcm[sample_index] = adjusted
                changed = True

    for sample_index in range(trailing_start, total):
        if pcm[sample_index] != 0:
            pcm[sample_index] = 0
            changed = True

    return changed


def _declip_flat_topped_pcm_runs(pcm: array) -> bool:
    limit = int(round(32767 * WAV_DECLIP_THRESHOLD))
    changed = False
    index = 0
    total = len(pcm)

    while index < total:
        sample = pcm[index]
        if abs(sample) < limit:
            index += 1
            continue

        start = index
        sign = 1 if sample >= 0 else -1
        while index < total:
            current = pcm[index]
            if abs(current) < limit or (1 if current >= 0 else -1) != sign:
                break
            index += 1

        left_index = start - 1
        right_index = index
        left_value = pcm[left_index] if left_index >= 0 else 0
        right_value = pcm[right_index] if right_index < total else 0
        span = max(1, right_index - left_index)

        for clipped_index in range(start, right_index):
            blend = (clipped_index - left_index) / float(span)
            replacement = int(round(left_value + (right_value - left_value) * blend))
            if replacement != pcm[clipped_index]:
                pcm[clipped_index] = replacement
                changed = True

    return changed


def build_tts_service(root_dir: Path, config: Dict[str, Any]):
    provider = str(config.get("tts_provider", "none") or "none").strip().lower() or "none"
    if provider in {"gptsovits", "gpt-sovits", "gpt_sovits"}:
        return GptSoVitsService(root_dir=root_dir, config=config)

    return PlaceholderTTSService(
        provider="none",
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
        provider_text = _normalize_text_for_tts_provider(normalized_text)
        if not provider_text:
            raise TTSServiceUnavailableError("text has no speakable content")

        if not self.api_key or _looks_like_placeholder(self.api_key):
            raise TTSServiceUnavailableError("GPT-SoVITS API key is not configured.")

        voice_profile = self._resolve_voice_profile(voice)
        request_options = dict(options or {})
        payload = self._build_payload(
            provider_text,
            voice_profile,
            thread_id,
            user_id,
            request_options,
            reference_text=normalized_text,
        )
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
                    audio_format = _guess_audio_format(content_type, voice_profile.output_format or self.output_format)
                    return TTSResult(
                        text=normalized_text,
                        audio_bytes=_normalize_wav_headroom(response_bytes, audio_format),
                        audio_format=audio_format,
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
            audio_bytes = _normalize_wav_headroom(audio_bytes, audio_format)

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
            normalized_extra_body = dict(extra_body) if isinstance(extra_body, dict) else {}
            normalized_extra_body.pop(REFERENCE_PROFILES_FIELD, None)
            reference_profiles = _normalize_reference_profiles(raw_profile.get(REFERENCE_PROFILES_FIELD))
            for field_name in PROMPT_AUDIO_PROFILE_FIELDS + PROMPT_TEXT_PROFILE_FIELDS:
                raw_value = raw_profile.get(field_name)
                if raw_value is None:
                    continue
                if isinstance(raw_value, str):
                    normalized_value = raw_value.strip()
                    if not normalized_value:
                        continue
                    normalized_extra_body.setdefault(field_name, normalized_value)
                elif raw_value:
                    normalized_extra_body.setdefault(field_name, raw_value)
            profiles[normalized_voice_id] = VoiceProfile(
                voice_id=normalized_voice_id,
                name=str(raw_profile.get("name", normalized_voice_id) or normalized_voice_id).strip() or normalized_voice_id,
                api_url=str(raw_profile.get("api_url", "") or "").strip(),
                model_id=str(raw_profile.get("model_id", "") or "").strip(),
                speaker_id=str(raw_profile.get("speaker_id", "") or "").strip(),
                output_format=_normalize_output_format(raw_profile.get("output_format", self.output_format), self.output_format),
                speed=_coerce_float(raw_profile.get("speed")),
                emotion=str(raw_profile.get("emotion", "") or "").strip(),
                text_lang=str(raw_profile.get("text_lang", "zh") or "zh").strip() or "zh",
                prompt_lang=str(raw_profile.get("prompt_lang", "zh") or "zh").strip() or "zh",
                extra_body=normalized_extra_body,
                reference_profiles=reference_profiles,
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
        reference_text: Optional[str] = None,
    ) -> Dict[str, Any]:
        requested_speed = _coerce_float(options.get("speed"))
        requested_format = _normalize_output_format(
            options.get("audio_format") or options.get("format"),
            voice_profile.output_format or self.output_format,
        )
        explicit_text_lang = str(options.get("text_lang") or "").strip().lower()
        configured_text_lang = str(voice_profile.text_lang or "zh").strip().lower() or "zh"
        resolved_text_lang = explicit_text_lang or _resolve_text_lang_for_input(text, configured_text_lang)
        payload: Dict[str, Any] = {
            "text": text,
            "voice": voice_profile.voice_id,
            "output_format": requested_format,
            "text_lang": resolved_text_lang,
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

        if voice_profile.model_id:
            payload["model_id"] = voice_profile.model_id
        if voice_profile.speaker_id:
            payload["speaker_id"] = voice_profile.speaker_id

        for key, value in voice_profile.extra_body.items():
            if key == REFERENCE_PROFILES_FIELD:
                continue
            if key not in payload and value is not None:
                payload[key] = value

        requested_reference_profile = str(
            options.get("reference_profile") or options.get("reference_profile_id") or ""
        ).strip()
        if not _should_use_default_reference_profile(requested_reference_profile):
            selected_reference_key = _select_reference_profile_key(
                str(reference_text or text),
                voice_profile.reference_profiles,
                requested_reference_profile,
            )
            if selected_reference_key:
                _apply_reference_profile_to_payload(payload, voice_profile.reference_profiles[selected_reference_key])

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
