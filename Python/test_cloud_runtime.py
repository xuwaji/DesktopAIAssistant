from __future__ import annotations

import gc
import shutil
import tempfile
import unittest
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))

from runtime_store import RuntimeStore
from tts_service import build_tts_service, split_text_for_streaming


class RuntimeStoreExecutorTests(unittest.TestCase):
    def test_executor_queue_lifecycle(self) -> None:
        temp_dir = tempfile.mkdtemp()
        store = None
        try:
            db_path = Path(temp_dir) / "runtime.db"
            store = RuntimeStore(db_path)
            status = store.initialize()
            self.assertTrue(status.ready)

            device = store.register_executor_device(
                device_id="desktop-main",
                display_name="Main Desktop",
                platform="windows",
                token_hash="hash-value",
                capabilities=["command", "open_application"],
            )
            self.assertIsNotNone(device)
            self.assertEqual(device.device_id, "desktop-main")

            task = store.enqueue_executor_task(
                device_id="desktop-main",
                action_type="command",
                value="echo hello",
                payload={"shell": "powershell"},
                requested_by="test",
                thread_id="thread-1",
            )
            self.assertIsNotNone(task)
            self.assertEqual(store.count_executor_tasks(status="pending"), 1)

            claimed = store.claim_executor_tasks("desktop-main", limit=5, lease_seconds=300)
            self.assertEqual(len(claimed), 1)
            self.assertEqual(claimed[0].status, "claimed")

            completed = store.complete_executor_task(
                request_id=claimed[0].request_id,
                device_id="desktop-main",
                success=True,
                output="hello",
                result={"returncode": 0},
            )
            self.assertIsNotNone(completed)
            self.assertEqual(completed.status, "completed")
            self.assertEqual(store.count_executor_tasks(status="completed"), 1)
        finally:
            store = None
            gc.collect()
            shutil.rmtree(temp_dir, ignore_errors=True)


class GptSoVitsRuntimeServiceTests(unittest.TestCase):
    def test_build_service_with_autodl_voice_profile(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            voice_profiles_path = root / "voice_profiles.json"
            voice_profiles_path.write_text(
                """
                {
                  "aili-main": {
                    "name": "爱莉希雅",
                    "api_url": "https://example.com/tts",
                    "output_format": "wav",
                    "text_lang": "zh",
                    "prompt_lang": "zh",
                    "speed": 1.0
                  }
                }
                """.strip(),
                encoding="utf-8",
            )

            config = {
                "tts_provider": "gptsovits",
                "tts_voice": "aili-main",
                "tts_output_format": "wav",
                "voice_profiles_path": str(voice_profiles_path),
                "gptsovits_api_key": "secret-key",
                "gptsovits_timeout_seconds": 90,
                "gptsovits_auth_scheme": "bearer",
            }

            service = build_tts_service(root_dir=root, config=config)
            self.assertEqual(type(service).__name__, "GptSoVitsService")
            capabilities = service.capabilities()
            self.assertTrue(capabilities["available"])
            self.assertEqual(capabilities["default_voice"], "aili-main")
            self.assertEqual(capabilities["default_voice_mode"], "remote_api")

    def test_build_payload_uses_autodl_voice_defaults(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            voice_profiles_path = root / "voice_profiles.json"
            voice_profiles_path.write_text(
                """
                {
                  "aili-main": {
                    "name": "爱莉希雅",
                    "api_url": "https://example.com/tts",
                    "output_format": "wav",
                    "text_lang": "zh",
                    "prompt_lang": "zh",
                    "speed": 1.0,
                    "extra_body": {
                      "top_k": 15
                    }
                  }
                }
                """.strip(),
                encoding="utf-8",
            )

            config = {
                "tts_provider": "gptsovits",
                "tts_voice": "aili-main",
                "tts_output_format": "wav",
                "voice_profiles_path": str(voice_profiles_path),
                "gptsovits_api_key": "secret-key",
                "gptsovits_timeout_seconds": 90,
                "gptsovits_auth_scheme": "bearer",
            }

            service = build_tts_service(root_dir=root, config=config)
            self.assertEqual(type(service).__name__, "GptSoVitsService")

            capabilities = service.capabilities()
            self.assertTrue(capabilities["available"])
            self.assertEqual(capabilities["default_voice_mode"], "remote_api")

            profile = service._resolve_voice_profile("aili-main")
            payload = service._build_payload("你好，我是爱丽。", profile, "thread-1", "user-1", {})
            self.assertEqual(payload["voice"], "aili-main")
            self.assertEqual(payload["text_lang"], "zh")
            self.assertEqual(payload["prompt_lang"], "zh")
            self.assertEqual(payload["speed"], 1.0)
            self.assertEqual(payload["top_k"], 15)

    def test_split_text_for_streaming_keeps_short_multi_sentence_reply_in_single_chunk(self) -> None:
        text = (
            "第一句先出来。第二句也要保留！"
            "第三句比较长，需要在逗号这里拆开一点，避免单段太长，"
            "这样首句和后续句子都能更快播放。"
        )

        segments = split_text_for_streaming(text)

        self.assertEqual(segments, [text])

    def test_split_text_for_streaming_still_breaks_long_reply_at_sentence_and_secondary_pauses(self) -> None:
        text = (
            "第一句先出来，给出开头。第二句继续补充，让语气更完整！"
            "第三句比较长，需要在逗号这里拆开一点，避免单段太长，"
            "这样首句和后续句子都能更快播放，同时又不会把整段语音拆得太碎。"
            "第四句收尾，确认长回复依然可以继续流式输出。"
        )

        segments = split_text_for_streaming(text)

        self.assertGreaterEqual(len(segments), 2)
        self.assertTrue(any(segment.endswith("！") for segment in segments))
        self.assertTrue(any("第三句比较长" in segment for segment in segments))
        self.assertTrue(all(segment.strip() for segment in segments))


if __name__ == "__main__":
    unittest.main()
