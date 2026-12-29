"""NTC 训练: 一组纹理 -> latent 金字塔(BC4 存储) + 小 MLP, 导出 .ntc (v2)。

与 enginecontent/Shaders/Ntc/NtcCommon.cginc 严格对齐的六件事, 任何一条不一致都会
表现为"训练指标很好但引擎里结果不对", 而且事后极难归因:

  1. **先量化再插值**。latent 在采样之前就过一遍 BC4 往返(训练内模拟, QAT),
     硬件采 BC4 就是这个顺序。反过来(先插值后量化)GPU 无法复现。
  2. **插值在 MLP 之前**。先对 latent 双线性, 再逐像素过 3 层 MLP。
     这与 BC 的"解码后再插值"相反, 所以只能在训练时就用同样的顺序。
  3. **采样约定**: u=(x+0.5)/texW -> fx=u*latW-0.5 -> clamp 到 [0,latW-1]。
     对应 F.grid_sample(align_corners=False, padding_mode='border')。
     差半像素的表现是全图轻微模糊, 事后极难归因。
  4. **域**: 直接在 sRGB 编码域 (8bit 值 /255) 上回归, 不做 gamma 变换。
     探针右半屏就是直接 SampleLevel(srv)。引擎里的 .srv 是 UNORM 而不是 *_SRGB,
     硬件不解码, 返回的也是 sRGB 编码值(引擎所有 albedo 采样点都写成
     sRGB2Linear(SampleLevel(...)), 就是这个约定)。两边同域, 任何 gamma 转换都是错的。
  5. **BC4 块边界补 0**。ntc_format.bc4_encode_plane 把宽高向上补到 4 的倍数并写 0,
     训练侧必须同样补 0(而不是 replicate), 否则边界块的端点与导出不一致。
  6. **激活与损失**: LeakyReLU + 按通道 std 归一的加权 MSE。ReLU 会让稀疏通道
     (零占比 >90% 的 mask)整片神经元死亡, MAE/纯 MSE 会让它直接退化成常数解。
     两种退化的表现都是"该通道 PSNR 从第一步起逐位不变"。

用法:
  # 单图 (编辑器入口用的就是这条)
  python train_ntc.py --image <tga> --out cache/temp/ntc/face.ntc --steps 4000

  # 非方形贴图: --size 0 保留原始长宽比 (默认 512 是长边上限, 等比缩小, 永不放大)
  python train_ntc.py --image 512x768.tga --out cache/temp/ntc/a.ntc --size 0

  # 材质集: 多张图共享一个 latent + 一个 decoder
  python train_ntc.py --image RGB.tga --image N.tga --image MASK01.tga@gray \\
      --out cache/temp/ntc/m01.ntc --size 512 --latent-levels 4,8,16,32
"""

import argparse
import json
import math
import os
import random
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from PIL import Image

import ntc_format as nf


# ---------------------------------------------------------------- 路径

def repo_root():
    """从脚本位置向上找 EngineAll.sln, 让默认路径不依赖 cwd。"""
    p = os.path.dirname(os.path.abspath(__file__))
    while True:
        if os.path.exists(os.path.join(p, 'EngineAll.sln')):
            return p
        parent = os.path.dirname(p)
        if parent == p:
            return None
        p = parent


def resolve_path(path):
    """相对路径: 先按 cwd 解释, 父目录不存在再按仓库根解释。"""
    p = os.path.normpath(path)
    if os.path.isabs(p) or os.path.exists(p):
        return p
    from_cwd = os.path.abspath(p)
    if os.path.isdir(os.path.dirname(from_cwd)):
        return from_cwd
    root = repo_root()
    return os.path.normpath(os.path.join(root, p)) if root else from_cwd


# ---------------------------------------------------------------- 数据

def resolve_target_size(w, h, size):
    """把 --size 规格换算成目标 (tw, th), 永不放大。

    size: 0/None = 跟随源图; N>0 = 长边上限(等比缩小); (w,h) = 精确尺寸。
    """
    if isinstance(size, (tuple, list)):
        return max(1, int(size[0])), max(1, int(size[1]))
    if not size:
        return w, h
    long_side = max(w, h)
    if long_side <= size:
        return w, h
    s = float(size) / long_side
    return max(1, int(round(w * s))), max(1, int(round(h * s)))


def parse_size(text):
    """--size: '0' = 跟随源图; '512' = 长边上限; '512x768' = 精确 (WxH)。"""
    s = str(text).strip().lower()
    if s in ('', '0', 'auto'):
        return 0
    if 'x' in s:
        a, b = s.split('x', 1)
        w, h = int(a), int(b)
        if w < 1 or h < 1:
            raise ValueError(f'--size 的精确尺寸必须是正数: {text}')
        return (w, h)
    n = int(s)
    if n < 0:
        raise ValueError(f'--size 不能为负数: {text}')
    return n


def load_texture(path, size, force_gray=False):
    """按 size 缩放到目标尺寸(保持长宽比, 不裁切)。返回 (C,H,W) 的 [0,1] 浮点张量。

    size 见 resolve_target_size: 0 = 原样, N = 长边上限, (w,h) = 精确。
    以前是居中裁成正方形, 非方形贴图上下/左右的内容会整块丢掉, 而运行期 shader
    按全 UV 采样, 落盘后就是拉伸失真 —— 所以这里必须等比缩放。

    force_gray 时只取 R 通道 —— 仓库里 mask 图是 RGB 容器装的单通道内容,
    按 3 通道训练等于把同一张图算三遍, 白白占掉两个输出通道的码率。
    """
    img = Image.open(path)
    src_w, src_h = img.size
    mode = img.mode
    if img.mode not in ('RGB', 'RGBA', 'L'):
        img = img.convert('RGB')
    elif img.mode == 'RGBA':
        img = img.convert('RGB')

    tw, th = resolve_target_size(src_w, src_h, size)
    if (tw, th) != img.size:
        img = img.resize((tw, th), Image.LANCZOS)
    print(f'[data] {path}: {src_w}x{src_h} {mode} -> {img.mode} {tw}x{th}')

    arr = np.asarray(img, dtype=np.float32) / 255.0
    if arr.ndim == 2:
        arr = arr[:, :, None]
    t = torch.from_numpy(arr)                       # (H,W,C)
    if force_gray and t.shape[2] >= 3:
        t = t[:, :, 0:1]
    return t.permute(2, 0, 1).contiguous()          # (C,H,W)


def load_set(specs, size):
    """多张图按顺序拼接通道。specs 是 'path' 或 'path@gray' 的列表。

    通道拼接要求同尺寸: 第一张图决定目标尺寸, 其余图缩到同一尺寸。
    """
    parts, names = [], []
    target_wh = None
    for spec in specs:
        force_gray = spec.endswith('@gray')
        path = resolve_path(spec[:-5] if force_gray else spec)
        t = load_texture(path, target_wh if target_wh is not None else size, force_gray)
        wh = (int(t.shape[2]), int(t.shape[1]))
        if target_wh is None:
            target_wh = wh
        elif wh != target_wh:
            raise SystemExit(f'[error] {path} 缩到 {wh[0]}x{wh[1]}, 与第一张图的 '
                             f'{target_wh[0]}x{target_wh[1]} 不一致; 通道拼接要求同尺寸')
        parts.append(t)
        names.append({'file': path, 'ch': int(t.shape[0])})
    return torch.cat(parts, dim=0), names


def pixel_grid(px, py, tex_w, tex_h):
    """像素中心 -> grid_sample 的 [-1,1] 坐标。

    grid = 2*(p+0.5)/texSize - 1 恰好让 grid_sample(align_corners=False)
    解出 (p+0.5)/texSize*latSize - 0.5, 与 shader 的 fx 完全一致。
    """
    gx = 2.0 * (px + 0.5) / tex_w - 1.0
    gy = 2.0 * (py + 0.5) / tex_h - 1.0
    return torch.stack([gx, gy], dim=-1)


def sample_latent(latent, grid):
    """latent (1,C,lh,lw) + grid (N,2) -> (N,C)。双线性 + border padding。"""
    g = grid.view(1, -1, 1, 2)
    out = F.grid_sample(latent, g, mode='bilinear',
                        align_corners=False, padding_mode='border')
    return out[0, :, :, 0].transpose(0, 1).contiguous()


# ---------------------------------------------------------------- BC4 (可微)

BC4_BLOCK = 4


def _to_blocks(z):
    """(C,H,W) -> (C,bh,bw,16)。宽高不是 4 的倍数时补 0, 与 ntc_format.bc4_encode_plane 一致。"""
    C, H, W = z.shape
    pad_h = (-H) % BC4_BLOCK
    pad_w = (-W) % BC4_BLOCK
    if pad_h or pad_w:
        z = F.pad(z, (0, pad_w, 0, pad_h), mode='constant', value=0.0)
    Hp, Wp = z.shape[1], z.shape[2]
    return z.view(C, Hp // BC4_BLOCK, BC4_BLOCK, Wp // BC4_BLOCK, BC4_BLOCK) \
            .permute(0, 1, 3, 2, 4).reshape(C, Hp // BC4_BLOCK, Wp // BC4_BLOCK, 16)


def _from_blocks(b, h, w):
    C, bh, bw, _ = b.shape
    z = b.view(C, bh, bw, BC4_BLOCK, BC4_BLOCK) \
         .permute(0, 1, 3, 2, 4).reshape(C, bh * BC4_BLOCK, bw * BC4_BLOCK)
    return z[:, :h, :w]


def _bc4_levels(e0u, e1u):
    """8 个重建级, 返回 0..255 的整数域值。端点也以整数给入。

    插值必须在整数域算: 硬件是 (6*e0+e1)//7 再 /255, 先除后插值会差最多 1/255。
    与 ntc_format._bc4_levels_u8 逐位一致。e0>e1 走 8 值, 否则 6 值(索引 6->0, 7->255)。
    """
    def fd(a, b):
        return torch.div(a, b, rounding_mode='floor')

    v255 = torch.full_like(e0u, 255.0)
    v0 = torch.zeros_like(e0u)
    six = torch.stack([e0u, e1u,
                       fd(6 * e0u + 1 * e1u, 7), fd(5 * e0u + 2 * e1u, 7),
                       fd(4 * e0u + 3 * e1u, 7), fd(3 * e0u + 4 * e1u, 7),
                       fd(2 * e0u + 5 * e1u, 7), fd(1 * e0u + 6 * e1u, 7)], dim=-1)
    four = torch.stack([e0u, e1u,
                        fd(4 * e0u + 1 * e1u, 5), fd(3 * e0u + 2 * e1u, 5),
                        fd(2 * e0u + 3 * e1u, 5), fd(1 * e0u + 4 * e1u, 5),
                        v0, v255], dim=-1)
    return torch.where((e0u > e1u).unsqueeze(-1), six, four)


def bc4_quantize(z, quantize=True):
    """可微 BC4: 前向返回真实重建值, 反向按 STE 直通。

    选级必须在 **整数域** 做: 用未量化的浮点去比最近级, 会在两级等距时" 取前一个"的
    平局判定上与导出不一致(实测差到 36/255), 且只在有纹理的块上才看得出来。
    q 与 ntc_format.bc4_encode_block 里的 round(v*255) 完全同源。
    """
    if not quantize:
        return z
    C, H, W = z.shape
    blk = _to_blocks(z)                                    # (C,bh,bw,16)
    q = torch.round(blk * 255.0)
    e0u = q.amax(dim=3)
    e1u = q.amin(dim=3)
    lv = _bc4_levels(e0u, e1u)                             # (C,bh,bw,8)
    d = (q.unsqueeze(-1) - lv.unsqueeze(-2)).abs()          # (...,16,8)
    idx = d.argmin(dim=-1)                                  # (...,16)
    rec = lv.unsqueeze(-2).expand_as(d).gather(-1, idx.unsqueeze(-1)).squeeze(-1) / 255.0
    rec = _from_blocks(rec, H, W)
    return z + (rec - z).detach()


# ---------------------------------------------------------------- 模型

class NtcMlp(nn.Module):
    """latent -> out_ch 通道。LeakyReLU 而不是 ReLU: 稀疏通道在 ReLU 下整片死亡。"""

    def __init__(self, in_ch, out_ch, hidden):
        super().__init__()
        self.fc1 = nn.Linear(in_ch, hidden)
        self.fc2 = nn.Linear(hidden, hidden)
        self.fc3 = nn.Linear(hidden, out_ch)

    def forward(self, x):
        x = F.leaky_relu(self.fc1(x), 0.01)
        x = F.leaky_relu(self.fc2(x), 0.01)
        return torch.sigmoid(self.fc3(x))


# ---------------------------------------------------------------- 训练

def sample_pyramid(latents, px, py, tex_w, tex_h, quantize=True):
    """每级先 BC4 量化再双线性, 结果按级顺序拼接喂 decoder。

    顺序不能反: 硬件采 BC4 是先解码后插值, 先插值再量化在 GPU 上无法复现。
    """
    grid = pixel_grid(px, py, tex_w, tex_h)
    feats = []
    for lat in latents:
        z = lat[0].clamp(0.0, 1.0)
        z = bc4_quantize(z, quantize).unsqueeze(0)
        feats.append(sample_latent(z, grid))
    return torch.cat(feats, dim=-1)


# ---------------------------------------------------------------- 诊断


def latent_oor_stats(latents):
    """latent 参数本体落在 [0,1] 之外的比例, 以及全局 min/max。

    统计的是**参数本体**, 不是 clamp 之后的值: 前向 clamp(0,1) 只截断数值,
    反向在界外梯度为 0 —— 漂出去的 texel 再也收不到梯度, 会永远卡在界外,
    导出时被压成 0/1, 那一份 latent 容量等于白扔。这个数字能看出有没有发生。
    """
    n = oor = 0
    vmin, vmax = float('inf'), float('-inf')
    for lat in latents:
        v = lat.detach()
        n += v.numel()
        oor += int((v < 0.0).sum()) + int((v > 1.0).sum())
        vmin = min(vmin, float(v.min()))
        vmax = max(vmax, float(v.max()))
    return oor / max(n, 1), vmin, vmax


def diagnose_latents(latents, levels):
    """逐级逐通道打印值域, 用来判断要不要把参数化改成投影或 sigmoid。"""
    print('[diag] latent 参数值域(区间外 = clamp 已把梯度归零, 不可恢复):')
    tot_n = tot_oor = 0
    for lv, (lat, s) in enumerate(zip(latents, levels)):
        v = lat.detach()[0]                      # (C,H,W)
        c, h, w = v.shape
        tot_n += c * h * w
        cells = []
        for ci in range(c):
            vc = v[ci]
            o = int((vc < 0.0).sum()) + int((vc > 1.0).sum())
            tot_oor += o
            cells.append(f'ch{ci} {o / (h * w) * 100:5.2f}% '
                         f'[{float(vc.min()):+.3f},{float(vc.max()):+.3f}]')
        print(f'  L{lv} scale={s:3d} {w}x{h}: ' + ' | '.join(cells))
    print(f'  total {tot_oor}/{tot_n} = {tot_oor / max(tot_n, 1) * 100:.2f}% 在 [0,1] 之外')


def train(args, target):
    out_ch, tex_h, tex_w = target.shape
    levels = args.levels
    latent_ch = args.latent_ch
    if latent_ch < 1:
        raise ValueError('--latent-ch 必须 >= 1')
    if args.hidden % 16 != 0:
        raise ValueError(f'--hidden 必须是 16 的倍数(matmul 对齐), 实际 {args.hidden}')

    torch.manual_seed(args.seed)
    random.seed(args.seed)
    np.random.seed(args.seed)

    latents = nn.ParameterList()
    for s in levels:
        lw, lh = nf.level_size(tex_w, tex_h, s)
        lat = nn.Parameter(torch.empty(1, latent_ch, lh, lw))
        with torch.no_grad():
            lat.uniform_(0.0, 1.0)
        latents.append(lat)

    in_ch = latent_ch * len(levels)
    mlp = NtcMlp(in_ch, out_ch, args.hidden)

    opt = torch.optim.Adam([
        {'params': list(latents.parameters()), 'lr': args.lr},
        {'params': mlp.parameters(), 'lr': args.lr * 2.0},
    ])
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(
        opt, T_max=max(1, args.steps), eta_min=args.lr * 0.02)

    target_flat = target.view(out_ch, -1)          # (C, N)
    total = tex_w * tex_h
    n_batch = min(args.batch, total)

    # 按通道 std 归一的权重: 稀疏 mask 通道(零占比 >90%)不加权就会被零区淹没,
    # 网络的最优解直接退化成"整通道输出常数"。std 设下限防除零, 再除以均值控制权重比。
    #
    # 常数通道(如全黑的 RGB.B)必须 **权重置零**, 不能当成"std 极小所以权重极大"。
    # 它的目标恒为 0, 要拟合就只能把 sigmoid 前值推到 -inf, 带动共享的隐层一起发散,
    # 实测: 4000 步 / 256² 的 m01 材质集上 RGB.R/G 被拖到恒 0
    # (PSNR 19.5/15.7 dB, 还不如直接预测均值), 而它们的真实权重本来只有 0.31/0.18。
    raw_std = target_flat.std(dim=1, unbiased=False)
    live = raw_std > 1.5 / 255.0
    if not bool(live.any()):
        # 全常数输入(例如全黑贴图): 没有任何通道需要训练, 不能走到下面的 mean()(空张量是 nan)
        raise SystemExit('[error] 所有通道都是常数(<=1.5/255), 没有可训练内容; 这种贴图不应该做 NTC')
    std = raw_std.clamp_min(1.5 / 255.0)
    ch_w = torch.where(live, 1.0 / std, torch.zeros_like(std))
    ch_w = ch_w / ch_w[live].mean().clamp_min(1e-6)
    # 上限防单通道垄断: mask 类通道 std 很小但信息量大, 不限就会抢走全部容量
    ch_w = ch_w.clamp(max=4.0)
    print('[train] channel weights: ' +
          ' '.join(f'{v:.2f}{"*" if not l else ""}' for v, l in zip(ch_w.tolist(), live.tolist())) +
          '  (* = 常数通道, 不参与损失)')

    t0 = time.time()
    log_every = max(1, args.steps // 20)
    for step in range(args.steps):
        # 均匀随机采样像素, 天然覆盖到边界(边界才体现 border padding)
        idx = torch.randint(0, total, (n_batch,), dtype=torch.int64)
        px = (idx % tex_w).float()
        py = (idx // tex_w).float()

        pred = mlp(sample_pyramid(latents, px, py, tex_w, tex_h, args.quantize))
        gt = target_flat[:, idx].transpose(0, 1)          # (N,C)

        loss = (((pred - gt) ** 2) * ch_w).mean()
        opt.zero_grad(set_to_none=True)
        loss.backward()
        opt.step()
        if args.project_latent:
            # 投影式约束: 每步把 latent 拉回 [0,1]。与只在前向 clamp 的差别在于
            # 梯度不会断 —— 否则漂出去的 texel 永久停在界外(实测 17% 左右),
            # 导出时被压成 0/1, 那些特征维度就再也调不动了。
            with torch.no_grad():
                for lat in latents:
                    lat.clamp_(0.0, 1.0)
        sched.step()

        if step % log_every == 0 or step == args.steps - 1:
            with torch.no_grad():
                per_ch = (((pred - gt) ** 2).mean(dim=0)).clamp_min(1e-12)
                psnrs = 10.0 * torch.log10(1.0 / per_ch)
                valid = psnrs[live]
                avg = float(valid.mean()) if valid.numel() else float(psnrs.mean())
            oor, vmin, vmax = latent_oor_stats(latents)
            print(f'[train] {step:5d}/{args.steps} loss={loss.item():.6f} '
                  f'psnr(batch avg, 剔除常数通道)={avg:6.2f} '
                  f'oor={oor * 100:5.2f}% lat=[{vmin:+.3f},{vmax:+.3f}] '
                  f'({time.time() - t0:6.1f}s)')

    diagnose_latents(latents, levels)

    return latents, mlp, tex_w, tex_h, out_ch


# ---------------------------------------------------------------- 评估 / 导出

@torch.no_grad()
def decode_full(latents, mlp, tex_w, tex_h, out_ch):
    """整图解码, 返回 (1,outCh,texH,texW)。与 GPU 同序: 量化 -> 插值 -> MLP。"""
    py = torch.arange(tex_h, dtype=torch.float32).repeat_interleave(tex_w)
    px = torch.arange(tex_w, dtype=torch.float32).repeat(tex_h)
    lat = sample_pyramid(latents, px, py, tex_w, tex_h, True)
    out = mlp(lat)
    return out.view(tex_h, tex_w, out_ch).permute(2, 0, 1).unsqueeze(0)


def metrics(decoded, target):
    """逐通道 PSNR。std 近乎为 0 的常数通道会给出 100+ dB 的假高分, 必须单独标出来。

    decoded 是 (1,C,H,W), target 是 (C,H,W) —— 两者维度不同, 不能共用同一个 dim 元组。
    """
    mse = ((decoded - target) ** 2).mean(dim=(0, 2, 3)).clamp_min(1e-12)
    psnr = 10.0 * torch.log10(1.0 / mse)
    std = target.std(dim=(1, 2), unbiased=False)
    # "直接输出均值"的 PSNR = std² 作为 MSE。这是判断模型到底学到东西了的底线:
    # 低于它就说明该通道还不如不学(常见于被其它通道拖死的退化状态)。
    baseline = 10.0 * torch.log10(1.0 / (std ** 2).clamp_min(1e-12))
    return {
        'psnr_per_ch': [round(float(v), 3) for v in psnr],
        'psnr_baseline_per_ch': [round(float(v), 3) for v in baseline],
        'gain_per_ch': [round(float(p - b), 3) for p, b in zip(psnr, baseline)],
        'std_per_ch': [round(float(v), 5) for v in std],
        'const_ch': [i for i, v in enumerate(std) if float(v) < 1.5 / 255.0],
        'psnr': round(float(psnr.mean()), 3),
        'mae': float((decoded - target).abs().mean()),
        'mse': float(((decoded - target) ** 2).mean()),
    }


def save_png(tensor, path, ch_count=3):
    """(C,H,W) 或 (1,C,H,W) 的 [0,1] -> 8bit PNG。只取前 min(3,C) 个通道。"""
    if tensor.dim() == 4:
        tensor = tensor[0]
    n = min(3, tensor.shape[0])
    arr = tensor[:n].permute(1, 2, 0).clamp(0, 1).numpy()
    if n == 1:
        arr = np.repeat(arr, 3, axis=2)
    Image.fromarray((arr * 255.0 + 0.5).astype(np.uint8), 'RGB').save(path)


def apply_const_channels(mlp, const_vals):
    """把常数通道改成"只有偏置"的神经元: 权重行置 0, 偏置取 logit(常数)。

    这些通道在训练里权重为 0, 从没收到过梯度, 输出会停在 sigmoid(0)=0.5,
    而调用方(比如 mask 通道)会把 0.5 当真值读走。必须显式改成常数。
    在导出 **之前** 改模型, 这样 metrics 报告的就是落盘后的真实数值。

    fc3.weight 形状是 [out, in], 所以要清的是**第 c 行**(该通道到全部隐单元的连接),
    写成 weight[:, c] 会清掉第 c 个隐单元对所有输出通道的权重 —— 常数通道既不常数,
    还会顺手废掉一个隐神经元。
    """
    if not const_vals:
        return
    with torch.no_grad():
        for c, v in const_vals.items():
            if c >= mlp.fc3.out_features:
                continue
            mlp.fc3.weight[c, :] = 0.0
            # 0.25/255 而不是 0.5/255: 解码侧是 v*255+0.5 取整, 0.25 落回字节 0,
            # 0.5 刚好落在取整边界上会变成 1。mask 通道差一个字节就是“有遮罩”。
            vv = min(1.0 - 0.25 / 255.0, max(0.25 / 255.0, float(v)))
            mlp.fc3.bias[c] = math.log(vv / (1.0 - vv))
    print('[export] constant channels written as bias-only: ' +
          ' '.join(f'ch{c}={v:.4f}' for c, v in sorted(const_vals.items())))


def export_ntc(latents, mlp, tex_w, tex_h, out_ch, levels, latent_ch, path):
    """按 ntc_format v2 的布局导出。

    每级 latent 独立做真实 BC4 编码(与训练内模拟同一套 min/max + 最近级定义),
    通道优先排列; 权重 [k][n] 行主序, 第一层补零到 kPadded 行, 末层补零到 outPadded 列。
    """
    k_padded, out_padded = nf.dims_for_matmul(latent_ch * len(levels), out_ch, mlp.fc1.out_features)

    blobs = []
    for lat, s in zip(latents, levels):
        lw, lh = nf.level_size(tex_w, tex_h, s)
        z = lat[0].clamp(0.0, 1.0).detach()
        planes = []
        for c in range(latent_ch):
            # 训练用 (C,H,W), 导出按行主序摊平
            vals = z[c].reshape(-1).tolist()
            planes.append(nf.bc4_encode_plane(vals, lw, lh))
        blobs.append(b''.join(planes))

    def to_kn(weight, in_pad, out_pad):
        # weight 形状 [out, in]; 文件要 [k][n]
        w = torch.zeros(in_pad, out_pad, dtype=torch.float32)
        w[:weight.shape[1], :weight.shape[0]] = weight.detach().t().float()
        return w.reshape(-1).tolist()

    hidden = mlp.fc1.out_features
    w1 = to_kn(mlp.fc1.weight, k_padded, hidden)
    w2 = to_kn(mlp.fc2.weight, hidden, hidden)
    w3 = to_kn(mlp.fc3.weight, hidden, out_padded)

    def pad_bias(bias, n):
        b = torch.zeros(n, dtype=torch.float32)
        b[:bias.shape[0]] = bias.detach().float()
        return b.tolist()

    b1 = pad_bias(mlp.fc1.bias, hidden)
    b2 = pad_bias(mlp.fc2.bias, hidden)
    b3 = pad_bias(mlp.fc3.bias, out_padded)

    data = nf.build_ntc(levels, blobs, (w1, w2, w3, b1, b2, b3),
                        tex_w, tex_h, out_ch, hidden)
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, 'wb') as f:
        f.write(data)
    return len(data)


# ---------------------------------------------------------------- main

def parse_levels(text):
    levels = [int(v) for v in text.split(',') if v.strip()]
    if not levels:
        raise ValueError('--latent-levels 不能为空')
    if any(v < 1 for v in levels):
        raise ValueError('--latent-levels 的倍率必须 >= 1')
    return sorted(set(levels))


def main():
    ap = argparse.ArgumentParser(description='NTC 训练 + 导出 .ntc (v2)')
    ap.add_argument('--image', action='append', default=None,
                    help='输入纹理, 可重复; 加 @gray 后缀表示按单通道读')
    ap.add_argument('--size', default='512',
                    help="0 = 跟随源图(不缩放); N = 长边上限(等比缩小, 永不放大); WxH = 精确尺寸")
    ap.add_argument('--latent-levels', default='4,8,16,32',
                    help='latent 金字塔的降采样倍率, 逗号分隔')
    ap.add_argument('--latent-ch', type=int, default=4)
    ap.add_argument('--hidden', type=int, default=64)
    ap.add_argument('--steps', type=int, default=16000)
    ap.add_argument('--batch', type=int, default=32768)
    ap.add_argument('--lr', type=float, default=5e-3)
    ap.add_argument('--seed', type=int, default=0)
    ap.add_argument('--quantize', type=int, default=1,
                    help='1 = 训练内模拟 BC4(QAT), 0 = 只在导出时压')
    ap.add_argument('--project-latent', type=int, default=0,
                    help='1 = 每步把 latent 投影回 [0,1](梯度不断); 0 = 只在前向 clamp')
    ap.add_argument('--out', default='cache/temp/ntc/material.ntc')
    args = ap.parse_args()

    if args.image is None:
        args.image = ['content/project_factory/belica/textures/T_Belica_Face_RGB.tga']
    args.out = resolve_path(args.out)
    args.size = parse_size(args.size)
    args.levels = parse_levels(args.latent_levels)
    args.quantize = bool(args.quantize)
    args.project_latent = bool(args.project_latent)

    torch.set_num_threads(max(1, (os.cpu_count() or 4) - 1))

    target, sources = load_set(args.image, args.size)
    print(f'[data] {len(sources)} file(s), {target.shape[0]} channels, '
          f'{target.shape[2]}x{target.shape[1]}')

    latents, mlp, tex_w, tex_h, out_ch = train(args, target)

    # 常数通道(全零/全一)不参与训练, 导出前用偏置精确重建
    ch_flat = target.reshape(out_ch, -1)
    ch_std = ch_flat.std(dim=1, unbiased=False)
    ch_mean = ch_flat.mean(dim=1)
    const_vals = {i: float(v) for i, v in enumerate(ch_mean.tolist())
                  if float(ch_std[i]) <= 1.5 / 255.0}
    apply_const_channels(mlp, const_vals)

    decoded = decode_full(latents, mlp, tex_w, tex_h, out_ch)
    m = metrics(decoded, target)

    stem = os.path.splitext(args.out)[0]
    nbytes = export_ntc(latents, mlp, tex_w, tex_h, out_ch,
                        args.levels, args.latent_ch, args.out)
    save_png(target, stem + '_target.png')
    save_png(decoded, stem + '_decoded.png')

    lat_dims = [nf.level_size(tex_w, tex_h, s) for s in args.levels]
    oor_frac, _, _ = latent_oor_stats(latents)
    bits = nf.bpp(tex_w, tex_h, args.levels, args.latent_ch, args.hidden, out_ch)
    valid = [v for i, v in enumerate(m['psnr_per_ch']) if i not in set(m['const_ch'])]
    gain = [v for i, v in enumerate(m['gain_per_ch']) if i not in set(m['const_ch'])]
    report = {
        'images': sources, 'size': [tex_w, tex_h], 'out_ch': out_ch,
        'levels': args.levels, 'latent_ch': args.latent_ch,
        'latent_dims': [list(d) for d in lat_dims],
        'hidden': args.hidden, 'quantize': args.quantize,
        'steps': args.steps, 'seed': args.seed, 'bytes': nbytes,
        'latent_oor_frac': round(oor_frac, 5),
        'bpp_per_channel': round(bits, 4),
        'psnr_per_ch': m['psnr_per_ch'], 'std_per_ch': m['std_per_ch'],
        'psnr_baseline_per_ch': m['psnr_baseline_per_ch'],
        'gain_per_ch': m['gain_per_ch'],
        'const_ch': m['const_ch'],
        'psnr_mean_all': m['psnr'],
        'psnr_mean_valid': round(sum(valid) / len(valid), 3) if valid else None,
        'gain_mean_valid': round(sum(gain) / len(gain), 3) if gain else None,
        'mae': round(m['mae'], 5), 'mse': m['mse'],
    }
    with open(stem + '.json', 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=2)

    print(f'[done] {args.out}: {nbytes} bytes, bpp={bits:.4f}/ch, '
          f'PSNR valid-mean={report["psnr_mean_valid"]} dB (gain over mean-predictor '
          f'{report["gain_mean_valid"]:+} dB, const ch excluded: {m["const_ch"]})')
    # 常数通道的 baseline 是 1/std² 限幅到 1e-12 算出来的 120 dB, 拿它比 gain 没有意义,
    # 打上 * 标记提醒读者这三列对它是噪声
    const = set(m['const_ch'])
    print('       per-ch PSNR / baseline / gain (* = const): ' +
          ' '.join(f'{p:.1f}/{b:.1f}/{g:+.1f}{"*" if i in const else ""}'
                   for i, (p, b, g) in enumerate(zip(m['psnr_per_ch'],
                                                    m['psnr_baseline_per_ch'],
                                                    m['gain_per_ch']))))
    print(f'[done] preview: {stem}_decoded.png / {stem}_target.png')


if __name__ == '__main__':
    main()
