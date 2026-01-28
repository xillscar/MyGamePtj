using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Experimental.AI;

namespace EcoSim
{
    // ===================================================================================
    // VERSION v6.4 VOXEL + HYBRID - ProjectileMoveJob
    // 功能: 
    // 1. 支持体素地形射线检测 (Voxel Raymarching) - 适用于可破坏地形
    // 2. 保留 NavMesh 射线检测 (NavMesh Raycast) - 适用于标准静态地形
    // 3. 统一处理动态单位和资源碰撞
    // ===================================================================================
    [BurstCompile]
    public unsafe struct ProjectileMoveJob : IJobParallelFor
    {
        public NativeArray<ProjectileEntity> Projectiles;
        [ReadOnly] public NativeArray<EntityState> UnitStates;

        // --- 模式开关 ---
        public bool UseVoxelPhysics; // true=体素模式, false=NavMesh模式

        // --- 1. 体素数据 (Voxel Data) ---
        // 假设地图是平铺的 3D 数组: index = x + y*Width + z*Width*Height
        // 0 = 空气, >0 = 实心
        [ReadOnly] public NativeArray<byte> VoxelMap;
        public int3 MapSize;    // (Width, Height, Depth)
        public float VoxelSize; // 例如 1.0f

        // --- 2. NavMesh 数据 (Standard Data) ---
        [NativeDisableUnsafePtrRestriction] public NavMeshQuery* Queries;
        public float3 Extents;

        // --- 3. 动态单位网格 (Dynamic Unit Grid) ---
        [ReadOnly] public NativeArray<SpatialBucket> SpatialBuckets;
        [ReadOnly] public NativeArray<int> SortedIndices;
        public int GridWidth;
        public float CellSize;

        // --- 4. 资源网格 (Resource Grid) ---
        [ReadOnly] public NativeArray<SpatialBucket> ResourceBuckets;
        [ReadOnly] public NativeArray<int> ResourceSortedIndices;
        [ReadOnly] public NativeArray<ResourceNode> ResourcesDB;

        // --- 输出队列 ---
        public NativeQueue<AttackEvent>.ParallelWriter AttackQueue;
        public NativeQueue<int>.ParallelWriter HitEffectQueue;

        public float Dt;

        public void Execute(int index)
        {
            var p = Projectiles[index];
            if (!p.IsActive) return;

            // ----------------------------------------------------------
            // A. 生命周期与追踪 (Life & Homing)
            // ----------------------------------------------------------
            p.LifeTime -= Dt;
            if (p.LifeTime <= 0) { p.IsActive = false; Projectiles[index] = p; return; }

            if (p.IsHoming && p.TargetID != -1 && p.TargetID < UnitStates.Length)
            {
                var targetState = UnitStates[p.TargetID];
                if (targetState.CurrentAction != ActionType.Dead)
                    p.TargetPos = targetState.Position + new float3(0, 1.0f, 0);
            }

            float3 toTarget = p.TargetPos - p.Position;
            if (p.IsHoming && p.TurnRate > 0)
            {
                float3 desiredDir = math.normalize(toTarget);
                float3 currentDir = math.normalize(p.Velocity);
                float3 newDir = math.lerp(currentDir, desiredDir, p.TurnRate * Dt);
                p.Velocity = math.normalize(newDir) * p.Speed;
            }

            // ----------------------------------------------------------
            // B. 物理检测核心 (Physics Core)
            // ----------------------------------------------------------
            float3 currentPos = p.Position;
            float3 nextPos = currentPos + p.Velocity * Dt;

            bool hasHit = false;
            float3 hitPos = nextPos;
            int hitResourceID = -1; // 用于区分是打中了人还是树

            // === Layer 1: 静态环境 (Static World) ===
            if (UseVoxelPhysics)
            {
                // [Mode A] 体素射线检测 (Voxel Raymarch)
                if (VoxelMap.IsCreated && VoxelSize > 0)
                {
                    float dist = math.distance(currentPos, nextPos);
                    // 步长设为体素的一半，防止穿透
                    float stepSize = VoxelSize * 0.5f;
                    int steps = (int)math.ceil(dist / stepSize);

                    for (int s = 1; s <= steps; s++)
                    {
                        float t = s / (float)steps;
                        float3 samplePos = math.lerp(currentPos, nextPos, t);

                        int vx = (int)math.floor(samplePos.x / VoxelSize);
                        int vy = (int)math.floor(samplePos.y / VoxelSize);
                        int vz = (int)math.floor(samplePos.z / VoxelSize);

                        // 边界检查
                        if (vx >= 0 && vx < MapSize.x && vy >= 0 && vy < MapSize.y && vz >= 0 && vz < MapSize.z)
                        {
                            int vIdx = vx + vy * MapSize.x + vz * MapSize.x * MapSize.y;
                            if (VoxelMap[vIdx] > 0) // 实心
                            {
                                hasHit = true;
                                hitPos = samplePos;
                                // 可以在这里记录打中了哪个体素，以便破坏
                                break;
                            }
                        }
                    }
                }
            }
            else
            {
                // [Mode B] NavMesh 射线检测 (Standard)
                var query = Queries[index % 64];
                NavMeshLocation startLoc = query.MapLocation(currentPos, Extents, 0);
                if (query.IsValid(startLoc))
                {
                    NavMeshHit hit;
                    var status = query.Raycast(out hit, startLoc, nextPos, -1);
                    if (status == PathQueryStatus.Success && hit.hit)
                    {
                        hasHit = true;
                        hitPos = hit.position;
                    }
                }
            }

            // === Layer 2: 动态单位 (Dynamic Units) ===
            // 只有当还没撞墙，或者撞墙点比单位更远时才检测
            // 简化：如果撞墙了就不检单位了 (环境优先)
            if (!hasHit)
            {
                // 计算当前 Grid Hash
                int x = (int)math.floor(currentPos.x / CellSize);
                int y = (int)math.floor(currentPos.z / CellSize);
                int safeX = x + 10000;
                int safeY = y + 10000;
                int hash = math.abs((safeX * 73856093) ^ (safeY * 19349663)) % GridWidth;

                var bucket = SpatialBuckets[hash];
                if (bucket.Count > 0)
                {
                    int start = bucket.StartIndex;
                    int end = start + bucket.Count;
                    //float unitRadiusSq = 0.5f * 0.5f;

                    for (int i = start; i < end; i++)
                    {
                        int victimID = SortedIndices[i];
                        if (victimID == p.AttackerID) continue;

                        var vState = UnitStates[victimID];
                        if (vState.CurrentAction == ActionType.Dead) continue;

                        // [FIX START] 修复高度差导致的穿透
                        // 1. 将判定中心抬高到胸口 (Y + 1.0)
                        // [v20.0 FIX START] 替换原有的“高级判定”部分
                        // ... (前面是SpatialBucket遍历代码) ...

                        // [优化] 将判定中心根据单位高度进行调整 (这里假设 EntityState 里没有 Height 字段，暂时硬编码 y+1.0)
                        // 如果未来 EntityStats 有 Height 字段，建议替换为: vState.Position.y + vStats.Height * 0.5f
                        float3 unitCenter = vState.Position + new float3(0, 1.0f, 0);

                        // [修复] 增大判定半径，防止高速穿透
                        float hitRadiusSq = 1.0f * 1.0f; // 1.0m 半径

                        // 投影向量法计算线段到点的最短距离
                        float3 v = nextPos - currentPos;
                        float3 w = unitCenter - currentPos;

                        float vMagSq = math.dot(v, v);
                        float3 closestPoint;

                        // [CRITICAL FIX] 增加极小值检查，防止除以零
                        if (vMagSq > 1e-6f)
                        {
                            float t = math.dot(w, v) / vMagSq;
                            t = math.clamp(t, 0, 1);
                            closestPoint = currentPos + v * t;
                        }
                        else
                        {
                            // 如果位移极小，退化为点对点距离检测
                            closestPoint = currentPos;
                        }

                        if (math.distancesq(closestPoint, unitCenter) < hitRadiusSq)
                        {
                            hasHit = true;
                            hitPos = unitCenter; // 吸附到胸口

                            for (int di = 0; di < p.DmgHit; di++)
                            {
                                AttackQueue.Enqueue(new AttackEvent
                                {
                                    AttackerID = p.AttackerID,
                                    TargetID = victimID,
                                    Damage = p.Damage,
                                    DmgID = p.DmgID,
                                    DmgParam = p.DmgParam,
                                    SourceSkillID = p.SkillID,
                                    SourceSkillUID = p.SkillUID,
                                    IsRanged = true
                                });
                            }
                            break;
                        }

                        // [FIX END]
                    }
                }
            }

            // === Layer 3: 可破坏资源 (Resources) ===
            // 同样，只有没撞到别的东西才检测
            if (!hasHit)
            {
                int x = (int)math.floor(currentPos.x / CellSize);
                int y = (int)math.floor(currentPos.z / CellSize);
                int safeX = x + 10000;
                int safeY = y + 10000;
                int hash = math.abs((safeX * 73856093) ^ (safeY * 19349663)) % GridWidth;
                // 这里假设 CellSize 和 GridWidth 一致
                var rBucket = ResourceBuckets[hash]; // 需确保 ResourceBuckets 用同样的 Hash 逻辑构建
                if (rBucket.Count > 0)
                {
                    int start = rBucket.StartIndex;
                    int end = start + rBucket.Count;
                    float treeRadiusSq = 1.0f; // 树半径

                    for (int i = start; i < end; i++)
                    {
                        int rID = ResourceSortedIndices[i];
                        var rNode = ResourcesDB[rID];

                        if (rNode.AmountLeft <= 0) continue; // 已破坏

                        if (math.distancesq(nextPos, rNode.Position) < treeRadiusSq)
                        {
                            hasHit = true;
                            hitPos = rNode.Position;
                            hitResourceID = rID;

                            for (int di = 0; di < p.DmgHit; di++)
                            {
                                // 资源伤害入队 (TargetID 负数编码)
                                AttackQueue.Enqueue(new AttackEvent
                                {
                                    AttackerID = p.AttackerID,
                                    TargetID = -rID - 10000,
                                    Damage = p.Damage,
                                    DmgID = p.DmgID,
                                    DmgParam = p.DmgParam,
                                    SourceSkillID = p.SkillID,
                                    SourceSkillUID = p.SkillUID,
                                    IsRanged = true
                                });
                            }
                            break;
                        }
                    }
                }
            }

            // ----------------------------------------------------------
            // C. 结算 (Finalize)
            // ----------------------------------------------------------
            if (hasHit)
            {
                p.Position = hitPos;
                p.IsActive = false; // 销毁

                // 播放特效 (如果是资源，可能需要不同的特效 ID，这里简单发一个信号)
                // 主线程可以根据 hitPos 和 hitResourceID 判断播什么特效
                HitEffectQueue.Enqueue(index);
            }
            else
            {
                p.Position = nextPos;
            }

            Projectiles[index] = p;
        }
    }

    //===================================================================================
    // [v6.7 NEW] Burst Powered Multi-Pipeline Rendering
    // ===================================================================================

    // 步骤 1: 分类 Job - 将粒子索引按 EffectID 放入 HashMap
    [BurstCompile]
    public struct ClassifyProjectilesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<ProjectileEntity> Projectiles;
        public NativeParallelMultiHashMap<int, int>.ParallelWriter Map;

        public void Execute(int index)
        {
            var p = Projectiles[index];
            if (p.IsActive)
            {
                // Key: EffectID, Value: ProjectileIndex
                Map.Add(p.EffectTypeID, index);
            }
        }
    }

    // 步骤 2: 提取 Job - 从全局列表提取特定 ID 的数据并转换为 Vector4
    // 注意：这是 IJob (单线程)，因为我们在处理单个渲染器的 List 写入，且一个 ID 的粒子数通常不多
    // 如果单个 ID 的粒子数极大 (>10k)，可以改为 IJobParallelFor，但需要先收集 Indices
    [BurstCompile]
    public struct ExtractVFXDataJob : IJob
    {
        [ReadOnly] public NativeParallelMultiHashMap<int, int> Map;
        [ReadOnly] public NativeArray<ProjectileEntity> AllProjectiles;
        public int TargetEffectID;

        // 输出到该 ID 对应的 List
        public NativeList<Vector4> OutputList;

        public void Execute()
        {
            // 遍历 HashMap 中所有 Key == TargetEffectID 的值
            // NativeMultiHashMap 的遍历器
            if (Map.TryGetFirstValue(TargetEffectID, out int pIndex, out var it))
            {
                do
                {
                    var p = AllProjectiles[pIndex];

                    // --- Data Packing (v6.6 Standard) ---
                    // Vector4 A: Pos(xyz) + Vel.x
                    OutputList.Add(new Vector4(p.Position.x, p.Position.y, p.Position.z, p.Velocity.x));

                    // Vector4 B: Vel.yz + Life + Type
                    OutputList.Add(new Vector4(p.Velocity.y, p.Velocity.z, p.LifeTime, (float)p.EffectTypeID));

                } while (Map.TryGetNextValue(out pIndex, ref it));
            }
        }
    }

}
