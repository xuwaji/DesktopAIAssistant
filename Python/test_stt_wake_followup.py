from __future__ import annotations

import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from backend_server import (  # noqa: E402
    CONFIG,
    WAKE_FOLLOWUP_PURPOSE,
    _build_dashscope_asr_options,
    _build_whisper_options,
    _normalize_stt_purpose,
    _normalize_stt_text,
    _resolve_stt_initial_prompt,
)


class DummyWhisperModel:
    device = None


class WakeFollowUpSttTests(unittest.TestCase):
    def test_prompt_hint_infers_wake_followup_purpose(self) -> None:
        self.assertEqual(
            _normalize_stt_purpose(None, "已唤醒后的短句识别，优先识别中文口语命令"),
            WAKE_FOLLOWUP_PURPOSE,
        )

    def test_cleanup_strips_mixed_language_tail(self) -> None:
        diagnostics = {"stt_purpose": WAKE_FOLLOWUP_PURPOSE}
        cleaned = _normalize_stt_text("今天气怎么样啊OhAhでも嗯Oh还在是Ah", diagnostics)

        self.assertEqual(cleaned, "今天气怎么样")
        self.assertTrue(diagnostics.get("wake_followup_tail_truncated"))
        self.assertTrue(diagnostics.get("wake_followup_cleanup_applied"))

    def test_cleanup_keeps_mixed_script_command(self) -> None:
        diagnostics = {"stt_purpose": WAKE_FOLLOWUP_PURPOSE}
        cleaned = _normalize_stt_text("帮我打开coding面板", diagnostics)

        self.assertEqual(cleaned, "帮我打开coding面板")
        self.assertFalse(diagnostics.get("wake_followup_tail_truncated", False))

    def test_cleanup_keeps_english_app_name_with_open_command(self) -> None:
        diagnostics = {"stt_purpose": WAKE_FOLLOWUP_PURPOSE}
        cleaned = _normalize_stt_text("帮我打开QQ Music", diagnostics)

        self.assertEqual(cleaned, "帮我打开QQ Music")
        self.assertFalse(diagnostics.get("wake_followup_tail_truncated", False))

    def test_dashscope_asr_options_do_not_force_chinese_for_wake_followup(self) -> None:
        self.assertNotIn("language", _build_dashscope_asr_options(WAKE_FOLLOWUP_PURPOSE))
        self.assertNotIn("language", _build_dashscope_asr_options(None))

    def test_whisper_options_do_not_force_configured_language_for_wake_followup(self) -> None:
        original_language = CONFIG.get("stt_language")
        try:
            CONFIG["stt_language"] = "zh"
            wake_followup_options = _build_whisper_options(DummyWhisperModel(), purpose=WAKE_FOLLOWUP_PURPOSE)
            default_options = _build_whisper_options(DummyWhisperModel(), purpose=None)
        finally:
            CONFIG["stt_language"] = original_language

        self.assertNotIn("language", wake_followup_options)
        self.assertNotIn("language", default_options)

    def test_whisper_options_force_configured_language_for_wakeword_only(self) -> None:
        original_language = CONFIG.get("stt_language")
        try:
            CONFIG["stt_language"] = "zh"
            wakeword_options = _build_whisper_options(DummyWhisperModel(), purpose="wakeword")
        finally:
            CONFIG["stt_language"] = original_language

        self.assertEqual(wakeword_options.get("language"), "zh")

    def test_whisper_options_keep_explicit_non_chinese_language_for_general_stt(self) -> None:
        original_language = CONFIG.get("stt_language")
        try:
            CONFIG["stt_language"] = "en"
            default_options = _build_whisper_options(DummyWhisperModel(), purpose=None)
        finally:
            CONFIG["stt_language"] = original_language

        self.assertEqual(default_options.get("language"), "en")

    def test_wake_followup_prompt_preserves_english_app_names(self) -> None:
        prompt = _resolve_stt_initial_prompt(None, purpose=WAKE_FOLLOWUP_PURPOSE)

        self.assertIn("QQ Music", prompt)
        self.assertIn("VS Code", prompt)
        self.assertIn("英文应用名", prompt)

    def test_general_stt_prompt_preserves_english_app_names(self) -> None:
        prompt = _resolve_stt_initial_prompt(None, purpose=None)

        self.assertIn("QQ Music", prompt)
        self.assertIn("Chrome", prompt)
        self.assertIn("不要改成中文近音词", prompt)


if __name__ == "__main__":
    unittest.main()
