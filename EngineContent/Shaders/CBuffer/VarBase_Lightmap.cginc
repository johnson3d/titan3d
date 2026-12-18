#ifndef __VARBASE_LIGHTMAP_SHADERINC__
#define __VARBASE_LIGHTMAP_SHADERINC__
#include "../Inc/GlobalDefine.cginc"
#include "../Inc/SystemEnumDefine.cginc"

// 场景烘焙 lightmap 图集的每 drawcall 参数 (由渲染提交阶段自动绑定):
//   LightmapUVScaleBias: xy = uvScale, zw = uvBias (atlasUV = extraUV.xy * xy + zw)
//   LightmapExtraData:   x = 当前子网格的 per-instance extra 起始相对 uint 下标 (实例化路径使用)
cbuffer cbLightmap DX_BIND_B(6)
{
	float4 LightmapUVScaleBias;
	float4 LightmapExtraData;
};

#endif
