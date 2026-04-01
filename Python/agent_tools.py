"""
LangChain Agent 可调用的「桌面工具」集合。
================================================================================
角色：
  - ``build_desktop_tools`` 返回一组用 ``@tool`` 装饰的函数，供 ``agent_runtime.DesktopAgentRuntime``
    在创建 LangGraph / LangChain Agent 时注入。
  - 每个工具**返回值必须是字符串**：实践中统一为 JSON 字符串（见 ``_tool_payload``），
    这样 LLM 与前端都能解析 success / output / 扩展字段。

依赖：
  - 优先使用 ``langchain.tools.tool``；若未安装 langchain，则用本文件内的空操作 ``tool`` 装饰器，
    避免 import 整个后端时崩溃（此时 Agent 本身也不会可用）。

安全：
  - ``execute_command`` 在 ``allow_shell_commands=False`` 时**不执行**命令，而是调用
    ``agent_confirmations.create_pending_command_confirmation`` 登记待确认项，由用户在前端确认后再执行。
"""

import json  # 工具返回值统一序列化为 JSON 字符串
import os  # 路径展开、环境变量、存在性检查
import platform  # 系统信息工具里读取 OS 等
import subprocess  # 启动应用、执行 shell、xdg-open
import sys  # 判断 win 与其它平台
import webbrowser  # 用默认浏览器打开 URL
from pathlib import Path  # 跨平台路径与用户主目录
from typing import Any, Callable, Dict, List, Optional  # 类型标注

from agent_confirmations import create_pending_command_confirmation  # shell 需确认时登记待确认记录

# 尝试导入 LangChain 的 tool 装饰器；失败则用下方桩函数，避免无 langchain 时整个包 import 失败
try:
    from langchain.tools import tool  # 官方装饰器，注册工具元数据
except Exception:
    def tool(*args, **kwargs):
        if args and callable(args[0]) and len(args) == 1 and not kwargs:
            return args[0]  # @tool 直接装饰：返回原函数

        def decorator(func):
            return func  # 带参装饰：原样返回函数，不注册

        return decorator  # 返回内层装饰器


def _tool_payload(tool_name: str, success: bool, output: str, **extra: Any) -> str:
    """
    构造工具返回的标准 JSON 字符串。

    Args:
        tool_name: 逻辑工具名，与函数名对应（如 open_application）。
        success: 本工具调用是否视为成功。
        output: 面向模型/用户可读的主要文本（人类语言摘要或错误信息）。
        **extra: 附加键值，会合并进 JSON（例如 request_id、requires_confirmation）。

    Returns:
        UTF-8 JSON 字符串（ensure_ascii=False 以便中文直接可读）。
    """
    payload: Dict[str, Any] = {  # 基础三字段结构
        "tool": tool_name,  # 工具名
        "success": bool(success),  # 是否成功
        "output": str(output or "").strip(),  # 主输出文本
    }
    payload.update(extra)  # 合并调用方附加字段（如 request_id）
    return json.dumps(payload, ensure_ascii=False)  # 序列化为 JSON 字符串返回给 LLM


def _open_application_impl(app_name: str) -> str:
    """
    Windows 使用 ``cmd /c start`` 交给 shell 解析；其它平台直接 ``Popen`` 可执行名。
    注意：与具体 shell 注入无关，由操作系统解析 app_name。
    """
    if sys.platform.startswith("win"):  # Windows 分支
        subprocess.Popen(["cmd", "/c", "start", "", app_name], shell=False)  # start 后空串保留标题位
    else:  # 非 Windows
        subprocess.Popen([app_name], shell=False)  # 直接启动可执行或关联程序
    return f"Opened: {app_name}"  # 返回人类可读成功信息


def _open_url_impl(url: str) -> str:
    """无 scheme 时自动补 ``https://``，再用默认浏览器打开。"""
    normalized_url = str(url or "").strip()  # 规范化输入
    if not normalized_url.startswith(("http://", "https://")):  # 缺协议则补全
        normalized_url = "https://" + normalized_url  # 默认走 HTTPS

    if not webbrowser.open(normalized_url):  # 系统拒绝打开时 open 返回 False
        raise RuntimeError(f"Browser refused to open: {normalized_url}")  # 明确失败原因

    return f"Opened: {normalized_url}"  # 成功文案


def _open_folder_impl(path: str) -> str:
    """路径经 expanduser/expandvars/abs 规范化；不存在则抛 FileNotFoundError。"""
    normalized_path = os.path.abspath(os.path.expandvars(os.path.expanduser(str(path or "").strip())))  # 解析 ~ 与环境变量并绝对化
    if not os.path.exists(normalized_path):  # 路径必须存在
        raise FileNotFoundError(f"Folder not found: {normalized_path}")  # 不存在则异常

    if sys.platform.startswith("win"):  # Windows 用资源管理器
        os.startfile(normalized_path)  # type: ignore[attr-defined]  # 系统 API 打开目录
    else:  # 类 Unix
        subprocess.Popen(["xdg-open", normalized_path], shell=False)  # 桌面默认文件管理器

    return f"Opened: {normalized_path}"  # 成功文案


def _search_files_impl(query: str, search_path: str = "") -> Dict[str, Any]:
    """
    在本地递归 Walk 目录，按**文件名子串**（大小写不敏感）匹配。

    - ``search_path`` 为空时从用户主目录开始，避免误扫全盘根目录。
    - 跳过 node_modules / .git 等大目录以控制耗时。
    - 最多返回 20 条路径，防止上下文爆炸。
    """
    search_root = str(search_path or "").strip()  # 用户指定根目录，可能为空
    if not search_root:  # 未指定则从用户主目录开始
        search_root = str(Path.home())  # 当前用户 home

    root_path = Path(search_root)  # 转为 Path 对象
    if not root_path.exists():  # 根必须存在
        raise FileNotFoundError(f"Search path not found: {search_root}")  # 否则报错

    matches: List[str] = []  # 累积匹配到的完整文件路径
    lowered_query = str(query or "").strip().lower()  # 查询串转小写做子串匹配
    if not lowered_query:  # 空查询直接返回空结果
        return {"count": 0, "results": [], "search_path": str(root_path)}  # 结构化空结果

    for current_root, directory_names, file_names in os.walk(root_path):  # 递归遍历目录树
        directory_names[:] = [name for name in directory_names if name not in {"node_modules", ".git", "__pycache__", "Library", "Temp"}]  # 原地过滤子目录，跳过常见大包

        for file_name in file_names:  # 当前目录下每个文件
            if lowered_query in file_name.lower():  # 文件名包含查询子串
                matches.append(str(Path(current_root) / file_name))  # 记录绝对路径字符串
                if len(matches) >= 20:  # 达到上限提前返回
                    return {"count": len(matches), "results": matches, "search_path": str(root_path)}  # 截断结果

    return {"count": len(matches), "results": matches, "search_path": str(root_path)}  # 遍历结束返回全部（≤20）


def _execute_command_impl(command: str) -> str:
    """
    同步 subprocess：``shell=True`` 与用户在终端输入等价；仅应在配置显式允许时由上层调用。
    失败时抛出 RuntimeError，由上层或 ``build_desktop_tools.execute_command`` 转为 JSON 失败载荷。
    """
    process = subprocess.run(  # 同步执行 shell 命令
        command,  # 完整命令字符串
        shell=True,  # 交给系统 shell 解析
        capture_output=True,  # 捕获 stdout/stderr
        text=True,  # 以 str 而非 bytes 返回
        encoding="utf-8",  # 文本编码
        errors="replace",  # 非法字节替换为占位符
    )

    output = (process.stdout or "").strip()  # 标准输出去空白
    error_output = (process.stderr or "").strip()  # 标准错误去空白
    if process.returncode == 0:  # 退出码 0 视为成功
        return output or "Command completed."  # 无输出也给一句完成提示

    raise RuntimeError(error_output or output or f"Command failed with exit code {process.returncode}")  # 失败抛异常带原因


def _dispatch_remote_tool(
    tool_name: str,
    action_type: str,
    value: str,
    dispatcher: Callable[..., Dict[str, Any]],
    **payload: Any,
) -> str:
    try:
        result = dispatcher(action_type=action_type, value=value, payload=payload or None) or {}
        if not isinstance(result, dict):
            return _tool_payload(tool_name, False, "Remote dispatcher returned an invalid payload.", value=value)

        extra = {key: item for key, item in result.items() if key not in {"success", "output"}}
        return _tool_payload(
            tool_name,
            bool(result.get("success", False)),
            str(result.get("output", "") or "").strip() or f"Queued: {value}",
            value=value,
            **extra,
        )
    except Exception as exception:
        return _tool_payload(tool_name, False, str(exception), value=value)


def build_desktop_tools(
    allow_shell_commands: bool = False,
    remote_dispatcher: Optional[Callable[..., Dict[str, Any]]] = None,
):
    """
    构建并返回 LangChain Tool 对象列表。

    Args:
        allow_shell_commands: True 时 ``execute_command`` 直接 ``_execute_command_impl``；
            False 时走待确认队列，返回 blocked/requires_confirmation 等字段。

    Returns:
        与 LangChain ``create_agent(..., tools=...)`` 兼容的可调用对象列表。
    """
    @tool
    def get_system_info() -> str:
        """Read basic system information for the current machine."""
        info = {  # 组装系统信息字典
            "os": platform.system(),  # 系统名如 Windows
            "os_version": platform.version(),  # 版本字符串
            "machine": platform.machine(),  # 机器架构
            "processor": platform.processor(),  # CPU 描述
            "python_version": platform.python_version(),  # 当前 Python 版本
            "user": os.getenv("USERNAME", os.getenv("USER", "Unknown")),  # Windows 用 USERNAME，否则 USER
            "hostname": platform.node(),  # 主机名
            "cwd": os.getcwd(),  # 当前工作目录
        }
        return _tool_payload("get_system_info", True, json.dumps(info, ensure_ascii=False), value="system")  # 包成工具 JSON

    @tool
    def open_application(app_name: str) -> str:
        """Open an installed application, file, or registered protocol on the local machine."""
        if remote_dispatcher is not None:
            return _dispatch_remote_tool("open_application", "open_application", app_name, remote_dispatcher)
        try:  # 捕获打开失败
            return _tool_payload("open_application", True, _open_application_impl(app_name), value=app_name)  # 成功载荷
        except Exception as exception:  # 任意异常
            return _tool_payload("open_application", False, str(exception), value=app_name)  # 失败载荷带错误信息

    @tool
    def open_url(url: str) -> str:
        """Open a URL in the default browser."""
        if remote_dispatcher is not None:
            return _dispatch_remote_tool("open_url", "open_url", url, remote_dispatcher)
        try:
            return _tool_payload("open_url", True, _open_url_impl(url), value=url)
        except Exception as exception:
            return _tool_payload("open_url", False, str(exception), value=url)

    @tool
    def open_folder(path: str) -> str:
        """Open a folder in the local file explorer."""
        if remote_dispatcher is not None:
            return _dispatch_remote_tool("open_folder", "open_folder", path, remote_dispatcher)
        try:
            return _tool_payload("open_folder", True, _open_folder_impl(path), value=path)
        except Exception as exception:
            return _tool_payload("open_folder", False, str(exception), value=path)

    @tool
    def search_files(query: str, search_path: str = "") -> str:
        """Search for files by fuzzy name match. Provide search_path only when the user asks for a specific folder."""
        if remote_dispatcher is not None:
            return _dispatch_remote_tool(
                "search_files",
                "search_files",
                query,
                remote_dispatcher,
                search_path=search_path,
            )
        try:
            result = _search_files_impl(query, search_path)  # 执行搜索
            lines = result["results"]  # 路径列表
            preview = "\n".join(lines[:8]) if lines else "No matching files."  # 最多 8 行预览给模型
            return _tool_payload(
                "search_files",
                True,
                preview,
                value=query,
                count=result["count"],
                search_path=result["search_path"],
            )
        except Exception as exception:
            return _tool_payload("search_files", False, str(exception), value=query, search_path=search_path)

    @tool
    def execute_command(command: str) -> str:
        """Execute a shell command. Use only when safer tools are insufficient and never for destructive actions."""
        if remote_dispatcher is not None:
            return _dispatch_remote_tool("execute_command", "command", command, remote_dispatcher)
        if not allow_shell_commands:  # 配置禁止直接执行 shell
            confirmation = create_pending_command_confirmation(command)  # 登记待用户确认
            return _tool_payload(
                "execute_command",
                False,
                "Shell command execution requires explicit user confirmation before it can run.",
                value=command,
                blocked=True,
                requires_confirmation=True,
                request_id=confirmation.request_id,
                expires_at_unix=confirmation.expires_at_unix,
            )

        try:
            return _tool_payload("execute_command", True, _execute_command_impl(command), value=command)
        except Exception as exception:
            return _tool_payload("execute_command", False, str(exception), value=command)

    return [
        get_system_info,  # 工具引用列表第一项
        open_application,
        open_url,
        open_folder,
        search_files,
        execute_command,
    ]
