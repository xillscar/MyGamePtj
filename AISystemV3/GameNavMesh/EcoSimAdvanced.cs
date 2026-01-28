using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace EcoSim
{
    // ===================================================================================
    // VERSION v5.0 CORE - EcoSimAdvanced.cs
    // 功能: 线性空间分区 (Linear Spatial Partitioning) + RVO 核心算法
    // ===================================================================================

    // 空间桶：描述排序后数组中，属于该网格的一段连续区域
    public struct SpatialBucket
    {
        public int StartIndex;
        public int Count;
    }

    // 1. 计算每个单位的网格 ID
    [BurstCompile]
    public struct CalcGridIDJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> States;
        [WriteOnly] public NativeArray<int> OutGridIDs;
        [WriteOnly] public NativeArray<int> OutIndices; // 存 EntityIndex (用于排序)
        public float CellSize;
        public int GridWidth;

        public void Execute(int index)
        {
            var pos = States[index].Position;
            // 坐标映射哈希
            int x = (int)math.floor(pos.x / CellSize);
            int y = (int)math.floor(pos.z / CellSize);
            // 偏移防止负数
            x += 10000;
            y += 10000;

            // 简单的空间哈希 Key
            int hash = (x * 73856093) ^ (y * 19349663);
            hash = math.abs(hash) % GridWidth;

            OutGridIDs[index] = hash;
            OutIndices[index] = index;
        }
    }

    // 2. 构建网格查找表 (必须在 Sort 之后执行)
    [BurstCompile]
    public struct BuildGridLookupJob : IJob
    {
        [ReadOnly] public NativeArray<int> SortedGridIDs;
        [WriteOnly] public NativeArray<SpatialBucket> OutBuckets;

        public void Execute()
        {
            // 初始化清空
            for (int i = 0; i < OutBuckets.Length; i++)
                OutBuckets[i] = new SpatialBucket { StartIndex = -1, Count = 0 };

            int length = SortedGridIDs.Length;
            if (length == 0) return;

            int currentID = SortedGridIDs[0];
            int start = 0;

            for (int i = 1; i < length; i++)
            {
                int id = SortedGridIDs[i];
                if (id != currentID)
                {
                    OutBuckets[currentID] = new SpatialBucket { StartIndex = start, Count = i - start };
                    currentID = id;
                    start = i;
                }
            }
            OutBuckets[currentID] = new SpatialBucket { StartIndex = start, Count = length - start };
        }
    }

    // 3. RVO 求解器 (无状态辅助类)
    public struct RVOSolver
    {
        // 评估候选速度的罚分 (0 = 完美)
        public static float EvaluateVelocity(
            float3 candidateVel,
            float3 myPos,
            float myRadius,
            int myIndex,
            NativeArray<EntityState> allStates,
            NativeArray<int> sortedIndices,
            NativeArray<SpatialBucket> allBuckets,
            int myGridID,
            int gridWidth,
            float cellSize
            )
        {
            float penalty = 0f;
            float timeHorizon = 1.0f;

            // 扫描九宫格 (包括自己)
            // 反算 Grid X,Y 比较麻烦，这里简化为只扫描同 Hash 的桶 
            // 注意：在实际极高密度下，应该扫描相邻 Hash，但为了性能和 Hash 碰撞特性，扫描自己桶通常足够处理紧贴的邻居
            // 也可以通过多次 Probe 解决。这里演示扫描自己桶 + 简单距离剔除。

            var bucket = allBuckets[myGridID];
            penalty += ScanBucket(candidateVel, myPos, myRadius, myIndex, allStates, sortedIndices, bucket, timeHorizon);

            return penalty;
        }

        private static float ScanBucket(float3 myVel, float3 myPos, float myRadius, int myIndex,
            NativeArray<EntityState> allStates, NativeArray<int> sortedIndices,
            SpatialBucket bucket, float timeHorizon)
        {
            float penalty = 0f;
            if (bucket.Count == 0) return 0f;

            int end = bucket.StartIndex + bucket.Count;
            // 限制最大邻居数，防止极端情况卡死
            int countChecked = 0;
            int maxNeighbors = 15;

            for (int i = bucket.StartIndex; i < end; i++)
            {
                int otherIdx = sortedIndices[i];
                if (otherIdx == myIndex) continue;

                var otherState = allStates[otherIdx];
                if (otherState.CurrentAction == ActionType.Dead) continue;

                float3 toOther = otherState.Position - myPos;
                float distSq = math.lengthsq(toOther);

                // 剔除过远的
                if (distSq > 16.0f) continue;

                // 计数限制
                countChecked++;
                if (countChecked > maxNeighbors) break;

                // --- RVO 简化计算 ---
                float3 myFuture = myPos + myVel * timeHorizon;
                // 假设对方也在移动 (简单预测对方保持当前位置作为静态障碍，或者读取 Velocity)
                // 这里采用静态障碍假设，对于密集人群效果类似流体
                float3 otherFuture = otherState.Position;

                float distFutureSq = math.distancesq(myFuture, otherFuture);
                float combinedRadius = myRadius + 0.5f; // 假设对方半径0.5

                // 碰撞预测罚分
                if (distFutureSq < combinedRadius * combinedRadius)
                {
                    penalty += 1000.0f; // 未来会撞
                }

                // 当前挤压罚分
                if (distSq < combinedRadius * combinedRadius)
                {
                    penalty += 5000.0f; // 现在挤在一起
                }
            }
            return penalty;
        }
    }

    // 排序比较器
    public struct GridIDComparer : System.Collections.Generic.IComparer<int>
    {
        [ReadOnly] public NativeArray<int> GridIDs;
        public int Compare(int x, int y)
        {
            return GridIDs[x].CompareTo(GridIDs[y]);
        }
    }
}
