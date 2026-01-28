using Unity.Mathematics;

namespace EcoSim
{
    /// <summary>
    /// [v19.0] 物理效果计算库
    /// 提供：引力、爆炸、击退等向量计算
    /// </summary>
    public static class PhysicsEffectUtils
    {
        // 计算击飞/爆炸力向量
        public static float3 CalculateExplosionForce(float3 targetPos, float3 explosionCenter, float force, float radius, float upliftModifier)
        {
            float3 dir = targetPos - explosionCenter;
            float dist = math.length(dir);
            if (dist > radius) return float3.zero;

            if (dist < 0.001f) dir = new float3(0, 1, 0);
            else dir = math.normalize(dir);

            float attenuation = 1.0f - (dist / radius);

            // 水平推力
            float3 finalForce = dir * (force * attenuation);

            // 垂直升力 (决定抛射角)
            // UpliftModifier 越大，飞得越高，水平击退越小
            if (upliftModifier > 0)
            {
                // 简单的叠加 Y 分量
                finalForce.y += force * upliftModifier * attenuation;
            }
            else
            {
                // 如果没有 Uplift，稍微给一点点 Y 防止贴地摩擦太强，或者完全为 0 做纯击退
                finalForce.y += 1.0f;
            }

            return finalForce;
        }

        // 2. 计算引力旋涡 (Vortex / Black Hole)
        // negative force = 吸力, positive = 斥力
        public static float3 CalculateVortexForce(float3 targetPos, float3 vortexCenter, float force, float radius, float maxSpeed)
        {
            float3 dir = vortexCenter - targetPos; // 指向中心
            float dist = math.length(dir);

            if (dist > radius || dist < 0.1f) return float3.zero;

            dir = math.normalize(dir);

            // 引力模型：距离越远吸力越大(拉回来)，或者距离越近吸力越大(黑洞)
            // 这里用平方反比模拟黑洞：近处吸力极大
            float strength = force * (1.0f - (dist / radius));

            // 叠加切向力 (让它旋转起来)
            // 切向向量 = Cross(Up, Dir)
            float3 tangent = math.cross(new float3(0, 1, 0), dir);

            float3 finalForce = (dir * strength) + (tangent * (strength * 0.5f));

            return finalForce;
        }

        // 3. 计算击倒状态 (Knockdown)
        // 这是一个状态设置器，不产生位移，只产生状态
        public static void ApplyKnockdown(ref EntityState state, float duration)
        {
            if (state.IsSuperArmor) return; // 霸体免疫

            state.PhysState = PhysicsState.Knockdown;
            state.PhysStateTimer = duration;
            state.CurrentAction = ActionType.Idle; // 打断施法
            // 清空寻路
            // (注意：这里只能改 State，Job 里需要配套清理 Nav)
        }
    }
}
