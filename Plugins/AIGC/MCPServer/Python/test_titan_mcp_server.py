import json
import os
import socket
import sys
import threading
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import titan_mcp_server as bridge


class FakeEngine:
    """Minimal line-JSON engine stub used to exercise the bridge without the editor."""

    def __init__(self, handlers):
        self.handlers = handlers
        self.requests = []
        self.sock = socket.socket()
        self.sock.bind(("127.0.0.1", 0))
        self.sock.listen(5)
        self.port = self.sock.getsockname()[1]
        self.thread = threading.Thread(target=self._serve, daemon=True)
        self.thread.start()

    def _serve(self):
        while True:
            try:
                conn, _ = self.sock.accept()
            except OSError:
                return
            with conn:
                data = b""
                while b"\n" not in data:
                    chunk = conn.recv(65536)
                    if not chunk:
                        break
                    data += chunk
                if not data:
                    continue
                req = json.loads(data.decode("utf-8").splitlines()[0])
                self.requests.append(req)
                tool = req.get("tool")
                handler = self.handlers.get(tool)
                if handler is None:
                    resp = {"success": False, "error": f"tool '{tool}' not found"}
                else:
                    resp = handler(req.get("args") or {})
                conn.sendall((json.dumps(resp) + "\n").encode("utf-8"))

    def close(self):
        self.sock.close()


PLUGIN_SCHEMAS = {
    "count": 2,
    "tools": [
        {
            "name": "terrain_get_info",
            "description": "Read terrain node info",
            "returnDescription": "json",
            "parameters": [
                {"name": "scene", "type": "String", "description": "scene name", "required": False},
            ],
        },
        {
            "name": "set_node_properties",
            "description": "Set node properties",
            "returnDescription": "json",
            "parameters": [
                {"name": "nodeName", "type": "String", "description": "node to edit", "required": True},
                {"name": "properties", "type": "String", "description": "json patch", "required": True},
            ],
        },
    ],
}


def make_engine(with_schemas=True):
    handlers = {
        "list_tools": lambda args: {"success": True, "content": "ping,get_logs,plugin_tool,plugin_tools,plugin_tool_schemas,open_scene"},
        "plugin_tool": lambda args: {"success": True, "content": f"plugin:{args.get('name')}:" + json.dumps(args.get("args") or {}, sort_keys=True)},
        "open_scene": lambda args: {"success": True, "content": f"opened:{args.get('name')}"},
    }
    if with_schemas:
        handlers["plugin_tool_schemas"] = lambda args: {"success": True, "content": json.dumps(PLUGIN_SCHEMAS)}
    else:
        handlers["plugin_tools"] = lambda args: {"success": True, "content": "terrain_get_info: Read terrain node info\nset_node_properties: Set node properties\n"}
    return FakeEngine(handlers)


class BridgeDiscoveryTests(unittest.TestCase):
    def test_discover_merges_tcp_and_plugin_tools(self):
        engine = make_engine()
        try:
            tools, tcp_names, plugin_names = bridge.discover_tools(engine.port)
        finally:
            engine.close()
        names = [t["name"] for t in tools]
        self.assertIn("open_scene", names)
        self.assertIn("terrain_get_info", names)
        self.assertIn("set_node_properties", names)
        self.assertIn("open_scene", tcp_names)
        self.assertEqual(plugin_names, {"terrain_get_info", "set_node_properties"})
        open_scene = next(t for t in tools if t["name"] == "open_scene")
        self.assertEqual(open_scene["inputSchema"]["required"], ["name"])

    def test_plugin_schema_maps_parameters(self):
        engine = make_engine()
        try:
            tools, _, _ = bridge.discover_tools(engine.port)
        finally:
            engine.close()
        tool = next(t for t in tools if t["name"] == "set_node_properties")
        props = tool["inputSchema"]["properties"]
        self.assertEqual(props["nodeName"]["type"], "string")
        self.assertEqual(props["nodeName"]["description"], "node to edit")
        self.assertEqual(tool["inputSchema"]["required"], ["nodeName", "properties"])
        self.assertIn("Returns: json", tool["description"])

    def test_parse_text_fallback_when_schemas_missing(self):
        engine = make_engine(with_schemas=False)
        try:
            tools, _, plugin_names = bridge.discover_tools(engine.port)
        finally:
            engine.close()
        tool = next(t for t in tools if t["name"] == "terrain_get_info")
        self.assertEqual(tool["description"], "Read terrain node info")
        self.assertEqual(tool["inputSchema"]["type"], "object")
        self.assertIn("terrain_get_info", plugin_names)

    def test_fallback_catalog_when_engine_unreachable(self):
        sock = socket.socket()
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
        sock.close()
        tools, tcp_names, plugin_names = bridge.discover_tools(port)
        names = [t["name"] for t in tools]
        self.assertIn("open_scene", names)
        self.assertIn("pie", names)
        self.assertEqual(tcp_names, set())
        self.assertEqual(plugin_names, set())


class BridgeCallTests(unittest.TestCase):
    def test_plugin_tool_routed_through_plugin_tool(self):
        engine = make_engine()
        try:
            _, tcp_names, plugin_names = bridge.discover_tools(engine.port)
            ret = bridge.call_tool(engine.port, "set_node_properties", {"nodeName": "a", "properties": "{}"}, tcp_names, plugin_names)
            last = engine.requests[-1]
        finally:
            engine.close()
        self.assertTrue(ret["success"])
        self.assertEqual(last["tool"], "plugin_tool")
        self.assertEqual(last["args"]["name"], "set_node_properties")
        self.assertEqual(last["args"]["args"], {"nodeName": "a", "properties": "{}"})

    def test_tcp_tool_called_directly(self):
        engine = make_engine()
        try:
            _, tcp_names, plugin_names = bridge.discover_tools(engine.port)
            ret = bridge.call_tool(engine.port, "open_scene", {"name": "x.scene"}, tcp_names, plugin_names)
            last = engine.requests[-1]
        finally:
            engine.close()
        self.assertTrue(ret["success"])
        self.assertEqual(last["tool"], "open_scene")

    def test_unknown_tcp_tool_retries_as_plugin_tool(self):
        engine = make_engine()
        try:
            ret = bridge.call_tool(engine.port, "terrain_get_info", {}, set(), set())
            last = engine.requests[-1]
        finally:
            engine.close()
        self.assertTrue(ret["success"])
        self.assertEqual(last["tool"], "plugin_tool")
        self.assertEqual(last["args"]["name"], "terrain_get_info")


if __name__ == "__main__":
    unittest.main()
