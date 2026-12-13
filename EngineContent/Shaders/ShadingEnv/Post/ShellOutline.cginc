#ifndef _SHELL_OUTLINE_H_
#define _SHELL_OUTLINE_H_

// Inverted-hull (shell) outline for EShadingMode_Toon geometry.
//
// Why a shell on top of the existing screen-space pass (Outline.cginc):
//   - The screen-space pass detects edges by depth/normal gradients, so its width is limited
//     by the discontinuity it can find. A Toon character loses its contour when it is far away,
//     when the silhouette is soft, or when two Toon surfaces have the same depth.
//   - A shell is a real geometric extrusion, so it produces a contour of constant *pixel*
//     width at any view distance and does not depend on tessellation.
// They are complementary: keep both, the shell for the outer contour, the screen-space pass
// for interior creases (cloth folds, mouth line) that a shell cannot produce.
//
// Rendering contract (enforced by TtShellOutlineNode.GetOrCreateShellPipeline):
//   - Rasterizer: ECullMode.CMD_FRONT -> only the back faces of the extruded hull survive, which
//     is exactly the ring lying outside the real silhouette.
//   - Depth: test ON, write OFF (DSWM_ZERO). Inside the silhouette the hull sits behind the real
//     surface and is rejected by the depth test; writing depth is useless there and would corrupt
//     the depth buffer that later passes (fog / volumetric / HZB) still read.
//   - Color: SrcAlpha/InvSrcAlpha so the antialiased hull edge fades instead of stair-stepping.
//
// This pass writes the *lit* HDR color buffer (it runs after DeferredDirLighting), therefore the
// outline is a flat color and is never modulated by lighting. Do not move it into the G-Buffer:
// a shell pixel has no meaningful normal/roughness, so shading it would only darken the line.

// Prelude mirrors MobileOpaque.cginc / ForwordOpaque.cginc: the "Material" include must come
// before "MdfQueue" because the generated MdfQueue code refers to the material-side types.
#include "../../Inc/VertexLayout.cginc"
#include "../../Inc/LightCommon.cginc"
#include "../../Inc/Math.cginc"
#include "../../Inc/ShadowCommon.cginc"
#include "../../Inc/FogCommon.cginc"
#include "../../Inc/MixUtility.cginc"
#include "../../Inc/SysFunction.cginc"

#include "Material"
#include "MdfQueue"

#include "../../Inc/SysFunctionDefImpl.cginc"

struct FShellOutlineParams
{
    float4 Color;   // rgb = outline color, a = opacity multiplier
    float  Width;   // outline width in pixels
    float  _Pad0;
    float2 _Pad1;
};

cbuffer cbShellOutline DX_AUTOBIND
{
    FShellOutlineParams ShellParams;
};

// Same vertex pipeline as DeferredOpaque.cginc (VS_INPUT -> VS_MODIFIER -> MdfQueue modifiers
// -> WorldMatrix) so that skinning / morph / any other mesh modifier deforms the hull exactly
// like it deforms the visible surface. Extrusion happens after the modifiers, in view space.
PS_INPUT VS_Main(VS_INPUT input1)
{
    VS_MODIFIER input = VS_INPUT_TO_VS_MODIFIER(input1);
    PS_INPUT output = (PS_INPUT)0;
    Default_VSInput2PSInput(output, input);

    // Identical modifier chain to DeferredOpaque.cginc, so the hull is deformed by skinning /
    // morph / material vertex offset exactly like the visible surface. If these steps diverge the
    // outline detaches from the mesh.
    MTL_OUTPUT mtl = (MTL_OUTPUT)0;
    {
#ifdef DO_VS_MATERIAL
        DO_VS_MATERIAL(output, mtl);
#endif

#ifdef MDFQUEUE_FUNCTION
        MdfQueueDoModifiers(output, input);
#endif
    }
    output.vPosition.xyz += mtl.mVertexOffset;

    float4 worldPos = mul(float4(output.vPosition.xyz, 1.0f), WorldMatrix);
    float3 worldNormal = normalize(mul(float4(output.Get_vNormal(), 0.0f), WorldMatrix).xyz);

    // ViewPrjMtx == CameraViewMatrix * PrjMtx (row-vector convention, see ICamera.cpp), so going
    // world -> view -> clip here produces the same clip position the base pass would have produced
    // before the extrusion.
    float4 viewPos = mul(worldPos, CameraViewMatrix);
    float3 viewNormal = normalize(mul(float4(worldNormal, 0.0f), CameraViewMatrix).xyz);

    // Constant pixel width: one pixel spans 2*|z| / (viewportHeight * PrjMtx[1][1]) units in
    // view space (PrjMtx[1][1] is the 1/tan(fov/2) y-scale of the projection). Using |z| instead
    // of -z keeps this valid for both reverse-Z and normal-Z projections.
    float projYScale = max(abs(PrjMtx[1][1]), 1e-6f);
    float pixelToView = (2.0f * abs(viewPos.z)) / (ViewportSizeAndRcp.y * projYScale);
    viewPos.xyz += viewNormal * (ShellParams.Width * pixelToView);

    output.vPosition = mul(viewPos, PrjMtx);
    return output;
}

struct PS_OUTPUT
{
    float4 RT0 : SV_Target0;
};

PS_OUTPUT PS_Main(PS_INPUT input)
{
    PS_OUTPUT output = (PS_OUTPUT)0;
    output.RT0.rgb = ShellParams.Color.rgb;
    output.RT0.a = ShellParams.Color.a;
    return output;
}

#endif//_SHELL_OUTLINE_H_
