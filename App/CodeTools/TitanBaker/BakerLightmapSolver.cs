using System;

namespace EngineNS.Bricks.Bake.Worker
{
    /// <summary>
    /// LightmapDirect 参考 CPU 求解器：对每个 texel 只计算直接光（不含间接光）。
    /// 输出的是辐照度 E = Σ L_i * cosθ（未除 π、未乘 albedo），后续接入材质后由着色侧换算。
    /// 约定：
    ///   - Directional/Spot 的 Direction 为光线前进方向（阳光从太阳射向场景），场景点指向光源的方向 L = -Direction（Spot 按球面锥角计算）；
    ///   - Point/Spot 采用平方反比衰减，Range > 0 时叠加窗口函数 (1 - (d/R)^4)^2，d >= Range 截断；
    ///   - 阴影射线为硬阴影（只被 CastShadow=true 的实例遮挡），起点沿法线偏移 RayBias 避免自相交。
    /// </summary>
    public sealed class BakerDirectLightSolver
    {
        const float DirectionalShadowDistance = 1e30f;

        private readonly BakerScene mScene;
        private readonly BakerTracer mTracer;

        public BakerDirectLightSolver(BakerScene scene, BakerTracer tracer)
        {
            mScene = scene ?? throw new ArgumentNullException(nameof(scene));
            mTracer = tracer ?? throw new ArgumentNullException(nameof(tracer));
        }

        /// <summary>求解整个 LightmapDirect 请求：按 texel 顺序输出图集坐标与辐照度。</summary>
        public BakerBakeResult Bake(BakerBakeRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (request.TaskKind != EBakerTaskKind.LightmapDirect)
                throw new NotSupportedException($"BakerDirectLightSolver only handles LightmapDirect, got {request.TaskKind}");
            request.Validate();

            var result = BakerBakeResult.CreateFor(request);
            float rayBias = request.Lightmap.RayBias;
            for (int i = 0; i < request.LightmapTexels.Count; i++)
            {
                var texel = request.LightmapTexels[i];
                result.LightmapResults.Add(new BakerLightmapIrradiance
                {
                    X = texel.X,
                    Y = texel.Y,
                    Irradiance = ShadeTexel(texel.Position, texel.Normal, rayBias),
                });
            }
            return result;
        }

        /// <summary>计算单个表面采样点（位置 + 法线，场景局部空间）的直接光辐照度。</summary>
        public BakerVec3 ShadeTexel(BakerVec3 position, BakerVec3 normal, float rayBias)
        {
            var n = BakerMath.Normalize(normal);
            if (BakerMath.LengthSq(n) <= 0.5f)
                return new BakerVec3(0, 0, 0);
            if (rayBias < 0.0f)
                rayBias = 0.0f;

            BakerVec3 sum = new BakerVec3(0, 0, 0);
            for (int i = 0; i < mScene.Lights.Count; i++)
            {
                var light = mScene.Lights[i];
                if (light == null || light.Intensity <= 0.0f)
                    continue;

                BakerVec3 dirToLight;
                float attenuation = 1.0f;
                float shadowDistance = DirectionalShadowDistance;
                switch (light.Kind)
                {
                    case EBakerLightKind.Directional:
                        {
                            var travel = BakerMath.Normalize(light.Direction);
                            if (BakerMath.LengthSq(travel) <= 1e-12f)
                                continue;
                            dirToLight = BakerMath.Mul(travel, -1.0f);
                            break;
                        }
                    case EBakerLightKind.Point:
                    case EBakerLightKind.Spot:
                        {
                            var toLight = BakerMath.Sub(light.Position, position);
                            float distSq = BakerMath.LengthSq(toLight);
                            if (distSq <= 1e-12f)
                                continue;
                            float dist = (float)Math.Sqrt(distSq);
                            if (light.Range > 0.0f && dist >= light.Range)
                                continue;
                            dirToLight = BakerMath.Mul(toLight, 1.0f / dist);
                            attenuation = 1.0f / distSq;
                            if (light.Range > 0.0f)
                            {
                                float t = dist / light.Range;
                                float t2 = t * t;
                                float w = 1.0f - t2 * t2;
                                attenuation *= w * w;
                            }
                            if (light.Kind == EBakerLightKind.Spot)
                            {
                                var spotDir = BakerMath.Normalize(light.Direction);
                                if (BakerMath.LengthSq(spotDir) <= 1e-12f)
                                    continue;
                                // 光源前进方向与「光源->表面」同向；cosAngle = dot(-L, spotDir)
                                float cosAngle = -BakerMath.Dot(dirToLight, spotDir);
                                float outer = light.OuterConeCos;
                                float inner = light.InnerConeCos;
                                if (cosAngle <= outer)
                                    continue;
                                if (cosAngle < inner && inner > outer)
                                {
                                    float k = (cosAngle - outer) / (inner - outer);
                                    attenuation *= k * k * (3.0f - 2.0f * k);
                                }
                            }
                            shadowDistance = dist;
                            break;
                        }
                    default:
                        continue;
                }

                float ndotl = BakerMath.Dot(n, dirToLight);
                if (ndotl <= 0.0f)
                    continue;

                var shadowOrigin = BakerMath.AddScaled(position, n, rayBias);
                float shadowMax = shadowDistance;
                if (!float.IsInfinity(shadowDistance))
                    shadowMax = Math.Max(0.0f, shadowDistance - rayBias);
                if (shadowMax > 0.0f)
                {
                    var shadowRay = new BakerProbeRay(shadowOrigin, dirToLight, 0.0f, shadowMax);
                    if (mTracer.IntersectShadow(shadowRay).Hit)
                        continue;
                }

                float scale = light.Intensity * attenuation * ndotl;
                sum = BakerMath.Add(sum, BakerMath.Mul(light.Color, scale));
            }
            return sum;
        }
    }
}
