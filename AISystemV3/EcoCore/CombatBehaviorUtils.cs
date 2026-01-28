using Unity.Mathematics;
using Unity.Burst;

namespace EcoSim
{
    /// <summary>
    /// [v16.2 NEW] 战斗走位数学库
    /// 负责计算具体的 TargetPosition
    /// </summary>
    public static class CombatBehaviorUtils
    {
        /// <summary>
        /// 计算最终的战术目标点
        /// </summary>
        public static float3 CalculateTacticalPosition(
            float3 myPos,
            float3 targetPos,
            float targetRadius,
            CombatStrategy strategy,
            MovementPattern pattern,
            float skillRange,
            float dt,
            ref float timer,      // 引用传递，用于更新内部计时
            ref int strafeDir,    // 引用传递，用于更新方向
            int entityUID,         // 用于随机种子
            bool isMeleeVsMelee
        )
        {
            // 1. 更新通用计时器
            timer += dt;

            // 2. 根据 Strategy 确定 "基准距离" 和 "基准方向"
            float3 toTarget = targetPos - myPos;
            float dist = math.length(toTarget);
            float3 fwd = math.normalize(toTarget); // 指向敌人


            // 处理重叠
            if (dist < 0.01f) { fwd = new float3(0, 0, 1); dist = 0.01f; }

            float3 right = math.cross(new float3(0, 1, 0), fwd); // 右向量

            float3 baseTarget = targetPos;
            bool isRetreating = false;

            // [v16.3 优化] 近战死循环破解 (Anti-Circle Logic)
            // -----------------------------------------------------
            if (isMeleeVsMelee && dist < 2.0f) // 只有贴身肉搏时才触发
            {
                // 策略 A: 僵持 (Clinch)
                // 利用 Timer 的正弦波，每隔一段时间产生一个 "停顿期"
                // 比如：动3秒，停1秒。这能打破连续的绕圈。
                float clinchCycle = math.sin(timer * 2.0f); // 周期约 3秒
                if (clinchCycle > 0.8f) // 峰值区间 (约占20%时间)
                {
                    return myPos; // 站定不动 (模拟角力/格挡)
                }

                // 策略 B: 强制直线 (Ram)
                // 如果本来是 Orbit，但在近距离下，有一定概率强行改为 Linear
                // 使用 entityUID 作为确定性随机源，保证两个人只有一个变，或者都变
                bool forceLinear = ((entityUID + (int)timer) % 10 < 3); // 30% 概率

                if (forceLinear)
                {
                    // 直接怼脸，不带任何侧向偏移
                    return targetPos - fwd * 0.5f;
                }
            }

            // --- 宏观战略层: 确定基准点 (Base Target) ---
            switch (strategy)
            {
                case CombatStrategy.Assault:
                    // 目标是敌人中心 (稍微留一点距离防止穿模)
                    baseTarget = targetPos - fwd * (targetRadius * 0.5f);
                    break;

                case CombatStrategy.Skirmish:
                    // 目标是射程边缘 (0.8 ~ 0.9 倍射程)
                    baseTarget = targetPos - fwd * (skillRange * 0.85f);
                    break;

                case CombatStrategy.Kite:
                    // 反向跑
                    isRetreating = true;
                    if (dist < skillRange)
                        baseTarget = myPos - fwd * 5.0f; // 还没拉开，继续跑
                    else
                        baseTarget = myPos; // 拉开了，停下（或转为攻击）
                    break;

                case CombatStrategy.Turtle:
                    // 原地不动 (或者极小范围挪动)
                    return myPos;

                case CombatStrategy.Intercept:
                    // 简化版：假设对方不动，等同于 Assault
                    baseTarget = targetPos;
                    break;

                case CombatStrategy.Bait:
                    // 诱敌：周期性进退
                    // 2秒进，2秒退
                    float cycle = math.sin(timer * 1.5f);
                    if (cycle > 0) baseTarget = targetPos - fwd * (skillRange * 0.5f); // 进
                    else baseTarget = myPos - fwd * 3.0f; // 退
                    break;
            }

            // --- 微观走位层: 在基准点上叠加偏移 (Offset) ---

            // 如果是在单纯逃跑，通常不需要复杂的几何花样，除非是 ZigZag
            if (isRetreating && pattern != MovementPattern.ZigZag)
            {
                return baseTarget;
            }

            float3 finalPos = baseTarget;

            // 随机种子用于产生个体差异
            float randomOffset = (entityUID % 100) * 0.01f;

            switch (pattern)
            {
                case MovementPattern.Linear:
                    // 朴实无华，不做修正
                    break;

                case MovementPattern.Orbit:
                    // 原有: finalPos = baseTarget + right * (strafeDir * 3.0f);

                    // 优化: 近战绕圈时，不要纯切向，要带一点向心的倾向
                    // 否则两个人都会越绕越远，或者在切线上无限追逐
                    if (dist < 1.0f)
                    {
                        // 如果太近，带一点后撤 (Spiraling Out) 以便再次冲锋
                        finalPos = baseTarget + right * (strafeDir * 2.0f) - fwd * 0.5f;
                    }
                    else
                    {
                        // 如果距离适中，正常绕
                        finalPos = baseTarget + right * (strafeDir * 2.0f);
                    }
                    break;

                case MovementPattern.ZigZag:
                    // 之字形：高频左右摆动
                    // Frequency = 3.0, Amplitude = 1.5
                    float zig = math.sin((timer + randomOffset) * 5.0f) * 1.5f;
                    finalPos = baseTarget + right * zig;
                    break;

                case MovementPattern.Pendulum:
                    // 钟摆：低频大范围摆动 (扇形)
                    // 像雨刷器一样
                    float pen = math.sin((timer + randomOffset) * 1.0f) * 4.0f;
                    finalPos = baseTarget + right * pen;
                    break;

                case MovementPattern.Spiral:
                    // 螺旋：Orbit + 距离缩放
                    // 这里的基准点已经在缩放了(由 Strategy 决定)，只需叠加 Orbit
                    if (strafeDir == 0) strafeDir = 1;
                    finalPos = baseTarget + right * (strafeDir * 2.0f);
                    break;

                case MovementPattern.Hook:
                    // 侧切钩子：先直走，最后阶段侧移
                    // 利用距离判断阶段
                    if (dist < 5.0f) // 接近了
                    {
                        if (strafeDir == 0) strafeDir = (entityUID % 2 == 0) ? 1 : -1;
                        finalPos = baseTarget + right * (strafeDir * 3.0f);
                    }
                    break;

                case MovementPattern.Chaos:
                    // 随机噪点 (Perlin Noise 模拟)
                    // 这里用简单的 Sin/Cos 模拟噪声
                    float nX = math.sin(timer * 3.0f + entityUID);
                    float nZ = math.cos(timer * 4.7f + entityUID);
                    finalPos = baseTarget + new float3(nX, 0, nZ) * 2.0f;
                    break;
            }


            // [v16.4 修正] 强制距离约束
            // 确保计算出的 finalPos 距离 targetPos 至少有 (Radius + TargetRadius) 的距离

            float minCombatDist = 1.5f; // 0.5(我) + 0.5(他) + 0.2(空隙)

            float3 finalToTarget = targetPos - finalPos;
            float finalDist = math.length(finalToTarget);

            // 如果计算出的点太靠前了 (比如 Assault 策略)
            if (finalDist < minCombatDist)
            {
                // 把它拉回来
                // 新位置 = 目标位置 - 方向 * 最小距离
                float3 dirBack = (finalDist < 0.001f) ? fwd : math.normalize(finalToTarget);
                finalPos = targetPos - dirBack * minCombatDist;
            }


            return finalPos;
        }

        /// <summary>
        /// [Helper] 根据职业和性格选择最佳策略组合
        /// </summary>
        public static void SelectCombatBehavior(
            int unitClass,
            float aggressiveness,
            float survivalInstinct,
            float threatScore,
            float skillRange,
            bool isRangedSkill,
            ref CombatStrategy outStrategy,
            ref MovementPattern outPattern,
            ref int strafeDir,
            ref Unity.Mathematics.Random rng
        )
        {
            // 1. 决定大战略 (Strategy)
            // -----------------------

            // 极度危险 -> 必须风筝/逃跑
            if (threatScore > 80.0f || (survivalInstinct > 0.8f && threatScore > 40.0f))
            {
                outStrategy = CombatStrategy.Kite;
            }
            // 远程职业
            else if (isRangedSkill)
            {
                // 好战者 -> Skirmish (压在射程边缘打)
                if (aggressiveness > 0.6f) outStrategy = CombatStrategy.Skirmish;
                // 胆小者 -> Kite (只要靠近就跑)
                else if (survivalInstinct > 0.6f) outStrategy = CombatStrategy.Kite;
                // 普通 -> Skirmish
                else outStrategy = CombatStrategy.Skirmish;
            }
            // 近战职业
            else
            {
                // 坦克/重装 -> Turtle 或 Assault
                if (unitClass == 2) // 假设2是坦克
                    outStrategy = (threatScore > 50) ? CombatStrategy.Turtle : CombatStrategy.Assault;
                else
                    outStrategy = CombatStrategy.Assault;
            }

            // 2. 决定微观走位 (Pattern)
            // -----------------------
            // 基于随机性 + 职业风格

            float roll = rng.NextFloat();

            if (outStrategy == CombatStrategy.Kite)
            {
                // 逃跑时，大部分直跑，少部分蛇皮
                outPattern = (roll < 0.7f) ? MovementPattern.Linear : MovementPattern.ZigZag;
            }
            else if (outStrategy == CombatStrategy.Assault)
            {
                // 冲锋时
                if (unitClass == 1) // 刺客
                    outPattern = MovementPattern.Hook; // 侧切
                else if (aggressiveness > 0.8f)
                    outPattern = MovementPattern.Linear; // 狂战士直冲
                else
                    outPattern = MovementPattern.Spiral; // 螺旋逼近
            }
            else // Skirmish / Turtle
            {
                // 对峙时
                if (roll < 0.4f) outPattern = MovementPattern.Orbit; // 绕圈
                else if (roll < 0.7f) outPattern = MovementPattern.Pendulum; // 左右晃
                else outPattern = MovementPattern.Chaos; // 瞎逛
            }

            // 初始化方向 (如果还没初始化)
            if (strafeDir == 0) strafeDir = (rng.NextBool() ? 1 : -1);
        }
    }
}
