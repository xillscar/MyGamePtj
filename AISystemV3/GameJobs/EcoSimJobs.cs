using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Jobs;

namespace EcoSim
{
    /// <summary>
    /// [v14.1] 构建 UID -> Index 的映射表
    /// </summary>
    [BurstCompile]
    public struct BuildUIDMapJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> States;
        [WriteOnly] public NativeParallelHashMap<long, int>.ParallelWriter UIDMap;

        public void Execute(int index)
        {
            var state = States[index];
            // 过滤掉未初始化的无效 UID (0)
            if (state.EntityUID != 0)
            {
                UIDMap.TryAdd(state.EntityUID, index);
            }
        }
    }

    // -----------------------------------------------------------------------
    // 1. Grid 构建 (保持不变)
    // -----------------------------------------------------------------------
    [BurstCompile]
    public struct BuildGridJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> States;
        [WriteOnly] public NativeParallelMultiHashMap<int, int>.ParallelWriter GridWriter;
        public float CellSize;

        public void Execute(int index)
        {
            var state = States[index];
            if (state.CurrentAction == ActionType.Dead) return;

            int cellX = (int)math.floor(state.Position.x / CellSize);
            int cellY = (int)math.floor(state.Position.z / CellSize);
            int hash = (cellX * 73856093) ^ (cellY * 19349663);
            GridWriter.Add(hash, index);
        }
    }

    // -----------------------------------------------------------------------
    // 5. 辅助 Jobs
    // -----------------------------------------------------------------------
    [BurstCompile]
    public struct TransformSyncJob : IJobParallelForTransform
    {
        [ReadOnly] public NativeArray<EntityState> States;
        public void Execute(int index, TransformAccess transform)
        {
            var state = States[index];
            transform.position = state.Position;

            if (state.CurrentAction == ActionType.Dead)
            {
                // 死亡时躺倒 (X轴旋转90度)
                transform.rotation = quaternion.Euler(math.radians(90), 0, 0);
            }
            else
            {
                // 活着时，确保 Direction 是水平的
                float3 flatDir = new float3(state.Direction.x, 0, state.Direction.z);
                if (math.lengthsq(flatDir) > 0.001f)
                {
                    // 使用 math.up() 作为 up 向量，LookRotation 会自动处理，只要 forward 向量大致水平
                    transform.rotation = quaternion.LookRotation(math.normalize(flatDir), math.up());
                }
            }
        }
    }

    [BurstCompile]
    public struct CopyStatesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> Source;
        [WriteOnly] public NativeArray<EntityState> Destination;
        public void Execute(int index) => Destination[index] = Source[index];
    }


    // ===================================================================================
    // VERSION v3.1 - Shop Restock Job
    // ===================================================================================
    [BurstCompile]
    public struct ShopRestockJob : IJobParallelFor
    {
        public NativeArray<ShopData> Shops;
        [NativeDisableContainerSafetyRestriction] public NativeArray<ShopInventoryItem> Shelf;
        [ReadOnly] public NativeArray<ShopProductPoolItem> Pool;

        public float CurrentTime;
        public uint Seed;

        public void Execute(int index)
        {
            var shop = Shops[index];
            // 检查刷新时间
            if (CurrentTime < shop.NextRestockTime) return;

            var rng = new Unity.Mathematics.Random(Seed + (uint)index * 997 + (uint)CurrentTime);
            // 更新下次刷新时间
            shop.NextRestockTime = CurrentTime + rng.NextFloat(60.0f, 120.0f);
            Shops[index] = shop;

            int poolCount = shop.PoolCount;
            int shelfCap = shop.ShelfCapacity;
            int poolStart = shop.PoolStartIndex;
            int shelfStart = shop.ShelfStartIndex;

            if (poolCount == 0 || shelfCap == 0) return;

            // 使用栈内存分配临时数组 (避免 GC)
            // 假设单个商店配置不会超过 128 种商品
            unsafe
            {
                // 1. 分类: 找出常驻的和随机的
                int* permIndices = stackalloc int[poolCount];
                int* randIndices = stackalloc int[poolCount];
                int permCount = 0;
                int randCount = 0;

                for (int i = 0; i < poolCount; i++)
                {
                    if (Pool[poolStart + i].IsPermanent)
                    {
                        permIndices[permCount++] = i;
                    }
                    else
                    {
                        randIndices[randCount++] = i;
                    }
                }

                // 2. 随机洗牌 (仅针对随机池)
                if (randCount > 0)
                {
                    for (int i = randCount - 1; i > 0; i--)
                    {
                        int j = rng.NextInt(0, i + 1);
                        int temp = randIndices[i];
                        randIndices[i] = randIndices[j];
                        randIndices[j] = temp;
                    }
                }

                // 3. 填充货架
                int currentShelfIdx = 0;

                // 3.1 先放常驻的
                for (int i = 0; i < permCount; i++)
                {
                    if (currentShelfIdx >= shelfCap) break; // 货架满了，常驻也没位置放了(配置错误)

                    int poolIndexRelative = permIndices[i];
                    FillShelfSlot(shelfStart + currentShelfIdx, poolStart + poolIndexRelative, ref rng);
                    currentShelfIdx++;
                }

                // 3.2 再放随机的
                for (int i = 0; i < randCount; i++)
                {
                    if (currentShelfIdx >= shelfCap) break;

                    int poolIndexRelative = randIndices[i];
                    FillShelfSlot(shelfStart + currentShelfIdx, poolStart + poolIndexRelative, ref rng);
                    currentShelfIdx++;
                }

                // 3.3 填不满的置空
                for (int i = currentShelfIdx; i < shelfCap; i++)
                {
                    Shelf[shelfStart + i] = new ShopInventoryItem { ItemID = 0 };
                }
            }
        }

        // 辅助: 填充单个货架格
        private void FillShelfSlot(int shelfAbsIndex, int poolAbsIndex, ref Unity.Mathematics.Random rng)
        {
            var poolItem = Pool[poolAbsIndex];
            Shelf[shelfAbsIndex] = new ShopInventoryItem
            {
                ItemID = poolItem.ItemID,
                MaxStock = poolItem.MaxStock,
                StockCount = rng.NextInt(poolItem.MinStock, poolItem.MaxStock + 1),
                PriceMultiplier = poolItem.PriceMultiplier
            };
        }
    }

    [BurstCompile]
    public struct ResourceJob : IJobParallelFor
    {
        [NativeDisableContainerSafetyRestriction] public NativeArray<ResourceNode> AllResourcesDB;
        public float logicDt;
        public void Execute(int index)
        {
            ResourceProcess(index, ref AllResourcesDB);
        }

        /// <summary>
        /// 资源自然恢复
        /// </summary>
        /// <param name="ress"></param>
        private void ResourceProcess(int index, ref NativeArray<ResourceNode> ress)
        {
            unsafe
            {
                // 获取数组首地址
                ResourceNode* ptr = (ResourceNode*)AllResourcesDB.GetUnsafePtr();

                // [Fix] 直接定位到当前 Job 负责的那个资源，不要写 for 循环！
                ResourceNode* specificNode = ptr + index;

                if (specificNode->IsRestBool)
                {
                    specificNode->TmpRestTime += logicDt;
                    if (specificNode->TmpRestTime >= specificNode->RestTime)
                    {
                        specificNode->TmpRestTime = 0;
                        specificNode->AmountLeft += 1;
                        if (specificNode->AmountLeft >= specificNode->TmpAmountLeft)
                        {
                            specificNode->AmountLeft = specificNode->TmpAmountLeft;
                            specificNode->IsRestBool = false;
                        }
                    }
                }
            }
        }
    }


    [BurstCompile]
    public struct GatherSortedIDsJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<int> Indices;
        [ReadOnly] public NativeArray<int> Source;
        [WriteOnly] public NativeArray<int> Output;
        public void Execute(int i) { Output[i] = Source[Indices[i]]; }
    }

    [BurstCompile]
    public struct SortIndicesJob : IJob
    {
        public NativeArray<int> Indices; // 待排序的索引数组
        [ReadOnly] public NativeArray<int> Keys; // 用于比较的 GridID 数组

        public void Execute()
        {
            // 在子线程中执行标准排序
            Indices.Sort(new GridIDComparer { GridIDs = Keys });
        }
    }

    // [v16.0 NEW] 记忆清理 Job
    // 建议：每天游戏时间 0点 执行一次
    //[BurstCompile]
    public struct MemoryPruningJob : IJobParallelFor
    {
        [NativeDisableParallelForRestriction]
        public NativeArray<MemoryFragment> MemoryBuffer;
        public float AbsoluteWorldTime;

        public void Execute(int entityIndex)
        {
            int start = entityIndex * EcoSimManager.MEMORY_CAPACITY;
            int end = start + EcoSimManager.MEMORY_CAPACITY;
            float threshold = AbsoluteWorldTime - (7f * 24f); // 7天前

            for (int i = start; i < end; i++)
            {
                var mem = MemoryBuffer[i];
                // 只有非空的才需要检查
                if (mem.UID != 0)
                {
                    // 如果过期，直接删除 (UID置0)
                    if (mem.Timestamp < threshold)
                    {
                        // 直接修改 Struct 的字段并写回
                        mem.UID = 0;
                        // 这里可以顺手把其他字段也清零，保持干净，但置0 UID 是核心
                        mem.Importance = 0;
                        mem.Type = 0;

                        MemoryBuffer[i] = mem;
                    }
                }
            }
        }
    }
}
