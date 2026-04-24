from __future__ import annotations

import asyncio
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import backend_server


class _FakeResponse:
    def __init__(self, status: int, payload: dict) -> None:
        self.status = status
        self._text = json.dumps(payload, ensure_ascii=False)

    async def text(self) -> str:
        return self._text

    async def __aenter__(self):
        return self

    async def __aexit__(self, exc_type, exc, tb) -> bool:
        return False


class _FakeSession:
    def __init__(self, response: _FakeResponse) -> None:
        self._response = response
        self.last_url = None
        self.last_headers = None
        self.last_json = None
        self.last_timeout = None

    def post(self, url, headers=None, json=None, timeout=None):
        self.last_url = url
        self.last_headers = headers
        self.last_json = json
        self.last_timeout = timeout
        return self._response


class DashScopeSttProviderTests(unittest.TestCase):
    def test_load_config_assigns_local_fallback_for_dashscope_primary(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            config_path = Path(temp_dir) / "backend_config.json"
            config_path.write_text(
                json.dumps(
                    {
                        "stt_provider": "dashscope",
                        "stt_fallback_provider": "none",
                        "dashscope_api_key": "test-api-key",
                        "whisper_model": "base",
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )

            with patch.object(backend_server, "CONFIG_PATH", config_path), patch.dict(os.environ, {}, clear=False):
                config = backend_server.load_config()

        self.assertEqual(config["stt_fallback_provider"], "local")

    def test_extract_dashscope_stt_text_supports_output_choices_shape(self) -> None:
        payload = {
            "output": {
                "choices": [
                    {
                        "message": {
                            "content": [
                                {
                                    "text": "今天天气怎么样",
                                }
                            ]
                        }
                    }
                ]
            }
        }

        self.assertEqual(backend_server._extract_dashscope_stt_text(payload), "今天天气怎么样")

    def test_dashscope_empty_transcript_is_retryable(self) -> None:
        provider = backend_server.DashScopeSTTProvider()
        fake_response = _FakeResponse(
            200,
            {
                "id": "chatcmpl-empty-transcript",
                "choices": [
                    {
                        "message": {
                            "role": "assistant",
                            "content": "",
                        }
                    }
                ],
            },
        )
        fake_session = _FakeSession(fake_response)

        async def fake_get_http_session():
            return fake_session

        original_api_key = backend_server.CONFIG.get("dashscope_api_key")
        try:
            backend_server.CONFIG["dashscope_api_key"] = "test-api-key"
            with patch("backend_server.get_http_session", fake_get_http_session):
                result = asyncio.run(provider.transcribe(b"RIFFfakewavdata"))
        finally:
            backend_server.CONFIG["dashscope_api_key"] = original_api_key

        self.assertEqual(result.error, "DashScope 未返回可用转写结果")
        self.assertTrue(result.retry_recommended)
        self.assertEqual(result.error_code, backend_server.STT_RETRYABLE_AUDIO_CODE)
        self.assertEqual(backend_server.stt_error_status(result), 400)
        self.assertEqual(result.diagnostics.get("http_status"), 200)
        self.assertEqual(result.diagnostics.get("response_id"), "chatcmpl-empty-transcript")
        self.assertTrue(str(result.diagnostics.get("response_preview", "")).strip())


if __name__ == "__main__":
    unittest.main()
