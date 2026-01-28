using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace EcoSim
{
    [BurstCompile]
    public struct ExplosionResolutionJob : IJob
    {
        public NativeQueue<ExplosionEvent> ExplosionQueue;
        public NativeArray<EntityState> States;

        [ReadOnly] public NativeArray<SpatialBucket> SpatialBuckets;
        [ReadOnly] public NativeArray<int> SortedIndices;
        public int GridWidth;
        public float CellSize;

        public void Execute()
        {
            while (ExplosionQueue.TryDequeue(out ExplosionEvent e))
            {
                // 1. 确定搜索范围
                int minX = (int)math.floor((e.Position.x - e.Radius) / CellSize);
                int maxX = (int)math.floor((e.Position.x + e.Radius) / CellSize);
                int minZ = (int)math.floor((e.Position.z - e.Radius) / CellSize);
                int maxZ = (int)math.floor((e.Position.z + e.Radius) / CellSize);

                for (int x = minX; x <= maxX; x++)
                {
                    for (int z = minZ; z <= maxZ; z++)
                    {
                        int safeX = x + 10000;
                        int safeZ = z + 10000;
                        int hash = (safeX * 73856093) ^ (safeZ * 19349663);
                        hash = math.abs(hash) % GridWidth;

                        var bucket = SpatialBuckets[hash];
                        if (bucket.Count == 0) continue;

                        int start = bucket.StartIndex;
                        int end = start + bucket.Count;

                        for (int i = start; i < end; i++)
                        {
                            int entityIndex = SortedIndices[i];
                            var state = States[entityIndex];

                            if (state.CurrentAction == ActionType.Dead) continue;
                            if (state.IsSuperArmor) continue; // 霸体免疫爆炸控制

                            float3 forceVec = float3.zero;

                            // 2. 计算力向量
                            if (e.Type == ForceType.Impulse)
                            {
                                // 爆炸 / 击退
                                forceVec = PhysicsEffectUtils.CalculateExplosionForce(
                                    state.Position,
                                    e.Position,
                                    e.Force,
                                    e.Radius,
                                    e.Uplift
                                );
                            }
                            else if (e.Type == ForceType.Attraction)
                            {
                                // 旋涡 / 黑洞 (吸力通常不改变物理状态为 Launched，只是拉扯)
                                forceVec = PhysicsEffectUtils.CalculateVortexForce(
                                    state.Position,
                                    e.Position,
                                    e.Force,
                                    e.Radius,
                                    e.Force * 2.0f
                                );
                            }

                            // 3. 应用力与状态
                            if (math.lengthsq(forceVec) > 0.1f)
                            {
                                // 累加力
                                state.ExternalForce += forceVec;

                                // [v21.1 FIX START] 更新状态逻辑
                                // 只有 Impulse 类型的力才会导致物理状态切换 (黑洞吸力通常只改变位置)
                                if (e.Type == ForceType.Impulse)
                                {
                                    // 强制打断动作
                                    state.CurrentAction = ActionType.Idle;

                                    if (e.Uplift > 0.1f)
                                    {
                                        // 有明显的升力 -> 击飞 (Launched)
                                        // 规则：抛物线飞行，低阻尼，受重力
                                        state.PhysState = PhysicsState.Launched;
                                        // 保护时间，防止刚离地就被判定落地
                                        state.PhysStateTimer = 0.2f;
                                    }
                                    else
                                    {
                                        // 纯水平力 -> 击退 (Sliding)
                                        // 规则：地面滑行，高阻尼，无重力
                                        // 如果当前已经是 Launched (空中被炸)，则保持 Launched，否则设为 Sliding
                                        if (state.PhysState != PhysicsState.Launched && state.PhysState != PhysicsState.Floating)
                                        {
                                            state.PhysState = PhysicsState.Sliding;
                                            state.PhysStateTimer = 0.5f; // 滑行硬直时间
                                        }
                                    }
                                }
                                // [v21.1 FIX END]

                                States[entityIndex] = state; // 写回
                            }
                        }
                    }
                }
            }
        }
    }
}
