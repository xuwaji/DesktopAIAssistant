from __future__ import annotations

import asyncio
import sys
import unittest
from pathlib import Path
from unittest.mock import AsyncMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import backend_server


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


if __name__ == "__main__":
    unittest.main()
