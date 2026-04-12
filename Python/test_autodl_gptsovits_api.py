from __future__ import annotations

import array
import io
import sys
import unittest
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from autodl_gptsovits_api import _extract_bearer_token, _resolve_tts_run_output, _samples_to_wav_bytes


def wav_samples(wav_bytes: bytes) -> list[int]:
    with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
        frames = wav_file.readframes(wav_file.getnframes())

    values = array.array("h")
    values.frombytes(frames)
    return list(values)


def longest_identical_hot_run(samples: list[int], threshold: int) -> int:
    max_run = 0
    current_run = 0
    previous = None

    for sample in samples:
        if abs(sample) >= threshold and sample == previous:
            current_run += 1
        else:
            current_run = 1
        previous = sample
        max_run = max(max_run, current_run)

    return max_run


class AutoDlGptSoVitsApiTests(unittest.TestCase):
    def test_extract_bearer_token_accepts_only_bearer_scheme(self) -> None:
        self.assertEqual(_extract_bearer_token("Bearer shared-secret"), "shared-secret")
        self.assertEqual(_extract_bearer_token("bearer shared-secret"), "shared-secret")
        self.assertEqual(_extract_bearer_token("Basic shared-secret"), "")
        self.assertEqual(_extract_bearer_token(""), "")

    def test_samples_to_wav_bytes_writes_mono_16_bit_wav(self) -> None:
        wav_bytes = _samples_to_wav_bytes([0.0, 0.5, -0.5], 32000)

        with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
            self.assertEqual(wav_file.getnchannels(), 1)
            self.assertEqual(wav_file.getsampwidth(), 2)
            self.assertEqual(wav_file.getframerate(), 32000)
            self.assertEqual(wav_file.getnframes(), 3)

    def test_samples_to_wav_bytes_leaves_headroom_for_full_scale_audio(self) -> None:
        wav_bytes = _samples_to_wav_bytes([0.0, 1.0, -1.0, 0.25], 32000)

        with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
            frames = wav_file.readframes(wav_file.getnframes())

        values = array.array("h")
        values.frombytes(frames)
        peak = max(abs(sample) for sample in values)

        self.assertLessEqual(peak, 30147)

    def test_samples_to_wav_bytes_normalizes_pcm_scale_audio_with_headroom(self) -> None:
        wav_bytes = _samples_to_wav_bytes([0, 32767, -32768, 8192], 32000)

        with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
            frames = wav_file.readframes(wav_file.getnframes())

        values = array.array("h")
        values.frombytes(frames)
        peak = max(abs(sample) for sample in values)

        self.assertLessEqual(peak, 30147)

    def test_samples_to_wav_bytes_preserves_quiet_pcm_scale_audio(self) -> None:
        wav_bytes = _samples_to_wav_bytes([0, 8192, -8192], 32000)

        with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
            frames = wav_file.readframes(wav_file.getnframes())

        values = array.array("h")
        values.frombytes(frames)
        peak = max(abs(sample) for sample in values)

        self.assertLessEqual(peak, 8192)

    def test_samples_to_wav_bytes_smooths_flat_topped_pcm_runs(self) -> None:
        wav_bytes = _samples_to_wav_bytes([0, 12000, 32767, 32767, 32767, 4000, 0, -12000, -32768, -32768, -6000, 0], 32000)

        samples = wav_samples(wav_bytes)
        peak = max(abs(sample) for sample in samples)

        self.assertLessEqual(peak, 30147)
        self.assertLessEqual(longest_identical_hot_run(samples, 28000), 1)

    def test_resolve_tts_run_output_accepts_single_chunk_generator(self) -> None:
        def run_output():
            yield 32000, [0.0, 0.25]

        sample_rate, samples = _resolve_tts_run_output(run_output())

        self.assertEqual(sample_rate, 32000)
        self.assertEqual(samples, [0.0, 0.25])

    def test_resolve_tts_run_output_combines_multi_chunk_generator(self) -> None:
        def run_output():
            yield 32000, [0.0, 0.25]
            yield 32000, [0.5, -0.25]

        sample_rate, samples = _resolve_tts_run_output(run_output())

        self.assertEqual(sample_rate, 32000)
        self.assertEqual(samples, [[0.0, 0.25], [0.5, -0.25]])

        wav_bytes = _samples_to_wav_bytes(samples, sample_rate)
        with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
            self.assertEqual(wav_file.getnframes(), 4)


if __name__ == "__main__":
    unittest.main()
