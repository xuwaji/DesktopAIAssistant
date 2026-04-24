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

    def test_split_text_for_streaming_packs_adjacent_sentences_until_max_length(self) -> None:
        text = (
            "第一句先出来。第二句也要保留！"
            "第三句比较长，需要继续补充很多很多的细节，来模拟一整段回复超过流式上限时的情况。"
            "为了避免每句话都重启一次合成，我们希望前面几个短句先并到一起，"
            "真正超过上限之后再往后拆。"
            "这里再追加一段补充说明，让这一整段文本稳定超过流式上限，"
            "这样测试才能覆盖到先合并再拆分的行为。"
        )

        segments = split_text_for_streaming(text)

        self.assertGreaterEqual(len(segments), 2)
        self.assertTrue(segments[0].startswith("第一句先出来。第二句也要保留！"))
        self.assertIn("第三句比较长", segments[0])
        self.assertEqual(sum(len(segment) for segment in segments), len(text))
        self.assertTrue(all(segment.strip() for segment in segments))

    def test_split_text_for_streaming_avoids_comma_breaks_within_single_sentence(self) -> None:
        text = (
            "这是一段比较长的单句说明，用来模拟语音播报时那种带多个逗号的回答，"
            "我们希望流式 TTS 不要在这些逗号位置切成多个独立音频块，"
            "否则每个分块开头的瞬态噪音都会被放大出来。"
        )

        segments = split_text_for_streaming(text)

        self.assertEqual(
            segments,
            [text],
            "Expected a single sentence with commas to stay in one stream segment so playback does not restart at each comma.",
        )

    def test_split_text_for_streaming_keeps_short_adjacent_sentences_in_one_chunk(self) -> None:
        text = "第一句先说完。第二句紧接着继续，不要在中间重新起一个带电噪的音频块。"

        segments = split_text_for_streaming(text)

        self.assertEqual(
            segments,
            [text],
            "Expected short adjacent sentences to stay in one stream segment so playback does not restart at each sentence boundary.",
        )


if __name__ == "__main__":
    unittest.main()
