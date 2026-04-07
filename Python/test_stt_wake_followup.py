from __future__ import annotations

import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from backend_server import (  # noqa: E402
    WAKE_FOLLOWUP_PURPOSE,
    _build_dashscope_asr_options,
    _normalize_stt_purpose,
    _normalize_stt_text,
)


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

    def test_dashscope_asr_options_force_chinese_for_wake_followup(self) -> None:
        self.assertEqual(
            _build_dashscope_asr_options(WAKE_FOLLOWUP_PURPOSE).get("language"),
            "zh",
        )
        self.assertNotIn("language", _build_dashscope_asr_options(None))


if __name__ == "__main__":
    unittest.main()
