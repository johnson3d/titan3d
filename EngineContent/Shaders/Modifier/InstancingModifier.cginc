
#include "../CBuffer/VarBase_Lightmap.cginc"

#if HW_VS_STRUCTUREBUFFER == 1
StructuredBuffer<FVSInstanceData> VSInstanceDataArray DX_AUTOBIND;//: register(t13);
FVSInstanceData GetInstanceData(VS_MODIFIER input)
{
	FVSInstanceData result = VSInstanceDataArray[input.vInstanceId];
	//result.InstanceId = input.vInstanceId;
	return result;
}
#define Def_GetInstanceData

// 每个 instance 的扩展数据(raw buffer): FVSInstanceData.ExtraData.x = 起始 uint 下标, .y = uint 个数
ByteAddressBuffer VSInstanceExtraData DX_AUTOBIND;

/// 越界 / 无扩展数据 一律返回 0: Load 越界在 DX12 也返回 0, 这里再兜一层
uint GetInstanceExtraUint(in FVSInstanceData inst, uint index)
{
	if (inst.ExtraData.y == 0 || index >= inst.ExtraData.y)
		return 0u;
	return VSInstanceExtraData.Load((inst.ExtraData.x + index) * 4u);
}
float2 GetInstanceExtraFloat2(in FVSInstanceData inst, uint index)
{
	return float2(asfloat(GetInstanceExtraUint(inst, index)),
		asfloat(GetInstanceExtraUint(inst, index + 1)));
}
float3 GetInstanceExtraFloat3(in FVSInstanceData inst, uint index)
{
	return float3(asfloat(GetInstanceExtraUint(inst, index)),
		asfloat(GetInstanceExtraUint(inst, index + 1)),
		asfloat(GetInstanceExtraUint(inst, index + 2)));
}
float4 GetInstanceExtraFloat4(in FVSInstanceData inst, uint index)
{
	return float4(asfloat(GetInstanceExtraUint(inst, index)),
		asfloat(GetInstanceExtraUint(inst, index + 1)),
		asfloat(GetInstanceExtraUint(inst, index + 2)),
		asfloat(GetInstanceExtraUint(inst, index + 3)));
}
#define Def_GetInstanceExtraUint
#endif

//#define VS_NO_WorldTransform
#define VPS_SpecialData_X_HitProxy

void DoInstancingModifierVS(inout PS_INPUT vsOut, inout VS_MODIFIER vert)
{
	FVSInstanceData instData = GetInstanceData(vert);

    float3 inst_pos = instData.Position.xyz;
    float4 inst_quat = instData.Quat;
    float3 inst_scale = instData.Scale.xyz;
	
	#if defined(INSTANCE_NONE_POS)
	inst_pos = float3(0,0,0);
	#endif
	
	#if defined(INSTANCE_NONE_QUAT)
	inst_quat = float4(0,0,0,1);
	#endif
	
	#if defined(INSTANCE_NONE_SCALE)
	inst_pos = float3(1,1,1);
	#endif
	
    float3 Pos = instData.Position.xyz + QuatRotateVector(vert.vPosition * instData.Scale.xyz, instData.Quat);

	vert.vPosition.xyz = Pos;
    vert.vNormal.xyz = QuatRotateVector(vert.vNormal.xyz, instData.Quat);

	vsOut.vPosition.xyz = Pos;
    vsOut.Set_vNormal(vert.vNormal);
    vsOut.Set_vSpecialDataX(instData.HitProxyId);

	if(instData.UserData.x>0)
    {
#if USE_PS_Color == 1
        float grayScale = (float) instData.UserData.x / 255.0f;
        grayScale = pow(grayScale, 3);
        vsOut.vColor.xyz = float3(grayScale, grayScale, grayScale);
#endif
    }

	// lightmap 图集 UV 映射: 每个实例按 (submesh, inst) 在 extra buffer 里存了 uvScale/uvBias,
	// 由 cbLightmap.LightmapExtraData.x 指向当前子网格的起始相对下标 (extra = [scaleU, scaleV, biasU, biasV])
	#if USE_VS_ExtraUV == 1 && USE_PS_ExtraUV == 1
	{
		uint extraBase = (uint)LightmapExtraData.x;
		if (instData.ExtraData.y >= extraBase + 4u)
		{
			float4 scaleBias = GetInstanceExtraFloat4(instData, extraBase);
			vsOut.vExtraUV.xy = vsOut.vExtraUV.xy * scaleBias.xy + scaleBias.zw;
		}
	}
	#endif

	//vsOut.vWorldPos = Pos;	
	
//#if HW_VS_STRUCTUREBUFFER
//	VSInstanceData InstData = VSInstanceDataArray[vert.vInstanceId];
//	vert.vPosition = mul(float4(vert.vPosition.xyz, 1), InstData.WorldMatrix).xyz;
//	vert.vNormal = normalize(mul(float4(vert.vNormal.xyz, 0), InstData.WorldMatrix).xyz);
//	vert.vTangent.xyz = normalize(mul(float4(vert.vTangent.xyz, 0), InstData.WorldMatrix).xyz);
//	vsOut.vWorldPos = vert.vPosition;
//
//	vsOut.SpecialData.x = vert.vInstanceId;
//#else
//	float3 Pos = vert.vInstPos.xyz + InstancingRotateVec(vert.vPosition * vert.vInstScale.xyz, vert.vInstQuat);
//	
//	vert.vPosition.xyz = Pos;
//	vert.vNormal.xyz = InstancingRotateVec(vert.vNormal.xyz, vert.vInstQuat);
//	
//	vsOut.SpecialData.x = vert.vInstScale.w;
//
//	for(int i=0;i<vert.vInstScale.w;i++)
//	{
//		uint lightIndex = vert.vF4_1[i];
//		vsOut.PointLightIndices[i] = (uint)lightIndex;
//	}
//#endif
}
