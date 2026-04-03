from __future__ import annotations

import argparse
import asyncio
import base64
import contextlib
import json
import logging
import os
import sys
import time
import uuid
import wave
from pathlib import Path
from threading import Lock
from typing import Any, Dict, Optional

from fastapi import FastAPI, Header, HTTPException
import uvicorn


PROMPT_AUDIO_FIELDS = (
    "spk_audio_prompt",
    "prompt_audio_path",
    "speaker_audio_path",
    "speaker_audio_prompt",
    "speaker_prompt_path",
    "reference_audio_path",
    "reference_audio",
)

FLOAT_OPTION_FIELDS = (
    "emo_alpha",
    "top_p",
    "temperature",
    "length_penalty",
    "repetition_penalty",
)

INT_OPTION_FIELDS = (
    "top_k",
    "num_beams",
    "max_mel_tokens",
    "max_text_tokens_per_segment",
)

BOOL_OPTION_FIELDS = (
    "do_sample",
    "use_emo_text",
    "use_random",
    "verbose",
)


def _parse_bool(value: Any, default: bool = False) -> bool:
    if isinstance(value, bool):
        return value
    if value is None:
        return default
    normalized = str(value).strip().lower()
    if normalized in {"1", "true", "yes", "y", "on"}:
        return True
    if normalized in {"0", "false", "no", "n", "off"}:
        return False
    return default


def _coerce_float(value: Any) -> Optional[float]:
    try:
        if value in {None, ""}:
            return None
        return float(value)
    except (TypeError, ValueError):
        return None


def _coerce_int(value: Any) -> Optional[int]:
    try:
        if value in {None, ""}:
            return None
        return int(value)
    except (TypeError, ValueError):
        return None


def _normalize_output_format(value: Any) -> str:
    normalized = str(value or "wav").strip().lower() or "wav"
    return normalized if normalized in {"wav"} else "wav"


def _parse_emo_vector(value: Any) -> Optional[list[float]]:
    candidate = value
    if isinstance(candidate, str):
        normalized = candidate.strip()
        if not normalized:
            return None
        try:
            candidate = json.loads(normalized)
        except json.JSONDecodeError:
            return None

    if not isinstance(candidate, list):
        return None

    values: list[float] = []
    for item in candidate:
        coerced = _coerce_float(item)
        if coerced is None:
            return None
        values.append(coerced)
    return values or None


def _extract_auth_token(authorization: Optional[str], x_api_key: Optional[str]) -> str:
    if x_api_key:
        return x_api_key.strip()

    normalized = str(authorization or "").strip()
    if not normalized:
        return ""
    if normalized.lower().startswith("bearer "):
        return normalized[7:].strip()
    return normalized


def _resolve_indextts_root(configured_root: Optional[str]) -> Path:
    candidates: list[Path] = []
    if configured_root:
        candidates.append(Path(configured_root).expanduser())

    current_file = Path(__file__).resolve()
    candidates.extend(
        [
            Path.cwd(),
            current_file.parent,
            current_file.parent.parent,
            Path("/workspace/index-tts"),
        ]
    )

    seen: set[str] = set()
    for candidate in candidates:
        resolved = candidate.resolve()
        marker = str(resolved)
        if marker in seen:
            continue
        seen.add(marker)

        if (resolved / "indextts" / "infer_v2.py").exists() and (resolved / "checkpoints").exists():
            return resolved

    raise RuntimeError(
        "Unable to locate the IndexTTS repository root. Pass --indextts-root and point it at the folder "
        "that contains indextts/infer_v2.py and checkpoints/."
    )


def _load_indextts_class(indextts_root: Path):
    root_str = str(indextts_root)
    package_str = str(indextts_root / "indextts")
    if root_str not in sys.path:
        sys.path.insert(0, root_str)
    if package_str not in sys.path:
        sys.path.insert(0, package_str)

    from indextts.infer_v2 import IndexTTS2

    return IndexTTS2


def _resolve_optional_path(value: Any, root_dir: Path) -> Optional[Path]:
    normalized = str(value or "").strip()
    if not normalized:
        return None

    candidate = Path(normalized).expanduser()
    if not candidate.is_absolute():
        candidate = (root_dir / candidate).resolve()
    return candidate


def _read_wave_duration_seconds(audio_path: Path) -> Optional[float]:
    try:
        with contextlib.closing(wave.open(str(audio_path), "rb")) as wav_file:
            frame_rate = wav_file.getframerate()
            if frame_rate <= 0:
                return None
            return wav_file.getnframes() / float(frame_rate)
    except Exception:
        logging.exception("[CloudStudioTTS] Failed to read WAV duration from %s", audio_path)
        return None


def _coerce_output_path(result: Any, fallback_path: Path) -> Path:
    if isinstance(result, Path):
        return result
    if isinstance(result, str) and result.strip():
        return Path(result.strip())
    if isinstance(result, (list, tuple)):
        for item in reversed(result):
            if isinstance(item, Path):
                return item
            if isinstance(item, str) and item.strip():
                return Path(item.strip())
    return fallback_path


class CloudStudioIndexTTSService:
    def __init__(
        self,
        indextts_root: Path,
        checkpoints_dir: Optional[str] = None,
        default_spk_audio_prompt: Optional[str] = None,
        use_fp16: bool = False,
    ) -> None:
        self.indextts_root = indextts_root
        self.checkpoints_dir = (
            Path(checkpoints_dir).expanduser().resolve()
            if checkpoints_dir
            else (self.indextts_root / "checkpoints").resolve()
        )
        self.default_spk_audio_prompt = _resolve_optional_path(default_spk_audio_prompt, self.indextts_root)
        self.output_dir = (self.indextts_root / "outputs" / "api").resolve()
        self.output_dir.mkdir(parents=True, exist_ok=True)
        self._lock = Lock()

        IndexTTS2 = _load_indextts_class(self.indextts_root)
        self._model = IndexTTS2(
            cfg_path=str(self.checkpoints_dir / "config.yaml"),
            model_dir=str(self.checkpoints_dir),
            use_fp16=use_fp16,
        )

    def status(self) -> Dict[str, Any]:
        return {
            "status": "ok",
            "provider": "indextts2-local",
            "indextts_root": str(self.indextts_root),
            "checkpoints_dir": str(self.checkpoints_dir),
            "default_spk_audio_prompt": str(self.default_spk_audio_prompt) if self.default_spk_audio_prompt else None,
            "default_spk_audio_prompt_exists": bool(self.default_spk_audio_prompt and self.default_spk_audio_prompt.exists()),
        }

    def synthesize(self, payload: Dict[str, Any]) -> Dict[str, Any]:
        text = str(payload.get("text", "") or "").strip()
        if not text:
            raise ValueError("text is required")

        output_format = _normalize_output_format(payload.get("output_format"))
        if output_format != "wav":
            raise ValueError("CloudStudio IndexTTS wrapper currently supports only wav output.")

        spk_audio_prompt = None
        for field_name in PROMPT_AUDIO_FIELDS:
            spk_audio_prompt = _resolve_optional_path(payload.get(field_name), self.indextts_root)
            if spk_audio_prompt is not None:
                break
        if spk_audio_prompt is None:
            spk_audio_prompt = self.default_spk_audio_prompt
        if spk_audio_prompt is None:
            raise ValueError("spk_audio_prompt is required. Provide it in the request or start the service with --default-spk-audio-prompt.")
        if not spk_audio_prompt.exists():
            raise FileNotFoundError(f"Speaker prompt audio was not found: {spk_audio_prompt}")

        emo_audio_prompt = _resolve_optional_path(payload.get("emo_audio_prompt"), self.indextts_root)
        if emo_audio_prompt is not None and not emo_audio_prompt.exists():
            raise FileNotFoundError(f"Emotion prompt audio was not found: {emo_audio_prompt}")

        emotion_text = str(payload.get("emo_text", "") or "").strip()
        if not emotion_text:
            emotion_text = str(payload.get("emotion", "") or "").strip()

        use_emo_text = _parse_bool(payload.get("use_emo_text"), bool(emotion_text))
        use_random = _parse_bool(payload.get("use_random"), False)
        verbose = _parse_bool(payload.get("verbose"), False)

        output_path = self.output_dir / f"tts_{int(time.time())}_{uuid.uuid4().hex}.wav"
        infer_kwargs: Dict[str, Any] = {
            "spk_audio_prompt": str(spk_audio_prompt),
            "text": text,
            "output_path": str(output_path),
            "use_random": use_random,
            "verbose": verbose,
        }

        if emo_audio_prompt is not None:
            infer_kwargs["emo_audio_prompt"] = str(emo_audio_prompt)

        if use_emo_text or emotion_text:
            infer_kwargs["use_emo_text"] = use_emo_text
            if emotion_text:
                infer_kwargs["emo_text"] = emotion_text

        emo_vector = _parse_emo_vector(payload.get("emo_vector"))
        if emo_vector is not None:
            infer_kwargs["emo_vector"] = emo_vector

        for option_name in FLOAT_OPTION_FIELDS:
            coerced = _coerce_float(payload.get(option_name))
            if coerced is not None:
                infer_kwargs[option_name] = coerced

        for option_name in INT_OPTION_FIELDS:
            coerced = _coerce_int(payload.get(option_name))
            if coerced is not None:
                infer_kwargs[option_name] = coerced

        for option_name in BOOL_OPTION_FIELDS:
            if option_name not in {"use_emo_text", "use_random", "verbose"} and payload.get(option_name) is not None:
                infer_kwargs[option_name] = _parse_bool(payload.get(option_name))

        final_path = output_path
        with self._lock:
            result = self._model.infer(**infer_kwargs)
            final_path = _coerce_output_path(result, output_path)

        if not final_path.exists():
            raise RuntimeError(f"IndexTTS inference did not create an audio file: {final_path}")

        audio_bytes = final_path.read_bytes()
        duration_seconds = _read_wave_duration_seconds(final_path)

        try:
            if final_path.exists():
                final_path.unlink()
        except OSError:
            logging.warning("[CloudStudioTTS] Failed to delete temporary output %s", final_path)

        return {
            "success": True,
            "provider": "indextts2-local",
            "voice": str(payload.get("voice", "") or "").strip(),
            "audio_base64": base64.b64encode(audio_bytes).decode("ascii"),
            "audio_format": output_format,
            "duration_seconds": duration_seconds,
            "metadata": payload.get("metadata") if isinstance(payload.get("metadata"), dict) else {},
        }


def create_app(service: CloudStudioIndexTTSService, api_key: str) -> FastAPI:
    app = FastAPI(title="CloudStudio IndexTTS API", version="0.1.0")

    def require_auth(authorization: Optional[str], x_api_key: Optional[str]) -> None:
        if not api_key:
            return

        token = _extract_auth_token(authorization, x_api_key)
        if token != api_key:
            raise HTTPException(status_code=401, detail="Unauthorized")

    @app.get("/health")
    async def health_route() -> Dict[str, Any]:
        return service.status()

    @app.post("/tts")
    async def tts_route(
        payload: Dict[str, Any],
        authorization: Optional[str] = Header(default=None),
        x_api_key: Optional[str] = Header(default=None),
    ) -> Dict[str, Any]:
        require_auth(authorization, x_api_key)
        try:
            return await asyncio.to_thread(service.synthesize, payload)
        except (ValueError, FileNotFoundError) as exception:
            raise HTTPException(status_code=400, detail=str(exception)) from exception
        except HTTPException:
            raise
        except Exception as exception:
            logging.exception("[CloudStudioTTS] Synthesis failed")
            raise HTTPException(status_code=500, detail=str(exception)) from exception

    return app


def _build_argument_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Expose a minimal /tts JSON API for a local CloudStudio IndexTTS checkout.")
    parser.add_argument("--host", default=os.getenv("CLOUDSTUDIO_TTS_HOST", "0.0.0.0"))
    parser.add_argument("--port", type=int, default=int(os.getenv("CLOUDSTUDIO_TTS_PORT", "8001")))
    parser.add_argument("--api-key", default=os.getenv("CLOUDSTUDIO_TTS_API_KEY", ""))
    parser.add_argument("--indextts-root", default=os.getenv("INDEXTTS_ROOT", ""))
    parser.add_argument("--checkpoints-dir", default=os.getenv("INDEXTTS_CHECKPOINTS_DIR", ""))
    parser.add_argument(
        "--default-spk-audio-prompt",
        default=os.getenv("INDEXTTS_DEFAULT_SPK_AUDIO_PROMPT", ""),
        help="Optional default speaker prompt WAV path. Relative paths are resolved from the IndexTTS repo root.",
    )
    parser.add_argument("--use-fp16", action="store_true", default=_parse_bool(os.getenv("INDEXTTS_USE_FP16"), False))
    parser.add_argument("--log-level", default=os.getenv("CLOUDSTUDIO_TTS_LOG_LEVEL", "info"))
    return parser


def main() -> None:
    parser = _build_argument_parser()
    args = parser.parse_args()

    logging.basicConfig(
        level=getattr(logging, str(args.log_level).strip().upper(), logging.INFO),
        format="%(asctime)s %(levelname)s %(message)s",
    )

    indextts_root = _resolve_indextts_root(args.indextts_root)
    service = CloudStudioIndexTTSService(
        indextts_root=indextts_root,
        checkpoints_dir=args.checkpoints_dir or None,
        default_spk_audio_prompt=args.default_spk_audio_prompt or None,
        use_fp16=bool(args.use_fp16),
    )
    app = create_app(service, api_key=str(args.api_key or "").strip())
    uvicorn.run(app, host=str(args.host), port=int(args.port), log_level=str(args.log_level))


if __name__ == "__main__":
    main()
