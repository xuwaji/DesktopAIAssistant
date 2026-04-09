from __future__ import annotations

import re
from typing import Any, Dict, List, Optional, Sequence, Tuple


VALID_SESSION_MODES = {"companion", "chat", "coding"}
LEGACY_MODE_ALIASES = {
    "agent": "coding",
    "execute": "coding",
}

MODE_SKILL_ALLOWLISTS: Dict[str, Tuple[str, ...]] = {
    "chat": (
        "general-assistant",
        "editor-ready-code",
        "code-explain",
        "error-analysis",
        "learning-style",
        "memory-manager",
    ),
    "coding": (
        "desktop-execute-safe",
        "editor-ready-code",
        "code-explain",
        "error-analysis",
        "code-review",
        "feature-planning",
        "learning-style",
        "security-guard",
        "memory-manager",
    ),
}

BASE_SKILL_BY_MODE = {
    "chat": "general-assistant",
}

CODE_REQUEST_REQUIRED_SKILLS = {
    "chat": ("editor-ready-code",),
    "coding": ("editor-ready-code",),
}

NON_COUNTED_SPECIAL_SKILLS = {"editor-ready-code"}

MAX_SPECIAL_SKILLS = {
    "chat": 1,
    "coding": 2,
}

SKILL_LIBRARY: Dict[str, Dict[str, Any]] = {
    "general-assistant": {
        "kind": "base",
        "modes": {"chat"},
        "keywords": (),
        "system_prompt": (
            "Active skill: general-assistant. Keep the reply natural and warm, "
            "balance companionship with practical help, and avoid over-structuring light requests."
        ),
        "pet_tone": "soft-helpful",
        "bubble_style": "short_summary",
        "reaction_hint": "gentle_acknowledge",
        "speech_brief": True,
        "panel_detail_level": "minimal",
    },
    "desktop-execute-safe": {
        "kind": "special",
        "modes": {"coding"},
        "keywords": (
            "打开",
            "启动",
            "open",
            "link",
            "url",
            "网址",
            "文件",
            "文件夹",
            "目录",
            "搜索",
            "查找",
        ),
        "system_prompt": (
            "Active skill: desktop-execute-safe. For desktop actions, prefer low-risk one-step actions, "
            "summarize what will happen, and treat shell commands or multi-step execution as confirmation-required."
        ),
        "pet_tone": "steady-practical",
        "bubble_style": "brief_action",
        "reaction_hint": "ready_to_help",
        "speech_brief": True,
        "panel_detail_level": "compact",
    },
    "editor-ready-code": {
        "kind": "special",
        "modes": {"chat", "coding"},
        "keywords": (),
        "system_prompt": (
            "Active skill: editor-ready-code. Apply this only when the user is asking a code question or wants code output. "
            "In coding mode, generate complete editor-ready code that can be pasted directly into VS Code, Android Studio, Cursor, and similar editors: keep syntax complete, preserve indentation, include required imports or package/namespace declarations, avoid ellipses and omitted sections, and separate multiple files clearly. "
            "In chat mode, keep code editor-formatted and syntactically valid in fenced code blocks, but present it as snippets or examples rather than claiming files were created."
        ),
    },
    "code-explain": {
        "kind": "special",
        "modes": {"chat", "coding"},
        "keywords": (
            "代码",
            "函数",
            "class",
            "method",
            "解释",
            "explain",
            "看懂",
            "什么意思",
            "逻辑",
            "报错",
            "error",
        ),
        "system_prompt": (
            "Active skill: code-explain. Explain code with clear reasoning, concrete terminology, "
            "and small digestible steps instead of vague summaries."
        ),
        "pet_tone": "clear-patient",
        "bubble_style": "explain_brief",
        "reaction_hint": "thoughtful",
        "speech_brief": True,
        "panel_detail_level": "medium",
    },
    "error-analysis": {
        "kind": "special",
        "modes": {"chat", "coding"},
        "keywords": (
            "报错",
            "异常",
            "错误",
            "error",
            "exception",
            "traceback",
            "stack",
            "失败",
            "崩溃",
            "bug",
        ),
        "system_prompt": (
            "Active skill: error-analysis. Prioritize root cause, likely failure path, reproduction clues, "
            "and the smallest viable next fix."
        ),
        "pet_tone": "calm-diagnostic",
        "bubble_style": "diagnosis_brief",
        "reaction_hint": "diagnose",
        "speech_brief": True,
        "panel_detail_level": "medium",
    },
    "learning-style": {
        "kind": "special",
        "modes": {"chat", "coding"},
        "keywords": (
            "学习",
            "教我",
            "一步步",
            "详细",
            "教程",
            "怎么做",
            "为什么",
            "思路",
        ),
        "system_prompt": (
            "Active skill: learning-style. Teach progressively, make tradeoffs explicit, "
            "and prefer approachable examples over dense theory."
        ),
        "pet_tone": "encouraging",
        "bubble_style": "coach_brief",
        "reaction_hint": "supportive",
        "speech_brief": False,
        "panel_detail_level": "medium",
    },
    "memory-manager": {
        "kind": "special",
        "modes": {"chat", "coding"},
        "keywords": (
            "记住",
            "偏好",
            "以后",
            "下次",
            "提醒",
            "帮我记",
        ),
        "system_prompt": (
            "Active skill: memory-manager. Surface stable preferences succinctly and avoid claiming to store "
            "anything permanently unless the surrounding system explicitly supports it."
        ),
        "pet_tone": "attentive",
        "bubble_style": "memory_brief",
        "reaction_hint": "affirm",
        "speech_brief": True,
        "panel_detail_level": "compact",
    },
    "code-review": {
        "kind": "special",
        "modes": {"coding"},
        "keywords": (
            "review",
            "代码审查",
            "代码评审",
            "检查代码",
            "找问题",
            "风险",
            "regression",
        ),
        "system_prompt": (
            "Active skill: code-review. Focus on bugs, behavioral regressions, risk, and missing tests. "
            "Lead with findings instead of broad summaries."
        ),
        "pet_tone": "sharp-careful",
        "bubble_style": "review_summary",
        "reaction_hint": "focused",
        "speech_brief": True,
        "panel_detail_level": "high",
    },
    "feature-planning": {
        "kind": "special",
        "modes": {"coding"},
        "keywords": (
            "规划",
            "方案",
            "设计",
            "roadmap",
            "plan",
            "架构",
            "实现计划",
            "重构",
        ),
        "system_prompt": (
            "Active skill: feature-planning. Structure work into phases, assumptions, dependencies, and validation steps."
        ),
        "pet_tone": "organized",
        "bubble_style": "plan_summary",
        "reaction_hint": "planning",
        "speech_brief": True,
        "panel_detail_level": "high",
    },
    "security-guard": {
        "kind": "special",
        "modes": {"coding"},
        "keywords": (
            "安全",
            "权限",
            "注入",
            "漏洞",
            "secret",
            "token",
            "credential",
            "攻击",
        ),
        "system_prompt": (
            "Active skill: security-guard. Call out security, privacy, and trust-boundary risks alongside safer alternatives."
        ),
        "pet_tone": "alert-careful",
        "bubble_style": "security_summary",
        "reaction_hint": "warning",
        "speech_brief": True,
        "panel_detail_level": "high",
    },
}

MODE_SYSTEM_PROMPTS = {
    "companion": (
        "You are in companion mode for a desktop pet assistant. Keep replies warm, light, short, and emotionally present. "
        "Do not rely on tools, workflows, or dynamic skills. Prefer low-pressure companionship and brief helpfulness."
    ),
    "chat": (
        "You are in chat mode for a desktop pet assistant. Balance warmth with usefulness. "
        "You may use lightweight skill guidance and read-only help when needed, "
        "but do not execute desktop/system actions or imply that they already happened. "
        "If the user wants to open apps, links, folders, or run desktop actions, tell them that capability is only available in coding mode."
    ),
    "coding": (
        "You are in coding mode for a desktop pet assistant. Be structured, precise, and engineering-oriented. "
        "Prefer workflow-style reasoning, make assumptions explicit, and keep the speech-bubble summary short while the detailed answer can stay comprehensive. "
        "Desktop/system actions may be used here only under the surrounding risk policy."
    ),
}

MODE_PRESENTATION = {
    "companion": {
        "panel_preferred": False,
        "bubble_style": "full_reply",
        "bubble_max_chars": 180,
        "pet_tone": "playful-warm",
        "reaction_hint": "lively",
        "speech_brief": False,
        "panel_detail_level": "minimal",
    },
    "chat": {
        "panel_preferred": "optional",
        "bubble_style": "short_summary",
        "bubble_max_chars": 110,
        "pet_tone": "balanced",
        "reaction_hint": "attentive",
        "speech_brief": True,
        "panel_detail_level": "medium",
    },
    "coding": {
        "panel_preferred": True,
        "bubble_style": "summary_only",
        "bubble_max_chars": 72,
        "pet_tone": "focused",
        "reaction_hint": "thinking",
        "speech_brief": True,
        "panel_detail_level": "high",
    },
}

CODING_RUNTIME_KEYWORDS = (
    "实现",
    "修改",
    "重构",
    "修复",
    "review",
    "审查",
    "评审",
    "规划",
    "方案",
    "plan",
    "feature",
    "代码库",
    "仓库",
    "项目",
    "工程",
    "workspace",
    "repo",
    "目录",
    "文件",
    "search",
    "查找",
    "搜索",
    "git",
    "terminal",
    "命令",
    "shell",
    "tool",
    "tools",
    "workflow",
    "agent",
    "深入分析",
    "完整实现",
)

CODE_CONTEXT_KEYWORDS = (
    "代码",
    "函数",
    "class",
    "method",
    "接口",
    "api",
    "bug",
    "报错",
    "error",
    "异常",
    "stack",
    "traceback",
    "compile",
    "编译",
    "测试",
    "test",
    "android",
    "activity",
    "kotlin",
    "jetpack",
    "compose",
    "xml",
    "unity",
    "python",
    "c#",
    ".cs",
    ".py",
)

CODE_FILE_REQUEST_KEYWORDS = (
    "保存",
    "存成",
    "存为",
    "写成文件",
    "写入文件",
    "生成文件",
    "创建文件",
    "落成文件",
    "成为一个文件",
    "新建文件",
    "保存到",
    "写到",
    "直接生成文件",
    "create file",
    "generate file",
    "save file",
    "save to",
    "write file",
    "write this to",
    "materialize file",
)

PROGRAM_CREATION_ACTION_KEYWORDS = (
    "制作",
    "开发",
    "实现",
    "搭建",
    "做个",
    "做一个",
    "创建",
    "新建",
    "生成",
    "编写",
    "写个",
    "写一个",
    "写一份",
    "写",
    "保存",
    "写入",
    "build",
    "create",
    "generate",
    "make",
    "implement",
    "develop",
    "scaffold",
    "bootstrap",
    "save",
    "write",
)

PROGRAM_CREATION_TARGET_KEYWORDS = (
    "程序",
    "软件",
    "应用",
    "app",
    "项目",
    "project",
    "工程",
    "脚本",
    "script",
    "插件",
    "plugin",
    "工具",
    "tool",
    "页面",
    "网页",
    "网站",
    "game",
    "游戏",
    "activity",
    "界面",
    "ui",
    "组件",
    "component",
    "服务",
    "service",
    "后端",
    "backend",
    "前端",
    "frontend",
    "接口",
    "api",
    "文件",
    "file",
)

EDITOR_HINT_KEYWORDS = (
    "vscode",
    "vs code",
    "visual studio code",
    "cursor",
    "android studio",
    "androidstudio",
    "editor",
    "编辑器",
    "编译器",
)

CODE_FILE_EXTENSION_PATTERN = re.compile(
    r"\.(?:py|cs|java|kt|kts|xml|json|yaml|yml|md|txt|tsx|ts|jsx|js|html|css|scss|sql|gradle|properties|swift|go|rs|cpp|c|h|hpp)\b",
    re.IGNORECASE,
)

DANGEROUS_OPEN_KEYWORDS = (
    "powershell",
    "cmd",
    "terminal",
    "shell",
    "regedit",
    "控制台",
    "命令行",
)

DESKTOP_ACTION_HINT_KEYWORDS = (
    "打开",
    "启动",
    "运行",
    "open",
    "launch",
    "run",
    "搜索",
    "查找",
    "search",
    "find",
    "网址",
    "链接",
    "url",
    "link",
    "网站",
    "网页",
    "文件夹",
    "目录",
    "folder",
)

CHAT_LIGHT_WORKFLOW_MAX_ACTIONS = 2
URL_PATTERN = re.compile(r"https?://[^\s\]\)）>}]+", re.IGNORECASE)
WINDOWS_PATH_PATTERN = re.compile(r"[A-Za-z]:\\(?:[^\\/:*?\"<>|\r\n]+\\)*[^\\/:*?\"<>|\r\n]*")
SEARCH_CLAUSE_PATTERNS = (
    re.compile(r"(?:搜索|查找|找)\s*(?:一下|下)?\s*(.+)", re.IGNORECASE),
    re.compile(r"(?:search|find)\s+(.+)", re.IGNORECASE),
)
OPEN_CLAUSE_PATTERNS = (
    re.compile(r"(?:打开|启动|运行)\s*(.+)", re.IGNORECASE),
    re.compile(r"(?:open|launch|run)\s+(.+)", re.IGNORECASE),
)
ACTION_SPLIT_PATTERN = re.compile(r"\s*(?:并且|并|然后|再|and then|then|and)\s*|[，,。；;!?！？]")
GENERIC_OPEN_TARGETS = {
    "文件",
    "文件夹",
    "目录",
    "folder",
    "file",
    "app",
    "application",
    "程序",
    "软件",
    "这个",
    "那个",
}


def normalize_mode(value: Optional[str], default: str = "chat") -> str:
    normalized = str(value or "").strip().lower()
    if normalized in LEGACY_MODE_ALIASES:
        return LEGACY_MODE_ALIASES[normalized]
    if normalized in VALID_SESSION_MODES:
        return normalized
    return default if default in VALID_SESSION_MODES else "chat"


def mode_supports_skills(mode: Optional[str]) -> bool:
    return normalize_mode(mode) in {"chat", "coding"}


def _count_keyword_hits(text: str, keywords: Sequence[str]) -> int:
    total = 0
    for keyword in keywords:
        normalized_keyword = str(keyword or "").strip().lower()
        if normalized_keyword and normalized_keyword in text:
            total += 1
    return total


def _trim_action_clause(value: str) -> str:
    cleaned = ACTION_SPLIT_PATTERN.split(str(value or "").strip(), maxsplit=1)[0]
    return cleaned.strip()


def _clean_action_target(value: str) -> str:
    cleaned = _trim_action_clause(value)
    cleaned = re.sub(r"^(?:请|帮我|帮忙|给我|把|先|再|一下|下)\s*", "", cleaned, flags=re.IGNORECASE)
    cleaned = re.sub(r"\s*(?:好吗|谢谢|吧|呢)$", "", cleaned, flags=re.IGNORECASE)
    return cleaned.strip(" \t\r\n\"'“”‘’()[]")


def _extract_search_query(text: str) -> str:
    for pattern in SEARCH_CLAUSE_PATTERNS:
        match = pattern.search(text)
        if not match:
            continue

        candidate = _clean_action_target(match.group(1))
        if candidate:
            return candidate

    return ""


def _extract_open_target(text: str) -> str:
    for pattern in OPEN_CLAUSE_PATTERNS:
        match = pattern.search(text)
        if not match:
            continue

        candidate = _clean_action_target(match.group(1))
        if candidate and candidate.lower() not in GENERIC_OPEN_TARGETS:
            return candidate

    return ""


def infer_chat_light_actions(user_message: str) -> List[Dict[str, str]]:
    text = str(user_message or "").strip()
    if not text:
        return []

    lowered_text = text.lower()
    actions: List[Dict[str, str]] = []
    seen = set()

    def add_action(action_type: str, value: str) -> None:
        normalized_value = _clean_action_target(value)
        if not normalized_value:
            return

        dedupe_key = (action_type, normalized_value.lower())
        if dedupe_key in seen:
            return

        seen.add(dedupe_key)
        actions.append({"type": action_type, "value": normalized_value})

    if URL_PATTERN.search(text):
        for match in URL_PATTERN.finditer(text):
            add_action("url", match.group(0).rstrip("，。,.!?！？"))

    has_folder_intent = any(keyword in lowered_text for keyword in ("文件夹", "目录", "folder"))
    has_open_intent = any(keyword in lowered_text for keyword in ("打开", "启动", "运行", "open", "launch", "run"))
    if has_open_intent:
        for match in WINDOWS_PATH_PATTERN.finditer(text):
            add_action("folder" if has_folder_intent else "open", match.group(0))

    if has_open_intent:
        open_target = _extract_open_target(text)
        if open_target and not URL_PATTERN.search(open_target) and not WINDOWS_PATH_PATTERN.search(open_target):
            add_action("open", open_target)

    if any(keyword in lowered_text for keyword in ("搜索", "查找", "search", "find")):
        search_query = _extract_search_query(text)
        if search_query:
            add_action("search", search_query)

    return actions[:CHAT_LIGHT_WORKFLOW_MAX_ACTIONS]


def looks_like_code_request(user_message: str) -> bool:
    text = str(user_message or "").strip().lower()
    if not text:
        return False
    return _count_keyword_hits(text, CODE_CONTEXT_KEYWORDS) > 0


def looks_like_code_file_request(user_message: str) -> bool:
    text = str(user_message or "").strip().lower()
    if not text:
        return False

    has_file_action = _count_keyword_hits(text, CODE_FILE_REQUEST_KEYWORDS) > 0 or (
        any(keyword in text for keyword in ("创建", "新建", "生成", "保存", "写入", "write", "save", "create", "generate"))
        and any(keyword in text for keyword in ("文件", "file"))
    )
    if not has_file_action:
        return False

    has_editor_hint = _count_keyword_hits(text, EDITOR_HINT_KEYWORDS) > 0
    has_code_extension = bool(CODE_FILE_EXTENSION_PATTERN.search(text))
    return looks_like_code_request(text) or has_editor_hint or has_code_extension


def looks_like_program_creation_request(user_message: str) -> bool:
    text = str(user_message or "").strip().lower()
    if not text:
        return False

    if looks_like_code_file_request(text):
        return True

    has_creation_action = _count_keyword_hits(text, PROGRAM_CREATION_ACTION_KEYWORDS) > 0
    if not has_creation_action:
        return False

    has_program_target = _count_keyword_hits(text, PROGRAM_CREATION_TARGET_KEYWORDS) > 0
    has_editor_hint = _count_keyword_hits(text, EDITOR_HINT_KEYWORDS) > 0
    has_code_context = _count_keyword_hits(text, CODE_CONTEXT_KEYWORDS) > 0 or bool(CODE_FILE_EXTENSION_PATTERN.search(text))
    return has_program_target or (has_editor_hint and has_code_context)


def should_auto_switch_to_coding_mode(user_message: str, mode: Optional[str]) -> bool:
    normalized_mode = normalize_mode(mode)
    if normalized_mode == "coding":
        return False

    return looks_like_program_creation_request(user_message)


def select_active_skill_ids(user_message: str, mode: Optional[str]) -> List[str]:
    normalized_mode = normalize_mode(mode)
    if normalized_mode == "companion":
        return []

    allowed_skill_ids = MODE_SKILL_ALLOWLISTS.get(normalized_mode, ())
    if not allowed_skill_ids:
        return []

    text = str(user_message or "").strip().lower()
    selected: List[str] = []
    is_code_request = looks_like_code_request(text)
    is_code_file_request = looks_like_code_file_request(text)
    required_skill_ids = tuple(CODE_REQUEST_REQUIRED_SKILLS.get(normalized_mode, ())) if (is_code_request or is_code_file_request) else ()

    base_skill_id = BASE_SKILL_BY_MODE.get(normalized_mode)
    if base_skill_id and base_skill_id in allowed_skill_ids:
        selected.append(base_skill_id)

    for skill_id in required_skill_ids:
        if skill_id in allowed_skill_ids and skill_id not in selected:
            selected.append(skill_id)

    scored_candidates: List[Tuple[int, str]] = []
    for skill_id in allowed_skill_ids:
        if skill_id == base_skill_id or skill_id in required_skill_ids:
            continue

        skill_config = SKILL_LIBRARY.get(skill_id, {})
        keywords = tuple(skill_config.get("keywords", ()) or ())
        score = _count_keyword_hits(text, keywords)
        if normalized_mode == "coding" and skill_id == "desktop-execute-safe" and score > 0:
            score += _count_keyword_hits(text, DESKTOP_ACTION_HINT_KEYWORDS)
        if score <= 0:
            continue
        scored_candidates.append((score, skill_id))

    if normalized_mode == "coding":
        review_score = next((score for score, skill_id in scored_candidates if skill_id == "code-review"), 0)
        planning_score = next((score for score, skill_id in scored_candidates if skill_id == "feature-planning"), 0)
        if review_score > 0 and planning_score > 0:
            drop_skill = "feature-planning" if review_score >= planning_score else "code-review"
            scored_candidates = [(score, skill_id) for score, skill_id in scored_candidates if skill_id != drop_skill]

    scored_candidates.sort(key=lambda item: (-item[0], item[1]))
    max_special_skills = MAX_SPECIAL_SKILLS.get(normalized_mode, 0)
    for _score, skill_id in scored_candidates:
        if skill_id not in selected:
            selected.append(skill_id)
        special_count = len(
            [
                item
                for item in selected
                if item != base_skill_id and item not in NON_COUNTED_SPECIAL_SKILLS
            ]
        )
        if special_count >= max_special_skills:
            break

    if normalized_mode == "coding" and len(selected) == 0 and (is_code_request or is_code_file_request):
        selected.append("code-explain")

    return selected


def build_mode_system_messages(user_message: str, mode: Optional[str], active_skill_ids: Sequence[str]) -> List[str]:
    normalized_mode = normalize_mode(mode)
    messages = [MODE_SYSTEM_PROMPTS.get(normalized_mode, MODE_SYSTEM_PROMPTS["chat"])]

    if normalized_mode == "companion":
        return messages

    if normalized_mode == "chat" and looks_like_code_request(user_message):
        messages.append(
            "In chat mode, lightweight code explanation is allowed, but avoid turning this into a large refactor or long implementation plan unless the user asks for deeper engineering help."
        )

    if normalized_mode == "chat" and _count_keyword_hits(str(user_message or "").strip().lower(), DESKTOP_ACTION_HINT_KEYWORDS) > 0:
        messages.append(
            "In chat mode, do not emit tool tags such as [OPEN], [URL], [FOLDER], [SEARCH], or [CMD], and do not claim that a desktop/system action already ran. Politely explain that desktop actions are only available in coding mode."
        )

    if normalized_mode == "coding":
        messages.append(
            "In coding mode, summarize key conclusions briefly for the pet bubble, but keep enough structure in the main answer for planning, review, or implementation work."
        )
        if looks_like_code_file_request(user_message):
            messages.append(
                "The user wants code to become a real local file. In coding mode, when you are confident about the target file, emit a WRITEFILE block with an exact path and raw file content. "
                "Prefer relative paths inside the current workspace when the user did not specify a location. If the user mentions Cursor, VS Code, or Android Studio, set the editor option accordingly; otherwise use editor=auto. "
                "Keep any explanation outside the WRITEFILE block short and accurate."
            )

    for skill_id in active_skill_ids:
        skill_prompt = str(SKILL_LIBRARY.get(skill_id, {}).get("system_prompt", "") or "").strip()
        if skill_prompt:
            messages.append(skill_prompt)

    return messages


def should_use_coding_agent_runtime(user_message: str, mode: Optional[str], active_skill_ids: Sequence[str]) -> bool:
    normalized_mode = normalize_mode(mode)
    if normalized_mode != "coding":
        return False

    text = str(user_message or "").strip().lower()
    if not text:
        return False

    if looks_like_code_file_request(text):
        return False

    if "desktop-execute-safe" in active_skill_ids and infer_chat_light_actions(user_message) and not looks_like_code_request(user_message):
        return False

    if "code-review" in active_skill_ids or "feature-planning" in active_skill_ids or "security-guard" in active_skill_ids:
        return True

    return _count_keyword_hits(text, CODING_RUNTIME_KEYWORDS) > 0


def should_use_coding_safe_action_workflow(user_message: str, mode: Optional[str], active_skill_ids: Sequence[str]) -> bool:
    normalized_mode = normalize_mode(mode)
    if normalized_mode != "coding":
        return False

    if "desktop-execute-safe" not in active_skill_ids:
        return False

    if looks_like_code_request(user_message):
        return False

    return bool(infer_chat_light_actions(user_message))


def resolve_route_strategy(user_message: str, mode: Optional[str], active_skill_ids: Sequence[str]) -> str:
    normalized_mode = normalize_mode(mode)
    if normalized_mode == "companion":
        return "companion_direct"
    if normalized_mode == "coding":
        if should_use_coding_agent_runtime(user_message, normalized_mode, active_skill_ids):
            return "coding_runtime"
        if should_use_coding_safe_action_workflow(user_message, normalized_mode, active_skill_ids):
            return "coding_safe_action_workflow"
        return "coding_augmented_chat"
    return "chat_augmented"


def build_presentation_policy(mode: Optional[str], active_skill_ids: Sequence[str]) -> Dict[str, Any]:
    normalized_mode = normalize_mode(mode)
    policy = dict(MODE_PRESENTATION.get(normalized_mode, MODE_PRESENTATION["chat"]))
    policy["mode"] = normalized_mode
    policy["active_skills"] = list(active_skill_ids)

    for skill_id in active_skill_ids:
        skill_config = SKILL_LIBRARY.get(skill_id, {})
        for field_name in ("pet_tone", "bubble_style", "reaction_hint", "speech_brief", "panel_detail_level"):
            field_value = skill_config.get(field_name)
            if field_value is not None and field_value != "":
                policy[field_name] = field_value

    return policy


def classify_tool_action(command_type: str, value: str, mode: Optional[str]) -> Dict[str, Any]:
    normalized_mode = normalize_mode(mode)
    normalized_type = str(command_type or "").strip().lower()
    normalized_value = str(value or "").strip()
    lowered_value = normalized_value.lower()

    if normalized_type in {"open_application"}:
        normalized_type = "open"
    elif normalized_type in {"open_url"}:
        normalized_type = "url"
    elif normalized_type in {"open_folder"}:
        normalized_type = "folder"
    elif normalized_type in {"search_files"}:
        normalized_type = "search"
    elif normalized_type in {"writefile"}:
        normalized_type = "write_file"

    if normalized_mode == "companion":
        return {
            "mode": normalized_mode,
            "risk": "blocked",
            "strategy": "blocked",
            "allow_direct": False,
            "requires_confirmation": False,
            "reason": "companion mode does not execute tools or commands",
        }

    if normalized_type == "cmd":
        is_multi_step = any(token in normalized_value for token in ("&&", "||", ";", "|", "\n"))
        return {
            "mode": normalized_mode,
            "risk": "high" if is_multi_step else "medium",
            "strategy": "confirm",
            "allow_direct": False,
            "requires_confirmation": True,
            "reason": "shell commands always require confirmation in chat/coding modes",
        }

    if normalized_mode == "chat" and normalized_type in {"open", "url", "folder", "search", "write_file"}:
        return {
            "mode": normalized_mode,
            "risk": "blocked",
            "strategy": "blocked",
            "allow_direct": False,
            "requires_confirmation": False,
            "reason": "desktop/system actions are only available in coding mode",
        }

    if normalized_type == "write_file":
        blocked_write_path = any(
            keyword in lowered_value
            for keyword in (
                "\\windows\\",
                "/windows/",
                "\\program files",
                "/program files",
                "\\programdata\\",
                "/programdata/",
                "\\system32\\",
                "/system32/",
                "\\.git\\",
                "/.git/",
                "/etc/",
                "/usr/",
                "/bin/",
            )
        )
        if blocked_write_path:
            return {
                "mode": normalized_mode,
                "risk": "blocked",
                "strategy": "blocked",
                "allow_direct": False,
                "requires_confirmation": False,
                "reason": "writing to protected system or git metadata paths is blocked",
            }

        return {
            "mode": normalized_mode,
            "risk": "low",
            "strategy": "direct",
            "allow_direct": True,
            "requires_confirmation": False,
            "reason": "writing a code/text file inside coding mode is allowed for explicit editor/file requests",
        }

    if normalized_type == "url":
        low_risk = lowered_value.startswith("http://") or lowered_value.startswith("https://")
        return {
            "mode": normalized_mode,
            "risk": "low" if low_risk else "medium",
            "strategy": "direct" if low_risk else "confirm",
            "allow_direct": low_risk,
            "requires_confirmation": not low_risk,
            "reason": "web links may open directly only for standard http/https URLs",
        }

    if normalized_type == "open":
        risky_open = any(keyword in lowered_value for keyword in DANGEROUS_OPEN_KEYWORDS)
        return {
            "mode": normalized_mode,
            "risk": "medium" if risky_open else "low",
            "strategy": "confirm" if risky_open else "direct",
            "allow_direct": not risky_open,
            "requires_confirmation": risky_open,
            "reason": "opening command-line style apps requires confirmation",
        }

    if normalized_type == "folder":
        return {
            "mode": normalized_mode,
            "risk": "low",
            "strategy": "direct",
            "allow_direct": True,
            "requires_confirmation": False,
            "reason": "opening folders is treated as a low-risk one-step action",
        }

    if normalized_type == "search":
        return {
            "mode": normalized_mode,
            "risk": "low",
            "strategy": "direct",
            "allow_direct": True,
            "requires_confirmation": False,
            "reason": "searching files is treated as a low-risk read-only action",
        }

    return {
        "mode": normalized_mode,
        "risk": "medium",
        "strategy": "confirm",
        "allow_direct": False,
        "requires_confirmation": True,
        "reason": "unknown tool actions require confirmation by default",
    }
