# Smoke test: start the sandboxed renderdoc_mcp over stdio and list its tools.
import asyncio
import pathlib
import sys

import renderdoc_mcp  # noqa: F401  (adds the bundled lib directory to sys.path)
import renderdoc
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

expected = pathlib.Path(renderdoc_mcp.__file__).parent / "lib" / "renderdoc.pyd"
actual = pathlib.Path(renderdoc.__file__).resolve()
print("python        :", sys.version.split()[0], sys.executable)
print("renderdoc.pyd :", actual)
print("version       :", renderdoc.GetVersionString())
if actual != expected.resolve():
    raise SystemExit("module did not load from the bundled lib directory")


async def main():
    params = StdioServerParameters(command=sys.executable, args=["-I", "-m", "renderdoc_mcp"])
    async with stdio_client(params) as (reader, writer):
        async with ClientSession(reader, writer) as session:
            await session.initialize()
            result = await session.list_tools()
            names = [t.name for t in result.tools]
            print("tools         :", len(names))
            print("              :", ", ".join(sorted(names)))


asyncio.run(asyncio.wait_for(main(), timeout=90))
