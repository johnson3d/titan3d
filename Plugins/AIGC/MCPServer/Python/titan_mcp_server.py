"""
TitanEngine MCP stdio bridge.

Bridges the MCP (Model Context Protocol) stdio transport used by IDE agents to the
engine-embedded tool server (TtEngineMCPServer, TCP 127.0.0.1:18118, line-JSON protocol).

Engine-side tools live in two registries:
  * TCP tools registered directly on TtEngineMCPServer (open_scene / goto_level / pie / ...);
  * plugin tools registered by the MCPServer plugin ([TtMCPTool]), listed by `plugin_tools`
    (text) or `plugin_tool_schemas` (JSON with parameters) and invoked through `plugin_tool`.

`tools/list` queries both registries live so the IDE sees every tool with its schema; when
the engine is unreachable it falls back to a small static catalog so the client still
connects. `tools/call` routes plugin tools through `plugin_tool` automatically.

No third-party dependencies: implements the minimal MCP handshake and
tools/list / tools/call over stdio, forwarding calls to the engine.

Usage: python titan_mcp_server.py [--port 18118]
"""
import argparse
import json
import socket
import sys

SERVER_VERSION = "1.1.0"
DEFAULT_PORT = 18118


def engine_call(port, tool, args):
    req = json.dumps({"tool": tool, "args": args or {}})
    with socket.create_connection(("127.0.0.1", port), timeout=180) as sock:
        sock.sendall(req.encode("utf-8") + b"\n")
        buf = b""
        while b"\n" not in buf:
            chunk = sock.recv(65536)
            if not chunk:
                break
            buf += chunk
    if not buf:
        raise RuntimeError("engine closed connection without response")
    return json.loads(buf.decode("utf-8").splitlines()[0])


def _object_schema(properties=None, required=None):
    schema = {
        "type": "object",
        "properties": properties or {},
        "additionalProperties": True,
    }
    if required:
        schema["required"] = required
    return schema


# Engine TCP tools only return names through list_tools, so the commonly used ones carry
# their argument schema here. Names not listed still appear with a permissive object schema.
TCP_TOOL_SCHEMAS = {
    "list_tools": {
        "description": "List all tools registered in the engine MCP server (comma separated names)",
        "inputSchema": _object_schema(),
    },
    "plugin_tools": {
        "description": "List plugin-side MCP tools (name: description lines) that plugin_tool can forward",
        "inputSchema": _object_schema(),
    },
    "plugin_tool_schemas": {
        "description": "Return plugin-side MCP tools as JSON with name/description/parameters",
        "inputSchema": _object_schema(),
    },
    "plugin_tool": {
        "description": "Forward a call to a plugin-side MCP tool (prefer calling the plugin tool by its own name)",
        "inputSchema": _object_schema(
            {
                "name": {"type": "string", "description": "plugin tool name, e.g. capture_screenshot"},
                "args": {"type": "object", "description": "arguments object for that tool"},
            },
            ["name"],
        ),
    },
    "ping": {
        "description": "Check the engine tool server is alive",
        "inputSchema": _object_schema(),
    },
    "get_logs": {
        "description": "Get recent editor logs",
        "inputSchema": _object_schema(
            {
                "count": {"type": "integer", "description": "max lines (1-2000)"},
                "filter": {"type": "string", "description": "substring filter"},
            }
        ),
    },
    "open_scene": {
        "description": "Open a scene asset in the editor (e.g. 'tutorials/terrain/terrain_scene.scene')",
        "inputSchema": _object_schema(
            {"name": {"type": "string", "description": "scene asset rname"}},
            ["name"],
        ),
    },
    "goto_level": {
        "description": "Goto a terrain level via the level grid editor",
        "inputSchema": _object_schema(
            {
                "levelX": {"type": "integer"},
                "levelZ": {"type": "integer"},
                "scene": {"type": "string", "description": "optional scene name"},
            },
            ["levelX", "levelZ"],
        ),
    },
    "get_level_states": {
        "description": "Get terrain level data states of the open scene",
        "inputSchema": _object_schema({"scene": {"type": "string", "description": "optional"}}),
    },
    "pie": {
        "description": "Control Play-In-Editor: action=start|stop|status, macross (e.g. 'survivor/survivorgame.macross:Game', default Config.PlayGameName), optional ds (bool)",
        "inputSchema": _object_schema(
            {
                "action": {"type": "string", "description": "start | stop | status (default start)"},
                "macross": {"type": "string", "description": "macross asset to run"},
                "ds": {"type": "boolean", "description": "start dedicated server"},
            }
        ),
    },
    "set_terrain_batch": {
        "description": "Toggle TtGpuCullingNode.EnableTerrainBatch in the scene editor render policy",
        "inputSchema": _object_schema(
            {
                "enabled": {"type": "boolean"},
                "scene": {"type": "string", "description": "optional"},
            },
            ["enabled"],
        ),
    },
    "level_height_stats": {
        "description": "Read per-level CPU authoring heightmap (SourceHeightMap) min/max/mean stats",
        "inputSchema": _object_schema(
            {
                "levelX": {"type": "integer"},
                "levelZ": {"type": "integer"},
                "scene": {"type": "string", "description": "optional"},
            }
        ),
    },
    "render_perf_report": {
        "description": "One-shot snapshot of GPU pass timings (EMA) and measured FPS",
        "inputSchema": _object_schema(
            {
                "top": {"type": "integer", "description": "max passes returned (default 40)"},
                "waitSeconds": {"type": "number", "description": "stabilize wait before reading (default 2)"},
                "scene": {"type": "string", "description": "optional"},
            }
        ),
    },
    "policy_node_prop": {
        "description": "Read/write a RenderPolicy graph node property (node '*': list nodes, '@policy': policy props)",
        "inputSchema": _object_schema(
            {
                "node": {"type": "string", "description": "node type short-name substring or '@policy'"},
                "prop": {"type": "string", "description": "property name"},
                "value": {"type": "string", "description": "optional; omit to read"},
                "scene": {"type": "string", "description": "optional"},
            },
            ["node", "prop"],
        ),
    },
}

# Shown when the engine is not reachable so the client still has a usable catalog.
FALLBACK_TOOL_NAMES = list(TCP_TOOL_SCHEMAS.keys())


def _split_names(content):
    return [n.strip() for n in (content or "").split(",") if n.strip()]


def _parse_plugin_tools_text(content):
    tools = []
    for raw in (content or "").splitlines():
        line = raw.rstrip()
        if not line.strip():
            continue
        name, sep, desc = line.partition(": ")
        is_name = bool(sep) and bool(name) and not any(c.isspace() for c in name)
        if is_name:
            tools.append({"name": name, "description": desc})
        elif tools:
            tools[-1]["description"] += "\n" + line.strip()
    return tools


_CS_TYPE_SCHEMA = {
    "String": {"type": "string"},
    "Int32": {"type": "integer"},
    "Int64": {"type": "integer"},
    "UInt32": {"type": "integer"},
    "Single": {"type": "number"},
    "Double": {"type": "number"},
    "Boolean": {"type": "boolean"},
}


def _plugin_input_schema(tool_def):
    properties = {}
    required = []
    for param in tool_def.get("parameters") or []:
        name = param.get("name")
        if not name:
            continue
        prop = dict(_CS_TYPE_SCHEMA.get(param.get("type"), {"type": "string"}))
        if param.get("description"):
            prop["description"] = param["description"]
        properties[name] = prop
        if param.get("required"):
            required.append(name)
    return _object_schema(properties, required)


def _describe_plugin_tool(tool_def):
    desc = tool_def.get("description") or ""
    ret = tool_def.get("returnDescription") or ""
    if ret:
        desc = (desc + "\n" if desc else "") + "Returns: " + ret
    return desc


def fallback_tools():
    tools = []
    for name in FALLBACK_TOOL_NAMES:
        meta = TCP_TOOL_SCHEMAS[name]
        tools.append({
            "name": name,
            "description": meta["description"],
            "inputSchema": meta["inputSchema"],
        })
    return tools


def discover_tools(port):
    """Query the engine for its full tool catalog.

    Returns (tools, tcp_names, plugin_names). On engine failure returns the fallback catalog
    with empty name sets.
    """
    try:
        ret = engine_call(port, "list_tools", {})
    except Exception:
        return fallback_tools(), set(), set()
    if not ret.get("success"):
        return fallback_tools(), set(), set()
    tcp_names = _split_names(ret.get("content", ""))
    if not tcp_names:
        return fallback_tools(), set(), set()

    plugin_defs = []
    try:
        ret = engine_call(port, "plugin_tool_schemas", {})
        if ret.get("success"):
            payload = json.loads(ret.get("content") or "{}")
            plugin_defs = payload.get("tools") or []
    except Exception:
        plugin_defs = []
    if not plugin_defs:
        # Older builds do not ship plugin_tool_schemas yet; fall back to the text listing.
        try:
            ret = engine_call(port, "plugin_tools", {})
            if ret.get("success"):
                plugin_defs = _parse_plugin_tools_text(ret.get("content", ""))
        except Exception:
            plugin_defs = []

    tools = []
    seen = set()
    tcp_set = set(tcp_names)
    for name in tcp_names:
        if name in seen:
            continue
        meta = TCP_TOOL_SCHEMAS.get(name)
        tools.append({
            "name": name,
            "description": meta["description"] if meta else f"Engine TCP tool '{name}'",
            "inputSchema": meta["inputSchema"] if meta else _object_schema(),
        })
        seen.add(name)

    plugin_set = set()
    for tool_def in plugin_defs:
        name = tool_def.get("name")
        if not name or name in seen:
            continue
        tools.append({
            "name": name,
            "description": _describe_plugin_tool(tool_def),
            "inputSchema": _plugin_input_schema(tool_def),
        })
        plugin_set.add(name)
        seen.add(name)

    return tools, tcp_set, plugin_set


def call_tool(port, tool, tool_args, tcp_names, plugin_names):
    """Invoke a tool on the engine, wrapping plugin tools through plugin_tool."""
    if tool in plugin_names and tool not in tcp_names:
        return engine_call(port, "plugin_tool", {"name": tool, "args": tool_args or {}})
    ret = engine_call(port, tool, tool_args)
    if not ret.get("success"):
        error = ret.get("error") or ""
        # Registry may have changed since the last tools/list; retry as a plugin tool.
        if "not found" in error:
            wrapped = engine_call(port, "plugin_tool", {"name": tool, "args": tool_args or {}})
            if wrapped.get("success") or "not found" not in (wrapped.get("error") or ""):
                return wrapped
    return ret


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=DEFAULT_PORT)
    args = parser.parse_args()
    port = args.port
    # Latest discovery snapshot; refreshed on every tools/list.
    tcp_names = set()
    plugin_names = set()

    for raw in sys.stdin:
        raw = raw.strip()
        if not raw:
            continue
        try:
            msg = json.loads(raw)
        except json.JSONDecodeError:
            continue

        method = msg.get("method")
        msg_id = msg.get("id")
        is_request = msg_id is not None

        def send(result=None, error=None):
            if not is_request:
                return
            resp = {"jsonrpc": "2.0", "id": msg_id}
            if error is not None:
                resp["error"] = error
            else:
                resp["result"] = result
            sys.stdout.write(json.dumps(resp) + "\n")
            sys.stdout.flush()

        if method == "initialize":
            send({
                "protocolVersion": msg.get("params", {}).get("protocolVersion", "2024-11-05"),
                "capabilities": {"tools": {}},
                "serverInfo": {"name": "titan-engine-mcp", "version": SERVER_VERSION},
            })
        elif method == "notifications/initialized":
            pass
        elif method == "tools/list":
            tools, tcp_names, plugin_names = discover_tools(port)
            send({"tools": tools})
        elif method == "tools/call":
            params = msg.get("params", {})
            tool = params.get("name")
            tool_args = params.get("arguments") or {}
            try:
                ret = call_tool(port, tool, tool_args, tcp_names, plugin_names)
                if ret.get("success"):
                    text = ret.get("content", "")
                    send({
                        "content": [{"type": "text", "text": str(text)}],
                        "isError": False,
                    })
                else:
                    send({
                        "content": [{"type": "text", "text": ret.get("error", "unknown error")}],
                        "isError": True,
                    })
            except Exception as exc:
                send({
                    "content": [{"type": "text", "text": f"engine call failed: {exc}"}],
                    "isError": True,
                })
        elif is_request:
            send(error={"code": -32601, "message": f"method not found: {method}"})


if __name__ == "__main__":
    main()
