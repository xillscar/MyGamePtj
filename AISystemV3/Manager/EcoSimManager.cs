using System;
using TheGame.Manager;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Experimental.AI;
using UnityEngine.Jobs;

namespace EcoSim
{
    public class EcoSimManager : Singleton<EcoSimManager>
    {
        [Header("World Settings")]
        public int entityCount = 1000;
        public int maxplayerCount = 2000;
        public float2 ThinkingTIme;
        public float2 StopDistance;
        //[Header("Capacity Settings")]
        internal int maxEntityCapacity => entityCount+ maxplayerCount + 1000;//5000;

        [Header("InventoryBoxNum")]
        public int slotsPerEntity = 4;
        public float TimeScale = 1.0f;
        [Range(0, 24)] public float WorldTime = 8.0f;

        [Header("Locations")]
        public Transform HumanBase;
        public Transform OrcBase;
        public Transform UndeadBase;
        public Transform ZoneBase;
        public Transform PublicBase;
        public float PublicRadius = 150f;

        [Header("Prefabs")]
        public GameObject[] entityPrefab;

        [Header("Debug")]
        public bool showDebugGizmos = true;

        [Header("Debug Visualization")]
        public bool ShowSlotGizmos = true; // 开关：是否显示坑位
        public bool ShowOccupiedOnly = false; // 开关：是否只显示被占用的

        public NativeArray<EntityStats> AllStats;
        public NativeArray<EntityState> AllStates;
        public NativeArray<EntityState> NextStates;
        public NativeArray<EntityCombatMemory> AllMemories;

        // [v2.1 NEW] 建筑与资源容器
        public NativeArray<BuildingData> AllBuildings;
        public NativeArray<ResourceNode> AllResources;
        public NativeArray<int> BuildingOccupancy;

        // [v2.3 NEW] 全局坑位数据
        // 坐标: 静态数据 (只读)
        public NativeArray<float3> AllBuildingSlots;
        // 状态: 动态数据 (读写, 存 EntityID, -1=空)
        public NativeArray<int> BuildingSlotStates;

        internal NativeQueue<AttackEvent> _attackQueue;
        internal NativeQueue<ProjectileSpawnEvent> _projectileQueue;
        internal TransformAccessArray _transformAccess;
        // [新增] 导航数据
        public NativeArray<AgentNavData> AllNavData;
        public NativeArray<NavMeshWorld> _navMeshWorldWrapper;
        // [新增] 预分配的查询对象池
        public NativeArray<NavMeshQuery> PreAllocatedQueries;

        public NativeArray<int> GlobalPathfindingBudget;

        private static int maxID = 50000;
        // [v3.1 NEW] 物品数据库
        public NativeArray<ItemData> ItemDatabase;
        public NativeArray<int> ItemIndexMap;
        public NativeArray<SkillData> SkillDatabase;
        public NativeArray<int> SkillIndexMap;
        public NativeArray<BuffData> BuffDatabase;
        public NativeArray<int> BuffIndexMap;


        // [v3.1 NEW] 商店系统数据
        public NativeArray<ShopData> AllShops;
        public NativeArray<ShopInventoryItem> GlobalShopInventory;
        public NativeArray<ShopProductPoolItem> GlobalShopProductPool;

        // [v3.1 UPDATE] 玩家背包 (类型变更)
        public NativeArray<InventorySlot> AllInventories;
        // [v9.1 NEW] 装备指令队列
        public NativeQueue<EquipmentChangeCommand> _equipmentQueue;

        // [v3.5 NEW] 全局唯一ID计数器
        public NativeArray<long> SnowflakeState;

        internal NativeArray<int> _gridIDs;
        internal NativeArray<int> _sortedIndices;
        internal NativeArray<SpatialBucket> _spatialBuckets;
        internal int _gridWidth => entityCount * 2;// 65535;
        internal float _cellSize = 5.0f;

        // [v6.0] 投射物系统字段
        internal NativeList<ProjectileEntity> _activeProjectiles;
        internal NativeQueue<int> _projectileHitQueue; // 用于特效同步

        [Header("Voxel Settings")]
        public bool UseVoxelPhysics = false; // 开关
        public int3 VoxelMapSize = new int3(100, 100, 100);
        public float VoxelSize = 1.0f;
        // 外部体素系统需要把数据灌入这个数组
        public NativeArray<byte> GlobalVoxelMap;

        // 资源空间索引 (静态构建)
        internal NativeArray<SpatialBucket> _resourceBuckets;
        internal NativeArray<int> _resourceSortedIndices;

        // [v9.0 NEW] 全局装备实例数据
        // Key: Item UID, Value: Instance Data
        public NativeParallelHashMap<long, EquipmentInstanceData> GlobalEquipmentMap;

        // [v12.0 NEW] 全局社交关系表
        // Key: 主体 EntityID (谁的关系)
        // Value: 社交记录 (跟谁、什么关系、多少好感)
        public NativeParallelHashMap<long, SocialRecord> GlobalSocialMap;

        // [v14.1 NEW] 全局 UID 映射表 (Key: UID, Value: EntityIndex)
        // 用于在 Job 中通过 UID 快速反查当前的 Index (解决 SwapBack 问题)
        public NativeParallelHashMap<long, int> GlobalUIDMap;

        // [v14.1 NEW] 社交事件队列
        // 用于收集各个并行 Job 产生的交互请求，交由 SocialResolutionJob 统一处理
        internal NativeQueue<SocialInteractionEvent> _socialQueue;

        // [v19.0 NEW] 物理爆炸事件队列
        internal NativeQueue<ExplosionEvent> _explosionQueue;
        // =========================================================
        // [v16.0 NEW] 记忆系统核心数据
        // =========================================================
        public const int MEMORY_CAPACITY = 256; // 每个单位记忆上限

        // 全局记忆缓冲区: Index = UnitIndex * 256 + MemorySlotIndex
        public NativeArray<MemoryFragment> GlobalMemoryBuffer;


        // 绝对游戏时间 (小时), 用于计算 7天 (7 * 24 = 168小时)
        // WorldTime 每天会重置为0，这个变量累加不重置
        public float AbsoluteWorldTime;
        // =========================================================

        // [v16.0 NEW] 记忆清理计时器
        private float _lastMemoryPruneTime = -999f;

        internal int GlobalProjectileUID = 0;

        internal long currentMillis;

        private void Start() => InitializeWorld();
        protected override void OnDestroy() => DisposeWorld();

        private void Update()
        {
            // 1. 基础检查与时间更新
            if (!AllStates.IsCreated) return;

            GlobalPathfindingBudget[0] = 200; // 每帧寻路配额

            float dt = Time.deltaTime;
            float hourDelta = dt * TimeScale * 0.1f;
            WorldTime += hourDelta;
            if (WorldTime >= 24.0f) WorldTime -= 24.0f;


            // [v16.0 NEW] 更新绝对时间
            AbsoluteWorldTime += hourDelta;

            // =========================================================
            // [v16.0 NEW] 周期性记忆清理 (Memory Pruning)
            // =========================================================
            // 逻辑：每隔 24 小时 (游戏时间) 执行一次
            // 为了避免与后续 Job 冲突，它将作为本帧依赖链的第一个环节 (如果执行的话)
            JobHandle pruneHandle = default;

            // 检查是否过了至少 24 小时
            if (AbsoluteWorldTime - _lastMemoryPruneTime >= 24.0f)
            {
                _lastMemoryPruneTime = AbsoluteWorldTime;

                var pruneJob = new MemoryPruningJob
                {
                    MemoryBuffer = GlobalMemoryBuffer,
                    AbsoluteWorldTime = AbsoluteWorldTime
                };

                // 调度 Job (并行处理所有单位)
                pruneHandle = pruneJob.Schedule(entityCount, 64);
            }



            currentMillis = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();


            // ===========================================================================
            // 阶段 0: 状态变更指令处理 (Equipment / Stats) - [v9.1 NEW]
            // ===========================================================================
            // 必须最先执行，因为后续的 GridBuild (读位置), Decision (读属性/技能) 都依赖它

            var equipJob = new EquipmentChangeJob
            {
                CommandQueue = _equipmentQueue,
                States = AllStates, // 注意：这里直接修改 AllStates (双缓冲还没开始翻转，或者视为上一帧结束后的即时修正)
                Stats = AllStats,
                EquipmentMap = GlobalEquipmentMap,
                ItemDB = ItemDatabase,
                BuffDB = BuffDatabase, // 假设已有名为 BuffDB 的字段
                ItemIndexMap= ItemIndexMap,
                BuffIndexMap= BuffIndexMap
            };
            // 立即调度
            JobHandle equipHandle = equipJob.Schedule(pruneHandle); //JobHandle equipHandle = equipJob.Schedule();
            

            GlobalUIDMap.Clear();
            var buildUidJob = new BuildUIDMapJob
            {
                States = AllStates,
                UIDMap = GlobalUIDMap.AsParallelWriter()
            };
            // 依赖 equipHandle (因为装备可能会改变状态，虽然目前主要改Stats，但保持顺序是个好习惯)
            JobHandle uidHandle = buildUidJob.Schedule(entityCount, 64, equipHandle);

            // ===========================================================================
            // 阶段 1.5: 时间与状态更新 (CD / Buff)
            // ===========================================================================
            // 将时间更新接在装备更新之后

            var skillTimeJob = new SKillActionTimeJob { States = AllStates, Dt = Time.deltaTime * TimeScale };
            JobHandle skillTimeHandle = skillTimeJob.Schedule(entityCount, 64, uidHandle); // 依赖 equipHandle

            var itemTimeJob = new ItemActionTimeJob { States = AllStates, Dt = Time.deltaTime * TimeScale };
            JobHandle itemTimeHandle = itemTimeJob.Schedule(entityCount, 64, skillTimeHandle);

            var buffTimeJob = new BuffActionTimeJob { States = AllStates, Stats = AllStats, BuffDatabase = BuffDatabase,BuffIndexMap= BuffIndexMap, Dt = Time.deltaTime * TimeScale };
            JobHandle buffTimeHandle = buffTimeJob.Schedule(entityCount, 64, itemTimeHandle);


            // ===========================================================================
            // 阶段 1: 空间分区构建 (Spatial Partitioning) - [v5.0 CORE]
            // ===========================================================================

            // 1.1 计算每个单位的网格 ID
            var calcGridJob = new CalcGridIDJob
            {
                States = AllStates, //基于上一帧位置构建网格
                OutGridIDs = _gridIDs,
                OutIndices = _sortedIndices,
                CellSize = _cellSize, // 较小的格子适合高密度 RVO
                GridWidth = _gridWidth
            };
            JobHandle gridHandle = calcGridJob.Schedule(entityCount, 64, buffTimeHandle);

            // 1.2 排序: 根据 GridID 对 EntityIndex 进行排序
            // 这让我们能通过遍历 _sortedIndices 连续访问同一个格子里的单位
            var sortJob = new SortIndicesJob
            {
                Indices = _sortedIndices,
                Keys = _gridIDs
            };
            JobHandle sortHandle = sortJob.Schedule(gridHandle);

            // 1.3 收集排序后的 GridID (为了构建查找表)
            // 我们需要一个临时数组来存“排序后的 GridID 序列”
            var sortedGridIDs = new NativeArray<int>(entityCount, Allocator.TempJob);
            var gatherJob = new GatherSortedIDsJob
            {
                Indices = _sortedIndices,
                Source = _gridIDs,
                Output = sortedGridIDs
            };
            JobHandle gatherHandle = gatherJob.Schedule(entityCount, 64, sortHandle);

            // 1.4 构建网格查找表 (Offset Table)
            var buildBucketJob = new BuildGridLookupJob
            {
                SortedGridIDs = sortedGridIDs,
                OutBuckets = _spatialBuckets
            };
            JobHandle bucketHandle = buildBucketJob.Schedule(gatherHandle);

            // ===========================================================================
            // 阶段 2: 核心逻辑循环 (Logic Loop)
            // ===========================================================================

            // 2.1 商店进货 (使用 bucketHandle 作为依赖，确保前面做完了)
            var restockJob = new ShopRestockJob
            {
                Shops = AllShops,
                Shelf = GlobalShopInventory,
                Pool = GlobalShopProductPool,
                CurrentTime = Time.time,
                Seed = (uint)Time.frameCount
            };
            JobHandle restockHandle = restockJob.Schedule(AllShops.Length, 4, bucketHandle);

            var resourceJob = new ResourceJob
            {
                AllResourcesDB = AllResources,
                logicDt = dt * TimeScale,
            };
            JobHandle resourceHandle = resourceJob.Schedule(AllResources.Length, 64, restockHandle);

            // 2.2 AI 决策 (Decision)
            // 读取 AllStates, 写入 NextStates
            var decisionJob = new DecisionJob
            {
                States = AllStates,
                OutStates = NextStates, // 写入结果

                // [v5.0] 传入空间数据用于感知
                SpatialBuckets = _spatialBuckets,
                SortedIndices = _sortedIndices,
                GridIDs = _gridIDs,
                GridWidth = _gridWidth,

                logicDt= dt * TimeScale,
                ThinkingTIme = ThinkingTIme,

                SocialQueue = _socialQueue.AsParallelWriter(), // [v15.1]
                // 传入其他数据
                Stats = AllStats,

                SkillDB = SkillDatabase,
                SkillIndexMap= SkillIndexMap,

                Memories = AllMemories,

                // [v16.1 FIX] 必须赋值！
                // 将 EcoSimManager 的成员变量赋值给 Job
                AbsoluteWorldTime = AbsoluteWorldTime,
                GlobalMemoryBuffer = GlobalMemoryBuffer,

                Inventories = AllInventories,

                ItemDatabaseDB = ItemDatabase,
                ItemIndexMap= ItemIndexMap,

                AllBuildingsDB = AllBuildings,
                OccupancyDB = BuildingOccupancy,
                AllResourcesDB = AllResources,

                CellSize = _cellSize,
                TimeSeed = (uint)Time.frameCount,
                CurrentTime = Time.time,
                PublicCenter = PublicBase != null ? (float3)PublicBase.position : float3.zero,
                PublicRadius = PublicRadius,
                // [v13.0 NEW] 注入社交表
                GlobalUIDMap= GlobalUIDMap,
                SocialMap = GlobalSocialMap,
                WorldTimeOfDay = WorldTime
            };
            JobHandle decHandle = decisionJob.Schedule(entityCount, 64, resourceHandle);

            // 2.3 行为执行 (Action Execution)
            // 在 NextStates 上继续修改 (状态流转、扣血、CD)
            var actionJob = new ActionExecutionJob
            {
                States = NextStates, // 读写 NextStates
                ReadOnlyStates = AllStates, // 某些查询可能需要旧状态
                Stats = AllStats,

                SkillDB = SkillDatabase,
                SkillIndexMap = SkillIndexMap,

                NavData = AllNavData,
                AllBuildingsDB = AllBuildings,
                AllBuildingSlots = AllBuildingSlots,
                BuildingSlotStates = BuildingSlotStates,
                Occupancy = BuildingOccupancy,
                AllResourcesDB = AllResources,
                AttackQueue = _attackQueue.AsParallelWriter(),
                ProjectileQueue = _projectileQueue.AsParallelWriter(),
                Memories = AllMemories,

                ItemDatabase = ItemDatabase,
                ItemIndexMap = ItemIndexMap,

                AllShops = AllShops,
                ShopInventory = GlobalShopInventory,
                Inventories = AllInventories,
                logicDt = dt * TimeScale,
                CurrentTime = Time.time,

                GridIDs = _gridIDs,
                GridWidth = _gridWidth,
                CellSize= _cellSize,

                BuffDatabase = BuffDatabase,
                BuffIndexMap= BuffIndexMap,

                // [v8.3 UPDATE] 注入 UID 生成器状态
                SnowflakeState = SnowflakeState,
                CurrentEpochMillis = currentMillis,

                SocialQueue= _socialQueue.AsParallelWriter(),

                Seed = (uint)Time.frameCount,
                SpatialBuckets= _spatialBuckets,
                SortedIndices= _sortedIndices,
                WorldTimeOfDay = WorldTime
            };
            JobHandle actHandle = actionJob.Schedule(entityCount, 64, decHandle);


            // ===========================================================================
            // 阶段 4: 结算与同步 (Finalize)
            // ===========================================================================

            // 4.1 伤害结算
            var dmgJob = new DamageResolutionJob
            {
                AttackQueue = _attackQueue,
                State = NextStates,
                Memories = AllMemories,

                // [v16.0 NEW] 传入记忆系统参数
                MemoryBuffer = GlobalMemoryBuffer,
                AbsoluteWorldTime = AbsoluteWorldTime,

                Stats = AllStats,
                SkillDB = SkillDatabase,
                SkillIndexMap = SkillIndexMap,

                BuffDatabase = BuffDatabase,
                BuffIndexMap = BuffIndexMap,

                // [v8.2 NEW] 注入 UID 生成所需状态
                SnowflakeState = SnowflakeState,
                CurrentEpochMillis = currentMillis,

                TimeSeed = (uint)Time.frameCount,
                CurrentTime = Time.time
            };
            JobHandle dmgHandle = dmgJob.Schedule(actHandle);

            // ===========================================================================
            // 阶段 3: 寻路与移动 (Navigation & Physics)
            // ===========================================================================

            _navMeshWorldWrapper[0] = NavMeshWorld.GetDefaultWorld();
            float3 extents = new float3(5.0f, 50.0f, 5.0f);

            unsafe
            {
                // 3.1 寻路 (A*)
                var pathJob = new TicketedPathfindingJob
                {
                    States = NextStates,
                    NavData = AllNavData,
                    Queries = (UnityEngine.Experimental.AI.NavMeshQuery*)PreAllocatedQueries.GetUnsafePtr(),
                    BudgetCounter = GlobalPathfindingBudget,
                    Extents = extents
                };
                JobHandle pathHandle = pathJob.Schedule(entityCount, 16, dmgHandle);

                var gamePhysicsJob = new ExplosionResolutionJob
                {
                    States = NextStates,
                    ExplosionQueue= _explosionQueue,
                    SpatialBuckets= _spatialBuckets,
                    SortedIndices= _sortedIndices,
                    CellSize = _cellSize,
                    GridWidth = _gridWidth

                };
                JobHandle gamePhysicsHandle = gamePhysicsJob.Schedule(pathHandle);


                // 3.2 移动与避障 (RVO Steering) - [v5.0 CORE]
                // 关键：为了 RVO 稳定性，我们需要读取所有人的“确切位置”。
                // 最佳实践是读取 AllStates (上一帧的静止快照) 来计算避障，写入 NextStates。
                var moveJob = new SteeringMovementJob
                {
                    States = NextStates, // 写入目标 (同时也包含这一帧刚更新的 TargetPosition)
                    ReadOnlyStates = AllStates, // 读取邻居 (Snapshot)

                    NavData = AllNavData,
                    Stats = AllStats,

                    SkillDatabase= SkillDatabase,
                    SkillIndexMap= SkillIndexMap,

                    StopDistance = StopDistance,

                    // [v5.0] 空间数据
                    SpatialBuckets = _spatialBuckets,
                    SortedIndices = _sortedIndices,
                    GridIDs = _gridIDs,
                    GridWidth = _gridWidth,

                    Queries = (NavMeshQuery*)PreAllocatedQueries.GetUnsafePtr(),
                    Dt = dt * TimeScale,
                    CellSize = _cellSize,
                    Extents = extents
                };
                JobHandle moveHandle = moveJob.Schedule(entityCount, 64, gamePhysicsHandle);

                // 4.2 Transform 同步 (表现层)
                // 注意：如果有 20000 个单位，这里会卡死。
                // 建议：仅在 Debug 模式或视锥体内执行此 Job，或者完全移除改为 GPU Instancing
                var syncJob = new TransformSyncJob { States = NextStates };
                JobHandle syncHandle = syncJob.Schedule(_transformAccess, moveHandle);


                // 4.2.5 社交事件结算 (Social Resolution)
                // 处理本帧产生的交互请求，更新 GlobalSocialMap
                var socialResJob = new SocialResolutionJob
                {
                    SocialQueue = _socialQueue,
                    SocialMap = GlobalSocialMap,

                    // [v15.0 NEW] 注入 State 访问权限
                    States = NextStates, // 注意：我们在 SyncJob 之后、CopyJob 之前执行，所以应该操作 NextStates？
                                         // 不，SyncJob 是读 NextStates。CopyJob 是 Next -> All。
                                         // 如果我们改 NextStates，CopyJob 会把它刷到 AllStates，这是对的。
                    UIDMap = GlobalUIDMap,

                    TimeSeed = (uint)Time.frameCount,
                    Dt = dt * TimeScale
                };
                // 单线程执行 (IJob)，因为 MultiHashMap 的写入管理较复杂，且交互事件通常不多
                JobHandle socialHandle = socialResJob.Schedule(syncHandle);

                // 4.3 状态回写 (Double Buffer Swap)
                var copyJob = new CopyStatesJob { Source = NextStates, Destination = AllStates };
                JobHandle finalHandle = copyJob.Schedule(entityCount, 64, socialHandle);

                // 4.4 资源释放
                // 必须等待所有依赖 sortedGridIDs 的 Job (即 bucketHandle 及其后续) 完成才能 Dispose
                // 由于 finalHandle 依赖链包含了 bucketHandle，所以在这里加 Dispose 是安全的
                // 但 NativeArray.Dispose(JobHandle) 是最优雅的方式
                sortedGridIDs.Dispose(bucketHandle);

                finalHandle.Complete();
            }

            // 处理投射物 (主线程) - 性能瓶颈，建议后续优化
            SkillManager.Instance.ProcessProjectiles();
            //sortedGridIDs.Dispose(bucketHandle);
        }

        /// <summary>
        /// 初始化
        /// </summary>
        private void InitializeWorld()
        {
            GlobalPathfindingBudget = new NativeArray<int>(1, Allocator.Persistent);

            // 1. 基础数据内存分配
            AllStats = new NativeArray<EntityStats>(maxEntityCapacity, Allocator.Persistent);
            AllStates = new NativeArray<EntityState>(maxEntityCapacity, Allocator.Persistent);
            NextStates = new NativeArray<EntityState>(maxEntityCapacity, Allocator.Persistent);
            AllMemories = new NativeArray<EntityCombatMemory>(maxEntityCapacity, Allocator.Persistent);
            AllNavData = new NativeArray<AgentNavData>(maxEntityCapacity, Allocator.Persistent);
            PreAllocatedQueries = new NativeArray<NavMeshQuery>(maxEntityCapacity, Allocator.Persistent);

            _gridIDs = new NativeArray<int>(maxEntityCapacity, Allocator.Persistent);
            _sortedIndices = new NativeArray<int>(maxEntityCapacity, Allocator.Persistent);
            _spatialBuckets = new NativeArray<SpatialBucket>(_gridWidth, Allocator.Persistent);

            _explosionQueue = new NativeQueue<ExplosionEvent>(Allocator.Persistent);

            // 3. 初始化背包 (使用 InventorySlot)
            AllInventories = new NativeArray<InventorySlot>(maxEntityCapacity * slotsPerEntity, Allocator.Persistent);
            _equipmentQueue = new NativeQueue<EquipmentChangeCommand>(Allocator.Persistent);

            //BuffDatabase = new NativeArray<BuffData>(10,Allocator.Persistent);
            //SkillDatabase = new NativeArray<SkillData>(10, Allocator.Persistent);

            _attackQueue = new NativeQueue<AttackEvent>(Allocator.Persistent);
            _projectileQueue = new NativeQueue<ProjectileSpawnEvent>(Allocator.Persistent);

            GlobalSocialMap = new NativeParallelHashMap<long, SocialRecord>(maxEntityCapacity * 50, Allocator.Persistent);
            GlobalUIDMap = new NativeParallelHashMap<long, int>(maxEntityCapacity, Allocator.Persistent);


            // 1. 初始化物品数据库 (硬编码示例，实际可读配置表)
            //ItemDatabase = new NativeArray<ItemData>(20,Allocator.Persistent);
            GlobalEquipmentMap = new NativeParallelHashMap<long, EquipmentInstanceData>(50000, Allocator.Persistent);

            _activeProjectiles = new NativeList<ProjectileEntity>(20000, Allocator.Persistent);
            _projectileHitQueue = new NativeQueue<int>(Allocator.Persistent);


            _socialQueue = new NativeQueue<SocialInteractionEvent>(Allocator.Persistent);

            // [v16.0 NEW] 初始化记忆缓冲区
            // Size = 20000 * 256 * 64bytes ≈ 312 MB
            int totalMemorySlots = maxEntityCapacity * MEMORY_CAPACITY;
            GlobalMemoryBuffer = new NativeArray<MemoryFragment>(totalMemorySlots, Allocator.Persistent);


            SnowflakeState = new NativeArray<long>(1, Allocator.Persistent);
            long startTs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SnowflakeState[0] = (startTs << 22);

            BuffDatabase = ConfigLoader.LoadConfig<BuffData>("Buffs.bin");
            SkillDatabase = ConfigLoader.LoadConfig<SkillData>("Skills.bin");
            ItemDatabase = ConfigLoader.LoadConfig<ItemData>("Items.bin");


            if (BuffDatabase.Length == 0)
            {
                BuffDatabase = new NativeArray<BuffData>(10, Allocator.Persistent);
                Debug.LogWarning("BuffDatabase is empty! Did you bake configs?");
            }
            else
            {
                BuffIndexMap = new NativeArray<int>(maxID + 1, Allocator.Persistent);

                for (int i = 0; i < BuffIndexMap.Length; i++) BuffIndexMap[i] = -1;

                // 2. 构建映射关系
                for (int i = 0; i < BuffDatabase.Length; i++)
                {
                    int realID = BuffDatabase[i].ID;
                    if (realID < maxID)
                    {
                        // [关键]：IDToIndexMap 的下标是 ID，值是 i
                        BuffIndexMap[realID] = i;
                    }
                }
            }

            if (SkillDatabase.Length == 0)
            {
                SkillDatabase = new NativeArray<SkillData>(10, Allocator.Persistent);
                Debug.LogWarning("SkillDatabase is empty! Did you bake configs?");
            }
            else
            {
                SkillIndexMap = new NativeArray<int>(maxID + 1, Allocator.Persistent);

                for (int i = 0; i < SkillIndexMap.Length; i++) SkillIndexMap[i] = -1;

                // 2. 构建映射关系
                for (int i = 0; i < SkillDatabase.Length; i++)
                {
                    int realID = SkillDatabase[i].ID;
                    if (realID < maxID)
                    {
                        // [关键]：IDToIndexMap 的下标是 ID，值是 i
                        SkillIndexMap[realID] = i;
                    }
                }
            }



            if (ItemDatabase.Length == 0)
            {
                ItemDatabase = new NativeArray<ItemData>(20, Allocator.Persistent);
                Debug.LogWarning("ItemDatabase is empty! Did you bake configs?");
            }
            else
            {
                ItemIndexMap = new NativeArray<int>(maxID + 1, Allocator.Persistent);

                for (int i = 0; i < ItemIndexMap.Length; i++) ItemIndexMap[i] = -1;

                // 2. 构建映射关系
                for (int i = 0; i < ItemDatabase.Length; i++)
                {
                    int realID = ItemDatabase[i].ID;
                    if (realID < maxID)
                    {
                        // [关键]：IDToIndexMap 的下标是 ID，值是 i
                        ItemIndexMap[realID] = i;
                    }
                }
            }

            SkillManager.Instance.Initialize();
            ItemManager.Instance.Initialize();


            // =======================================================
            // [v2.1.1 NEW] 从场景配置中烘焙建筑数据 (必须在 Entity 生成前完成)
            // =======================================================
            var buildingMarkers = FindObjectsOfType<BuildingMarker>();
            int bCount = buildingMarkers.Length;
            BuildingOccupancy = new NativeArray<int>(bCount, Allocator.Persistent);
            AllBuildings = new NativeArray<BuildingData>(bCount, Allocator.Persistent);


            for (int i = 0; i < bCount; i++)
            {
                var marker = buildingMarkers[i];
                AllBuildings[i] = new BuildingData
                {
                    ID = i,
                    Type = marker.Type,
                    OwnerFaction = marker.OwnerFaction,
                    Position = marker.transform.position,
                    Radius = marker.Radius,
                    MaxCapacity = marker.MaxCapacity,
                    CurrentOccupants = 0,
                    EntryCost = marker.EntryCost,
                    HourlyWage = marker.HourlyWage,
                    CostTime= marker.CostTime,
                };
            }


            // 2. 初始化商店数据 [v3.3 REFACTORED]

            // A. 预扫描：统计总库存槽位需求
            int shopCount = 0;
            int totalShelfSlots = 0; // 运行时货架总数
            int totalPoolSlots = 0;  // 配置池总数

            for (int i = 0; i < buildingMarkers.Length; i++)
            {
                if (buildingMarkers[i].Type == BuildingType.Shop)
                {
                    shopCount++;
                    // 货架大小：假设固定为 5，或者可以在 BuildingMarker 加一个字段 ShelfSize
                    totalShelfSlots += buildingMarkers[i].ShelfCapacity;
                    // 商品池大小：配置了多少种就是多少
                    totalPoolSlots += buildingMarkers[i].ShopItems.Count;
                }
            }

            // 2. 分配内存
            AllShops = new NativeArray<ShopData>(shopCount, Allocator.Persistent);
            GlobalShopInventory = new NativeArray<ShopInventoryItem>(totalShelfSlots, Allocator.Persistent); // 货架
            GlobalShopProductPool = new NativeArray<ShopProductPoolItem>(totalPoolSlots, Allocator.Persistent); // 池

            // 3. 填充数据
            int currentShopIdx = 0;
            int currentShelfIdx = 0;
            int currentPoolIdx = 0;

            for (int i = 0; i < buildingMarkers.Length; i++)
            {
                var marker = buildingMarkers[i];
                // ... BuildingData init ...

                if (marker.Type == BuildingType.Shop)
                {
                    int poolCount = marker.ShopItems.Count;
                    int shelfSize = marker.ShelfCapacity;

                    AllShops[currentShopIdx] = new ShopData
                    {
                        BuildingID = i,
                        ShelfStartIndex = currentShelfIdx,
                        ShelfCapacity = shelfSize,
                        PoolStartIndex = currentPoolIdx,
                        PoolCount = poolCount,
                        NextRestockTime = 0 // 立即触发第一次刷新
                    };

                    // A. 填充商品池数据 (Pool)
                    for (int k = 0; k < poolCount; k++)
                    {
                        var cfg = marker.ShopItems[k];
                        GlobalShopProductPool[currentPoolIdx + k] = new ShopProductPoolItem
                        {
                            ItemID = (int)cfg.ItemID,
                            MinStock = cfg.InitialStock, // 复用字段：Initial作为Min
                            MaxStock = cfg.MaxStock > 0 ? cfg.MaxStock : 99,
                            PriceMultiplier = cfg.PriceMultiplier > 0 ? cfg.PriceMultiplier : 1.0f,
                            IsPermanent = cfg.IsPermanent
                        };
                    }

                    // B. 初始化货架 (Shelf) - 全部置空，等待 Job 刷新
                    for (int k = 0; k < shelfSize; k++)
                    {
                        GlobalShopInventory[currentShelfIdx + k] = new ShopInventoryItem { ItemID = 0 };
                    }

                    currentShopIdx++;
                    currentShelfIdx += shelfSize;
                    currentPoolIdx += poolCount;
                }
            }


            // 清空
            for (int i = 0; i < AllInventories.Length; i++) AllInventories[i] = new InventorySlot { ItemID = 0, Count = 0 };


            // 2. 准备 NavMesh 环境
            _navMeshWorldWrapper = new NativeArray<NavMeshWorld>(1, Allocator.Persistent);
            _navMeshWorldWrapper[0] = NavMeshWorld.GetDefaultWorld();
            if (!_navMeshWorldWrapper[0].IsValid()) Debug.LogError("FATAL: NavMeshWorld is INVALID!");

            // 1. 计算总坑位数
            int totalSlots = 0;
            for (int i = 0; i < bCount; i++) totalSlots += AllBuildings[i].MaxCapacity;

            // 2. 分配内存
            AllBuildingSlots = new NativeArray<float3>(totalSlots, Allocator.Persistent);
            BuildingSlotStates = new NativeArray<int>(totalSlots, Allocator.Persistent);

            // 3. 初始化状态为 -1 (空)
            for (int i = 0; i < totalSlots; i++) BuildingSlotStates[i] = -1;

            // 4. 生成坐标并回填 Index
            int currentSlotIndex = 0;
            for (int i = 0; i < bCount; i++)
            {
                var b = AllBuildings[i];
                // 回填 StartIndex
                b.SlotStartIndex = currentSlotIndex;
                AllBuildings[i] = b; // 结构体是值类型，修改后要写回

                // 生成具体坐标
                // 策略: 简单的同心圆分布
                float3 center = b.Position;
                int cap = b.MaxCapacity;
                float ringRadius = 2.0f;
                int ringCount = 0;
                int itemsInRing = 6;

                for (int k = 0; k < cap; k++)
                {
                    // 简单的螺旋排布
                    if (k >= ringCount + itemsInRing)
                    {
                        ringRadius += 1.5f; // 下一圈半径变大
                        ringCount += itemsInRing;
                        itemsInRing = (int)(ringRadius * 3.14f); // 周长估算容量
                    }

                    float angle = (k % itemsInRing) * (math.PI * 2 / itemsInRing);
                    float3 offset = new float3(math.cos(angle), 0, math.sin(angle)) * ringRadius;

                    AllBuildingSlots[currentSlotIndex + k] = center + offset;
                }
                currentSlotIndex += cap;
            }

            // =======================================================
            // [v2.1.1 NEW] 从场景配置中烘焙资源数据
            // =======================================================
            var resourceMarkers = FindObjectsOfType<ResourceMarker>();
            int rCount = resourceMarkers.Length;
            AllResources = new NativeArray<ResourceNode>(rCount, Allocator.Persistent);

            for (int i = 0; i < rCount; i++)
            {
                var marker = resourceMarkers[i];
                AllResources[i] = new ResourceNode
                {
                    ID = i,
                    Type = marker.Type,
                    Position = marker.transform.position,
                    Value = marker.Value,
                    AmountLeft = marker.Amount,
                    RestTime=marker.RestTime,
                    TmpAmountLeft= marker.Amount,
                };
                marker.Init(i, this);
            }
            //Debug.Log($"[EcoSim] Baked {rCount} resource nodes from scene.");


            // 2. 初始化体素地图 (如果没有外部系统赋值，就建个空的防报错)
            if (!GlobalVoxelMap.IsCreated)
            {
                int totalVoxels = VoxelMapSize.x * VoxelMapSize.y * VoxelMapSize.z;
                GlobalVoxelMap = new NativeArray<byte>(totalVoxels, Allocator.Persistent);
            }

            // 3. 构建资源网格 (一次性静态构建)
            //int rCount = AllResources.Length;
            if (rCount > 0)
            {
                var rGridIDs = new NativeArray<int>(rCount, Allocator.TempJob);
                var rIndices = new NativeArray<int>(rCount, Allocator.TempJob);

                // 计算 GridID (逻辑需与 Job 保持一致: CellSize=5.0f)
                //float rCellSize = 5.0f;
                //int rGridWidth = 65535;

                // 使用 Job 并行计算 (比主线程快)
                var rCalcJob = new CalcGridIDJob // 复用之前的 Job, 但需要适配 ResourceNode 结构?
                {
                    // CalcGridIDJob 用的是 EntityState，ResourceNode 结构不同
                    // 这里简单起见，我们手写一个小 Job 或者直接主线程循环
                    // 鉴于初始化只有一次，主线程循环 2000 次是可以接受的
                };

                // 主线程构建资源 GridID
                for (int i = 0; i < rCount; i++)
                {
                    float3 pos = AllResources[i].Position;
                    int x = (int)math.floor(pos.x / _cellSize) + 10000;
                    int y = (int)math.floor(pos.z / _cellSize) + 10000;
                    int hash = math.abs((x * 73856093) ^ (y * 19349663)) % _gridWidth;
                    rGridIDs[i] = hash;
                    rIndices[i] = i;
                }

                // 排序
                //var rSortJob = rIndices.Sort(new GridIDComparer { GridIDs = rGridIDs });
                //rSortJob.Complete();
                rIndices.Sort(new GridIDComparer { GridIDs = rGridIDs });

                // 构建 Buckets
                _resourceBuckets = new NativeArray<SpatialBucket>(_gridWidth, Allocator.Persistent);
                _resourceSortedIndices = new NativeArray<int>(rCount, Allocator.Persistent);
                rIndices.CopyTo(_resourceSortedIndices); // 保存排序后的索引

                // 填充 Buckets (清空)
                for (int i = 0; i < _gridWidth; i++) _resourceBuckets[i] = new SpatialBucket { StartIndex = -1, Count = 0 };

                // 填充 Buckets (数据)
                int currentID = rGridIDs[rIndices[0]];
                int start = 0;
                for (int i = 1; i < rCount; i++)
                {
                    int id = rGridIDs[rIndices[i]];
                    if (id != currentID)
                    {
                        _resourceBuckets[currentID] = new SpatialBucket { StartIndex = start, Count = i - start };
                        currentID = id;
                        start = i;
                    }
                }
                _resourceBuckets[currentID] = new SpatialBucket { StartIndex = start, Count = rCount - start };

                rGridIDs.Dispose();
                rIndices.Dispose();
            }
            else
            {
                // 防空指针
                _resourceBuckets = new NativeArray<SpatialBucket>(65535, Allocator.Persistent);
                _resourceSortedIndices = new NativeArray<int>(0, Allocator.Persistent);
            }


            // 3. 生成实体 (此时已有建筑数据可供查询)
            NpcManager.Instance.Initialize();
        }


        public static class SocialKeyHelper
        {
            // [v14.3 FIX] 使用 UID 组合，而非 Index
            // 这样即使 Index 变了，关系依然存在
            public static long GetKey(long subjectUID, long targetUID)
            {
                // 简单的位组合 (假设 UID 低位随机性较好)
                // 为了减少冲突，可以使用 Hash 算法，或者简单的异或位移
                // 假设 UID 是雪花算法生成的，高位是时间，低位是序列
                // 我们可以用 System.HashCode 或者自定义混淆

                // 方案 A: 简单的 XOR (冲突率高，不推荐)
                // 方案 B: 旋转异或
                // return subjectUID ^ (targetUID << 13 | targetUID >> 51);

                // 方案 C: 为了绝对安全，Key 应该是 128位的 (GUID)。但 NativeHashMap 不支持 128位 Key。
                // 
                // 妥协方案: 使用 Unity.Mathematics.Random 的 Hash 算法生成 64位 Hash
                // xxHash64 是理想选择，但这里我们用简单的 split mix

                uint h1 = (uint)subjectUID.GetHashCode();
                uint h2 = (uint)targetUID.GetHashCode();
                return ((long)h1 << 32) | h2;

                // 注意: 这种 Hash 可能会冲突。
                // 但在游戏规模 (几千人) 下，概率极低。
                // 真正的解决之道是 NativeHashMap<Hash128, Record> (DOTS 1.0 支持，但这里假设通用)
            }
        }


        private void DisposeWorld()
        {
            if (AllStats.IsCreated) AllStats.Dispose();
            if (AllStates.IsCreated) AllStates.Dispose();
            if (NextStates.IsCreated) NextStates.Dispose();
            if (AllMemories.IsCreated) AllMemories.Dispose();
            if (GlobalSocialMap.IsCreated) GlobalSocialMap.Dispose();
            if (BuffDatabase.IsCreated) BuffDatabase.Dispose();
            if (SkillDatabase.IsCreated) SkillDatabase.Dispose();
            if (ItemDatabase.IsCreated) ItemDatabase.Dispose();
            if (GlobalEquipmentMap.IsCreated) GlobalEquipmentMap.Dispose();
            if (AllShops.IsCreated) AllShops.Dispose();
            if (GlobalShopInventory.IsCreated) GlobalShopInventory.Dispose();
            if (GlobalShopProductPool.IsCreated) GlobalShopProductPool.Dispose();
            if (AllInventories.IsCreated) AllInventories.Dispose();
            if (_equipmentQueue.IsCreated) _equipmentQueue.Dispose();

            if (BuffIndexMap.IsCreated) BuffIndexMap.Dispose();
            if (SkillIndexMap.IsCreated) SkillIndexMap.Dispose();
            if (ItemIndexMap.IsCreated) ItemIndexMap.Dispose();

            if (_activeProjectiles.IsCreated) _activeProjectiles.Dispose();
            if (_projectileHitQueue.IsCreated) _projectileHitQueue.Dispose();

            if (_gridIDs.IsCreated) _gridIDs.Dispose();
            if (_sortedIndices.IsCreated) _sortedIndices.Dispose();
            if (_spatialBuckets.IsCreated) _spatialBuckets.Dispose();
            if (_attackQueue.IsCreated) _attackQueue.Dispose();
            if (_projectileQueue.IsCreated) _projectileQueue.Dispose();
            if (_transformAccess.isCreated) _transformAccess.Dispose();
            if (_explosionQueue.IsCreated) _explosionQueue.Dispose();
            if (AllNavData.IsCreated) AllNavData.Dispose();
            if (GlobalPathfindingBudget.IsCreated) GlobalPathfindingBudget.Dispose();
            if (AllBuildings.IsCreated) AllBuildings.Dispose();
            if (AllResources.IsCreated) AllResources.Dispose();
            if (BuildingOccupancy.IsCreated) BuildingOccupancy.Dispose();
            if (AllBuildingSlots.IsCreated) AllBuildingSlots.Dispose();
            if (BuildingSlotStates.IsCreated) BuildingSlotStates.Dispose();

            if (_activeProjectiles.IsCreated) _activeProjectiles.Dispose();
            if (_projectileHitQueue.IsCreated) _projectileHitQueue.Dispose();
            if (_resourceBuckets.IsCreated) _resourceBuckets.Dispose();
            if (_resourceSortedIndices.IsCreated) _resourceSortedIndices.Dispose();
            if (GlobalVoxelMap.IsCreated) GlobalVoxelMap.Dispose();


            if (GlobalUIDMap.IsCreated) GlobalUIDMap.Dispose();
            if (_socialQueue.IsCreated) _socialQueue.Dispose();

            // [v16.0 NEW] 释放记忆缓冲区
            if (GlobalMemoryBuffer.IsCreated) GlobalMemoryBuffer.Dispose();


            if (SnowflakeState.IsCreated) SnowflakeState.Dispose();

            // 3. [关键修复] 释放 NavMeshWorld 包装器 (修复 Leak Detected: 1 allocation)
            if (_navMeshWorldWrapper.IsCreated) _navMeshWorldWrapper.Dispose();
            // 4. 释放寻路查询对象池 (使用 Unsafe 方式避免 SafetyHandle 报错)
            if (PreAllocatedQueries.IsCreated)
            {
                unsafe
                {
                    var ptr = (UnityEngine.Experimental.AI.NavMeshQuery*)NativeArrayUnsafeUtility.GetUnsafePtr(PreAllocatedQueries);
                    for (int i = 0; i < PreAllocatedQueries.Length; i++)
                    {
                        try { ptr[i].Dispose(); } catch { } // 强制忽略关闭时的错误
                    }
                }
                PreAllocatedQueries.Dispose();
            }

        }

        // ===================================================================================
        // [v4.4 NEW] 外部控制 API (External Control API)
        // 注意：只能在主线程调用，且必须在 Job 完成后 (即 LateUpdate 或下一帧 Update 初)
        // ===================================================================================

        /// <summary>
        /// [API] 命令单位移动到指定位置
        /// </summary>
        /// <param name="entityIndex">单位索引</param>
        /// <param name="targetPos">目标世界坐标</param>
        /// <param name="forceTeleport">是否直接瞬移过去</param>
        public void CommandMoveTo(int entityIndex, Vector3 targetPos, bool forceTeleport = false)
        {
            if (entityIndex < 0 || entityIndex >= entityCount) return;

            // 先清理旧坑位，防止数据腐烂
            ForceFreeSlotMainThread(entityIndex);

            // 1. 获取数据副本
            var state = AllStates[entityIndex];
            var nav = AllNavData[entityIndex];

            // 2. 设置目标
            state.TargetPosition = targetPos;

            if (forceTeleport)
            {
                // 瞬移模式
                state.Position = targetPos;
                state.TeleportMode = 1; // 1 = Arbitrary Teleport

                // 停止导航状态
                nav.IsStopped = true;
                nav.HasPath = false;
                nav.Waypoints.Clear();
            }
            else
            {
                // 正常移动模式
                // 切换为 Idle 或 Adventure 以便让移动逻辑接管，或者自定义一个 ActionType.ForcedMove
                // 这里我们暂用 Idle，但带有明确的 TargetPosition 和导航状态

                // 如果当前在睡觉或工作，可能需要强制打断
                state.CurrentAction = ActionType.Idle;
                state.OccupiedBuildingID = -1; // 强制离座 (注意：这里没做 FreeSlot 原子操作，可能会残留坑位占用，建议仅用于调试或非坑位状态)

                // 激活导航
                nav.Destination = targetPos;
                nav.IsStopped = false;
                nav.HasPath = false;
                nav.WaypointIndex = 0;
                nav.Waypoints.Clear(); // 清空以触发重算
                nav.LastPathTarget = new float3(-9999, -9999, -9999); // 强制刷新
            }

            // 3. 写回数据
            AllStates[entityIndex] = state;
            AllNavData[entityIndex] = nav;
        }

        /// <summary>
        /// [API] 停止单位导航 (原地待命)
        /// </summary>
        public void CommandStop(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= entityCount) return;

            // 先清理旧坑位，防止数据腐烂
            ForceFreeSlotMainThread(entityIndex);

            var nav = AllNavData[entityIndex];
            var state = AllStates[entityIndex];

            nav.IsStopped = true;
            nav.HasPath = false;
            nav.Waypoints.Clear();

            // 打断当前行为
            state.CurrentAction = ActionType.Idle;

            AllNavData[entityIndex] = nav;
            AllStates[entityIndex] = state;
        }

        /// <summary>
        /// [API] 恢复单位导航 (继续前往当前目标)
        /// </summary>
        public void CommandResume(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= entityCount) return;

            var nav = AllNavData[entityIndex];
            var state = AllStates[entityIndex];

            nav.IsStopped = false;
            nav.HasPath = true;
            // 不清空 Waypoints，尝试继续走。如果卡住了，下一帧 Job 会自动重算。

            AllNavData[entityIndex] = nav;
        }

        /// <summary>
        /// [API] 修改单位基础移动速度
        /// </summary>
        /// <param name="entityIndex">单位索引</param>
        /// <param name="newSpeed">新速度 (米/秒)</param>
        public void CommandSetSpeed(int entityIndex, float newSpeed)
        {
            if (entityIndex < 0 || entityIndex >= entityCount) return;

            var stats = AllStats[entityIndex];
            stats.MoveSpeed = newSpeed;
            AllStats[entityIndex] = stats;
        }

        /// <summary>
        /// [API] 强制设置单位状态 (如强制睡觉、强制战斗)
        /// </summary>
        public void CommandSetAction(int entityIndex, ActionType action, int targetID = -1)
        {
            if (entityIndex < 0 || entityIndex >= entityCount) return;

            var state = AllStates[entityIndex];
            state.CurrentAction = action;
            if (targetID != -1) state.TargetID = targetID;

            // 重置进度
            state.ActionProgress = 0;

            AllStates[entityIndex] = state;
        }

        // [辅助] 主线程安全的退坑方法
        private void ForceFreeSlotMainThread(int entityIndex)
        {
            var state = AllStates[entityIndex];
            if (state.OccupiedBuildingID != -1)
            {
                int slotIdx = state.OccupiedBuildingID;
                int bID = state.TargetID;

                // 1. 释放椅子
                BuildingSlotStates[slotIdx] = -1;

                // 2. 减少计数
                if (bID >= 0 && bID < BuildingOccupancy.Length)
                {
                    BuildingOccupancy[bID]--;
                }

                state.OccupiedBuildingID = -1;
                AllStates[entityIndex] = state;
            }
        }


        // [API] 对指定单位施加力 (击退/击飞)
        public void CommandApplyForce(int index, Vector3 force)
        {
            if (index < 0 || index >= entityCount) return;
            var state = AllStates[index];

            // 直接叠加到 ExternalForce，等待 Job 处理
            state.ExternalForce += (float3)force;

            // 如果力很大，自动打断当前动作
            if (force.sqrMagnitude > 25.0f)
            {
                state.CurrentAction = ActionType.Idle;
            }

            AllStates[index] = state;
        }

        // [API] 范围爆炸 (击飞一群人)
        public void CommandExplosion(Vector3 center, float force, float radius, float uplift)
        {
            // 这个通常在 Job 里做 (ProjectileMoveJob)，但如果主线程想调用：
            // 遍历所有单位 (性能较差，慎用)
            for (int i = 0; i < entityCount; i++)
            {
                float3 pos = AllStates[i].Position;
                if (math.distancesq(pos, center) < radius * radius)
                {
                    float3 f = PhysicsEffectUtils.CalculateExplosionForce(pos, center, force, radius, uplift);
                    CommandApplyForce(i, f);
                }
            }
        }

        // [API] 施加状态 (击倒/眩晕)
        public void CommandApplyStatus(int index, PhysicsState status, float duration)
        {
            if (index < 0 || index >= entityCount) return;
            var state = AllStates[index];
            state.PhysState = status;
            state.PhysStateTimer = duration;
            state.CurrentAction = ActionType.Idle; // 打断
            AllStates[index] = state;
        }



        // 切换控制权
        public void CommandSetPlayerControl(int index, bool enable)
        {
            if (index < 0 || index >= entityCount) return;
            var state = AllStates[index];
            state.IsPlayerControlled = enable;

            if (enable)
            {
                state.CurrentAction = ActionType.Idle;
                state.VerticalVelocity = 0;
                // 停止 AI 寻路
                var nav = AllNavData[index];
                nav.IsStopped = true;
                nav.HasPath = false;
                nav.Waypoints.Clear();
                AllNavData[index] = nav;
            }
            AllStates[index] = state;
        }

        // 切换飞行模式
        public void CommandToggleFlight(int index)
        {
            if (index < 0 || index >= entityCount) return;
            var state = AllStates[index];
            state.IsFlying = !state.IsFlying;
            state.VerticalVelocity = 0; // 重置速度
            AllStates[index] = state;
        }

        // 输入同步
        public void CommandPlayerInput(int index, Vector3 dir, bool jump, bool crouch, bool attack)
        {
            if (index < 0 || index >= entityCount) return;
            var state = AllStates[index];
            if (state.IsPlayerControlled)
            {
                state.PlayerInputDirection = dir;
                state.PlayerInputJump = jump;
                state.PlayerInputCrouch = crouch;
                state.PlayerInputAttack = attack;
            }
            AllStates[index] = state;
        }

        private void OnDrawGizmos()
        {
            // 确保数据已初始化且游戏正在运行
            if (ShowSlotGizmos && AllBuildingSlots.IsCreated && BuildingSlotStates.IsCreated)
            {
                for (int i = 0; i < AllBuildingSlots.Length; i++)
                {
                    // 获取数据
                    Vector3 pos = AllBuildingSlots[i]; // float3 隐式转 Vector3
                    int occupantID = BuildingSlotStates[i];
                    bool isOccupied = occupantID != -1;

                    // 过滤显示
                    if (ShowOccupiedOnly && !isOccupied) continue;

                    // 设置颜色与形状
                    if (isOccupied)
                    {
                        // 被占用：实心红球
                        Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.9f); // 红色
                        Gizmos.DrawSphere(pos, 0.3f); // 实心球表示有人

                        // 可选：画一条线连向占用的单位 (如果单位在视距内)
                        // 注意：这里访问 AllStates 需要小心，因为是主线程访问 NativeArray
                        // if (AllStates.IsCreated && occupantID < AllStates.Length)
                        // {
                        //     Gizmos.DrawLine(pos, AllStates[occupantID].Position);
                        // }
                    }
                    else
                    {
                        // 空闲：空心绿球
                        Gizmos.color = new Color(0f, 1f, 0f, 0.5f); // 半透明绿色
                        Gizmos.DrawWireSphere(pos, 0.2f); // 空心圈表示空位
                    }
                }
            }

            //// [辅助显示] 建筑中心与范围
            //if (Application.isPlaying && AllBuildings.IsCreated)
            //{
            //    foreach (var b in AllBuildings)
            //    {
            //        Gizmos.color = new Color(1, 1, 1, 0.2f);
            //        Gizmos.DrawWireSphere(b.Position, b.Radius);
            //    }
            //}

            // 必须检查 AllNavData 是否已创建
            if (!showDebugGizmos || !AllStates.IsCreated || !AllNavData.IsCreated) return;

            int drawCount = Mathf.Min(entityCount, 300); // 限制绘制数量，防止卡顿

            for (int i = 0; i < drawCount; i++)
            {
                var state = AllStates[i];
                var stat = AllStats[i];
                var nav = AllNavData[i]; // [新增] 获取导航数据
                Vector3 pos = state.Position;

                // 1. 绘制本体颜色 (保持原样)
                Color c = Color.white;
                if (stat.Faction == FactionType.Human) c = Color.cyan;
                if (stat.Faction == FactionType.Orc) c = Color.green;
                if (stat.Faction == FactionType.Undead) c = Color.magenta;
                if (stat.Faction == FactionType.Zone) c = Color.yellow;
                if (state.CurrentAction == ActionType.Dead) c = Color.black;

                Gizmos.color = c;
                Gizmos.DrawWireSphere(pos, 0.5f);

                // 2. [新增] 绘制朝向 (红色短线) - 让你看清单位现在的脸朝哪
                Gizmos.color = Color.red;
                Gizmos.DrawLine(pos, pos + (Vector3)state.Direction * 1.5f);

                // 3. [新增] 绘制移动路径信息
                if (nav.HasPath && !nav.IsStopped)
                {
                    // A. 绘制最终目的地 (蓝色空心方块)
                    Gizmos.color = new Color(0, 0, 1, 0.5f);
                    Gizmos.DrawWireCube(nav.Destination, Vector3.one * 0.5f);
                    // Gizmos.DrawLine(pos, nav.Destination); // 可选：连线到终点

                    // B. 绘制当前正在前往的路点 (黄色实心球 + 线)
                    // 这是单位当前应该朝向的点！
                    if (nav.Waypoints.Length > 0 && nav.WaypointIndex < nav.Waypoints.Length)
                    {
                        Vector3 currentTarget = nav.Waypoints[nav.WaypointIndex];

                        Gizmos.color = Color.yellow;
                        Gizmos.DrawLine(pos, currentTarget);
                        Gizmos.DrawSphere(currentTarget, 0.2f);

                        // C. 绘制剩余路径 (灰色连线)
                        Gizmos.color = Color.gray;
                        for (int k = nav.WaypointIndex; k < nav.Waypoints.Length - 1; k++)
                        {
                            Gizmos.DrawLine(nav.Waypoints[k], nav.Waypoints[k + 1]);
                        }
                    }
                }

                // 4. 战斗目标连线 (保持原样)
                if (state.TargetID != -1 && state.CurrentAction == ActionType.Combat)
                {
                    Gizmos.color = new Color(1, 0, 0, 0.3f);
                    Gizmos.DrawLine(pos, state.TargetPosition);
                }
            }

            //if (PublicZone)
            //{
            //    Gizmos.color = new Color(1, 1, 0, 0.1f);
            //    Gizmos.DrawWireSphere(PublicZone.position, PublicRadius);
            //}
        }
    }
}
