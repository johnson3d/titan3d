"""NTC (Neural Texture Compression) 文件格式 v2.

本文件是 .ntc 格式的**唯一权威定义**, 与下面四份消费方必须逐字节一致:

  enginecontent/Shaders/Ntc/NtcCommon.cginc         (GPU 解码函数库)
  CSharpCode/Grapics/Pipeline/Common/Post/NtcAsset.cs        (资产 + BuildBlob)
  CSharpCode/Grapics/Pipeline/Common/Post/NtcProbeNode.cs    (CPU 参考解码)
  CSharpCode/Grapics/Pipeline/Common/Post/NtcCpuDecoder.cs   (编辑器 CPU 解码)

与 v1 的差别 (v1 不再支持, 遇到 NTC1 直接报错要求重新导出)
------------------------------------------------------------
  1. latent 用 **BC4 块压缩**存储, 每级每通道一张 BC4 平面, 每 texel 4 bit。
     v1 是裸 fp16 (每 texel 16 bit), 二者码率差 4 倍。
  2. latent 是 **金字塔**: levelCount 级不同分辨率的 latent 拼接喂 MLP。
     单级 latent 必须同时承担高频与低频, 实测 5 万步仍饱和。
  3. 输出通道数可变 (v1 固定 3), 一套 PBR 材质的 9~12 个通道共享一个 latent。
  4. inCh = sum(level.ch) 可到 16, hidden 可变 (v1 固定 16)。

文件布局
--------
  128 字节小端头
  levelTable  : levelCount * 16 字节, 每条 [scale, ch, bytes, off]
  每级 latent : BC4 字节流, 通道优先 (先通道 0 的整张平面, 再通道 1 ...)
  weight 段   : W1 W2 W3 b1 b2 b3, 每段 128 字节对齐

几个硬约束
----------
  * 权重段每段都 128 对齐, 因为 dx::linalg 的 Matrix::Load 默认 Align=128。
  * W 存 [k][n] (k = 输入, n = 输出), 即 PyTorch Linear.weight 的转置。
  * W1 的 k 宽度是 kPadded, W3 的 n 宽度是 outPadded, 补零部分由导出侧写 0。
  * BC4 平面的宽度/高度是 ceil(latW/4) 个块, 不是 latW 个 texel。
"""

import argparse
import math
import os
import random
import struct

MAGIC = b"NTC2"
VERSION = 2

HEADER_BYTES = 128
LEVEL_ENTRY_BYTES = 16
LATENT_ALIGN = 128
WEIGHT_ALIGN = 128

K_PADDED = 16      # matmul 的 K 下限, 也是对齐粒度
OUT_PADDED = 16    # matmul 的 N 下限
LAYER_COUNT = 3

BC4_BLOCK = 4
BC4_BYTES = 8      # 2 个 u8 端点 + 16 个 3 bit 索引
BC4_BITS_PER_TEXEL = 4

FLAG_LATENT_BC4 = 0x1

# 头部字段偏移 (与 shader 的 NTC_HDR_* 一致)
OFF_MAGIC = 0
OFF_VERSION = 4
OFF_FLAGS = 8
OFF_TEXW = 12
OFF_TEXH = 16
OFF_OUT_CH = 20
OFF_IN_CH = 24
OFF_K_PADDED = 28
OFF_HIDDEN = 32
OFF_LAYER_COUNT = 36
OFF_LEVEL_COUNT = 40
OFF_LEVEL_TABLE_OFF = 44
OFF_LATENT_OFF = 48
OFF_LATENT_BYTES = 52
OFF_WEIGHT_OFF = 56
OFF_WEIGHT_BYTES = 60

# levelTable 每条 16 字节
LV_SCALE = 0
LV_CH = 4
LV_BYTES = 8
LV_OFF = 12


def align_up(value, alignment):
    return (value + alignment - 1) // alignment * alignment


def level_size(tex_w, tex_h, scale):
    """一级 latent 的 texel 尺寸。"""
    return max(1, tex_w // scale), max(1, tex_h // scale)


def bc4_plane_bytes(lat_w, lat_h, ch):
    """一级 latent 的 BC4 字节数: 块数 x 通道数 x 8 字节。"""
    bw = (lat_w + BC4_BLOCK - 1) // BC4_BLOCK
    bh = (lat_h + BC4_BLOCK - 1) // BC4_BLOCK
    return bw * bh * ch * BC4_BYTES


def latent_bytes(tex_w, tex_h, levels, ch):
    total = 0
    for s in levels:
        lw, lh = level_size(tex_w, tex_h, s)
        total += bc4_plane_bytes(lw, lh, ch)
    return total


def dims_for_matmul(in_ch, out_ch, hidden):
    """返回 (k_padded, out_padded), 都是 16 的倍数且不小于 16。"""
    return (max(K_PADDED, align_up(in_ch, K_PADDED)),
            max(OUT_PADDED, align_up(out_ch, OUT_PADDED)))


def weight_layout(hidden, k_padded, out_padded):
    """返回 dict: 各段相对 weightOff 的字节偏移 + 总字节数。"""
    w1 = 0
    w2 = align_up(w1 + k_padded * hidden * 2, WEIGHT_ALIGN)
    w3 = align_up(w2 + hidden * hidden * 2, WEIGHT_ALIGN)
    b1 = align_up(w3 + hidden * out_padded * 2, WEIGHT_ALIGN)
    b2 = align_up(b1 + hidden * 2, WEIGHT_ALIGN)
    b3 = align_up(b2 + hidden * 2, WEIGHT_ALIGN)
    total = align_up(b3 + out_padded * 2, WEIGHT_ALIGN)
    return {
        'w1': w1, 'w2': w2, 'w3': w3, 'b1': b1, 'b2': b2, 'b3': b3,
        'total': total,
        'w1_count': k_padded * hidden,
        'w2_count': hidden * hidden,
        'w3_count': hidden * out_padded,
        'b1_count': hidden,
        'b2_count': hidden,
        'b3_count': out_padded,
    }


def bpp(tex_w, tex_h, levels, ch, hidden, out_ch, in_ch=None):
    """每通道每像素的比特数 (含 MLP 权重, 摊到全部输出通道)。"""
    if in_ch is None:
        in_ch = ch * len(levels)
    k_padded, out_padded = dims_for_matmul(in_ch, out_ch, hidden)
    lay = weight_layout(hidden, k_padded, out_padded)
    lat = latent_bytes(tex_w, tex_h, levels, ch)
    return (lat + lay['total']) * 8.0 / (tex_w * tex_h * out_ch)


# ---------------------------------------------------------------- BC4
# BC4 是格式的一部分, 不是某个训练脚本的私货: 训练时模拟量化、导出时真实编码、
# CPU 参考解码时反解, 三处必须是同一套实现, 否则训练出来的值落盘就对不上。
#
# 每块 8 字节 = 2 个 u8 UNORM 端点 + 16 个 3 bit 索引(48 bit 小端位打包)。
#   e0 >  e1 : 8 值模式, 索引 0..7 = e0, e1, (6e0+e1)/7, (5e0+2e1)/7 ... (e0+6e1)/7
#   e0 <= e1 : 6 值模式, 索引 0..5 同上有 4 个插值, 6 -> 0.0, 7 -> 1.0

def _bc4_levels_u8(e0, e1):
    """按端点返回 8 个 0..255 的整数级(与硬件解码逐位一致)。"""
    if e0 > e1:
        return [e0, e1,
                (6 * e0 + 1 * e1) // 7, (5 * e0 + 2 * e1) // 7,
                (4 * e0 + 3 * e1) // 7, (3 * e0 + 4 * e1) // 7,
                (2 * e0 + 5 * e1) // 7, (1 * e0 + 6 * e1) // 7]
    return [e0, e1,
            (4 * e0 + 1 * e1) // 5, (3 * e0 + 2 * e1) // 5,
            (2 * e0 + 3 * e1) // 5, (1 * e0 + 4 * e1) // 5,
            0, 255]


def bc4_encode_block(vals):
    """16 个 [0,1] 浮点 -> 8 字节块。min/max 取端点, 每 texel 选最近级。

    不跑端点搜索: 训练内模拟(QAT)用的就是这个最简定义, 导出必须与之一致,
    否则训练学到的量化网格和落盘的网格不是一个, 质量会掉。
    """
    q = [min(255, max(0, int(round(v * 255.0)))) for v in vals]
    e0 = max(q)
    e1 = min(q)
    lv = _bc4_levels_u8(e0, e1)
    idx = 0
    for i, v in enumerate(q):
        best = 0
        bestd = 1 << 30
        for j, l in enumerate(lv):
            d = abs(v - l)
            if d < bestd:
                bestd = d
                best = j
        idx |= (best & 0x7) << (3 * i)
    return bytes([e0, e1]) + idx.to_bytes(6, 'little')


def bc4_decode_block(block):
    """8 字节块 -> 16 个 [0,1] 浮点(与硬件重建值一致)。"""
    e0, e1 = block[0], block[1]
    lv = _bc4_levels_u8(e0, e1)
    bits = int.from_bytes(block[2:8], 'little')
    return [lv[(bits >> (3 * i)) & 0x7] / 255.0 for i in range(16)]


def bc4_encode_plane(values, w, h):
    """单通道平面编码。values 是长度 w*h 的行主序 [0,1] 序列。

    平面尺寸向上补到 4 的倍数, 补出来的 texel 写 0 —— 解码侧同样按 ceil 读, 不会越界。
    """
    bw = (w + BC4_BLOCK - 1) // BC4_BLOCK
    bh = (h + BC4_BLOCK - 1) // BC4_BLOCK
    out = bytearray(bw * bh * BC4_BYTES)
    for by in range(bh):
        for bx in range(bw):
            vals = []
            for ty in range(BC4_BLOCK):
                for tx in range(BC4_BLOCK):
                    x = bx * BC4_BLOCK + tx
                    y = by * BC4_BLOCK + ty
                    vals.append(values[y * w + x] if (x < w and y < h) else 0.0)
            ofs = (by * bw + bx) * BC4_BYTES
            out[ofs:ofs + BC4_BYTES] = bc4_encode_block(vals)
    return bytes(out)


def bc4_decode_plane(data, w, h):
    """bc4_encode_plane 的逆, 返回长度 w*h 的列表。"""
    bw = (w + BC4_BLOCK - 1) // BC4_BLOCK
    bh = (h + BC4_BLOCK - 1) // BC4_BLOCK
    out = [0.0] * (w * h)
    for by in range(bh):
        for bx in range(bw):
            ofs = (by * bw + bx) * BC4_BYTES
            vals = bc4_decode_block(data[ofs:ofs + BC4_BYTES])
            for ty in range(BC4_BLOCK):
                for tx in range(BC4_BLOCK):
                    x = bx * BC4_BLOCK + tx
                    y = by * BC4_BLOCK + ty
                    if x < w and y < h:
                        out[y * w + x] = vals[ty * BC4_BLOCK + tx]
    return out


def _pack_halfs(values):
    return b''.join(struct.pack('<e', float(v)) for v in values)


def build_ntc(levels, latent_blobs, weights, tex_w, tex_h, out_ch, hidden):
    """把 BC4 latent 金字塔与权重打成一份 .ntc 字节流。

    levels      : [scale, ...] 从小到大 (4, 8, 16, 32)
    latent_blobs: 与 levels 同序的 bytes, 每份是 bc4_plane_bytes 算出的长度
    weights     : (W1, W2, W3, b1, b2, b3) 扁平 fp16 值序列,
                  W1 是 [kPadded][hidden], W3 是 [hidden][outPadded]
    """
    ch = None
    for blob, s in zip(latent_blobs, levels):
        lw, lh = level_size(tex_w, tex_h, s)
        if not isinstance(blob, (bytes, bytearray)):
            raise TypeError(f'level {s} 的 latent 必须是 bytes, 实际 {type(blob)}')
        # 通道数由调用方在 weights 里隐含, 这里用总长反推
        each = bc4_plane_bytes(lw, lh, 1)
        if len(blob) % each != 0:
            raise ValueError(f'level {s} latent {len(blob)} 不是单通道平面 {each} 的整数倍')
        this_ch = len(blob) // each
        if ch is None:
            ch = this_ch
        elif ch != this_ch:
            raise ValueError(f'各 level 的通道数不一致: {ch} vs {this_ch}')

    in_ch = ch * len(levels)
    k_padded, out_padded = dims_for_matmul(in_ch, out_ch, hidden)
    lay = weight_layout(hidden, k_padded, out_padded)

    w1, w2, w3, b1, b2, b3 = weights
    for name, blob, expect in (
            ('W1', w1, lay['w1_count']), ('W2', w2, lay['w2_count']),
            ('W3', w3, lay['w3_count']), ('b1', b1, lay['b1_count']),
            ('b2', b2, lay['b2_count']), ('b3', b3, lay['b3_count'])):
        if len(blob) != expect:
            raise ValueError(f'{name} 长度 {len(blob)} != {expect}')

    level_count = len(levels)
    table_off = align_up(HEADER_BYTES, LATENT_ALIGN)
    table_bytes = level_count * LEVEL_ENTRY_BYTES
    latent_off = align_up(table_off + table_bytes, LATENT_ALIGN)

    # 每级在 latent 段内按 128 对齐, 便于以后按级单独替换
    entries = []
    cursor = 0
    for blob, s in zip(latent_blobs, levels):
        cursor = align_up(cursor, LATENT_ALIGN)
        entries.append({'scale': s, 'ch': ch, 'bytes': len(blob), 'off': cursor})
        cursor += len(blob)
    total_latent = cursor

    weight_off = align_up(latent_off + total_latent, WEIGHT_ALIGN)

    header = bytearray(HEADER_BYTES)
    header[OFF_MAGIC:OFF_MAGIC + 4] = MAGIC

    def u32(off, v):
        struct.pack_into('<I', header, off, int(v))

    u32(OFF_VERSION, VERSION)
    u32(OFF_FLAGS, FLAG_LATENT_BC4)
    u32(OFF_TEXW, tex_w)
    u32(OFF_TEXH, tex_h)
    u32(OFF_OUT_CH, out_ch)
    u32(OFF_IN_CH, in_ch)
    u32(OFF_K_PADDED, k_padded)
    u32(OFF_HIDDEN, hidden)
    u32(OFF_LAYER_COUNT, LAYER_COUNT)
    u32(OFF_LEVEL_COUNT, level_count)
    u32(OFF_LEVEL_TABLE_OFF, table_off)
    u32(OFF_LATENT_OFF, latent_off)
    u32(OFF_LATENT_BYTES, total_latent)
    u32(OFF_WEIGHT_OFF, weight_off)
    u32(OFF_WEIGHT_BYTES, lay['total'])

    table = bytearray(table_bytes)
    for i, e in enumerate(entries):
        base = i * LEVEL_ENTRY_BYTES
        struct.pack_into('<IIII', table, base, e['scale'], e['ch'], e['bytes'], e['off'])

    out = bytearray(weight_off + lay['total'])
    out[0:HEADER_BYTES] = header
    out[table_off:table_off + table_bytes] = table
    for e, blob in zip(entries, latent_blobs):
        start = latent_off + e['off']
        out[start:start + len(blob)] = blob

    for key, values in (('w1', w1), ('w2', w2), ('w3', w3),
                        ('b1', b1), ('b2', b2), ('b3', b3)):
        raw = _pack_halfs(values)
        start = weight_off + lay[key]
        out[start:start + len(raw)] = raw

    return bytes(out)


def read_ntc(path):
    """读回 .ntc, 返回 dict (调试用, 也是格式自检)。"""
    with open(path, 'rb') as f:
        data = f.read()
    if data[OFF_MAGIC:OFF_MAGIC + 4] == b'NTC1':
        raise ValueError(f'{path} 是 v1 格式, 已不再支持; 请用新版 train_ntc.py 重新导出')
    if data[OFF_MAGIC:OFF_MAGIC + 4] != MAGIC:
        raise ValueError(f'{path} 不是 .ntc (magic={data[OFF_MAGIC:OFF_MAGIC + 4]!r})')

    def u32(off):
        return struct.unpack_from('<I', data, off)[0]

    info = {
        'version': u32(OFF_VERSION), 'flags': u32(OFF_FLAGS),
        'tex_w': u32(OFF_TEXW), 'tex_h': u32(OFF_TEXH),
        'out_ch': u32(OFF_OUT_CH), 'in_ch': u32(OFF_IN_CH),
        'k_padded': u32(OFF_K_PADDED), 'hidden': u32(OFF_HIDDEN),
        'layer_count': u32(OFF_LAYER_COUNT), 'level_count': u32(OFF_LEVEL_COUNT),
        'level_table_off': u32(OFF_LEVEL_TABLE_OFF),
        'latent_off': u32(OFF_LATENT_OFF), 'latent_bytes': u32(OFF_LATENT_BYTES),
        'weight_off': u32(OFF_WEIGHT_OFF), 'weight_bytes': u32(OFF_WEIGHT_BYTES),
    }

    info['levels'] = []
    for i in range(info['level_count']):
        base = info['level_table_off'] + i * LEVEL_ENTRY_BYTES
        scale, ch, nbytes, off = struct.unpack_from('<IIII', data, base)
        info['levels'].append({
            'scale': scale, 'ch': ch, 'bytes': nbytes, 'off': off,
            'latent': data[info['latent_off'] + off:
                           info['latent_off'] + off + nbytes],
        })

    lay = weight_layout(info['hidden'], info['k_padded'],
                        max(OUT_PADDED, align_up(info['out_ch'], OUT_PADDED)))
    woff = info['weight_off']
    for key in ('w1', 'w2', 'w3', 'b1', 'b2', 'b3'):
        n = lay[key + '_count']
        values = struct.unpack_from(f'<{n}e', data, woff + lay[key])
        info[key] = values
    return info


def make_random_ntc(tex_w=1024, tex_h=1024, levels=(4,), latent_ch=4,
                    out_ch=3, hidden=64, seed=1):
    """自检用: 完全随机但可复现的 latent 金字塔 + 权重。

    权重按 1/sqrt(K) 缩放, 保证三层累加后落在 sigmoid 的线性区附近,
    这样 fp16 舍入不会淹没"布局错位"这种量级的错误。
    每级各通道的 BC4 字节是随机的, 所以解码出来的值也是随机的 —— 这是故意的,
    本函数只验证"布局能被对端字节级还原", 不验证数值质量。
    """
    if isinstance(levels, int):
        levels = (levels,)
    levels = list(levels)
    rnd = random.Random(seed)
    blobs = []
    for s in levels:
        lw, lh = level_size(tex_w, tex_h, s)
        n = bc4_plane_bytes(lw, lh, latent_ch)
        blobs.append(bytes(rnd.getrandbits(8) for _ in range(n)))

    in_ch = latent_ch * len(levels)
    k_padded, out_padded = dims_for_matmul(in_ch, out_ch, hidden)
    lay = weight_layout(hidden, k_padded, out_padded)

    k = 1.0 / math.sqrt(k_padded)
    w1 = [rnd.gauss(0.0, k) for _ in range(lay['w1_count'])]
    w2 = [rnd.gauss(0.0, k) for _ in range(lay['w2_count'])]
    w3 = [rnd.gauss(0.0, k) for _ in range(lay['w3_count'])]
    # 补零列: 只有前 out_ch 列有意义
    for n in range(out_padded):
        if n < out_ch:
            continue
        for kk in range(hidden):
            w3[kk * out_padded + n] = 0.0
    b1 = [rnd.gauss(0.0, 0.1) for _ in range(lay['b1_count'])]
    b2 = [rnd.gauss(0.0, 0.1) for _ in range(lay['b2_count'])]
    b3 = [rnd.gauss(0.0, 0.1) for _ in range(lay['b3_count'])]

    return build_ntc(levels, blobs, (w1, w2, w3, b1, b2, b3),
                     tex_w, tex_h, out_ch, hidden)


def main():
    ap = argparse.ArgumentParser(description='NTC 格式工具 / 随机权重生成')
    ap.add_argument('--out', default='test_random.ntc')
    ap.add_argument('--tex', default='1024x1024')
    ap.add_argument('--levels', default='4,8,16,32',
                    help='latent 金字塔的降采样倍率, 逗号分隔, 从小到大')
    ap.add_argument('--latent-ch', type=int, default=4)
    ap.add_argument('--out-ch', type=int, default=9)
    ap.add_argument('--hidden', type=int, default=64)
    ap.add_argument('--seed', type=int, default=1)
    ap.add_argument('--info', default=None, help='打印已有 .ntc 的头')
    args = ap.parse_args()

    if args.info:
        info = read_ntc(args.info)
        for key, value in info.items():
            if key == 'levels':
                for i, lv in enumerate(value):
                    print(f'  level[{i}] scale={lv["scale"]} ch={lv["ch"]} '
                          f'bytes={lv["bytes"]} off={lv["off"]}')
            elif isinstance(value, tuple):
                print(f'{key:16s}: <{len(value)} elems>')
            else:
                print(f'{key:16s}: {value}')
        return

    tex_w, tex_h = (int(v) for v in args.tex.lower().split('x'))
    levels = [int(v) for v in args.levels.split(',') if v.strip()]
    data = make_random_ntc(tex_w, tex_h, levels, args.latent_ch,
                           args.out_ch, args.hidden, args.seed)
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, 'wb') as f:
        f.write(data)

    bits = bpp(tex_w, tex_h, levels, args.latent_ch, args.hidden, args.out_ch)
    print(f'{args.out}: {len(data)} bytes, {tex_w}x{tex_h}, '
          f'levels={levels} latent_ch={args.latent_ch} (BC4), '
          f'out={args.out_ch}, hidden={args.hidden}, bpp={bits:.4f}/ch')


if __name__ == '__main__':
    main()
