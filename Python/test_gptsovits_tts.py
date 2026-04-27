from __future__ import annotations

import array
import base64
import io
import json
import math
import sys
import tempfile
import unittest
import wave
from pathlib import Path
from typing import Any, Dict, List, Optional

from aiohttp import web

sys.path.insert(0, str(Path(__file__).resolve().parent))

from tts_service import (
    TTSResult,
    TTSServiceUnavailableError,
    _normalize_wav_headroom,
    _suppress_delayed_trailing_artifacts_pcm,
    append_wav_silence_to_result,
    build_tts_service,
)


def make_wav(samples: List[int], sample_rate: int = 32000) -> bytes:
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)
        wav_file.setframerate(sample_rate)
        pcm = array.array("h", samples)
        wav_file.writeframes(pcm.tobytes())
    return buffer.getvalue()


def wav_peak(wav_bytes: bytes) -> int:
    with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
        frames = wav_file.readframes(wav_file.getnframes())
    pcm = array.array("h")
    pcm.frombytes(frames)
    return max(abs(sample) for sample in pcm)


def wav_samples(wav_bytes: bytes) -> List[int]:
    with wave.open(io.BytesIO(wav_bytes), "rb") as wav_file:
        frames = wav_file.readframes(wav_file.getnframes())
    pcm = array.array("h")
    pcm.frombytes(frames)
    return list(pcm)


def longest_identical_hot_run(samples: List[int], threshold: int) -> int:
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


def frame_rms(samples: List[int], start: int, end: int) -> float:
    segment = samples[start:end]
    if not segment:
        return 0.0
    energy = sum((sample / 32768.0) ** 2 for sample in segment) / float(len(segment))
    return energy**0.5


def high_frequency_energy_ratio(samples: List[int], sample_rate: int, cutoff_hz: float) -> float:
    try:
        import numpy as np
    except Exception:
        return 1.0

    values = np.array(samples, dtype=np.float64) / 32768.0
    if values.size == 0:
        return 0.0

    spectrum = np.fft.rfft(values * np.hanning(values.size))
    power = np.abs(spectrum) ** 2
    total_power = float(power.sum())
    if total_power <= 0.0:
        return 0.0

    frequencies = np.fft.rfftfreq(values.size, d=1.0 / float(sample_rate))
    return float(power[frequencies >= cutoff_hz].sum()) / total_power


def low_frequency_energy_ratio(samples: List[int], sample_rate: int, cutoff_hz: float) -> float:
    try:
        import numpy as np
    except Exception:
        return 1.0

    values = np.array(samples, dtype=np.float64) / 32768.0
    if values.size == 0:
        return 0.0

    spectrum = np.fft.rfft(values * np.hanning(values.size))
    power = np.abs(spectrum) ** 2
    total_power = float(power.sum())
    if total_power <= 0.0:
        return 0.0

    frequencies = np.fft.rfftfreq(values.size, d=1.0 / float(sample_rate))
    return float(power[frequencies <= cutoff_hz].sum()) / total_power


class RemovedIndexTTSProviderTests(unittest.TestCase):
    def test_indextts_provider_is_no_longer_supported(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            service = build_tts_service(
                root_dir=Path(temp_dir),
                config={
                    "tts_provider": "indextts",
                    "tts_output_format": "wav",
                    "tts_voice": "aili-main",
                },
            )

        capabilities = service.capabilities()

        self.assertEqual(type(service).__name__, "PlaceholderTTSService")
        self.assertFalse(capabilities["available"])
        self.assertEqual(capabilities["provider"], "none")


class GptSoVitsServiceTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self) -> None:
        self.requests: List[Dict[str, Any]] = []
        app = web.Application()
        app.router.add_post("/json", self._json_tts)
        app.router.add_post("/binary", self._binary_tts)
        app.router.add_post("/hot_json_wav", self._hot_json_wav_tts)
        app.router.add_post("/flat_top_json_wav", self._flat_top_json_wav_tts)
        app.router.add_post("/quiet_json_wav", self._quiet_json_wav_tts)
        app.router.add_post("/noisy_floor_json_wav", self._noisy_floor_json_wav_tts)
        app.router.add_post("/buzz_json_wav", self._buzz_json_wav_tts)
        app.router.add_post("/pause_buzz_json_wav", self._pause_buzz_json_wav_tts)
        app.router.add_post("/comma_tail_buzz_json_wav", self._comma_tail_buzz_json_wav_tts)
        app.router.add_post("/pause_and_onset_buzz_json_wav", self._pause_and_onset_buzz_json_wav_tts)
        app.router.add_post("/repeating_pause_buzz_json_wav", self._repeating_pause_buzz_json_wav_tts)
        app.router.add_post("/ending_buzz_json_wav", self._ending_buzz_json_wav_tts)
        app.router.add_post("/ending_loud_buzz_json_wav", self._ending_loud_buzz_json_wav_tts)
        app.router.add_post("/hum_json_wav", self._hum_json_wav_tts)
        app.router.add_post("/soft_attack_json_wav", self._soft_attack_json_wav_tts)
        app.router.add_post("/soft_bridge_json_wav", self._soft_bridge_json_wav_tts)
        app.router.add_post("/leading_blank_hum_json_wav", self._leading_blank_hum_json_wav_tts)
        app.router.add_post("/leading_blank_buzz_json_wav", self._leading_blank_buzz_json_wav_tts)
        app.router.add_post("/leading_blank_short_buzz_json_wav", self._leading_blank_short_buzz_json_wav_tts)
        app.router.add_post("/leading_short_buzz_json_wav", self._leading_short_buzz_json_wav_tts)
        app.router.add_post("/leading_mixed_buzz_json_wav", self._leading_mixed_buzz_json_wav_tts)
        app.router.add_post("/leading_blank_impulse_click_json_wav", self._leading_blank_impulse_click_json_wav_tts)
        app.router.add_post("/leading_blank_soft_onset_json_wav", self._leading_blank_soft_onset_json_wav_tts)
        app.router.add_post("/bridge_prefix_buzz_json_wav", self._bridge_prefix_buzz_json_wav_tts)
        app.router.add_post("/ending_mixed_buzz_json_wav", self._ending_mixed_buzz_json_wav_tts)
        app.router.add_post("/ending_double_tap_buzz_json_wav", self._ending_double_tap_buzz_json_wav_tts)
        app.router.add_post("/ending_sparse_double_tap_buzz_json_wav", self._ending_sparse_double_tap_buzz_json_wav_tts)
        app.router.add_post("/fail", self._failed_tts)
        self.runner = web.AppRunner(app)
        await self.runner.setup()
        self.site = web.TCPSite(self.runner, "127.0.0.1", 0)
        await self.site.start()
        server = self.site._server
        socket = server.sockets[0]
        self.base_url = f"http://127.0.0.1:{socket.getsockname()[1]}"

    async def asyncTearDown(self) -> None:
        await self.runner.cleanup()

    async def _json_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(b"json-wav").decode("ascii"),
                "audio_format": "wav",
                "duration_seconds": 1.25,
            }
        )

    async def _binary_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        return web.Response(body=b"binary-wav", content_type="audio/wav")

    async def _hot_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        wav_bytes = make_wav([0, 32767, -32768, 8192])
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _quiet_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        wav_bytes = make_wav([0, 8192, -8192])
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _flat_top_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        wav_bytes = make_wav([0, 12000, 32767, 32767, 32767, 4000, 0, -12000, -32768, -32768, -6000, 0])
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _noisy_floor_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        quiet_frame = [120 if index % 2 == 0 else -120 for index in range(320)]
        speech_frame = [
            int(round(9000 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)))
            for index in range(320)
        ]
        wav_bytes = make_wav(quiet_frame + speech_frame, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        samples: List[int] = []
        for index in range(1024):
            voice = 7200 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)
            buzz = 2600 * math.sin(2.0 * math.pi * 11000.0 * index / sample_rate)
            samples.append(int(round(voice + buzz)))
        wav_bytes = make_wav(samples, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _pause_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        buzzing_pause = [
            int(round(420 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(320)
        ]
        trailing_speech = [
            int(round(8500 * math.sin(2.0 * math.pi * 380.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(leading_speech + buzzing_pause + trailing_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _comma_tail_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        comma_tail_buzz = [
            int(round(2500 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(96)
        ]
        comma_pause = [0 for _ in range(320)]
        trailing_speech = [
            int(round(8500 * math.sin(2.0 * math.pi * 380.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(leading_speech + comma_tail_buzz + comma_pause + trailing_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _pause_and_onset_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        speech_a = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        buzzing_pause = [
            int(round(420 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(256)
        ]
        onset_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(64)
        ]
        speech_b = [
            int(round(8500 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(speech_a + buzzing_pause + onset_buzz + speech_b, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _repeating_pause_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        speech_a = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        buzzing_pause_a = [
            int(round(420 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(320)
        ]
        speech_b = [
            int(round(8600 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)))
            for index in range(640)
        ]
        buzzing_pause_b = [
            int(round(400 * math.sin(2.0 * math.pi * 9600.0 * index / sample_rate)))
            for index in range(320)
        ]
        speech_c = [
            int(round(8400 * math.sin(2.0 * math.pi * 410.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(
            speech_a + buzzing_pause_a + speech_b + buzzing_pause_b + speech_c,
            sample_rate,
        )
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _ending_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(640)
        ]
        trailing_buzz = [
            int(round(520 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(120)
        ]
        wav_bytes = make_wav(leading_speech + trailing_buzz, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _ending_loud_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(960)
        ]
        trailing_buzz = [
            int(round(4200 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(360)
        ]
        wav_bytes = make_wav(leading_speech + trailing_buzz, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _hum_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        samples: List[int] = []
        for index in range(2048):
            voice = 7000 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)
            hum = 1300 * math.sin(2.0 * math.pi * 100.0 * index / sample_rate)
            samples.append(int(round(voice + hum)))
        wav_bytes = make_wav(samples, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _soft_attack_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        soft_onset = [
            int(round(900 * math.sin(2.0 * math.pi * 280.0 * index / sample_rate)))
            for index in range(320)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(soft_onset + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _soft_bridge_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        soft_bridge = [
            int(round(900 * math.sin(2.0 * math.pi * 280.0 * index / sample_rate)))
            for index in range(320)
        ]
        trailing_speech = [
            int(round(8500 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(leading_speech + soft_bridge + trailing_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_blank_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_blank = [0 for _ in range(48)]
        leading_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(48)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_blank + leading_buzz + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_blank_hum_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_blank = [0 for _ in range(48)]
        leading_hum = [
            int(round(520 * math.sin(2.0 * math.pi * 120.0 * index / sample_rate)))
            for index in range(48)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_blank + leading_hum + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_mixed_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(96)
        ]
        soft_onset = [
            int(round(950 * math.sin(2.0 * math.pi * 280.0 * index / sample_rate)))
            for index in range(224)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_buzz + soft_onset + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_blank_short_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_blank = [0 for _ in range(24)]
        leading_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(12)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_blank + leading_buzz + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_short_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(12)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_buzz + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_blank_impulse_click_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_blank = [0 for _ in range(1920)]
        leading_clicks = [
            -16384, -8192, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            -16384, -8192, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            10922, 21845, 10922, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_blank + leading_clicks + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _leading_blank_soft_onset_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_blank = [0 for _ in range(1920)]
        soft_onset = [
            int(round(950 * math.sin(2.0 * math.pi * 280.0 * index / sample_rate)))
            for index in range(224)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(960)
        ]
        wav_bytes = make_wav(leading_blank + soft_onset + strong_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _bridge_prefix_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        bridge_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(96)
        ]
        soft_bridge = [
            int(round(950 * math.sin(2.0 * math.pi * 280.0 * index / sample_rate)))
            for index in range(224)
        ]
        trailing_speech = [
            int(round(8500 * math.sin(2.0 * math.pi * 360.0 * index / sample_rate)))
            for index in range(640)
        ]
        wav_bytes = make_wav(leading_speech + bridge_buzz + soft_bridge + trailing_speech, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _ending_mixed_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(640)
        ]
        soft_release = [
            int(round(950 * math.sin(2.0 * math.pi * 260.0 * index / sample_rate)))
            for index in range(224)
        ]
        trailing_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(96)
        ]
        wav_bytes = make_wav(leading_speech + soft_release + trailing_buzz, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _ending_double_tap_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(960)
        ]
        soft_release = [
            int(round(950 * math.sin(2.0 * math.pi * 260.0 * index / sample_rate)))
            for index in range(224)
        ]
        tap_buzz = [
            int(round(620 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(12)
        ]
        tap_gap = [0 for _ in range(12)]
        wav_bytes = make_wav(leading_speech + soft_release + tap_buzz + tap_gap + tap_buzz, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _ending_sparse_double_tap_buzz_json_wav_tts(self, request: web.Request) -> web.Response:
        payload = await request.json()
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": payload,
            }
        )
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(960)
        ]
        soft_release = [
            int(round(950 * math.sin(2.0 * math.pi * 260.0 * index / sample_rate)))
            for index in range(224)
        ]
        tap_buzz = [
            int(round(900 * math.sin(2.0 * math.pi * 5200.0 * index / sample_rate)))
            for index in range(12)
        ]
        tap_gap = [0 for _ in range(16)]
        wav_bytes = make_wav(leading_speech + soft_release + tap_buzz + tap_gap + tap_buzz, sample_rate)
        return web.json_response(
            {
                "success": True,
                "provider": "gptsovits",
                "voice": payload.get("voice"),
                "audio_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "audio_format": "wav",
            }
        )

    async def _failed_tts(self, request: web.Request) -> web.Response:
        self.requests.append(
            {
                "path": request.path,
                "authorization": request.headers.get("Authorization"),
                "payload": await request.json(),
            }
        )
        return web.json_response({"success": False, "error": "forbidden voice"}, status=403)

    def _build_service(self, route: str = "/json", profile_overrides: Optional[Dict[str, Any]] = None):
        temp_dir = tempfile.TemporaryDirectory()
        self.addCleanup(temp_dir.cleanup)
        root = Path(temp_dir.name)
        voice_profiles_path = root / "voice_profiles.json"
        profile: Dict[str, Any] = {
            "name": "爱莉希雅",
            "api_url": f"{self.base_url}{route}",
            "output_format": "wav",
            "text_lang": "zh",
            "prompt_lang": "zh",
            "speed": 1.0,
            "extra_body": {
                "top_k": 15,
            },
        }
        if isinstance(profile_overrides, dict):
            profile.update(profile_overrides)

        voice_profiles_path.write_text(
            json.dumps({"aili-main": profile}, ensure_ascii=False, indent=2),
            encoding="utf-8",
        )

        service = build_tts_service(
            root_dir=root,
            config={
                "tts_provider": "gptsovits",
                "tts_voice": "aili-main",
                "tts_output_format": "wav",
                "voice_profiles_path": str(voice_profiles_path),
                "gptsovits_api_key": "shared-secret",
                "gptsovits_timeout_seconds": 30,
            },
        )
        self.assertEqual(type(service).__name__, "GptSoVitsService")
        return service

    async def test_builds_available_gptsovits_service_from_voice_profile(self) -> None:
        service = self._build_service()

        capabilities = service.capabilities()

        self.assertTrue(capabilities["available"])
        self.assertEqual(capabilities["provider"], "gptsovits")
        self.assertEqual(capabilities["default_voice"], "aili-main")
        self.assertEqual(capabilities["voice_profile_count"], 1)
        self.assertTrue(capabilities["api_key_configured"])
        self.assertTrue(capabilities["default_voice_ready"])

    async def test_synthesize_json_payload_uses_shared_bearer_and_voice_defaults(self) -> None:
        service = self._build_service()

        result = await service.synthesize("你好，我是爱莉希雅。", thread_id="thread-1", user_id="user-1")

        self.assertEqual(result.audio_bytes, b"json-wav")
        self.assertEqual(result.audio_format, "wav")
        self.assertEqual(result.duration_seconds, 1.25)
        self.assertEqual(self.requests[0]["authorization"], "Bearer shared-secret")
        payload = self.requests[0]["payload"]
        self.assertEqual(payload["text"], "你好，我是爱莉希雅。")
        self.assertEqual(payload["voice"], "aili-main")
        self.assertEqual(payload["output_format"], "wav")
        self.assertEqual(payload["text_lang"], "zh")
        self.assertEqual(payload["prompt_lang"], "zh")
        self.assertEqual(payload["speed"], 1.0)
        self.assertEqual(payload["top_k"], 15)
        self.assertEqual(payload["metadata"]["thread_id"], "thread-1")
        self.assertEqual(payload["metadata"]["user_id"], "user-1")

    async def test_synthesize_json_payload_preserves_punctuation_for_natural_pacing(self) -> None:
        service = self._build_service()

        result = await service.synthesize("你好，我是爱莉希雅！今天：继续测试；标点……好吗？")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["text"], "你好，我是爱莉希雅！今天：继续测试；标点……好吗？")
        self.assertEqual(result.text, "你好，我是爱莉希雅！今天：继续测试；标点……好吗？")

    async def test_synthesize_json_payload_switches_pure_english_text_to_en_language(self) -> None:
        service = self._build_service()

        await service.synthesize("Please read this sentence in natural English.")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["text_lang"], "en")
        self.assertEqual(payload["prompt_lang"], "zh")

    async def test_synthesize_json_payload_includes_model_and_speaker_when_configured(self) -> None:
        service = self._build_service(profile_overrides={"model_id": "aili-model-v2", "speaker_id": "aili-speaker"})

        await service.synthesize("固定音色。")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["model_id"], "aili-model-v2")
        self.assertEqual(payload["speaker_id"], "aili-speaker")

    async def test_synthesize_json_payload_omits_speaker_id_when_not_configured(self) -> None:
        service = self._build_service(profile_overrides={"model_id": "aili-model-v2"})

        await service.synthesize("仅模型。")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["model_id"], "aili-model-v2")
        self.assertNotIn("speaker_id", payload)

    async def test_synthesize_json_payload_accepts_top_level_prompt_conditioning_fields(self) -> None:
        service = self._build_service(
            profile_overrides={
                "prompt_text": "晚安,不要不要偷看女孩子的睡颜啊.",
                "reference_audio_path": "/opt/desktop-ai/voices/aili.wav",
            }
        )

        await service.synthesize("继续说话。")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["prompt_text"], "晚安,不要不要偷看女孩子的睡颜啊.")
        self.assertEqual(payload["reference_audio_path"], "/opt/desktop-ai/voices/aili.wav")

    async def test_synthesize_json_payload_keeps_default_reference_when_no_profile_requested(self) -> None:
        service = self._build_service(
            profile_overrides={
                "extra_body": {
                    "ref_audio_path": "/workspace/voices/aili/aili_default.wav",
                    "prompt_text": "默认参考。",
                },
                "reference_profiles": {
                    "question": {
                        "ref_audio_path": "/workspace/voices/aili/aili_question.wav",
                        "prompt_text": "疑问参考？",
                    },
                },
            }
        )

        await service.synthesize("你还在听吗？")

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["text"], "你还在听吗？")
        self.assertEqual(payload["ref_audio_path"], "/workspace/voices/aili/aili_default.wav")
        self.assertEqual(payload["prompt_text"], "默认参考。")

    async def test_synthesize_json_payload_selects_reference_profile_for_text_shape_when_auto_requested(self) -> None:
        service = self._build_service(
            profile_overrides={
                "reference_profiles": {
                    "normal": {
                        "ref_audio_path": "/workspace/voices/aili/aili_normal.wav",
                        "prompt_text": "普通参考。",
                    },
                    "question": {
                        "ref_audio_path": "/workspace/voices/aili/aili_question.wav",
                        "prompt_text": "疑问参考？",
                    },
                    "exclaim": {
                        "ref_audio_path": "/workspace/voices/aili/aili_exclaim.wav",
                        "prompt_text": "感叹参考！",
                    },
                    "soft_tail": {
                        "ref_audio_path": "/workspace/voices/aili/aili_soft_tail.wav",
                        "prompt_text": "轻声收尾参考呢。",
                    },
                    "soft_start": {
                        "ref_audio_path": "/workspace/voices/aili/aili_soft_start.wav",
                        "prompt_text": "弱起音参考。",
                    },
                    "long": {
                        "ref_audio_path": "/workspace/voices/aili/aili_long.wav",
                        "prompt_text": "长句说明参考。",
                    },
                }
            }
        )
        cases = [
            ("你还在听吗？", "/workspace/voices/aili/aili_question.wav", "疑问参考？"),
            ("太好了！", "/workspace/voices/aili/aili_exclaim.wav", "感叹参考！"),
            ("来嘛来嘛，肯定不会让你失望的。", "/workspace/voices/aili/aili_soft_start.wav", "弱起音参考。"),
            ("我会一直陪着你的呢。", "/workspace/voices/aili/aili_soft_tail.wav", "轻声收尾参考呢。"),
            (
                "这是一段明显更长的说明文字，需要稳定一点的参考音频来减少中间断句和句尾的电噪。",
                "/workspace/voices/aili/aili_long.wav",
                "长句说明参考。",
            ),
            ("测试一下新的参考音频。", "/workspace/voices/aili/aili_normal.wav", "普通参考。"),
        ]

        for text, expected_ref_audio_path, expected_prompt_text in cases:
            await service.synthesize(text, options={"reference_profile": "auto"})
            payload = self.requests[-1]["payload"]
            self.assertEqual(payload["ref_audio_path"], expected_ref_audio_path)
            self.assertEqual(payload["prompt_text"], expected_prompt_text)
            self.assertNotIn("reference_profiles", payload)

        question_payload = self.requests[0]["payload"]
        self.assertEqual(question_payload["text"], "你还在听吗？")
        self.assertEqual(question_payload["ref_audio_path"], "/workspace/voices/aili/aili_question.wav")

    async def test_synthesize_json_payload_can_keep_default_reference_for_stable_stream_voice(self) -> None:
        service = self._build_service(
            profile_overrides={
                "extra_body": {
                    "ref_audio_path": "/workspace/voices/aili/aili_default.wav",
                    "prompt_text": "默认参考。",
                },
                "reference_profiles": {
                    "question": {
                        "ref_audio_path": "/workspace/voices/aili/aili_question.wav",
                        "prompt_text": "疑问参考？",
                    },
                },
            }
        )

        await service.synthesize("你还在听吗？", options={"reference_profile": "default"})

        payload = self.requests[0]["payload"]
        self.assertEqual(payload["text"], "你还在听吗？")
        self.assertEqual(payload["ref_audio_path"], "/workspace/voices/aili/aili_default.wav")
        self.assertEqual(payload["prompt_text"], "默认参考。")

    async def test_synthesize_accepts_binary_audio_response(self) -> None:
        service = self._build_service("/binary")

        result = await service.synthesize("二进制音频。")

        self.assertEqual(result.audio_bytes, b"binary-wav")
        self.assertEqual(result.audio_format, "wav")
        self.assertEqual(self.requests[0]["authorization"], "Bearer shared-secret")

    async def test_synthesize_json_wav_leaves_headroom_for_clipped_audio(self) -> None:
        service = self._build_service("/hot_json_wav")

        result = await service.synthesize("削波音频。")

        self.assertLessEqual(wav_peak(result.audio_bytes), 30147)

    async def test_synthesize_json_wav_preserves_quiet_audio(self) -> None:
        service = self._build_service("/quiet_json_wav")

        result = await service.synthesize("安静音频。")

        self.assertLessEqual(wav_peak(result.audio_bytes), 8192)

    async def test_synthesize_json_wav_reduces_low_level_noise_floor(self) -> None:
        service = self._build_service("/noisy_floor_json_wav")

        result = await service.synthesize("底噪音频。")

        samples = wav_samples(result.audio_bytes)
        quiet_rms = frame_rms(samples, 0, 320)
        speech_rms = frame_rms(samples, 320, 640)
        self.assertLess(quiet_rms, 0.0045)
        self.assertGreater(speech_rms, 0.16)

    async def test_synthesize_json_wav_reduces_high_frequency_buzz_during_speech(self) -> None:
        service = self._build_service("/buzz_json_wav")

        result = await service.synthesize("电流滋滋音。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(high_frequency_energy_ratio(samples, 32000, 7000.0), 0.035)
        self.assertGreater(frame_rms(samples, 0, len(samples)), 0.12)

    async def test_synthesize_json_wav_suppresses_mid_phrase_pause_buzz(self) -> None:
        service = self._build_service("/pause_buzz_json_wav")

        result = await service.synthesize("停顿处不要有电流音。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 960), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:960]), 900)
        self.assertGreater(frame_rms(samples, 0, 640), 0.14)
        self.assertGreater(frame_rms(samples, 960, 1600), 0.13)

    async def test_synthesize_json_wav_suppresses_comma_pause_trailing_buzz(self) -> None:
        service = self._build_service("/comma_tail_buzz_json_wav")

        result = await service.synthesize("逗号前那一截电音不要留下，后面继续正常说。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 736), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:736]), 900)
        self.assertLess(frame_rms(samples, 736, 1056), 0.0035)
        self.assertGreater(frame_rms(samples, 0, 640), 0.14)
        self.assertGreater(frame_rms(samples, 1056, 1696), 0.13)

    async def test_synthesize_json_wav_suppresses_sentence_gap_buzz_and_next_onset_buzz(self) -> None:
        service = self._build_service("/pause_and_onset_buzz_json_wav")

        result = await service.synthesize("中间断句和后一句开头都不要有电流音。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 960), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:960]), 900)
        self.assertGreater(frame_rms(samples, 960, 1600), 0.13)
        self.assertGreater(max(abs(sample) for sample in samples[960:1600]), 1200)

    async def test_synthesize_json_wav_suppresses_repeated_pause_boundary_buzz(self) -> None:
        service = self._build_service("/repeating_pause_buzz_json_wav")

        result = await service.synthesize("重复边界电噪不要一处一处冒出来。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 960), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:960]), 900)
        self.assertLess(frame_rms(samples, 1600, 1920), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[1600:1920]), 900)
        self.assertGreater(frame_rms(samples, 0, 640), 0.14)
        self.assertGreater(frame_rms(samples, 960, 1600), 0.13)
        self.assertGreater(frame_rms(samples, 1920, 2560), 0.13)

    async def test_synthesize_json_wav_suppresses_sentence_ending_buzz(self) -> None:
        service = self._build_service("/ending_buzz_json_wav")

        result = await service.synthesize("句尾不要有电流音。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 760), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:760]), 900)
        self.assertGreater(frame_rms(samples, 0, 640), 0.14)

    async def test_synthesize_json_wav_suppresses_loud_sentence_ending_buzz(self) -> None:
        service = self._build_service("/ending_loud_buzz_json_wav")

        result = await service.synthesize("每句话结尾那一下很响的电噪不要留下。")

        samples = wav_samples(result.audio_bytes)
        total = len(samples)
        self.assertLess(frame_rms(samples, total - 360, total), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[total - 360:total]), 900)
        self.assertGreater(frame_rms(samples, 0, 960), 0.14)

    async def test_synthesize_json_wav_reduces_persistent_low_frequency_hum(self) -> None:
        service = self._build_service("/hum_json_wav")

        result = await service.synthesize("背景底噪不要持续嗡鸣。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(low_frequency_energy_ratio(samples, 32000, 180.0), 0.026)
        self.assertGreater(frame_rms(samples, 0, len(samples)), 0.145)

    async def test_synthesize_json_wav_preserves_soft_sentence_onset(self) -> None:
        service = self._build_service("/soft_attack_json_wav")

        result = await service.synthesize("开头不要被切掉。")

        samples = wav_samples(result.audio_bytes)
        self.assertGreater(frame_rms(samples, 0, 320), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[0:320]), 600)
        self.assertGreater(frame_rms(samples, 320, 960), 0.12)

    async def test_synthesize_json_wav_trims_sentence_start_blank_buzz_before_first_speech(self) -> None:
        service = self._build_service("/leading_blank_buzz_json_wav")

        result = await service.synthesize("每句开头空白里的电音不要播出来。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 0, 96), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[0:96]), 180)
        self.assertGreater(frame_rms(samples, 96, 320), 0.15)
        self.assertGreater(max(abs(sample) for sample in samples[96:320]), 1200)

    async def test_synthesize_json_wav_trims_sentence_start_blank_hum_before_first_speech(self) -> None:
        service = self._build_service("/leading_blank_hum_json_wav")

        result = await service.synthesize("每句开头空白里的嗡声不要播出来。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 0, 96), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[0:96]), 180)
        self.assertGreater(frame_rms(samples, 96, 320), 0.15)
        self.assertGreater(max(abs(sample) for sample in samples[96:320]), 1200)

    async def test_synthesize_json_wav_trims_sentence_start_short_buzz_before_first_speech(self) -> None:
        service = self._build_service("/leading_blank_short_buzz_json_wav")

        result = await service.synthesize("开口前那一下短电噪不要先响。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 0, 36), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[0:36]), 180)
        self.assertGreater(frame_rms(samples, 36, 320), 0.16)
        self.assertGreater(max(abs(sample) for sample in samples[36:320]), 1200)

    async def test_synthesize_json_wav_trims_immediate_start_short_buzz_before_speech(self) -> None:
        service = self._build_service("/leading_short_buzz_json_wav")

        result = await service.synthesize("刚开始播放不要先啪一下电噪。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 0, 12), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[0:12]), 180)
        self.assertGreater(frame_rms(samples, 12, 320), 0.16)
        self.assertGreater(max(abs(sample) for sample in samples[12:320]), 1200)

    async def test_normalize_wav_headroom_trims_loud_start_buzz_after_short_blank(self) -> None:
        sample_rate = 32000
        leading_blank = [0 for _ in range(1600)]
        leading_buzz = [
            int(round(18000 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(960)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(1600)
        ]
        wav_bytes = make_wav(leading_blank + leading_buzz + strong_speech, sample_rate)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")

        samples = wav_samples(normalized)
        speech_start = len(leading_blank) + len(leading_buzz)
        self.assertLess(frame_rms(samples, 0, speech_start), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[0:speech_start]), 420)
        self.assertGreater(frame_rms(samples, speech_start, speech_start + 640), 0.13)

    async def test_normalize_wav_headroom_trims_loud_start_buzz_after_long_blank(self) -> None:
        sample_rate = 32000
        leading_blank = [0 for _ in range(8000)]
        leading_buzz = [
            int(round(18000 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(960)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(1600)
        ]
        wav_bytes = make_wav(leading_blank + leading_buzz + strong_speech, sample_rate)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")

        samples = wav_samples(normalized)
        speech_start = len(leading_blank) + len(leading_buzz)
        self.assertLess(frame_rms(samples, 0, speech_start), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[0:speech_start]), 420)
        self.assertGreater(frame_rms(samples, speech_start, speech_start + 640), 0.13)

    async def test_append_wav_silence_to_result_adds_quiet_sentence_break_without_touching_voice(self) -> None:
        sample_rate = 32000
        voice_samples = [
            int(round(7000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(640)
        ]
        result = TTSResult(
            text="第一句。",
            audio_bytes=make_wav(voice_samples, sample_rate),
            audio_format="wav",
            duration_seconds=len(voice_samples) / sample_rate,
        )

        extended = append_wav_silence_to_result(result, 0.18)

        samples = wav_samples(extended.audio_bytes)
        silence_start = len(voice_samples)
        self.assertEqual(samples[:silence_start], voice_samples)
        self.assertEqual(samples[silence_start:], [0 for _ in range(int(round(sample_rate * 0.18)))])
        self.assertAlmostEqual(extended.duration_seconds or 0.0, 0.20, places=4)

    async def test_normalize_wav_headroom_trims_immediate_loud_start_buzz(self) -> None:
        sample_rate = 32000
        leading_buzz = [
            int(round(18000 * math.sin(2.0 * math.pi * 9800.0 * index / sample_rate)))
            for index in range(960)
        ]
        strong_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 320.0 * index / sample_rate)))
            for index in range(1600)
        ]
        wav_bytes = make_wav(leading_buzz + strong_speech, sample_rate)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")

        samples = wav_samples(normalized)
        speech_start = len(leading_buzz)
        self.assertLess(frame_rms(samples, 0, speech_start), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[0:speech_start]), 420)
        self.assertGreater(frame_rms(samples, speech_start, speech_start + 640), 0.13)

    async def test_synthesize_json_wav_preserves_low_energy_voiced_bridge(self) -> None:
        service = self._build_service("/soft_bridge_json_wav")

        result = await service.synthesize("句中轻声衔接不要被抹掉。")

        samples = wav_samples(result.audio_bytes)
        self.assertGreater(frame_rms(samples, 640, 960), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[640:960]), 600)
        self.assertGreater(frame_rms(samples, 0, 640), 0.14)
        self.assertGreater(frame_rms(samples, 960, 1600), 0.13)

    async def test_synthesize_json_wav_trims_leading_buzz_before_soft_onset(self) -> None:
        service = self._build_service("/leading_mixed_buzz_json_wav")

        result = await service.synthesize("开头的电音不要带出来。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 0, 96), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[0:96]), 420)
        self.assertGreater(frame_rms(samples, 96, 320), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[96:320]), 600)

    async def test_synthesize_json_wav_trims_sparse_impulse_prefix_after_long_leading_blank(self) -> None:
        service = self._build_service("/leading_blank_impulse_click_json_wav")

        result = await service.synthesize("长静音后的电噪前缀不要播出来。")

        samples = wav_samples(result.audio_bytes)
        onset_start = 1920
        onset_end = onset_start + 48
        self.assertLess(frame_rms(samples, onset_start, onset_end), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[onset_start:onset_end]), 420)
        self.assertGreater(frame_rms(samples, onset_end, onset_start + 320), 0.16)
        self.assertGreater(max(abs(sample) for sample in samples[onset_end:onset_start + 320]), 1200)

    async def test_synthesize_json_wav_preserves_soft_onset_after_long_leading_blank(self) -> None:
        service = self._build_service("/leading_blank_soft_onset_json_wav")

        result = await service.synthesize("长静音后的柔和起音不要被切掉。")

        samples = wav_samples(result.audio_bytes)
        onset_start = 1920
        onset_mid = onset_start + 224
        self.assertGreater(frame_rms(samples, onset_start, onset_mid), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[onset_start:onset_mid]), 600)
        self.assertGreater(frame_rms(samples, onset_mid, onset_mid + 320), 0.16)

    async def test_synthesize_json_wav_trims_prefix_buzz_inside_low_energy_bridge(self) -> None:
        service = self._build_service("/bridge_prefix_buzz_json_wav")

        result = await service.synthesize("句中的起始电音不要顶成重音。")

        samples = wav_samples(result.audio_bytes)
        self.assertLess(frame_rms(samples, 640, 736), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[640:736]), 420)
        self.assertGreater(frame_rms(samples, 736, 960), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[736:960]), 600)

    async def test_synthesize_json_wav_trims_trailing_buzz_after_soft_release(self) -> None:
        service = self._build_service("/ending_mixed_buzz_json_wav")

        result = await service.synthesize("结尾的促音电流不要留下。")

        samples = wav_samples(result.audio_bytes)
        self.assertGreater(frame_rms(samples, 640, 864), 0.012)
        self.assertGreater(max(abs(sample) for sample in samples[640:864]), 600)
        self.assertLess(frame_rms(samples, 864, 960), 0.0065)
        self.assertLess(max(abs(sample) for sample in samples[864:960]), 420)

    async def test_synthesize_json_wav_trims_sentence_end_double_tap_buzz_after_release(self) -> None:
        service = self._build_service("/ending_double_tap_buzz_json_wav")

        result = await service.synthesize("句尾的哒哒两下电噪不要留下。")

        samples = wav_samples(result.audio_bytes)
        total = len(samples)
        self.assertGreater(frame_rms(samples, 960, 1184), 0.02)
        self.assertGreater(max(abs(sample) for sample in samples[960:1184]), 600)
        self.assertLess(frame_rms(samples, total - 72, total), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[total - 72:total]), 180)

    async def test_synthesize_json_wav_trims_sentence_end_sparse_double_tap_buzz_after_release(self) -> None:
        service = self._build_service("/ending_sparse_double_tap_buzz_json_wav")

        result = await service.synthesize("句尾字后面那两下滋滋电噪不要留下。")

        samples = wav_samples(result.audio_bytes)
        total = len(samples)
        self.assertGreater(frame_rms(samples, 960, 1184), 0.02)
        self.assertGreater(max(abs(sample) for sample in samples[960:1184]), 600)
        self.assertLess(frame_rms(samples, total - 72, total), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[total - 72:total]), 180)

    async def test_normalize_wav_headroom_keeps_near_silent_sentence_gap_quiet_before_clipped_onset(self) -> None:
        sample_rate = 32000
        lead_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 220.0 * index / sample_rate)))
            for index in range(960)
        ]
        near_silent_gap = ([12, 14, 15, 17, 16, 17, 17, 14, 12, 10, 7, 5, 5, 6, 5, 7, 10, 11, 12, 14, 15, 15, 15, 16] * 7)
        clipped_onset = [
            int(round(1800 * math.sin(2.0 * math.pi * 240.0 * index / sample_rate)))
            for index in range(224)
        ]
        for impulse_index in (2, 17, 26, 40):
            if impulse_index < len(clipped_onset):
                clipped_onset[impulse_index] = -32767 if impulse_index % 2 == 0 else 32767
        trailing_speech = [
            int(round(10000 * math.sin(2.0 * math.pi * 240.0 * index / sample_rate)))
            for index in range(960)
        ]

        wav_bytes = make_wav(lead_speech + near_silent_gap + clipped_onset + trailing_speech, sample_rate)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)
        gap_start = len(lead_speech)
        onset_start = gap_start + len(near_silent_gap)

        self.assertLess(frame_rms(samples, gap_start, gap_start + 160), 0.0045)
        self.assertLess(max(abs(sample) for sample in samples[gap_start:gap_start + 160]), 320)
        self.assertGreater(frame_rms(samples, onset_start, onset_start + 160), 0.015)
        self.assertGreater(max(abs(sample) for sample in samples[onset_start:onset_start + 160]), 900)

    async def test_normalize_wav_headroom_trims_delayed_sentence_end_double_tap_before_padding(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(960)
        ]
        soft_release = [
            int(round(950 * math.sin(2.0 * math.pi * 260.0 * index / sample_rate)))
            for index in range(224)
        ]
        post_release_gap = [0 for _ in range(1600)]
        tap_buzz = [
            int(round(1400 * math.sin(2.0 * math.pi * 6200.0 * index / sample_rate)))
            for index in range(18)
        ]
        tap_gap = [0 for _ in range(18)]
        trailing_padding = [0 for _ in range(9600)]
        wav_bytes = make_wav(
            leading_speech + soft_release + post_release_gap + tap_buzz + tap_gap + tap_buzz + trailing_padding,
            sample_rate,
        )

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)
        tap_start = len(leading_speech) + len(soft_release) + len(post_release_gap)
        tap_end = tap_start + len(tap_buzz) + len(tap_gap) + len(tap_buzz)

        self.assertGreater(frame_rms(samples, 960, 1184), 0.02)
        self.assertLess(frame_rms(samples, tap_start, tap_end), 0.0035)
        self.assertLess(max(abs(sample) for sample in samples[tap_start:tap_end]), 180)

    async def test_normalize_wav_headroom_trims_sparse_late_tail_spikes_before_padding(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(9000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(32000)
        ]
        soft_tail = [
            int(round((2400 * (1.0 - index / 3200.0)) * math.sin(2.0 * math.pi * 520.0 * index / sample_rate)))
            for index in range(3200)
        ]
        quiet_gap = [0 for _ in range(3200)]
        sparse_spikes = [0 for _ in range(1600)]
        for spike_index in (220, 900, 1280):
            sparse_spikes[spike_index] = 16384
            sparse_spikes[spike_index + 1] = -16384
        trailing_padding = [0 for _ in range(9600)]
        wav_bytes = make_wav(leading_speech + soft_tail + quiet_gap + sparse_spikes + trailing_padding, sample_rate)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)
        spike_start = len(leading_speech) + len(soft_tail) + len(quiet_gap)
        spike_end = spike_start + len(sparse_spikes)

        self.assertGreater(frame_rms(samples, 0, len(leading_speech)), 0.14)
        self.assertLess(frame_rms(samples, spike_start, spike_end), 0.001)
        self.assertLess(max(abs(sample) for sample in samples[spike_start:spike_end]), 180)

    async def test_delayed_trailing_artifact_uses_real_context_before_tiny_tail_residue(self) -> None:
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
        samples = array.array(
            "h",
            real_context
            + gap_after_context
            + tiny_tail_residue
            + gap_before_artifact
            + artifact
            + trailing_padding,
        )
        artifact_start = len(real_context) + len(gap_after_context) + len(tiny_tail_residue) + len(gap_before_artifact)
        artifact_end = artifact_start + len(artifact)

        changed = _suppress_delayed_trailing_artifacts_pcm(samples, sample_rate)

        self.assertTrue(changed)
        self.assertLess(max(abs(sample) for sample in samples[artifact_start:artifact_end]), 180)

    async def test_normalize_wav_headroom_trims_clustered_high_frequency_tail_buzz_after_pause(self) -> None:
        sample_rate = 32000
        real_context = [
            int(round(6000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(16000)
        ]
        gap_after_context = [0 for _ in range(2000)]
        precursor_spike = [16384, -16384]
        gap_before_cluster = [0 for _ in range(2000)]
        cluster_a = [int(round((12000 if index % 2 == 0 else -12000) * (1.0 - 0.25 * index / 596.0))) for index in range(596)]
        internal_gap = [0 for _ in range(448)]
        cluster_b = [int(round((18000 if index % 2 == 0 else -18000) * (1.0 - 0.35 * index / 2151.0))) for index in range(2151)]
        trailing_padding = [0 for _ in range(8000)]
        wav_bytes = make_wav(
            real_context
            + gap_after_context
            + precursor_spike
            + gap_before_cluster
            + cluster_a
            + internal_gap
            + cluster_b
            + trailing_padding,
            sample_rate,
        )
        cluster_start = len(real_context) + len(gap_after_context)
        cluster_end = (
            cluster_start
            + len(precursor_spike)
            + len(gap_before_cluster)
            + len(cluster_a)
            + len(internal_gap)
            + len(cluster_b)
        )

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        self.assertGreater(frame_rms(samples, 0, len(real_context)), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[cluster_start:cluster_end]), 180)

    async def test_normalize_wav_headroom_trims_short_internal_boundary_artifact_cluster(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(7000 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(24000)
        ]
        first_gap = [0 for _ in range(720)]
        boundary_cluster = [
            int(round((11000 if index % 2 == 0 else -11000) * (1.0 - 0.15 * index / 240.0)))
            for index in range(240)
        ]
        second_gap = [0 for _ in range(640)]
        trailing_speech = [
            int(round(7200 * math.sin(2.0 * math.pi * 300.0 * index / sample_rate)))
            for index in range(22000)
        ]
        wav_bytes = make_wav(
            leading_speech +
            first_gap +
            boundary_cluster +
            second_gap +
            trailing_speech,
            sample_rate,
        )
        cluster_start = len(leading_speech) + len(first_gap)
        cluster_end = cluster_start + len(boundary_cluster)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        trailing_start = cluster_end + len(second_gap)
        trailing_end = trailing_start + len(trailing_speech)

        self.assertGreater(frame_rms(samples, 0, len(leading_speech)), 0.10)
        self.assertGreater(frame_rms(samples, trailing_start, trailing_end), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[cluster_start:cluster_end]), 180)

    async def test_normalize_wav_headroom_trims_multi_span_internal_boundary_artifact_cluster(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(7200 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(24000)
        ]
        first_gap = [0 for _ in range(832)]
        boundary_impulse = [10924, -10924]
        middle_gap = [0 for _ in range(768)]
        boundary_cluster = [
            int(round((10900 if index % 2 == 0 else -10900) * (1.0 - 0.18 * index / 240.0)))
            for index in range(240)
        ]
        second_gap = [0 for _ in range(576)]
        trailing_speech = [
            int(round(7400 * math.sin(2.0 * math.pi * 300.0 * index / sample_rate)))
            for index in range(22000)
        ]
        wav_bytes = make_wav(
            leading_speech +
            first_gap +
            boundary_impulse +
            middle_gap +
            boundary_cluster +
            second_gap +
            trailing_speech,
            sample_rate,
        )
        cluster_start = len(leading_speech) + len(first_gap)
        cluster_end = cluster_start + len(boundary_impulse) + len(middle_gap) + len(boundary_cluster)
        trailing_start = cluster_end + len(second_gap)
        trailing_end = trailing_start + len(trailing_speech)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        self.assertGreater(frame_rms(samples, 0, len(leading_speech)), 0.10)
        self.assertGreater(frame_rms(samples, trailing_start, trailing_end), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[cluster_start:cluster_end]), 180)

    async def test_normalize_wav_headroom_trims_longer_internal_boundary_artifact_region_between_sentence_bodies(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(7600 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(42000)
        ]
        first_gap = [0 for _ in range(3600)]
        artifact_cluster_a = [
            int(round((16300 if index % 2 == 0 else -16300) * (1.0 - 0.20 * index / 560.0)))
            for index in range(560)
        ]
        inner_gap = [0 for _ in range(640)]
        artifact_cluster_b = [
            int(round((17800 if index % 2 == 0 else -17800) * (1.0 - 0.25 * index / 820.0)))
            for index in range(820)
        ]
        second_gap = [0 for _ in range(960)]
        trailing_speech = [
            int(round(7800 * math.sin(2.0 * math.pi * 300.0 * index / sample_rate)))
            for index in range(46000)
        ]
        wav_bytes = make_wav(
            leading_speech +
            first_gap +
            artifact_cluster_a +
            inner_gap +
            artifact_cluster_b +
            second_gap +
            trailing_speech,
            sample_rate,
        )
        region_start = len(leading_speech) + len(first_gap)
        region_end = region_start + len(artifact_cluster_a) + len(inner_gap) + len(artifact_cluster_b)
        trailing_start = region_end + len(second_gap)
        trailing_end = trailing_start + len(trailing_speech)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        self.assertGreater(frame_rms(samples, 0, len(leading_speech)), 0.10)
        self.assertGreater(frame_rms(samples, trailing_start, trailing_end), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[region_start:region_end]), 180)

    async def test_normalize_wav_headroom_trims_extended_internal_boundary_artifact_region(self) -> None:
        sample_rate = 32000
        def sparse_artifact(length: int, peak: int, step: int) -> List[int]:
            samples = [0 for _ in range(length)]
            for sample_index in range(0, length - 1, step):
                samples[sample_index] = peak
                samples[sample_index + 1] = -peak
            return samples

        leading_speech = [
            int(round(7800 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(46000)
        ]
        first_gap = [0 for _ in range(3700)]
        first_tick = [16000, -16000] + [0 for _ in range(8)]
        wide_internal_gap = [0 for _ in range(1598)]
        artifact_cluster_a = sparse_artifact(1084, 21800, 216)
        inner_gap_a = [0 for _ in range(590)]
        artifact_cluster_b = sparse_artifact(783, 26200, 260)
        inner_gap_b = [0 for _ in range(650)]
        second_tick = [16380, -16380]
        inner_gap_c = [0 for _ in range(605)]
        artifact_cluster_c = sparse_artifact(163, 21800, 80)
        inner_gap_d = [0 for _ in range(495)]
        artifact_cluster_d = sparse_artifact(190, 16400, 90)
        second_gap = [0 for _ in range(640)]
        trailing_speech = [
            int(round(7600 * math.sin(2.0 * math.pi * 300.0 * index / sample_rate)))
            for index in range(46000)
        ]
        wav_bytes = make_wav(
            leading_speech +
            first_gap +
            first_tick +
            wide_internal_gap +
            artifact_cluster_a +
            inner_gap_a +
            artifact_cluster_b +
            inner_gap_b +
            second_tick +
            inner_gap_c +
            artifact_cluster_c +
            inner_gap_d +
            artifact_cluster_d +
            second_gap +
            trailing_speech,
            sample_rate,
        )
        region_start = len(leading_speech) + len(first_gap)
        region_end = (
            region_start +
            len(first_tick) +
            len(wide_internal_gap) +
            len(artifact_cluster_a) +
            len(inner_gap_a) +
            len(artifact_cluster_b) +
            len(inner_gap_b) +
            len(second_tick) +
            len(inner_gap_c) +
            len(artifact_cluster_c) +
            len(inner_gap_d) +
            len(artifact_cluster_d)
        )
        trailing_start = region_end + len(second_gap)
        trailing_end = trailing_start + len(trailing_speech)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        self.assertGreater(frame_rms(samples, 0, len(leading_speech)), 0.10)
        self.assertGreater(frame_rms(samples, trailing_start, trailing_end), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[region_start:region_end]), 180)

    async def test_normalize_wav_headroom_trims_tiny_internal_click_after_short_phrase(self) -> None:
        sample_rate = 32000
        leading_speech = [
            int(round(7800 * math.sin(2.0 * math.pi * 330.0 * index / sample_rate)))
            for index in range(46000)
        ]
        first_gap = [0 for _ in range(950)]
        short_phrase = [
            int(round(26000 * math.sin(2.0 * math.pi * 470.0 * index / sample_rate)))
            for index in range(720)
        ]
        click_gap = [0 for _ in range(410)]
        tiny_click = [16380, 8190]
        second_gap = [0 for _ in range(410)]
        trailing_speech = [
            int(round(7600 * math.sin(2.0 * math.pi * 300.0 * index / sample_rate)))
            for index in range(46000)
        ]
        wav_bytes = make_wav(
            leading_speech +
            first_gap +
            short_phrase +
            click_gap +
            tiny_click +
            second_gap +
            trailing_speech,
            sample_rate,
        )
        phrase_start = len(leading_speech) + len(first_gap)
        phrase_end = phrase_start + len(short_phrase)
        click_start = phrase_end + len(click_gap)
        click_end = click_start + len(tiny_click)
        trailing_start = click_end + len(second_gap)
        trailing_end = trailing_start + len(trailing_speech)

        normalized = _normalize_wav_headroom(wav_bytes, "wav")
        samples = wav_samples(normalized)

        self.assertGreater(frame_rms(samples, phrase_start, phrase_end), 0.10)
        self.assertGreater(frame_rms(samples, trailing_start, trailing_end), 0.10)
        self.assertLess(max(abs(sample) for sample in samples[click_start:click_end]), 180)

    async def test_synthesize_json_wav_smooths_flat_topped_clipping_runs(self) -> None:
        service = self._build_service("/flat_top_json_wav")

        result = await service.synthesize("去削波音频。")

        samples = wav_samples(result.audio_bytes)
        self.assertLessEqual(wav_peak(result.audio_bytes), 30147)
        self.assertLessEqual(longest_identical_hot_run(samples, 28000), 1)

    async def test_synthesize_turns_upstream_error_into_tts_unavailable(self) -> None:
        service = self._build_service("/fail")

        with self.assertRaisesRegex(TTSServiceUnavailableError, "HTTP 403.*forbidden voice"):
            await service.synthesize("这次会失败。")


if __name__ == "__main__":
    unittest.main()
