from __future__ import annotations

import argparse
import json
import mimetypes
import sys
import uuid
from pathlib import Path
from typing import Any, Dict, Optional, Tuple
from urllib import error, request


DEFAULT_CHAT_MESSAGE = "你好，请用一句话确认聊天链路已经打通。"
DEFAULT_TTS_TEXT = "你好，我是爱丽。"
DEFAULT_VOICE = "aili-main"


class ProbeError(RuntimeError):
    pass


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Probe the deployed Desktop AI runtime endpoints for mixed CloudStudio TTS validation."
    )
    parser.add_argument("--base-url", required=True, help="Base URL of the main backend, for example https://example.com")
    parser.add_argument("--timeout", type=int, default=30, help="Request timeout in seconds")
    parser.add_argument("--message", default=DEFAULT_CHAT_MESSAGE, help="Chat probe message")
    parser.add_argument("--tts-text", default=DEFAULT_TTS_TEXT, help="TTS probe text")
    parser.add_argument("--voice", default=DEFAULT_VOICE, help="Voice id used for the TTS probe")
    parser.add_argument("--model-id", default="", help="Optional chat model id, for example qwen-flash")
    parser.add_argument("--audio-file", default="", help="Optional WAV file path used to probe /one_shot")
    return parser.parse_args()


def normalize_base_url(value: str) -> str:
    normalized = str(value or "").strip()
    if not normalized:
        raise ProbeError("base URL is required")
    return normalized.rstrip("/")


def build_url(base_url: str, path: str) -> str:
    return f"{normalize_base_url(base_url)}{path}"


def load_json_response(method: str, url: str, payload: Optional[Dict[str, Any]], timeout: int, headers: Optional[Dict[str, str]] = None) -> Dict[str, Any]:
    request_headers = {"Accept": "application/json"}
    if headers:
        request_headers.update(headers)

    body = None
    if payload is not None:
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        request_headers["Content-Type"] = "application/json"

    req = request.Request(url, data=body, method=method.upper(), headers=request_headers)
    try:
        with request.urlopen(req, timeout=timeout) as response:
            raw = response.read()
    except error.HTTPError as exception:
        detail = exception.read().decode("utf-8", errors="replace").strip()
        raise ProbeError(f"{method.upper()} {url} failed with HTTP {exception.code}: {detail or 'empty response body'}") from exception
    except error.URLError as exception:
        raise ProbeError(f"{method.upper()} {url} failed: {exception.reason}") from exception

    try:
        data = json.loads(raw.decode("utf-8"))
    except Exception as exception:
        raise ProbeError(f"{method.upper()} {url} returned invalid JSON: {exception}") from exception

    if isinstance(data, dict) and data.get("success") is False:
        raise ProbeError(f"{method.upper()} {url} returned an application error: {data.get('error', 'unknown error')}")
    return data


def build_multipart_body(fields: Dict[str, str], audio_path: Path) -> Tuple[bytes, str]:
    boundary = f"----DesktopAIAssistantProbe{uuid.uuid4().hex}"
    chunks = []

    for key, value in fields.items():
        chunks.append(f"--{boundary}\r\n".encode("utf-8"))
        chunks.append(f'Content-Disposition: form-data; name="{key}"\r\n\r\n'.encode("utf-8"))
        chunks.append(str(value).encode("utf-8"))
        chunks.append(b"\r\n")

    content_type = mimetypes.guess_type(audio_path.name)[0] or "audio/wav"
    audio_bytes = audio_path.read_bytes()
    chunks.append(f"--{boundary}\r\n".encode("utf-8"))
    chunks.append(
        (
            f'Content-Disposition: form-data; name="file"; filename="{audio_path.name}"\r\n'
            f"Content-Type: {content_type}\r\n\r\n"
        ).encode("utf-8")
    )
    chunks.append(audio_bytes)
    chunks.append(b"\r\n")
    chunks.append(f"--{boundary}--\r\n".encode("utf-8"))

    return b"".join(chunks), f"multipart/form-data; boundary={boundary}"


def load_multipart_json_response(url: str, fields: Dict[str, str], audio_path: Path, timeout: int) -> Dict[str, Any]:
    body, content_type = build_multipart_body(fields, audio_path)
    req = request.Request(
        url,
        data=body,
        method="POST",
        headers={
            "Accept": "application/json",
            "Content-Type": content_type,
        },
    )
    try:
        with request.urlopen(req, timeout=timeout) as response:
            raw = response.read()
    except error.HTTPError as exception:
        detail = exception.read().decode("utf-8", errors="replace").strip()
        raise ProbeError(f"POST {url} failed with HTTP {exception.code}: {detail or 'empty response body'}") from exception
    except error.URLError as exception:
        raise ProbeError(f"POST {url} failed: {exception.reason}") from exception

    try:
        data = json.loads(raw.decode("utf-8"))
    except Exception as exception:
        raise ProbeError(f"POST {url} returned invalid JSON: {exception}") from exception

    if isinstance(data, dict) and data.get("success") is False:
        raise ProbeError(f"POST {url} returned an application error: {data.get('error', 'unknown error')}")
    return data


def print_pass(label: str, detail: str) -> None:
    print(f"[PASS] {label}: {detail}")


def print_skip(label: str, detail: str) -> None:
    print(f"[SKIP] {label}: {detail}")


def extract_runtime_capabilities_payload(data: Dict[str, Any]) -> Dict[str, Any]:
    runtime = data.get("runtime")
    if isinstance(runtime, dict):
        return runtime
    return data


def probe_health(base_url: str, timeout: int) -> None:
    data = load_json_response("GET", build_url(base_url, "/health"), payload=None, timeout=timeout)
    if data.get("status") != "ok":
        raise ProbeError("/health did not return status=ok")
    if not data.get("chat_configured", False):
        raise ProbeError("/health reported chat_configured=false")
    if str(data.get("tts_provider", "") or "").strip().lower() != "indextts":
        raise ProbeError("/health did not report tts_provider=indextts")

    print_pass(
        "GET /health",
        f"chat_configured={data.get('chat_configured')} tts_provider={data.get('tts_provider')} agent_available={data.get('agent_available')}",
    )


def probe_capabilities(base_url: str, timeout: int, voice: str) -> None:
    data = load_json_response("GET", build_url(base_url, "/runtime/capabilities"), payload=None, timeout=timeout)
    runtime = extract_runtime_capabilities_payload(data)
    storage = runtime.get("storage") or {}
    tts = runtime.get("tts") or {}
    if not storage.get("ready", False):
        raise ProbeError("/runtime/capabilities reported storage.ready=false")
    if str(tts.get("provider", "") or "").strip().lower() != "indextts":
        raise ProbeError("/runtime/capabilities did not report tts.provider=indextts")
    if not tts.get("available", False):
        raise ProbeError("/runtime/capabilities reported tts.available=false")
    if not tts.get("default_voice_ready", False):
        raise ProbeError("/runtime/capabilities reported tts.default_voice_ready=false")

    detail = (
        f"storage.ready={storage.get('ready')} "
        f"tts.available={tts.get('available')} "
        f"default_voice={tts.get('default_voice')} "
        f"voice_ready={tts.get('default_voice_ready')}"
    )
    if voice and tts.get("default_voice") != voice:
        detail += f" requested_voice={voice}"
    print_pass("GET /runtime/capabilities", detail)


def probe_chat(base_url: str, timeout: int, message: str, model_id: str) -> None:
    payload: Dict[str, Any] = {
        "message": message,
        "includeTts": False,
    }
    if model_id:
        payload["modelId"] = model_id

    data = load_json_response("POST", build_url(base_url, "/chat"), payload=payload, timeout=timeout)
    response = str(data.get("response", "") or "").strip()
    if not response:
        raise ProbeError("/chat returned an empty response")

    model_name = str(data.get("model_name", "") or data.get("model_id", "")).strip()
    thread_id = str(data.get("thread_id", "") or "").strip()
    print_pass("POST /chat", f"model={model_name or 'unknown'} thread_id={thread_id or 'n/a'} response={response[:60]}")


def probe_tts(base_url: str, timeout: int, text: str, voice: str) -> None:
    payload = {
        "text": text,
        "voice": voice,
    }
    data = load_json_response("POST", build_url(base_url, "/tts"), payload=payload, timeout=timeout)
    audio_base64 = str(data.get("audio_base64", "") or "").strip()
    audio_format = str(data.get("audio_format", "") or "").strip()
    if not audio_base64:
        raise ProbeError("/tts did not return audio_base64")
    if not audio_format:
        raise ProbeError("/tts did not return audio_format")

    print_pass("POST /tts", f"voice={data.get('voice', voice)} format={audio_format} audio_base64_length={len(audio_base64)}")


def probe_one_shot(base_url: str, timeout: int, audio_file: str, model_id: str) -> None:
    if not audio_file:
        print_skip("POST /one_shot", "no --audio-file provided")
        return

    audio_path = Path(audio_file).expanduser().resolve()
    if not audio_path.exists():
        raise ProbeError(f"audio file not found: {audio_path}")

    fields = {"includeTts": "false"}
    if model_id:
        fields["modelId"] = model_id

    data = load_multipart_json_response(build_url(base_url, "/one_shot"), fields=fields, audio_path=audio_path, timeout=timeout)
    transcript = str(data.get("text", "") or "").strip()
    response = str(data.get("response", "") or "").strip()
    if not transcript:
        raise ProbeError("/one_shot did not return recognized text")
    if not response:
        raise ProbeError("/one_shot did not return an assistant response")

    print_pass(
        "POST /one_shot",
        f"stt_provider={data.get('stt_provider', 'unknown')} transcript={transcript[:40]} response={response[:60]}",
    )


def main() -> int:
    args = parse_args()
    base_url = normalize_base_url(args.base_url)

    probe_health(base_url, args.timeout)
    probe_capabilities(base_url, args.timeout, args.voice)
    probe_chat(base_url, args.timeout, args.message, args.model_id)
    probe_tts(base_url, args.timeout, args.tts_text, args.voice)
    probe_one_shot(base_url, args.timeout, args.audio_file, args.model_id)

    print_pass("Summary", "remote runtime probe completed successfully")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except ProbeError as exception:
        print(f"[FAIL] {exception}", file=sys.stderr)
        raise SystemExit(1)
