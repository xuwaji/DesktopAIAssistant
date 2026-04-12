from __future__ import annotations

import argparse
import asyncio
import base64
import contextlib
import hmac
import io
import json
import logging
import math
import os
import sys
import threading
import time
import wave
from array import array
from pathlib import Path
from typing import Any, Dict, Iterable, Optional, Tuple

from fastapi import FastAPI, Header, HTTPException, Request
import uvicorn


PASSTHROUGH_FIELDS = {
    "batch_size",
    "batch_threshold",
    "fragment_interval",
    "parallel_infer",
    "repetition_penalty",
    "return_fragment",
    "sample_steps",
    "seed",
    "split_bucket",
    "super_sampling",
    "temperature",
    "text_split_method",
    "top_k",
    "top_p",
}

PCM_HEADROOM_PEAK = 0.92
PCM_FLOAT_OVERSHOOT_THRESHOLD = 16.0
PCM_DECLIP_THRESHOLD = 0.999


def _extract_bearer_token(authorization: str) -> str:
    parts = str(authorization or "").strip().split(None, 1)
    if len(parts) != 2:
        return ""
    scheme, token = parts
    if scheme.lower() != "bearer":
        return ""
    return token.strip()


def _is_authorized(authorization: str, expected_api_key: str) -> bool:
    expected = str(expected_api_key or "").strip()
    if not expected:
        return False
    return hmac.compare_digest(_extract_bearer_token(authorization), expected)


def _iter_scalar_samples(value: Any) -> Iterable[Any]:
    if hasattr(value, "detach"):
        value = value.detach().cpu().numpy()
    if hasattr(value, "tolist"):
        value = value.tolist()
    if isinstance(value, (list, tuple)):
        for item in value:
            yield from _iter_scalar_samples(item)
        return
    yield value


def _samples_to_wav_bytes(samples: Any, sample_rate: int) -> bytes:
    pcm = _prepare_samples_for_pcm(_iter_scalar_samples(samples))

    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)
        wav_file.setframerate(int(sample_rate))
        wav_file.writeframes(pcm.tobytes())
    return buffer.getvalue()


def _resolve_tts_run_output(run_output: Any) -> Tuple[int, Any]:
    if isinstance(run_output, tuple) and len(run_output) == 2:
        return int(run_output[0]), run_output[1]

    try:
        iterator = iter(run_output)
    except TypeError as exception:
        raise ValueError("GPT-SoVITS TTS.run returned an unsupported output format.") from exception

    sample_rate: Optional[int] = None
    audio_chunks = []
    for chunk in iterator:
        if not (isinstance(chunk, tuple) and len(chunk) == 2):
            raise ValueError("GPT-SoVITS TTS.run returned an unsupported chunk format.")
        chunk_rate = int(chunk[0])
        if sample_rate is None:
            sample_rate = chunk_rate
        elif chunk_rate != sample_rate:
            raise ValueError("GPT-SoVITS TTS.run returned chunks with different sample rates.")
        audio_chunks.append(chunk[1])

    if sample_rate is None:
        raise ValueError("GPT-SoVITS TTS.run returned no audio chunks.")
    if len(audio_chunks) == 1:
        return sample_rate, audio_chunks[0]
    return sample_rate, audio_chunks


def _coerce_float(value: Any, default: float) -> float:
    try:
        if value is None or value == "":
            return default
        return float(value)
    except (TypeError, ValueError):
        return default


def _pick_text(payload: Dict[str, Any], *keys: str, default: str = "") -> str:
    for key in keys:
        value = payload.get(key)
        if value is None:
            continue
        normalized = str(value).strip()
        if normalized:
            return normalized
    return default


def _resolve_optional_path(value: Optional[str], root: Path) -> Optional[Path]:
    normalized = str(value or "").strip()
    if not normalized:
        return None
    candidate = Path(normalized)
    if candidate.is_absolute():
        return candidate.resolve()
    return (root / candidate).resolve()


def _resolve_gptsovits_root(configured_root: str) -> Path:
    candidates = []
    if configured_root:
        candidates.append(Path(configured_root))
    candidates.extend(
        [
            Path.cwd(),
            Path("/workspace/GPT-SoVITS"),
            Path("/workspace/GPT-SoVITS-main"),
            Path("/workspace/GPT-SoVITS-v2"),
            Path("/root/GPT-SoVITS"),
            Path("/root/GPT-SoVITS-main"),
        ]
    )

    for candidate in candidates:
        resolved = candidate.expanduser().resolve()
        if (resolved / "GPT_SoVITS" / "TTS_infer_pack").exists():
            return resolved
        if (resolved / "TTS_infer_pack").exists() and (resolved / "configs").exists():
            return resolved.parent if resolved.name == "GPT_SoVITS" else resolved

    raise FileNotFoundError(
        "Unable to locate GPT-SoVITS. Pass --gpt-sovits-root pointing at the repository root."
    )


def _coerce_audio_sample(value: Any) -> float:
    try:
        numeric = float(value)
    except (TypeError, ValueError):
        return 0.0

    return numeric if math.isfinite(numeric) else 0.0


def _prepare_samples_for_pcm(samples: Iterable[Any]) -> array:
    raw_samples = []
    saw_non_integer_sample = False
    for sample in samples:
        raw_samples.append(_coerce_audio_sample(sample))
        if not isinstance(sample, int):
            saw_non_integer_sample = True

    peak = max((abs(sample) for sample in raw_samples), default=0.0)
    if peak <= 0:
        return array("h", [0 for _ in raw_samples])

    if peak <= 1.0 or (saw_non_integer_sample and peak <= PCM_FLOAT_OVERSHOOT_THRESHOLD):
        normalized_samples = raw_samples
    else:
        normalized_samples = [sample / 32768.0 for sample in raw_samples]

    pcm = array("h")
    for sample in normalized_samples:
        normalized = max(-1.0, min(1.0, sample))
        pcm.append(max(-32768, min(32767, int(round(normalized * 32767.0)))))

    _declip_flat_topped_pcm_runs(pcm)
    peak = max((abs(sample) for sample in pcm), default=0)
    target_peak = int(round(32767 * PCM_HEADROOM_PEAK))
    if peak > target_peak and peak > 0:
        rescaled = array("h")
        multiplier = target_peak / float(peak)
        for sample in pcm:
            rescaled.append(max(-32768, min(32767, int(round(sample * multiplier)))))
        return rescaled

    return pcm


def _declip_flat_topped_pcm_runs(pcm: array) -> bool:
    limit = int(round(32767 * PCM_DECLIP_THRESHOLD))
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


class GptSoVitsRuntime:
    def __init__(
        self,
        root: Path,
        config_path: Optional[Path],
        voice_id: str,
        voice_name: str,
        default_ref_audio: Optional[Path],
        default_prompt_text: str,
        default_text_lang: str,
        default_prompt_lang: str,
        gpt_weights: Optional[Path],
        sovits_weights: Optional[Path],
    ) -> None:
        self.root = Path(root)
        self.voice_id = str(voice_id or "aili-main").strip() or "aili-main"
        self.voice_name = str(voice_name or self.voice_id).strip() or self.voice_id
        self.default_ref_audio = default_ref_audio
        self.default_prompt_text = str(default_prompt_text or "").strip()
        self.default_text_lang = str(default_text_lang or "zh").strip() or "zh"
        self.default_prompt_lang = str(default_prompt_lang or "zh").strip() or "zh"
        self.gpt_weights = gpt_weights
        self.sovits_weights = sovits_weights
        self._lock = threading.Lock()

        self._pipeline = self._load_pipeline(config_path)
        self._load_weights()

    def health(self) -> Dict[str, Any]:
        return {
            "status": "ok",
            "provider": "gptsovits",
            "voice": self.voice_id,
            "voice_name": self.voice_name,
            "root": str(self.root),
            "default_ref_audio": str(self.default_ref_audio) if self.default_ref_audio else "",
            "default_ref_audio_exists": bool(self.default_ref_audio and self.default_ref_audio.exists()),
            "gpt_weights": str(self.gpt_weights) if self.gpt_weights else "",
            "sovits_weights": str(self.sovits_weights) if self.sovits_weights else "",
        }

    def synthesize(self, payload: Dict[str, Any]) -> Dict[str, Any]:
        text = _pick_text(payload, "text")
        if not text:
            raise ValueError("text is required")

        ref_audio = _resolve_optional_path(
            _pick_text(payload, "ref_audio_path", "reference_audio_path", "prompt_audio_path"),
            self.root,
        )
        if ref_audio is None:
            ref_audio = self.default_ref_audio
        if ref_audio is None:
            raise ValueError("ref_audio_path is required unless --default-ref-audio is configured")
        if not ref_audio.exists():
            raise FileNotFoundError(f"Reference audio was not found: {ref_audio}")

        request_payload: Dict[str, Any] = {
            "text": text,
            "text_lang": _pick_text(payload, "text_lang", default=self.default_text_lang),
            "ref_audio_path": str(ref_audio),
            "prompt_text": _pick_text(payload, "prompt_text", default=self.default_prompt_text),
            "prompt_lang": _pick_text(payload, "prompt_lang", default=self.default_prompt_lang),
            "speed_factor": _coerce_float(payload.get("speed_factor", payload.get("speed")), 1.0),
            "media_type": "wav",
        }
        for key in PASSTHROUGH_FIELDS:
            if key in payload and payload[key] is not None:
                request_payload[key] = payload[key]

        with self._lock:
            sample_rate, audio_samples = _resolve_tts_run_output(self._pipeline.run(request_payload))

        wav_bytes = _samples_to_wav_bytes(audio_samples, int(sample_rate))
        return {
            "success": True,
            "provider": "gptsovits",
            "voice": _pick_text(payload, "voice", default=self.voice_id),
            "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
            "audio_format": "wav",
            "duration_seconds": self._estimate_duration_seconds(wav_bytes),
        }

    def _load_pipeline(self, config_path: Optional[Path]):
        root_str = str(self.root)
        package_str = str(self.root / "GPT_SoVITS")
        if root_str not in sys.path:
            sys.path.insert(0, root_str)
        if package_str not in sys.path:
            sys.path.insert(0, package_str)

        from TTS_infer_pack.TTS import TTS, TTS_Config

        resolved_config = config_path or (self.root / "GPT_SoVITS" / "configs" / "tts_infer.yaml")
        tts_config = TTS_Config(str(resolved_config))
        return TTS(tts_config)

    def _load_weights(self) -> None:
        if self.gpt_weights:
            self._pipeline.init_t2s_weights(str(self.gpt_weights))
        if self.sovits_weights:
            self._pipeline.init_vits_weights(str(self.sovits_weights))

    @staticmethod
    def _estimate_duration_seconds(wav_bytes: bytes) -> Optional[float]:
        try:
            with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
                frames = wav_file.getnframes()
                rate = wav_file.getframerate()
                return frames / float(rate) if rate else None
        except Exception:
            return None


def create_app(runtime: GptSoVitsRuntime, api_key: str) -> FastAPI:
    app = FastAPI(title="AutoDL GPT-SoVITS API", version="0.1.0")
    configured_key = str(api_key or "").strip()

    @app.get("/health")
    async def health_route() -> Dict[str, Any]:
        return {
            **runtime.health(),
            "auth_configured": bool(configured_key),
            "routes": ["/health", "/tts"],
        }

    @app.post("/tts")
    async def tts_route(request: Request, authorization: str = Header(default="")) -> Dict[str, Any]:
        if not configured_key:
            raise HTTPException(status_code=503, detail="GPT-SoVITS API key is not configured.")
        if not _is_authorized(authorization, configured_key):
            raise HTTPException(status_code=403, detail="Invalid GPT-SoVITS API key.")

        try:
            payload = await request.json()
        except Exception as exception:
            raise HTTPException(status_code=400, detail=f"Invalid JSON body: {exception}") from exception
        if not isinstance(payload, dict):
            raise HTTPException(status_code=400, detail="JSON body must be an object.")

        try:
            return await asyncio.to_thread(runtime.synthesize, payload)
        except ValueError as exception:
            raise HTTPException(status_code=400, detail=str(exception)) from exception
        except FileNotFoundError as exception:
            raise HTTPException(status_code=404, detail=str(exception)) from exception
        except Exception as exception:
            logging.exception("[GPT-SoVITS] Synthesis failed")
            raise HTTPException(status_code=500, detail=str(exception)) from exception

    return app


def _build_argument_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Expose one GPT-SoVITS voice as a minimal /tts JSON API.")
    parser.add_argument("--host", default=os.getenv("AUTODL_GPTSOVITS_HOST", "0.0.0.0"))
    parser.add_argument("--port", type=int, default=int(os.getenv("AUTODL_GPTSOVITS_PORT", "6008")))
    parser.add_argument("--api-key", default=os.getenv("AUTODL_GPTSOVITS_API_KEY", ""))
    parser.add_argument("--gpt-sovits-root", default=os.getenv("GPT_SOVITS_ROOT", ""))
    parser.add_argument("--config-path", default=os.getenv("GPT_SOVITS_CONFIG_PATH", ""))
    parser.add_argument("--voice-id", default=os.getenv("AUTODL_GPTSOVITS_VOICE_ID", "aili-main"))
    parser.add_argument("--voice-name", default=os.getenv("AUTODL_GPTSOVITS_VOICE_NAME", "爱莉希雅"))
    parser.add_argument("--default-ref-audio", default=os.getenv("AUTODL_GPTSOVITS_DEFAULT_REF_AUDIO", ""))
    parser.add_argument("--default-prompt-text", default=os.getenv("AUTODL_GPTSOVITS_DEFAULT_PROMPT_TEXT", ""))
    parser.add_argument("--default-text-lang", default=os.getenv("AUTODL_GPTSOVITS_DEFAULT_TEXT_LANG", "zh"))
    parser.add_argument("--default-prompt-lang", default=os.getenv("AUTODL_GPTSOVITS_DEFAULT_PROMPT_LANG", "zh"))
    parser.add_argument("--gpt-weights", default=os.getenv("AUTODL_GPTSOVITS_GPT_WEIGHTS", ""))
    parser.add_argument("--sovits-weights", default=os.getenv("AUTODL_GPTSOVITS_SOVITS_WEIGHTS", ""))
    parser.add_argument("--log-level", default=os.getenv("AUTODL_GPTSOVITS_LOG_LEVEL", "info"))
    return parser


def main() -> None:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    args = _build_argument_parser().parse_args()
    root = _resolve_gptsovits_root(args.gpt_sovits_root)
    config_path = _resolve_optional_path(args.config_path, root)
    default_ref_audio = _resolve_optional_path(args.default_ref_audio, root)
    gpt_weights = _resolve_optional_path(args.gpt_weights, root)
    sovits_weights = _resolve_optional_path(args.sovits_weights, root)

    started_at = time.time()
    runtime = GptSoVitsRuntime(
        root=root,
        config_path=config_path,
        voice_id=args.voice_id,
        voice_name=args.voice_name,
        default_ref_audio=default_ref_audio,
        default_prompt_text=args.default_prompt_text,
        default_text_lang=args.default_text_lang,
        default_prompt_lang=args.default_prompt_lang,
        gpt_weights=gpt_weights,
        sovits_weights=sovits_weights,
    )
    logging.info("[GPT-SoVITS] Runtime loaded in %.1fs: %s", time.time() - started_at, json.dumps(runtime.health(), ensure_ascii=False))
    app = create_app(runtime, args.api_key)
    uvicorn.run(app, host=str(args.host), port=int(args.port), log_level=str(args.log_level))


if __name__ == "__main__":
    with contextlib.suppress(KeyboardInterrupt):
        main()
