"""Semantic probe: validates that renderdoc.pyd and the renderdoc.dll living in the
same renderdoc_mcp/lib directory agree on the SWIG value-struct layout.

The runtime pairs a self-built pyd with bin/renderdoc.dll (upstream v1.47), so run
this against a real capture after either binary is refreshed:

    python dll_compat_probe.py <capture.rdc>

A mixed-version pair still returns Success from OpenCapture but yields garbage
structs (width=17039872, mips=1024, TextureType=32), so success codes are not a
valid signal - only the value semantics below are. On a healthy pair every texture
is within legal ranges and the cbuffer sizes/offsets look plausible.
"""

import sys

import renderdoc_mcp  # noqa: F401  (puts renderdoc_mcp/lib on sys.path + dll dirs)
import renderdoc

rd = renderdoc.OpenCaptureFile()
print("open:", rd.OpenFile(sys.argv[1], "", None))
result, ctrl = rd.OpenCapture(renderdoc.ReplayOptions(), None)
print("capture:", result)

ctrl.SetFrameEvent(1, False)

bad = []
textures = ctrl.GetTextures()
for t in textures:
    if not (1 <= t.width <= 65536) or not (1 <= t.height <= 65536) or not (1 <= t.mips <= 32):
        bad.append((t.resourceId, t.width, t.height, t.mips))
print("textures:", len(textures), "invalid:", len(bad), bad[:3])


def walk(items):
    for item in items:
        yield item
        yield from walk(item.children)


roots = ctrl.GetRootActions()
actions = list(walk(roots))
draws = [a for a in actions if a.flags & renderdoc.ActionFlags.Drawcall]
print("actions:", len(actions), "draws:", len(draws))

for a in draws[:4]:
    ctrl.SetFrameEvent(a.eventId, True)
    ps = ctrl.GetPipelineState()
    pso = ps.GetGraphicsPipelineObject()
    vs = ps.GetShader(renderdoc.ShaderStage.Vertex)
    blocks = ps.GetConstantBlocks(renderdoc.ShaderStage.Vertex)
    info = [a.eventId, int(a.numIndices), int(a.numInstances), len(blocks)]
    try:
        entry = ps.GetShaderReflection(renderdoc.ShaderStage.Vertex).entryPoint
        for i in range(min(2, len(blocks))):
            cb = ps.GetConstantBlock(renderdoc.ShaderStage.Vertex, i, 0)
            desc = cb.descriptor
            variables = ctrl.GetCBufferVariableContents(
                pso, vs, renderdoc.ShaderStage.Vertex, entry, i,
                desc.resource, desc.byteOffset, desc.byteSize)
            info.append((int(desc.byteOffset), int(desc.byteSize), len(variables)))
    except Exception as exc:  # noqa: BLE001 - report, do not abort the comparison
        info.append(('cb-error', repr(exc)))
    vb = ps.GetVBuffers()
    info.append(("vb", len(vb), int(vb[0].byteStride) if vb else -1))
    print("draw:", info)

ctrl.Shutdown()
rd.Shutdown()
