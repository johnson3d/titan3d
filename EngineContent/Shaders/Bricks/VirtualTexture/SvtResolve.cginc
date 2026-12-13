#ifndef __SVT_RESOLVE_H__
#define __SVT_RESOLVE_H__

#include "../../Inc/GlobalDefine.cginc"
#include "SvtCommon.cginc"

// ---------------------------------------------------------------------------
// Feedback 收集 (每帧在 TtSvtPool.Tick 里各发一次, 顺序由命令列表保证):
//
//   CS_SvtFeedbackResolve        : 上一帧 PS 写进 Scratch 的请求 -> Out (异步回读)
//   CS_SvtFeedbackResetScratch   : 递增帧戳 + 清零 Scratch 计数, 给本帧 PS 用
//
// Scratch/Out 布局见 SvtCommon.cginc (SVT_FEEDBACK_CAPACITY / SVT_FEEDBACK_ENTRY_BYTES):
//   [0]              : 请求计数
//   [4 + slot*16 ..] : TexId / Mip / PageX / PageY
// 全部 raw (ByteAddress) 视图 —— C# 侧是 TtGpuBuffer<uint>, UAV/SRV 都是 raw view.
// ---------------------------------------------------------------------------

// PS 侧三件套 (SvtFeedbackControl / SvtFeedbackScratch / SvtFeedbackStamp) 已在
// SvtCommon.cginc 声明, 这里只补 CS 专有的两个视图 + Control 的 RW 视图。
// 同名不能重复声明成不同类型, 所以 CS 写 Control 用 SvtFeedbackControlRW。
ByteAddressBuffer SvtFeedbackScratchRead;   // Resolve 的输入 (scratch.Srv)
RWByteAddressBuffer SvtFeedbackOut;         // 回读目标 (out.Uav)
RWByteAddressBuffer SvtFeedbackControlRW;   // [0] = 帧戳 (control.Uav)

/**Meta Begin:(CS_SvtFeedbackResolve)
OPT=O3
Meta End:(CS_SvtFeedbackResolve)**/
[numthreads(DispatchX, DispatchY, DispatchZ)]
void CS_SvtFeedbackResolve(uint3 Dtid : SV_DispatchThreadID)
{
    // PS 侧 InterlockedAdd 可能超过容量, 回读端按容量截断
    uint count = min(SvtFeedbackScratchRead.Load(0), SVT_FEEDBACK_CAPACITY);
    if (Dtid.x == 0 && Dtid.y == 0 && Dtid.z == 0)
        SvtFeedbackOut.Store(0, count);

    // 4 个 uint 单独搬: 4 + slot*16 只保证 4 字节对齐, 不满足 Store4 的 16 字节对齐要求
    for (uint i = Dtid.x; i < count; i += (DispatchX * DispatchY * DispatchZ))
    {
        uint off = 4 + i * SVT_FEEDBACK_ENTRY_BYTES;
        SvtFeedbackOut.Store(off + 0, SvtFeedbackScratchRead.Load(off + 0));
        SvtFeedbackOut.Store(off + 4, SvtFeedbackScratchRead.Load(off + 4));
        SvtFeedbackOut.Store(off + 8, SvtFeedbackScratchRead.Load(off + 8));
        SvtFeedbackOut.Store(off + 12, SvtFeedbackScratchRead.Load(off + 12));
    }
}

/**Meta Begin:(CS_SvtFeedbackResetScratch)
OPT=O3
Meta End:(CS_SvtFeedbackResetScratch)**/
[numthreads(1, 1, 1)]
void CS_SvtFeedbackResetScratch(uint3 Dtid : SV_DispatchThreadID)
{
    // 帧戳自增: 同一页在更早的帧被请求过, 本帧还要再请求 (页仍缺就说明上次没补上)
    SvtFeedbackControlRW.Store(0, SvtFeedbackControlRW.Load(0) + 1u);
    SvtFeedbackScratch.Store(0, 0u);
}

#endif//__SVT_RESOLVE_H__
