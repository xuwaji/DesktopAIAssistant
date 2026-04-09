import unittest

from mode_skills import (
    classify_tool_action,
    infer_chat_light_actions,
    normalize_mode,
    resolve_route_strategy,
    select_active_skill_ids,
)


class ModeSkillsTests(unittest.TestCase):
    def test_normalize_mode_maps_legacy_values(self) -> None:
        self.assertEqual(normalize_mode("agent"), "coding")
        self.assertEqual(normalize_mode("execute"), "coding")
        self.assertEqual(normalize_mode("coding"), "coding")
        self.assertEqual(normalize_mode("unknown"), "chat")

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

    def test_route_strategy_keeps_chat_requests_out_of_light_action_workflow(self) -> None:
        skills = select_active_skill_ids("帮我打开QQ音乐", "chat")
        strategy = resolve_route_strategy("帮我打开QQ音乐", "chat", skills)
        self.assertEqual(strategy, "chat_augmented")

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
