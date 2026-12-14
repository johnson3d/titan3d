

float3 MTL_OUTPUT::GetWorldNormal(PS_INPUT input)
{
#if MTL_NORMAL_MODE==MTL_NORMALNONE
    return float3(0, 0, 0);
#elif MTL_NORMAL_MODE==MTL_NORMALMAP
	half3 worldNorm = normalize(mNormal);
	#if USE_PS_Normal == 1 && USE_PS_Tangent == 1
		CalcNormalMap((float3)mNormal, (float4) input.vTangent, (float3) input.vNormal, worldNorm);
	#endif
    return worldNorm;
#elif MTL_NORMAL_MODE==MTL_NORMALMAP_RGB
	half3 worldNorm = normalize(mNormal);
#if USE_PS_Normal == 1 && USE_PS_Tangent == 1
		CalcNormalMapRGB((float3)mNormal, (float4) input.vTangent, (float3) input.vNormal, worldNorm);
#endif
    return worldNorm;
#elif MTL_NORMAL_MODE==MTL_NORMAL	
	return (float3) normalize(mNormal);
#else
	return (float3) normalize(mNormal);
#endif
}

float3 MTL_OUTPUT::GetWorldTangent(PS_INPUT input)
{
    half3 worldTan = normalize(mTangent);
#if USE_PS_Normal == 1 && USE_PS_Tangent == 1 && MTL_FLOWMAP_TANGENT == 1
    CalcTangentMap((float3)mTangent, (float4) input.vTangent, (float3) input.vNormal, worldTan);
#endif
    return worldTan;
}

#if !defined(Def_GetTerrainDiffuse)
float3 GetTerrainDiffuse(float2 uv, PS_INPUT input)
{
	return float3(1,1,1);
}
#endif

#if !defined(Def_GetTerrainNormal)
float3 GetTerrainNormal(float2 uv, PS_INPUT input)
{
	return float3(1, 1, 1);
}
#endif

#if !defined(Def_GetInstanceData)
FVSInstanceData GetInstanceData(VS_MODIFIER input)
{
    FVSInstanceData result = (FVSInstanceData) 0;
#if USE_VS_InstPos == 1
	result.Position = input.vInstPos;
#endif
#if USE_VS_InstQuat == 1
	result.Quat = input.vInstQuat;
#endif
#if USE_VS_InstScale == 1
	result.Scale = input.vInstScale.xyz;
	result.HitProxyId = (uint)input.vInstScale.w;
#endif
	//result.InstanceId = input.vInstanceId;
	return result;
}
#endif

#if !defined(Def_GetInstanceExtraUint)
uint GetInstanceExtraUint(FVSInstanceData inst, uint index)
{
	return 0u;
}
float2 GetInstanceExtraFloat2(FVSInstanceData inst, uint index)
{
	return (float2)0;
}
float3 GetInstanceExtraFloat3(FVSInstanceData inst, uint index)
{
	return (float3)0;
}
float4 GetInstanceExtraFloat4(FVSInstanceData inst, uint index)
{
	return (float4)0;
}
#endif