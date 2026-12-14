#ifndef __MATERIAL_EXTRA_DATA_SHADERINC__
#define __MATERIAL_EXTRA_DATA_SHADERINC__

// 材质扩展数据: 所有材质(含材质实例)共用两张 raw uint buffer, 两条访问路径。
//
// 路径 A (当前材质, 变长区): 每个材质在 cbPerMaterial.MaterialExtraData 里持有 (offset, length),
//   直接 Load 即可, 长度不设上限。与 per-instance 扩展数据同构, 不参与材质 hash, 不影响合批。
//
// 路径 B (任意材质, 固定槽位区): TtMaterialExtraDataTable.AcquireHandle 给每个材质分配一个
//   handle, 上层把它烘进 instance data / 任何 CPU 结构, 下面用 GetMaterialExtraUintByMat(handle, i)
//   按 handle 读同一份数据。于是"一个 instanced draw 内多种材质数据"成为可能。
//
//   handle = generation * SlotCount + slot:
//     - slot 由材质表按 LRU 回收复用 (槽位总数有界, 长会话也不会耗尽);
//     - generation 每次复用槽位就 +1, shader 校验不匹配直接返回 0 —— 被淘汰的旧 handle
//       只会读到 0, 绝不会读到后来占据该槽位的其它材质的数据。
//   槽位里的 payload 是固定容量 (SlotUints), 所以表内重排布局对 handle 持有者是透明的:
//   不需要通知谁去刷新记录, 只有"槽位被回收"才会让 handle 失效 (见 TtMaterial.MaterialExtraDataHandleVersion)。
#include "../CBuffer/VarBase_PerMaterial.cginc"

/// 变长区: 路径 A 的 payload, 首尾相接, 由 cbPerMaterial.MaterialExtraData 定位。
ByteAddressBuffer MaterialExtraDataTable DX_AUTOBIND;
/// 固定槽位区: 下标 = slot * MATERIAL_EXTRA_SLOT_UINTS + index, 每个槽位容量恒定, 不随布局重排移动。
ByteAddressBuffer MaterialExtraDataSlotTable DX_AUTOBIND;
/// 每槽位级索引: (有效 uint 个数, generation, 0, 0)。
/// 越界 slot 读取在 D3D12 返回 0, 与"未设置扩展数据"同义。
StructuredBuffer<uint4> MaterialExtraDataHeader DX_AUTOBIND;

// 常量真源在 C# 的 EMaterialExtraConstants (TtShaderDefine 注入), 这里只做别名 (CodingGuidelines §3.6)
#define MATERIAL_EXTRA_SLOT_UINTS      EMaterialExtraConstants_SlotUints
#define MATERIAL_EXTRA_SLOT_COUNT      EMaterialExtraConstants_SlotCount
/// slot 取 handle 低位 (SlotCount 必须是 2 的幂), generation 取剩下的高位。
#define MATERIAL_EXTRA_SLOT_MASK       (MATERIAL_EXTRA_SLOT_COUNT - 1u)

/// 没有 handle 来源时的哨兵, 与 C# TtMaterialExtraDataTable.InvalidHandle 同值。
/// 传它的路径回落到 cbPerMaterial 的窗口 (全屏 quad / 地形 batch 这类没有 instance data 的走这里)。
#define MATERIAL_EXTRA_HANDLE_INVALID  0xFFFFFFFFu

/// 越界 / 未设置扩展数据 一律返回 0: Load 越界在 DX12 也返回 0, 这里再兜一层
uint GetMaterialExtraUint(uint index)
{
	if (MaterialExtraData.y == 0 || index >= MaterialExtraData.y)
		return 0u;
	return MaterialExtraDataTable.Load((MaterialExtraData.x + index) * 4u);
}
float2 GetMaterialExtraFloat2(uint index)
{
	return float2(asfloat(GetMaterialExtraUint(index)),
		asfloat(GetMaterialExtraUint(index + 1)));
}
float3 GetMaterialExtraFloat3(uint index)
{
	return float3(asfloat(GetMaterialExtraUint(index)),
		asfloat(GetMaterialExtraUint(index + 1)),
		asfloat(GetMaterialExtraUint(index + 2)));
}
float4 GetMaterialExtraFloat4(uint index)
{
	return float4(asfloat(GetMaterialExtraUint(index)),
		asfloat(GetMaterialExtraUint(index + 1)),
		asfloat(GetMaterialExtraUint(index + 2)),
		asfloat(GetMaterialExtraUint(index + 3)));
}

/// 按材质 handle 读扩展数据 (handle 来自 TtMaterial.MaterialExtraDataHandle)。
/// handle 传 MATERIAL_EXTRA_HANDLE_INVALID 或 0 时回落路径 A, 让"没有 instance data"的调用点无需分支。
/// 槽位 0 永远保留 (合法 handle 恒非 0), 所以 0 等价于"这个 draw 没传 handle" ——
/// 例如非 instancing 路径上 vSpecialData 整份为 0 的情况。
/// 返回 0 的三种情况语义都是"这个槽位当前没有该 index 的数据": 从未分配 / 已被回收 (generation 不符) / index 越界。
/// 同一 draw 里不同 instance 可以带不同 handle; 但 effect/PSO 仍按 draw 选, handle 只索引数据, 不索引 shader 变体。
uint GetMaterialExtraUintByMat(uint handle, uint index)
{
	if (handle == MATERIAL_EXTRA_HANDLE_INVALID || handle == 0u)
		return GetMaterialExtraUint(index);

	uint slot = handle & MATERIAL_EXTRA_SLOT_MASK;
	uint generation = handle / MATERIAL_EXTRA_SLOT_COUNT;
	uint4 hdr = MaterialExtraDataHeader[slot];
	// generation 不符 = 槽位已被别的材质接管, 旧 handle 必须读 0 而不是别人的数据
	if (hdr.y != generation || index >= hdr.x || index >= MATERIAL_EXTRA_SLOT_UINTS)
		return 0u;
	return MaterialExtraDataSlotTable.Load((slot * MATERIAL_EXTRA_SLOT_UINTS + index) * 4u);
}

#endif
