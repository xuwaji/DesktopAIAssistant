from __future__ import annotations

import sys
import unittest
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

from backend_server import (  # noqa: E402
    CONFIG,
    WAKE_FOLLOWUP_PURPOSE,
    _remove_powerline_hum,
    _build_dashscope_asr_options,
    _build_whisper_options,
    _normalize_stt_purpose,
    _normalize_stt_text,
    _resolve_stt_initial_prompt,
)


def _band_energy(signal: np.ndarray, sample_rate: int, center_hz: float, width_hz: float = 1.6) -> float:
    spectrum = np.abs(np.fft.rfft(signal.astype(np.float32, copy=False)))
    freqs = np.fft.rfftfreq(signal.size, d=1.0 / sample_rate)
    mask = np.abs(freqs - center_hz) <= max(0.5, width_hz)
    if not np.any(mask):
        return 0.0
    return float(np.mean(spectrum[mask]))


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

    def test_general_stt_cleanup_strips_repetitive_noise_suffix(self) -> None:
        diagnostics = {"stt_purpose": ""}
        cleaned = _normalize_stt_text("帮我打开历史面板 oh ah 嗯", diagnostics)

        self.assertEqual(cleaned, "帮我打开历史面板")
        self.assertTrue(diagnostics.get("general_noise_suffix_trimmed"))

    def test_general_stt_cleanup_preserves_single_english_app_name(self) -> None:
        diagnostics = {"stt_purpose": ""}
        cleaned = _normalize_stt_text("帮我打开QQ Music", diagnostics)

        self.assertEqual(cleaned, "帮我打开QQ Music")
        self.assertFalse(diagnostics.get("general_noise_suffix_trimmed", False))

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

    def test_powerline_hum_filter_reduces_50hz_and_harmonics(self) -> None:
        sample_rate = 16000
        duration_seconds = 1.2
        samples = int(sample_rate * duration_seconds)
        timeline = np.arange(samples, dtype=np.float32) / float(sample_rate)

        speech_like = (
            0.085 * np.sin(2.0 * np.pi * 190.0 * timeline)
            + 0.062 * np.sin(2.0 * np.pi * 320.0 * timeline)
        )
        powerline_hum = (
            0.055 * np.sin(2.0 * np.pi * 50.0 * timeline)
            + 0.031 * np.sin(2.0 * np.pi * 100.0 * timeline)
            + 0.019 * np.sin(2.0 * np.pi * 150.0 * timeline)
        )
        signal = np.clip(speech_like + powerline_hum, -1.0, 1.0).astype(np.float32)

        diagnostics = {}
        cleaned = _remove_powerline_hum(signal, sample_rate, diagnostics, purpose="wakeword")

        self.assertTrue(diagnostics.get("hum_removal_applied"))
        self.assertEqual(diagnostics.get("hum_frequency_hz"), 50.0)

        hum_before = sum(_band_energy(signal, sample_rate, harmonic * 50.0) for harmonic in (1, 2, 3))
        hum_after = sum(_band_energy(cleaned, sample_rate, harmonic * 50.0) for harmonic in (1, 2, 3))
        self.assertLess(hum_after, hum_before * 0.7)

        speech_before = _band_energy(signal, sample_rate, 190.0) + _band_energy(signal, sample_rate, 320.0)
        speech_after = _band_energy(cleaned, sample_rate, 190.0) + _band_energy(cleaned, sample_rate, 320.0)
        self.assertGreater(speech_after, speech_before * 0.55)

    def test_powerline_hum_filter_skips_clean_speech(self) -> None:
        sample_rate = 16000
        duration_seconds = 1.0
        samples = int(sample_rate * duration_seconds)
        timeline = np.arange(samples, dtype=np.float32) / float(sample_rate)
        signal = (
            0.09 * np.sin(2.0 * np.pi * 210.0 * timeline)
            + 0.06 * np.sin(2.0 * np.pi * 360.0 * timeline)
        ).astype(np.float32)

        diagnostics = {}
        cleaned = _remove_powerline_hum(signal, sample_rate, diagnostics, purpose=None)

        self.assertFalse(diagnostics.get("hum_removal_applied", False))
        max_delta = float(np.max(np.abs(cleaned - signal)))
        self.assertLess(max_delta, 1e-4)


if __name__ == "__main__":
    unittest.main()
