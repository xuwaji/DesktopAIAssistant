from __future__ import annotations

import os
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import backend_server


class GptSoVitsBackendConfigTests(unittest.TestCase):
    def test_load_config_accepts_gptsovits_environment_overrides(self) -> None:
        with patch.dict(
            os.environ,
            {
                "DESKTOP_AI_TTS_PROVIDER": "gptsovits",
                "DESKTOP_AI_GPTSOVITS_API_KEY": "shared-secret",
                "DESKTOP_AI_GPTSOVITS_TIMEOUT_SECONDS": "44",
            },
            clear=False,
        ):
            config = backend_server.load_config()

        self.assertEqual(config["tts_provider"], "gptsovits")
        self.assertEqual(config["gptsovits_api_key"], "shared-secret")
        self.assertEqual(config["gptsovits_timeout_seconds"], 44)

    def test_load_config_rejects_removed_indextts_provider(self) -> None:
        with patch.dict(
            os.environ,
            {
                "DESKTOP_AI_TTS_PROVIDER": "indextts",
                "DESKTOP_AI_INDEXTTS_API_KEY": "legacy-secret",
            },
            clear=False,
        ):
            config = backend_server.load_config()

        self.assertEqual(config["tts_provider"], "none")
        self.assertNotIn("indextts_api_key", config)


if __name__ == "__main__":
    unittest.main()
