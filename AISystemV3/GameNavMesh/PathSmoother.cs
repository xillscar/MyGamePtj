using Unity.Mathematics;
using Unity.Collections;

namespace EcoSim
{
    public static class PathSmoother
    {
        // 贝塞尔曲线采样精度 (每米生成多少个点)
        private const float Resolution = 2.0f;
        // 拐角切角距离 (离拐点多远开始拐弯)
        private const float CornerDistance = 1.5f;

        /// <summary>
        /// 将原始的折线路径平滑化
        /// </summary>
        /// <param name="rawPath">NavMeshQuery 算出的原始路径点</param>
        /// <param name="smoothPath">输出的平滑路径容器</param>
        public static void SmoothPath(ref NativeList<float3> rawPath, ref NativeList<float3> smoothPath)
        {
            smoothPath.Clear();

            // 路径点太少，不需要平滑，直接拷贝
            if (rawPath.Length < 3)
            {
                for (int i = 0; i < rawPath.Length; i++) smoothPath.Add(rawPath[i]);
                return;
            }

            // 添加起点
            smoothPath.Add(rawPath[0]);

            // 遍历所有中间拐点 (从第1个点到倒数第2个点)
            for (int i = 1; i < rawPath.Length - 1; i++)
            {
                float3 prev = rawPath[i - 1];
                float3 curr = rawPath[i];
                float3 next = rawPath[i + 1];

                // 计算向量
                float3 toPrev = math.normalize(prev - curr);
                float3 toNext = math.normalize(next - curr);

                // 1. 确定进入点 (Start Tangent)
                // 取 CornerDistance 和 实际线段长度的一半 之间的较小值，防止两个拐角重叠
                float distPrev = math.distance(prev, curr);
                float distIn = math.min(CornerDistance, distPrev * 0.45f);
                float3 pIn = curr + toPrev * distIn;

                // 2. 确定离开点 (End Tangent)
                float distNext = math.distance(next, curr);
                float distOut = math.min(CornerDistance, distNext * 0.45f);
                float3 pOut = curr + toNext * distOut;

                // 3. 既然我们要切角，就不需要把原始拐点 B 加入列表了
                // 我们在 pIn 和 pOut 之间生成贝塞尔曲线

                // 添加直线段：从 上一段终点 -> pIn
                // 注意：这里简单的 add pIn 即可，因为 Steering 会自动走直线
                smoothPath.Add(pIn);

                // 4. 生成曲线点 (Bezier)
                // 计算曲线长度估值
                float curveLen = math.distance(pIn, curr) + math.distance(curr, pOut);
                int segments = (int)(curveLen * Resolution);
                if (segments < 3) segments = 3; // 至少3段

                for (int j = 1; j <= segments; j++)
                {
                    float t = j / (float)segments;
                    // 二次贝塞尔公式: (1-t)^2 * P0 + 2(1-t)t * P1 + t^2 * P2
                    float3 curvePoint = GetBezierPoint(t, pIn, curr, pOut);
                    smoothPath.Add(curvePoint);
                }
            }

            // 添加终点
            smoothPath.Add(rawPath[rawPath.Length - 1]);
        }

        private static float3 GetBezierPoint(float t, float3 p0, float3 p1, float3 p2)
        {
            float u = 1 - t;
            float tt = t * t;
            float uu = u * u;
            // p0=起点, p1=控制点(原拐角), p2=终点
            return (uu * p0) + (2 * u * t * p1) + (tt * p2);
        }
    }
}
