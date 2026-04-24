import asyncio
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import AsyncMock, patch

from backend_server import (
    _build_editor_command_candidates,
    _ensure_file_request_materialization_response,
    _synthesize_write_file_command_from_response,
    ChatProfile,
    build_turn_context,
    build_chat_messages,
    classify_control_intent,
    coerce_chat_provider,
    execute_parsed_commands,
    is_supported_chat_provider,
    parse_chat_profile,
    resolve_chat_generation_settings,
    _write_file_local,
    parse_commands,
    chat_with_ai,
)
from mode_skills import (
    build_mode_system_messages,
    classify_tool_action,
    infer_chat_light_actions,
    looks_like_program_creation_request,
    normalize_mode,
    resolve_route_strategy,
    select_active_skill_ids,
    should_auto_switch_to_coding_mode,
)


class ModeSkillsTests(unittest.TestCase):
    def test_remote_non_coding_generation_settings_cap_tokens_to_560(self) -> None:
        remote_profile = ChatProfile(
            profile_id="remote-chat",
            name="Remote Chat",
            provider="openai_compatible",
            api_url="https://example.com/v1",
            api_key="secret",
            model="qwen-flash",
            temperature=0.25,
            max_tokens=900,
        )
        local_profile = ChatProfile(
            profile_id="local-chat",
            name="Local Chat",
            provider="openai_compatible",
            api_url="http://127.0.0.1:11434/v1",
            api_key="",
            model="deepseek-r1:8b",
            temperature=0.25,
            max_tokens=900,
        )

        self.assertEqual(
            resolve_chat_generation_settings("我们随便聊聊吧", remote_profile, requested_mode="chat")[1],
            560,
        )
        self.assertEqual(
            resolve_chat_generation_settings("我们随便聊聊吧", remote_profile, requested_mode="companion")[1],
            560,
        )
        self.assertEqual(
            resolve_chat_generation_settings("我们随便聊聊吧", remote_profile, requested_mode="coding")[1],
            640,
        )
        self.assertEqual(
            resolve_chat_generation_settings("我们随便聊聊吧", local_profile, requested_mode="chat")[1],
            640,
        )

    def test_remote_non_coding_build_chat_messages_trims_history_to_latest_turn_pair_budget(self) -> None:
        profile = ChatProfile(
            profile_id="remote-chat",
            name="Remote Chat",
            provider="openai_compatible",
            api_url="https://example.com/v1",
            api_key="secret",
            model="qwen-flash",
            temperature=0.25,
            max_tokens=900,
        )
        history = [
            {"role": "user", "content": "A" * 300},
            {"role": "assistant", "content": "B" * 300},
            {"role": "user", "content": "C" * 500},
            {"role": "assistant", "content": "D" * 500},
            {"role": "user", "content": "E" * 900},
            {"role": "assistant", "content": "F" * 900},
        ]

        with patch.dict("backend_server.CONFIG", {"max_history_turns": 6}, clear=False), \
             patch("backend_server.ensure_conversation_history_seeded"), \
             patch("backend_server.trim_history"), \
             patch("backend_server.get_conversation_history", return_value=history), \
             patch("backend_server.build_character_system_messages", return_value=[]), \
             patch("backend_server.build_task_system_messages", return_value=[]):
            messages, stats = build_chat_messages(
                "我们随便聊聊吧",
                profile,
                thread_id="thread-1",
                requested_mode="chat",
                include_history_stats=True,
            )

        history_messages = messages[:-1]
        self.assertEqual(stats["history_message_count"], 2)
        self.assertEqual(stats["history_char_count"], 1800)
        self.assertEqual([item["content"] for item in history_messages[-2:]], ["E" * 900, "F" * 900])
        self.assertNotIn("C" * 500, [item["content"] for item in history_messages])
        self.assertEqual(messages[-1], {"role": "user", "content": "我们随便聊聊吧"})

    def test_local_chat_build_chat_messages_keeps_full_history_without_remote_budget(self) -> None:
        profile = ChatProfile(
            profile_id="local-chat",
            name="Local Chat",
            provider="openai_compatible",
            api_url="http://127.0.0.1:11434/v1",
            api_key="",
            model="deepseek-r1:8b",
            temperature=0.25,
            max_tokens=900,
        )
        history = [
            {"role": "user", "content": "A" * 300},
            {"role": "assistant", "content": "B" * 300},
            {"role": "user", "content": "C" * 500},
            {"role": "assistant", "content": "D" * 500},
            {"role": "user", "content": "E" * 900},
            {"role": "assistant", "content": "F" * 900},
        ]

        with patch.dict("backend_server.CONFIG", {"max_history_turns": 6}, clear=False), \
             patch("backend_server.ensure_conversation_history_seeded"), \
             patch("backend_server.trim_history"), \
             patch("backend_server.get_conversation_history", return_value=history), \
             patch("backend_server.build_character_system_messages", return_value=[]), \
             patch("backend_server.build_task_system_messages", return_value=[]):
            messages, stats = build_chat_messages(
                "我们随便聊聊吧",
                profile,
                thread_id="thread-1",
                requested_mode="chat",
                include_history_stats=True,
            )

        history_messages = messages[:-1]
        self.assertEqual(stats["history_message_count"], 6)
        self.assertEqual(stats["history_char_count"], 3400)
        self.assertEqual([item["content"] for item in history_messages[-2:]], ["E" * 900, "F" * 900])
        self.assertIn("C" * 500, [item["content"] for item in history_messages])

    def test_chat_with_ai_logs_remote_latency_context(self) -> None:
        profile = ChatProfile(
            profile_id="remote-chat",
            name="Remote Chat",
            provider="openai_compatible",
            api_url="https://example.com/v1",
            api_key="secret",
            model="qwen-flash",
            temperature=0.25,
            max_tokens=900,
        )

        class FakeResponse:
            status = 200

            async def text(self):
                return json.dumps(
                    {
                        "choices": [
                            {
                                "message": {
                                    "content": "好的，这里是回复。",
                                }
                            }
                        ]
                    }
                )

            async def __aenter__(self):
                return self

            async def __aexit__(self, exc_type, exc, tb):
                return False

        class FakeSession:
            def __init__(self):
                self.last_json = None

            def post(self, _url, headers=None, json=None):
                self.last_json = json
                return FakeResponse()

        fake_session = FakeSession()

        with patch("backend_server.resolve_chat_profile", return_value=(profile, None)), \
             patch("backend_server.get_http_session", new=AsyncMock(return_value=fake_session)), \
             patch("backend_server.ensure_runtime_thread_id", return_value="thread-1"), \
             patch(
                 "backend_server.build_chat_messages",
                 return_value=(
                     [{"role": "system", "content": "system"}, {"role": "user", "content": "hello"}],
                     {"history_message_count": 2, "history_char_count": 1800, "latency_policy_applied": True},
                 ),
             ), \
             patch("backend_server.logging.info") as log_info, \
             patch("backend_server.logging.warning") as log_warning:
            response, error, _profile, error_code = asyncio.run(
                chat_with_ai(
                    "我们随便聊聊吧",
                    model_id="remote-chat",
                    thread_id="thread-1",
                    requested_mode="chat",
                )
            )

        self.assertEqual(response, "好的，这里是回复。")
        self.assertIsNone(error)
        self.assertIsNone(error_code)
        self.assertEqual(fake_session.last_json["max_tokens"], 560)
        self.assertEqual(fake_session.last_json["temperature"], 0.25)
        self.assertTrue(log_info.called)
        self.assertFalse(log_warning.called)
        logged = " ".join(str(item) for item in log_info.call_args[0])
        self.assertIn("mode=%s", logged)
        self.assertIn("history_messages=%d", logged)
        self.assertIn("history_chars=%d", logged)

    def test_normalize_mode_maps_legacy_values(self) -> None:
        self.assertEqual(normalize_mode("agent"), "coding")
        self.assertEqual(normalize_mode("execute"), "coding")
        self.assertEqual(normalize_mode("coding"), "coding")
        self.assertEqual(normalize_mode("unknown"), "chat")

    def test_chat_provider_is_openai_compatible_only(self) -> None:
        self.assertEqual(coerce_chat_provider("openai"), "openai_compatible")
        self.assertEqual(coerce_chat_provider("openai-compatible"), "openai_compatible")
        self.assertFalse(is_supported_chat_provider("anthropic"))
        profile = parse_chat_profile(
            {
                "id": "claude-through-gateway",
                "name": "Claude via Gateway",
                "provider": "anthropic",
                "api_url": "http://127.0.0.1:4000/v1",
                "model": "claude-sonnet",
            },
            1,
        )
        self.assertIsNotNone(profile)
        self.assertEqual(profile.provider, "openai_compatible")

    def test_companion_mode_disables_skills(self) -> None:
        self.assertEqual(select_active_skill_ids("帮我解释这个报错", "companion"), [])

    def test_chat_mode_keeps_general_skill_but_disables_desktop_execute_skill(self) -> None:
        skills = select_active_skill_ids("帮我打开这个文件夹并搜索日志", "chat")
        self.assertIn("general-assistant", skills)
        self.assertNotIn("desktop-execute-safe", skills)
        self.assertNotIn("code-explain", skills)
        self.assertNotIn("editor-ready-code", skills)

    def test_coding_mode_selects_safe_execute_skill_for_desktop_action(self) -> None:
        skills = select_active_skill_ids("帮我打开这个文件夹并搜索日志", "coding")
        self.assertIn("desktop-execute-safe", skills)

    def test_code_questions_always_enable_editor_ready_skill(self) -> None:
        chat_skills = select_active_skill_ids("请解释这段 Python 代码并给我修正版", "chat")
        coding_skills = select_active_skill_ids("请直接写一个 Android Activity", "coding")
        self.assertIn("editor-ready-code", chat_skills)
        self.assertIn("editor-ready-code", coding_skills)

    def test_coding_mode_avoids_review_and_planning_overlap(self) -> None:
        skills = select_active_skill_ids("请帮我 review 这个重构方案并做代码审查", "coding")
        self.assertFalse("code-review" in skills and "feature-planning" in skills)

    def test_route_strategy_uses_runtime_for_coding_repo_work(self) -> None:
        strategy = resolve_route_strategy("请在这个项目里实现并修改相关文件", "coding", ["code-explain"])
        self.assertEqual(strategy, "coding_runtime")

    def test_route_strategy_uses_safe_workflow_for_coding_desktop_action(self) -> None:
        skills = select_active_skill_ids("帮我打开QQ音乐", "coding")
        strategy = resolve_route_strategy("帮我打开QQ音乐", "coding", skills)
        self.assertEqual(strategy, "coding_safe_action_workflow")

    def test_route_strategy_keeps_file_materialization_in_augmented_chat(self) -> None:
        skills = select_active_skill_ids("请在 Cursor 里帮我创建一个 MainActivity.kt 文件", "coding")
        strategy = resolve_route_strategy("请在 Cursor 里帮我创建一个 MainActivity.kt 文件", "coding", skills)
        self.assertEqual(strategy, "coding_augmented_chat")

    def test_route_strategy_keeps_chat_requests_out_of_light_action_workflow(self) -> None:
        skills = select_active_skill_ids("帮我打开QQ音乐", "chat")
        strategy = resolve_route_strategy("帮我打开QQ音乐", "chat", skills)
        self.assertEqual(strategy, "chat_augmented")

    def test_program_creation_request_auto_switches_to_coding(self) -> None:
        self.assertTrue(looks_like_program_creation_request("请帮我做一个登录页面项目"))
        self.assertTrue(should_auto_switch_to_coding_mode("请帮我做一个登录页面项目", "chat"))

        turn_context = build_turn_context("请帮我做一个登录页面项目", "chat")
        self.assertEqual(turn_context["mode"], "coding")
        self.assertTrue(str(turn_context["route_strategy"]).startswith("coding_"))

    def test_api_example_request_does_not_open_integration_settings(self) -> None:
        intent = classify_control_intent("给个 API 调用示例")
        self.assertFalse(intent["handled"])
        self.assertEqual(intent["reason"], "chat")

    def test_api_settings_request_still_opens_integration_settings(self) -> None:
        intent = classify_control_intent("帮我打开 API 接入设置")
        self.assertTrue(intent["handled"])
        self.assertEqual(intent["command"], "open_settings")
        self.assertEqual(intent["section"], "integration")

    def test_code_explanation_request_does_not_auto_switch_to_coding(self) -> None:
        self.assertFalse(looks_like_program_creation_request("请解释一下这段 Python 代码为什么报错"))
        self.assertFalse(should_auto_switch_to_coding_mode("请解释一下这段 Python 代码为什么报错", "chat"))

    def test_tool_policy_blocks_companion_and_confirms_commands(self) -> None:
        blocked = classify_tool_action("open", "notepad", "companion")
        self.assertEqual(blocked["strategy"], "blocked")

        command = classify_tool_action("cmd", "git status", "chat")
        self.assertEqual(command["strategy"], "confirm")
        self.assertFalse(command["allow_direct"])

        url = classify_tool_action("url", "https://example.com", "chat")
        self.assertEqual(url["strategy"], "blocked")
        self.assertFalse(url["allow_direct"])

        search = classify_tool_action("search", "日志", "chat")
        self.assertEqual(search["strategy"], "blocked")
        self.assertFalse(search["allow_direct"])

        coding_open = classify_tool_action("open", "QQ音乐", "coding")
        self.assertEqual(coding_open["strategy"], "direct")
        self.assertTrue(coding_open["allow_direct"])

        chat_write = classify_tool_action("write_file", "src/MainActivity.kt", "chat")
        self.assertEqual(chat_write["strategy"], "blocked")
        self.assertFalse(chat_write["allow_direct"])

        coding_write = classify_tool_action("write_file", "src/MainActivity.kt", "coding")
        self.assertEqual(coding_write["strategy"], "direct")
        self.assertTrue(coding_write["allow_direct"])

    def test_coding_mode_file_request_adds_writefile_instruction(self) -> None:
        messages = build_mode_system_messages(
            "请在 VS Code 里帮我创建一个 hello.py 文件",
            "coding",
            ["editor-ready-code"],
        )
        self.assertTrue(any("WRITEFILE" in message for message in messages))

    def test_chat_mode_never_adds_writefile_instruction(self) -> None:
        messages = build_mode_system_messages(
            "请在 VS Code 里帮我创建一个 hello.py 文件",
            "chat",
            ["general-assistant", "editor-ready-code"],
        )
        self.assertFalse(any("WRITEFILE" in message for message in messages))

    def test_parse_commands_extracts_writefile_block(self) -> None:
        response = (
            "我已经准备好了这个文件。\n"
            "[WRITEFILE:app/src/main/java/com/example/MainActivity.kt|editor=androidstudio|open=true|overwrite=true]\n"
            "package com.example\n\n"
            "class MainActivity\n"
            "[/WRITEFILE]"
        )
        clean_response, commands = parse_commands(response)

        self.assertEqual(clean_response, "我已经准备好了这个文件。")
        self.assertEqual(len(commands), 1)
        self.assertEqual(commands[0][0], "write_file")
        self.assertEqual(commands[0][1], "app/src/main/java/com/example/MainActivity.kt")
        self.assertEqual(commands[0][3]["editor"], "androidstudio")
        self.assertTrue(commands[0][3]["open_in_editor"])
        self.assertTrue(commands[0][3]["overwrite"])
        self.assertIn("package com.example", commands[0][3]["content"])

    def test_parse_commands_does_not_extract_tags_inside_writefile_content(self) -> None:
        response = (
            "这里是文件。\n"
            "[WRITEFILE:Scripts/sample.py|editor=cursor]\n"
            "print('[OPEN:Notepad] should stay as plain text')\n"
            "[/WRITEFILE]"
        )
        clean_response, commands = parse_commands(response)

        self.assertEqual(clean_response, "这里是文件。")
        self.assertEqual(len(commands), 1)
        self.assertEqual(commands[0][0], "write_file")
        self.assertIn("[OPEN:Notepad]", commands[0][3]["content"])

    def test_auto_editor_candidates_follow_saved_preference(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            settings_path.write_text(
                json.dumps({"preferredCodeEditor": "VS Code"}),
                encoding="utf-8",
            )

            with patch("backend_server.APP_SETTINGS_PATH", settings_path):
                candidates = _build_editor_command_candidates("src/sample.py", "auto")

        self.assertGreaterEqual(len(candidates), 1)
        self.assertEqual(candidates[0][0], "code")

    def test_requested_editor_candidates_prefer_saved_explicit_matching_editor_path(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            cursor_path = str(Path(temp_dir) / "Cursor" / "Cursor.exe")
            settings_path.write_text(
                json.dumps({"preferredCodeEditor": cursor_path}),
                encoding="utf-8",
            )

            with patch("backend_server.APP_SETTINGS_PATH", settings_path):
                candidates = _build_editor_command_candidates("src/sample.py", "cursor")

        self.assertGreaterEqual(len(candidates), 1)
        self.assertEqual(candidates[0][0], cursor_path)

    def test_write_file_local_does_not_fallback_when_pinned_editor_is_missing(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            settings_path.write_text(
                json.dumps({"preferredCodeEditor": "cursor"}),
                encoding="utf-8",
            )
            target_path = Path(temp_dir) / "Generated" / "Sample.cs"

            with patch("backend_server.APP_SETTINGS_PATH", settings_path), \
                 patch("backend_server._resolve_safe_local_write_target_path", return_value=(str(target_path), "")), \
                 patch("backend_server.subprocess.Popen", side_effect=FileNotFoundError), \
                 patch("backend_server._open_file_with_default_editor") as fallback_open:
                success, output = asyncio.run(
                    _write_file_local(
                        {
                            "path": "Generated/Sample.cs",
                            "content": "class Sample {}\n",
                            "editor": "auto",
                            "open_in_editor": True,
                            "overwrite": True,
                        }
                    )
                )

            self.assertTrue(success)
            self.assertTrue(target_path.exists())
            self.assertIn("preferred editor 'cursor' was not available", output)
            fallback_open.assert_not_called()

    def test_write_file_local_reports_verified_readback_when_editor_open_is_disabled(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            target_path = Path(temp_dir) / "Generated" / "hello.py"

            with patch(
                "backend_server._resolve_safe_local_write_target_path",
                return_value=(str(target_path), ""),
            ):
                success, output = asyncio.run(
                    _write_file_local(
                        {
                            "path": "Generated/hello.py",
                            "content": "print('hello')\n",
                            "editor": "cursor",
                            "open_in_editor": False,
                            "overwrite": True,
                        }
                    )
                )

            self.assertTrue(success)
            self.assertTrue(target_path.exists())
            self.assertIn("verified readback", output.lower())

    def test_synthesize_write_file_command_from_response_uses_explicit_requested_file(self) -> None:
        command = _synthesize_write_file_command_from_response(
            "请在 Cursor 里帮我创建一个 hello.py 文件",
            "我已经准备好了代码。\n```python\nprint('hello')\n```",
        )

        self.assertIsNotNone(command)
        self.assertEqual(command[0], "write_file")
        self.assertEqual(command[1], "hello.py")
        self.assertEqual(command[3]["editor"], "cursor")
        self.assertIn("print('hello')", command[3]["content"])

    def test_synthesize_write_file_command_from_response_infers_default_file_when_path_missing(self) -> None:
        command = _synthesize_write_file_command_from_response(
            "请帮我做一个 Python 程序，直接给我可运行版本",
            "可以，代码如下：\n```python\nprint('hello world')\n```",
        )

        self.assertIsNotNone(command)
        self.assertEqual(command[0], "write_file")
        self.assertEqual(command[1], "main.py")
        self.assertIn("print('hello world')", command[3]["content"])

    def test_ensure_file_request_materialization_response_retries_when_missing_writefile(self) -> None:
        turn_context = {
            "mode": "coding",
            "extra_system_messages": [
                "In coding mode, if the user wants a real file, emit WRITEFILE."
            ],
        }

        async def fake_chat_with_ai(_user_message, **_kwargs):
            return (
                "已经补成真实文件了。\n"
                "[WRITEFILE:hello.py|editor=cursor|open=true|overwrite=true]\n"
                "print('hello from retry')\n"
                "[/WRITEFILE]",
                None,
                None,
                None,
            )

        with patch("backend_server.chat_with_ai", side_effect=fake_chat_with_ai):
            response_text, commands, _profile, _error_code, repaired = asyncio.run(
                _ensure_file_request_materialization_response(
                    "请在 Cursor 里帮我创建一个 hello.py 文件",
                    "我来帮你创建这个文件。",
                    "coding-main",
                    "thread-1",
                    "user-1",
                    turn_context,
                )
            )

        self.assertTrue(repaired)
        self.assertIn("真实文件", response_text)
        self.assertEqual(len(commands), 1)
        self.assertEqual(commands[0][0], "write_file")
        self.assertEqual(commands[0][3]["editor"], "cursor")

    def test_build_turn_context_appends_file_generation_policy_for_coding_file_requests(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            settings_path.write_text(
                json.dumps(
                    {
                        "fileGenerationPermissions": {
                            "enabled": True,
                            "allowOverwriteExistingFiles": False,
                            "allowMultiFileGeneration": False,
                        }
                    }
                ),
                encoding="utf-8",
            )

            with patch("backend_server.APP_SETTINGS_PATH", settings_path):
                context = build_turn_context("请在 Cursor 里创建一个 hello.py 文件", "coding")

        self.assertEqual(context["mode"], "coding")
        self.assertTrue(
            any("file generation policy" in message.lower() for message in context["extra_system_messages"])
        )

    def test_execute_parsed_commands_requires_confirmation_before_overwriting_existing_file_by_default(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            settings_path.write_text(
                json.dumps(
                    {
                        "fileGenerationPermissions": {
                            "enabled": True,
                            "allowOverwriteExistingFiles": False,
                            "allowMultiFileGeneration": False,
                        }
                    }
                ),
                encoding="utf-8",
            )
            target_path = Path(temp_dir) / "Scripts" / "hello.py"
            target_path.parent.mkdir(parents=True, exist_ok=True)
            target_path.write_text("print('old')\n", encoding="utf-8")
            handler_calls = []

            async def fake_handler(value: str, **_kwargs):
                handler_calls.append(value)
                return True, f"Saved file: {value}"

            commands = [
                (
                    "write_file",
                    str(target_path),
                    fake_handler,
                    {
                        "path": str(target_path),
                        "content": "print('new')\n",
                        "editor": "cursor",
                        "open_in_editor": True,
                        "overwrite": True,
                    },
                )
            ]

            with patch("backend_server.APP_SETTINGS_PATH", settings_path):
                result = asyncio.run(execute_parsed_commands(commands, mode="coding"))

        self.assertEqual(len(result), 1)
        self.assertTrue(result[0]["requires_confirmation"])
        self.assertFalse(result[0]["executed"])
        self.assertFalse(handler_calls)
        self.assertTrue(result[0]["request_id"])
        self.assertIn("overwrite", str(result[0]["output"]).lower())

    def test_execute_parsed_commands_requires_confirmation_for_multiple_generated_files_by_default(self) -> None:
        with tempfile.TemporaryDirectory() as temp_dir:
            settings_path = Path(temp_dir) / "settings.json"
            settings_path.write_text(
                json.dumps(
                    {
                        "fileGenerationPermissions": {
                            "enabled": True,
                            "allowOverwriteExistingFiles": False,
                            "allowMultiFileGeneration": False,
                        }
                    }
                ),
                encoding="utf-8",
            )
            handler_calls = []

            async def fake_handler(value: str, **_kwargs):
                handler_calls.append(value)
                return True, f"Saved file: {value}"

            first_path = Path(temp_dir) / "Generated" / "first.py"
            second_path = Path(temp_dir) / "Generated" / "second.py"
            commands = [
                (
                    "write_file",
                    str(first_path),
                    fake_handler,
                    {
                        "path": str(first_path),
                        "content": "print('first')\n",
                        "editor": "auto",
                        "open_in_editor": True,
                        "overwrite": True,
                    },
                ),
                (
                    "write_file",
                    str(second_path),
                    fake_handler,
                    {
                        "path": str(second_path),
                        "content": "print('second')\n",
                        "editor": "auto",
                        "open_in_editor": True,
                        "overwrite": True,
                    },
                ),
            ]

            with patch("backend_server.APP_SETTINGS_PATH", settings_path):
                result = asyncio.run(execute_parsed_commands(commands, mode="coding"))

        self.assertEqual(len(result), 2)
        self.assertTrue(all(item["requires_confirmation"] for item in result))
        self.assertTrue(all(not item["executed"] for item in result))
        self.assertEqual(handler_calls, [])

    def test_infer_chat_light_actions_extracts_open_and_search(self) -> None:
        actions = infer_chat_light_actions("帮我打开 VS Code 并搜索 error 日志")
        self.assertEqual(
            actions,
            [
                {"type": "open", "value": "VS Code"},
                {"type": "search", "value": "error 日志"},
            ],
        )

    def test_infer_chat_light_actions_extracts_url(self) -> None:
        actions = infer_chat_light_actions("打开这个链接 https://example.com/docs")
        self.assertEqual(actions, [{"type": "url", "value": "https://example.com/docs"}])


if __name__ == "__main__":
    unittest.main()
