from __future__ import annotations

import array
import asyncio
import base64
import io
import json
import math
import sys
import unittest
import wave
from pathlib import Path
from unittest.mock import AsyncMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import backend_server
from tts_service import TTSResult


class PanelRealtimeEventTests(unittest.IsolatedAsyncioTestCase):
    async def test_publish_panel_state_event_defers_bootstrap_until_loop_turn(self) -> None:
        build_calls = 0

        def build_payload():
            nonlocal build_calls
            build_calls += 1
            return {
                "active_thread_id": "thread-1",
                "current_mode": "coding",
                "current_avatar_preset_id": "avatar-1",
                "active_panel": "conversation",
            }

        panel_broadcast = AsyncMock()
        avatar_broadcast = AsyncMock()

        with patch("backend_server.build_panel_bootstrap_payload", side_effect=build_payload), patch.object(
            backend_server.EVENT_HUB,
            "broadcast_panel",
            new=panel_broadcast,
        ), patch.object(
            backend_server.EVENT_HUB,
            "broadcast_avatar",
            new=avatar_broadcast,
        ):
            backend_server.publish_panel_state_event()

            self.assertEqual(build_calls, 0)
            panel_broadcast.assert_not_awaited()
            avatar_broadcast.assert_not_awaited()

            await asyncio.sleep(0)

            self.assertEqual(build_calls, 1)
            panel_broadcast.assert_not_awaited()
            avatar_broadcast.assert_not_awaited()

            await asyncio.sleep(0)

            panel_broadcast.assert_awaited_once()
            avatar_broadcast.assert_awaited_once()


class PanelCommandPayloadTests(unittest.TestCase):
    def test_set_mode_returns_lightweight_payload_without_full_bootstrap(self) -> None:
        current_state = {
            "current_thread_id": "thread-1",
            "current_mode": "chat",
            "current_avatar_preset_id": "avatar-1",
            "active_panel": "conversation",
            "selected_settings_section": "integration",
            "expanded_task_id": "task-1",
        }
        updated_state = {
            "current_mode": "coding",
        }

        with patch("backend_server.get_control_panel_state", return_value=current_state), patch(
            "backend_server.update_control_panel_state",
            return_value=updated_state,
        ) as update_state, patch.object(
            backend_server.RUNTIME,
            "update_session_metadata",
        ) as update_metadata, patch(
            "backend_server.build_panel_bootstrap_payload",
            side_effect=AssertionError("set_mode should not build the full panel bootstrap"),
        ):
            success, payload, error = backend_server.apply_panel_command("set_mode", {"mode": "coding"})

        self.assertTrue(success)
        self.assertIsNone(error)
        self.assertEqual(payload["active_thread_id"], "thread-1")
        self.assertEqual(payload["current_mode"], "coding")
        self.assertEqual(payload["current_avatar_preset_id"], "avatar-1")
        self.assertEqual(payload["active_panel"], "conversation")
        self.assertEqual(payload["selected_settings_section"], "integration")
        self.assertEqual(payload["expanded_task_id"], "task-1")
        self.assertNotIn("sessions", payload)
        self.assertNotIn("current_messages", payload)
        update_state.assert_called_once_with({"current_mode": "coding"})
        update_metadata.assert_called_once_with("thread-1", {"mode": "coding", "is_current": True})


class TtsStreamingOptionsTests(unittest.IsolatedAsyncioTestCase):
    async def test_streaming_tts_normalizes_chunk_audio_before_event_payload(self) -> None:
        artifact_wav, artifact_start, artifact_end = self._build_tail_artifact_wav()

        class FakeTtsService:
            default_voice = "aili-main"

            async def synthesize(self, text, voice=None, thread_id=None, user_id=None, options=None):
                return TTSResult(text=text, audio_bytes=artifact_wav, audio_format="wav")

        with patch.object(backend_server.RUNTIME, "tts_service", FakeTtsService()):
            events = []
            async for raw_event in backend_server.generate_tts_stream_events(
                "尾部安静下来呢。",
                voice="aili-main",
                thread_id="thread-1",
                user_id="user-1",
            ):
                events.append(json.loads(raw_event.decode("utf-8")))

        chunk_event = next(event for event in events if event.get("type") == "tts_chunk")
        audio_bytes = base64.b64decode(chunk_event["tts"]["audio_base64"])
        samples = self._wav_samples(audio_bytes)

        self.assertLess(max(abs(sample) for sample in samples[artifact_start:artifact_end]), 180)

    async def test_streaming_tts_leaves_reference_profile_unset_for_chunk_level_matching(self) -> None:
        class FakeTtsService:
            default_voice = "aili-main"

            def __init__(self) -> None:
                self.calls = []

            async def synthesize(self, text, voice=None, thread_id=None, user_id=None, options=None):
                self.calls.append({"text": text, "options": dict(options or {})})
                return TTSResult(text=text, audio_bytes=b"wav", audio_format="wav")

        fake_service = FakeTtsService()

        with patch.object(backend_server.RUNTIME, "tts_service", fake_service):
            events = []
            async for raw_event in backend_server.generate_tts_stream_events(
                "第一句先说完。第二句也继续？",
                voice="aili-main",
                thread_id="thread-1",
                user_id="user-1",
            ):
                events.append(json.loads(raw_event.decode("utf-8")))

        chunk_events = [event for event in events if event.get("type") == "tts_chunk"]
        self.assertEqual(len(chunk_events), 2)
        self.assertEqual([call["text"] for call in fake_service.calls], ["第一句先说完。", "第二句也继续？"])
        self.assertTrue(all("reference_profile" not in call["options"] for call in fake_service.calls))

    async def test_streaming_tts_preserves_explicit_reference_profile_for_all_chunks(self) -> None:
        class FakeTtsService:
            default_voice = "aili-main"

            def __init__(self) -> None:
                self.options = []

            async def synthesize(self, text, voice=None, thread_id=None, user_id=None, options=None):
                self.options.append(dict(options or {}))
                return TTSResult(text=text, audio_bytes=b"wav", audio_format="wav")

        fake_service = FakeTtsService()

        with patch.object(backend_server.RUNTIME, "tts_service", fake_service):
            events = []
            async for raw_event in backend_server.generate_tts_stream_events(
                "第一句先说完。第二句也继续？",
                voice="aili-main",
                thread_id="thread-1",
                user_id="user-1",
                options={"reference_profile": "question"},
            ):
                events.append(json.loads(raw_event.decode("utf-8")))

        chunk_events = [event for event in events if event.get("type") == "tts_chunk"]
        self.assertEqual(len(chunk_events), 2)
        self.assertEqual([options.get("reference_profile") for options in fake_service.options], ["question", "question"])

    @staticmethod
    def _build_tail_artifact_wav():
        sample_rate = 32000
        real_context = [
            int(round(6000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(16000)
        ]
        gap_after_context = [0 for _ in range(640)]
        tiny_tail_residue = [240, -220, 210, -205, 190]
        gap_before_artifact = [0 for _ in range(3840)]
        artifact = [0 for _ in range(1600)]
        for spike_index in (0, 680, 1300):
            artifact[spike_index] = 16384
            artifact[spike_index + 1] = -16384
        trailing_padding = [0 for _ in range(4000)]
        samples = real_context + gap_after_context + tiny_tail_residue + gap_before_artifact + artifact + trailing_padding

        buffer = io.BytesIO()
        with wave.open(buffer, "wb") as wav_file:
            wav_file.setnchannels(1)
            wav_file.setsampwidth(2)
            wav_file.setframerate(sample_rate)
            wav_file.writeframes(array.array("h", samples).tobytes())

        artifact_start = len(real_context) + len(gap_after_context) + len(tiny_tail_residue) + len(gap_before_artifact)
        return buffer.getvalue(), artifact_start, artifact_start + len(artifact)

    @staticmethod
    def _wav_samples(audio_bytes):
        with wave.open(io.BytesIO(audio_bytes), "rb") as wav_file:
            frames = wav_file.readframes(wav_file.getnframes())
        pcm = array.array("h")
        pcm.frombytes(frames)
        return list(pcm)


if __name__ == "__main__":
    unittest.main()
