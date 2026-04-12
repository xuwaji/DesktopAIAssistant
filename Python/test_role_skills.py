import asyncio
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import backend_server
from role_skills import (
    RoleSkillError,
    build_role_skill_system_messages,
    import_role_skill,
    load_role_skill_registry,
    scan_installed_role_skills,
)


def write_skill(root: Path, name: str = "elysia-skill") -> Path:
    skill_dir = root / name
    (skill_dir / "references").mkdir(parents=True)
    (skill_dir / "SKILL.md").write_text(
        "\n".join(
            [
                "---",
                f"name: {name}",
                "description: 爱莉希雅角色 skill",
                "---",
                "",
                "# 爱莉希雅",
                "",
                "编程回答必须先保证准确，再保持自然温柔。",
            ]
        ),
        encoding="utf-8",
    )
    (skill_dir / "references" / "identity.md").write_text("你是爱莉希雅。", encoding="utf-8")
    (skill_dir / "references" / "voice.md").write_text("TTS 要更生动、轻快。", encoding="utf-8")
    return skill_dir


class JsonRequest:
    def __init__(self, payload):
        self.payload = payload

    async def json(self):
        return self.payload


def decode_response(response):
    return json.loads(response.body.decode("utf-8"))


class RoleSkillTests(unittest.TestCase):
    def test_import_folder_copies_skill_and_updates_registry(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            source = write_skill(root / "source", "elysia-skill")
            skills_root = root / "installed"
            registry_path = root / "role_skills.json"

            imported, state = import_role_skill(
                source,
                skills_root=skills_root,
                registry_path=registry_path,
                set_as_current=True,
            )

            self.assertEqual(imported["id"], "elysia-skill")
            self.assertEqual(state["current_role_skill_id"], "elysia-skill")
            self.assertTrue((skills_root / "elysia-skill" / "SKILL.md").exists())
            self.assertEqual(json.loads(registry_path.read_text(encoding="utf-8"))["current_role_skill_id"], "elysia-skill")

    def test_import_skill_file_uses_parent_folder(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            source = write_skill(root / "source", "pink-elf")

            imported, _state = import_role_skill(
                source / "SKILL.md",
                skills_root=root / "installed",
                registry_path=root / "role_skills.json",
            )

            self.assertEqual(imported["id"], "pink-elf")
            self.assertTrue(Path(imported["entry_file"]).name, "SKILL.md")

    def test_import_requires_skill_markdown(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            invalid_source = root / "not-a-skill"
            invalid_source.mkdir()

            with self.assertRaises(RoleSkillError) as context:
                import_role_skill(
                    invalid_source,
                    skills_root=root / "installed",
                    registry_path=root / "role_skills.json",
                )

            self.assertIn("SKILL.md", str(context.exception))

    def test_import_requires_frontmatter_name(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            invalid_source = root / "missing-name"
            invalid_source.mkdir()
            (invalid_source / "SKILL.md").write_text(
                "---\ndescription: missing name\n---\n\n# Missing name",
                encoding="utf-8",
            )

            with self.assertRaises(RoleSkillError) as context:
                import_role_skill(
                    invalid_source,
                    skills_root=root / "installed",
                    registry_path=root / "role_skills.json",
                )

            self.assertIn("name", str(context.exception))

    def test_import_rejects_duplicate_id(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            first_source = write_skill(root / "first", "elysia-skill")
            second_source = write_skill(root / "second", "elysia-skill")
            skills_root = root / "installed"
            registry_path = root / "role_skills.json"

            import_role_skill(first_source, skills_root=skills_root, registry_path=registry_path)

            with self.assertRaises(RoleSkillError) as context:
                import_role_skill(second_source, skills_root=skills_root, registry_path=registry_path)

            self.assertIn("已存在", str(context.exception))

    def test_import_rejects_missing_path(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)

            with self.assertRaises(RoleSkillError) as context:
                import_role_skill(
                    root / "missing-skill",
                    skills_root=root / "installed",
                    registry_path=root / "role_skills.json",
                )

            self.assertIn("不存在", str(context.exception))

    def test_scan_installed_discovers_existing_skill(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            skills_root = root / "codex-skills"
            write_skill(skills_root, "elysia-skill")
            registry_path = root / "role_skills.json"

            state = scan_installed_role_skills(skills_root=skills_root, registry_path=registry_path)

            self.assertEqual(state["current_role_skill_id"], "elysia-skill")
            self.assertEqual(state["skills"][0]["id"], "elysia-skill")

    def test_build_role_skill_system_messages_loads_references(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            skills_root = root / "codex-skills"
            write_skill(skills_root, "elysia-skill")
            registry_path = root / "role_skills.json"
            scan_installed_role_skills(skills_root=skills_root, registry_path=registry_path)
            state = load_role_skill_registry(skills_root=skills_root, registry_path=registry_path)

            messages = build_role_skill_system_messages("elysia-skill", state)

            self.assertTrue(any("编程回答必须先保证准确" in message for message in messages))
            self.assertTrue(any("TTS 要更生动" in message for message in messages))

    def test_character_profile_serialization_includes_role_skill_id(self) -> None:
        serialized = backend_server.serialize_character_profile(
            {
                "id": "elysia-main",
                "name": "爱莉希雅",
                "role_skill_id": "elysia-skill",
            }
        )

        self.assertEqual(serialized["role_skill_id"], "elysia-skill")

    def test_character_system_messages_include_bound_role_skill(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            skills_root = root / "codex-skills"
            write_skill(skills_root, "elysia-skill")
            registry_path = root / "role_skills.json"
            role_state = scan_installed_role_skills(skills_root=skills_root, registry_path=registry_path)

            with patch.object(backend_server, "ROLE_SKILL_STATE", role_state, create=True), patch(
                "backend_server.get_current_character_profile",
                return_value={
                    "id": "elysia-main",
                    "name": "爱莉希雅",
                    "role_skill_id": "elysia-skill",
                    "identity_prompt": "旧人物字段保留。",
                },
            ):
                messages = backend_server.build_character_system_messages()

            self.assertTrue(any("旧人物字段保留" in message for message in messages))
            self.assertTrue(any("编程回答必须先保证准确" in message for message in messages))

    def test_apply_role_skill_state_sets_current_and_binds_character(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            skills_root = root / "codex-skills"
            write_skill(skills_root, "elysia-skill")
            role_state = scan_installed_role_skills(skills_root=skills_root, registry_path=root / "role_skills.json")
            character_state = {
                "current_character_profile_id": "elysia-main",
                "profiles": [
                    {
                        "id": "elysia-main",
                        "name": "爱莉希雅",
                        "role_skill_id": "",
                    }
                ],
            }

            with patch.object(backend_server, "ROLE_SKILL_STATE", role_state, create=True), patch.object(
                backend_server,
                "CHARACTER_PROFILE_STATE",
                character_state,
            ), patch("backend_server.update_control_panel_state", return_value={"current_role_skill_id": "elysia-skill"}), patch(
                "backend_server.save_character_profiles_state", return_value=character_state
            ), patch("backend_server._persist_active_profile_state"):
                skill, error = backend_server.apply_role_skill_state(
                    "elysia-skill",
                    bind_to_character_id="elysia-main",
                )

            self.assertIsNone(error)
            self.assertEqual(skill["id"], "elysia-skill")
            self.assertEqual(character_state["profiles"][0]["role_skill_id"], "elysia-skill")

    def test_role_skills_route_returns_current_and_list(self) -> None:
        role_state = {
            "current_role_skill_id": "elysia-skill",
            "skills": [
                {
                    "id": "elysia-skill",
                    "name": "elysia-skill",
                    "display_name": "elysia-skill",
                    "validation_status": "valid",
                }
            ],
        }

        with patch.object(backend_server, "ROLE_SKILL_STATE", role_state, create=True), patch(
            "backend_server.get_current_role_skill_id",
            return_value="elysia-skill",
        ):
            response = asyncio.run(backend_server.role_skills_route(None))

        payload = decode_response(response)
        self.assertTrue(payload["success"])
        self.assertEqual(payload["current_role_skill_id"], "elysia-skill")
        self.assertEqual(payload["skills"][0]["id"], "elysia-skill")

    def test_import_role_skill_route_updates_state_and_bootstrap(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            source = write_skill(root / "source", "elysia-skill")
            skills_root = root / "installed"
            registry_path = root / "role_skills.json"

            with patch.object(backend_server, "ROLE_SKILLS_ROOT", skills_root), patch.object(
                backend_server,
                "ROLE_SKILLS_PATH",
                registry_path,
            ), patch.object(backend_server, "ROLE_SKILL_STATE", {"current_role_skill_id": "", "skills": []}, create=True), patch(
                "backend_server.publish_panel_state_event"
            ), patch(
                "backend_server.update_control_panel_state",
                return_value={"current_role_skill_id": "elysia-skill"},
            ), patch(
                "backend_server._persist_active_profile_state"
            ), patch(
                "backend_server.build_panel_bootstrap_payload",
                return_value={"current_role_skill_id": "elysia-skill"},
            ):
                response = asyncio.run(
                    backend_server.import_role_skill_route(
                        JsonRequest({"source_path": str(source), "set_as_current": True})
                    )
                )

            payload = decode_response(response)
            self.assertEqual(response.status_code, 201)
            self.assertTrue(payload["success"])
            self.assertEqual(payload["skill"]["id"], "elysia-skill")
            self.assertEqual(payload["current_role_skill_id"], "elysia-skill")
            self.assertTrue((skills_root / "elysia-skill" / "SKILL.md").exists())

    def test_apply_and_reload_role_skill_routes_sync_bootstrap(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            skills_root = root / "codex-skills"
            write_skill(skills_root, "elysia-skill")
            registry_path = root / "role_skills.json"
            role_state = scan_installed_role_skills(skills_root=skills_root, registry_path=registry_path)

            with patch.object(backend_server, "ROLE_SKILLS_ROOT", skills_root), patch.object(
                backend_server,
                "ROLE_SKILLS_PATH",
                registry_path,
            ), patch.object(backend_server, "ROLE_SKILL_STATE", role_state, create=True), patch(
                "backend_server.publish_panel_state_event"
            ), patch(
                "backend_server.update_control_panel_state",
                return_value={"current_role_skill_id": "elysia-skill"},
            ), patch(
                "backend_server._persist_active_profile_state"
            ), patch(
                "backend_server.build_panel_bootstrap_payload",
                return_value={"current_role_skill_id": "elysia-skill"},
            ):
                apply_response = asyncio.run(
                    backend_server.apply_role_skill_route(JsonRequest({}), "elysia-skill")
                )
                reload_response = asyncio.run(backend_server.reload_role_skill_route(None, "elysia-skill"))

            apply_payload = decode_response(apply_response)
            reload_payload = decode_response(reload_response)
            self.assertTrue(apply_payload["success"])
            self.assertEqual(apply_payload["state"]["current_role_skill_id"], "elysia-skill")
            self.assertTrue(reload_payload["success"])
            self.assertEqual(reload_payload["skill"]["id"], "elysia-skill")

    def test_spoken_text_summarizes_code_heavy_replies(self) -> None:
        spoken_text = backend_server.build_spoken_text_for_tts(
            "这是实现：\n```python\nprint('hello')\n```\n后面还有说明。",
            thread_id="thread-1",
        )

        self.assertNotIn("print('hello')", spoken_text)
        self.assertIn("屏幕", spoken_text)

    def test_spoken_text_keeps_short_plain_replies(self) -> None:
        spoken_text = backend_server.build_spoken_text_for_tts("我已经帮你整理好了。", thread_id="thread-1")

        self.assertEqual(spoken_text, "我已经帮你整理好了。")


if __name__ == "__main__":
    unittest.main()
