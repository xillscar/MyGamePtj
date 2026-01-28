using EcoSim;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.AI;
using UnityEngine.Jobs;

namespace TheGame.Manager
{
    public class NpcManager : Singleton<NpcManager>
    {
        internal void Initialize()
        {
            var transforms = new Transform[EcoSimManager.Instance.entityCount];
            var rng = new Unity.Mathematics.Random(1234);
            float3 initSearchExtents = new float3(10.0f, 100.0f, 10.0f);

            for (int i = 0; i < EcoSimManager.Instance.entityCount; i++)
            {
                // A. 预分配 Query
                EcoSimManager.Instance.PreAllocatedQueries[i] = new NavMeshQuery(EcoSimManager.Instance._navMeshWorldWrapper[0], Allocator.Persistent, 512);
                var query = EcoSimManager.Instance.PreAllocatedQueries[i];

                // 生成 UID
                var uidGen = new SnowflakeGenerator(EcoSimManager.Instance.SnowflakeState);
                long newUID = uidGen.NextID(System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                // B. [v2.1.1 Update] 智能分配种族与出生点
                // -------------------------------------------------------------------
                // 1. 随机一个种族
                int fRoll = rng.NextInt(0, 4);
                FactionType faction = (FactionType)(fRoll + 1);

                // 2. 在 AllBuildings 中寻找属于该种族的 House 作为老家
                float3 homePos = float3.zero;
                bool foundHome = false;

                var buildings = EcoSimManager.Instance.AllBuildings;
                int count = buildings.Length;

                // 1. 随机生成一个起始下标
                int startIndex = UnityEngine.Random.Range(0, count);

                for (int ih = 0; ih < count; ih++)
                {
                    // 2. 通过取模运算实现循环回绕，保证能遍历所有元素
                    int index = (startIndex + ih) % count;
                    var bData = buildings[index];

                    if (bData.Type == BuildingType.House && bData.OwnerFaction == faction)
                    {
                        homePos = bData.Position;
                        foundHome = true;
                        break; // 找到即停，效率高
                    }
                }


                // 如果没找到基地(比如野怪)，就退回到硬编码的 Transform 位置
                if (!foundHome)
                {
                    if (faction == FactionType.Human && EcoSimManager.Instance.HumanBase) homePos = EcoSimManager.Instance.HumanBase.position;
                    else if (faction == FactionType.Orc && EcoSimManager.Instance.OrcBase) homePos = EcoSimManager.Instance.OrcBase.position;
                    else if (faction == FactionType.Undead && EcoSimManager.Instance.UndeadBase) homePos = EcoSimManager.Instance.UndeadBase.position;
                    else if (faction == FactionType.Zone && EcoSimManager.Instance.ZoneBase) homePos = EcoSimManager.Instance.ZoneBase.position;
                }

                // 3. 生成具体的随机出生点 (在老家半径内)
                float2 rndCircle = rng.NextFloat2Direction() * rng.NextFloat(0, 8.0f); // 8米半径
                float3 randomPos = homePos + new float3(rndCircle.x, 0, rndCircle.y);

                // -------------------------------------------------------------------

                // C. 吸附 NavMesh (保持原逻辑)
                NavMeshLocation validLoc = query.MapLocation(randomPos, initSearchExtents, 0);
                if (!query.IsValid(validLoc)) validLoc = query.MapLocation(homePos, initSearchExtents, 0);
                float3 finalPos = query.IsValid(validLoc) ? (float3)validLoc.position : randomPos;

                if (!query.IsValid(validLoc)) Debug.LogWarning($"Unit {i} failed to find NavMesh.");

                // D. 实例化物体
                if (EcoSimManager.Instance.entityPrefab.Length>0)
                {
                    var go = Instantiate(EcoSimManager.Instance.entityPrefab[((int)faction)-1], finalPos, Quaternion.identity);
                    transforms[i] = go.transform;
                    var view = go.AddComponent<EntityDebugView>();
                    view.Init(i, EcoSimManager.Instance);
                    go.name = $"Unit_{i}";
                    transforms[i].position = finalPos;
                }

                // E. 初始化 NavData
                var nav = new AgentNavData
                {
                    Waypoints = new FixedList512Bytes<float3>(),
                    HasPath = false,
                    IsStopped = true,
                    CurrentLocation = validLoc,

                    // [v1.6] 缓存老家位置
                    CachedHomeLocation = query.MapLocation(finalPos, initSearchExtents, 0),

                    Destination = finalPos,
                    LastPathTarget = finalPos
                };
                if (!query.IsValid(nav.CachedHomeLocation)) nav.CachedHomeLocation = validLoc;
                EcoSimManager.Instance.AllNavData[i] = nav;

                // F. 初始化 Stats (包含 v2.0 性格)
                var s = new EntityStats
                {
                    InventoryStartIndex = i * EcoSimManager.Instance.slotsPerEntity,
                    InventoryCapacity = EcoSimManager.Instance.slotsPerEntity,
                    Faction = faction,
                    UnitID=i,
                    UnitUID = newUID,
                    // [v2.0] 性格
                    Aggressiveness = rng.NextFloat(0.1f, 1.0f),
                    Diligence = rng.NextFloat(0.1f, 1.0f),
                    Greed = rng.NextFloat(0.1f, 1.0f),
                    SurvivalInstinct = rng.NextFloat(0.1f, 1.0f)
                };

                // 种族特色修正
                if (faction == FactionType.Orc) { s.Aggressiveness += 0.3f; s.Diligence -= 0.2f; }
                if (faction == FactionType.Human) { s.Diligence += 0.2f; s.SurvivalInstinct += 0.1f; }

                // 1. 基础性格 (正态分布比均匀分布更自然)
                s.Aggressiveness = Clamp01(rng.NextFloat(0.3f, 0.7f) + (faction == FactionType.Orc ? 0.3f : 0f));
                s.Diligence = Clamp01(rng.NextFloat(0.3f, 0.7f) + (faction == FactionType.Human ? 0.2f : 0f));
                s.Greed = rng.NextFloat(0.1f, 0.9f);
                s.SurvivalInstinct = rng.NextFloat(0.1f, 0.9f);
                
                // 2. 扩展性格
                s.Sociality = rng.NextFloat(0.1f, 0.9f);
                s.Honor = (faction == FactionType.Undead) ? rng.NextFloat(0f, 0.4f) : rng.NextFloat(0.2f, 0.9f);
                s.Stability = rng.NextFloat(0.2f, 0.8f);
                s.Curiosity = rng.NextFloat(0.1f, 0.9f);

                // 3. 特质生成 (基于属性阈值涌现)
                s.TraitsMask = 0;
                
                // 极端的属性衍生出特质
                if (s.Aggressiveness > 0.85f) s.TraitsMask |= (int)PersonalityTrait.Berserker;
                if (s.SurvivalInstinct > 0.85f) s.TraitsMask |= (int)PersonalityTrait.Coward;
                if (s.Sociality < 0.2f) s.TraitsMask |= (int)PersonalityTrait.Loner;
                if (s.Sociality > 0.8f) s.TraitsMask |= (int)PersonalityTrait.Charismatic;
                if (s.Diligence > 0.9f) s.TraitsMask |= (int)PersonalityTrait.Workaholic;
                
                // 随机特质 (天赋)
                if (rng.NextFloat() < 0.05f) s.TraitsMask |= (int)PersonalityTrait.Vengeful;
                if (rng.NextFloat() < 0.05f) s.TraitsMask |= (int)PersonalityTrait.Tactician;
                if (rng.NextFloat() < 0.05f && s.Honor < 0.3f) s.TraitsMask |= (int)PersonalityTrait.Cruel;

                // 职业/属性生成 (保持原逻辑)
                float cRoll = rng.NextFloat();
                if (cRoll < 0.4f)
                {
                    s.MaxHealth = 200; s.MaxMana = 50; s.MaxStamina = 150; s.MaxHunger = 100;
                    s.Defense = 20; s.MoveSpeed = 5.0f; s.BasePower = 7;
                    s.UnitClass = 1;
                }
                else if (cRoll < 0.7f)
                {
                    s.MaxHealth = 100; s.MaxMana = 150; s.MaxStamina = 100; s.MaxHunger = 80;
                    s.Defense = 5; s.MoveSpeed = 4.5f; s.BasePower = 6;
                    s.UnitClass = 2;
                }
                else
                {
                    s.MaxHealth = 150; s.MaxMana = 100; s.MaxStamina = 120; s.MaxHunger = 100;
                    s.Defense = 15; s.MoveSpeed = 5.0f; s.BasePower = 9;
                    s.UnitClass = 3;
                }

                //AllInventories[s.InventoryStartIndex] = ItemID.HealthPotion;

                // G. 初始化 State
                var state = new EntityState
                {
                    EntityUID = newUID,
                    CurrentHealth = s.MaxHealth,
                    CurrentMana = s.MaxMana,
                    CurrentStamina = s.MaxStamina,
                    CurrentHunger = s.MaxHunger,
                    Position = finalPos,
                    TargetPosition = finalPos,

                    // [关键] 绑定找到的建筑位置作为老家
                    HomePosition = homePos,

                    CurrentAction = ActionType.Idle,
                    TargetID = -1,
                    ActiveItemSlot = -1,
                    LastCombatTime = -999f,
                    Direction = new float3(0, 0, 1),
                    SelectedSkillIndex = -1,
                    OccupiedBuildingID = -1,
                    TeleportMode = 0,

                    FatherUID = 0,
                    MotherUID = 0,
                    SpouseUID = 0,
                    MasterUID = 0,
                };


                for (int k = 0; k < 8; k++) state.SkillCooldowns.Add(0f);

                EcoSimManager.Instance.AllStats[i] = s;
                EcoSimManager.Instance.AllStates[i] = state;
                EcoSimManager.Instance.NextStates[i] = state;
                EcoSimManager.Instance.AllMemories[i] = new EntityCombatMemory { PrimaryAggressorID = -1 };

                switch (s.UnitClass)
                {
                    case 1:
                        SkillManager.Instance.CommandAddSkill(i, 1001);
                        SkillManager.Instance.CommandAddSkill(i, 1003);
                        SkillManager.Instance.CommandAddSkill(i, 1004);
                        break;
                    case 2:
                        SkillManager.Instance.CommandAddSkill(i, 1002);
                        SkillManager.Instance.CommandAddSkill(i, 1005);
                        SkillManager.Instance.CommandAddSkill(i, 1006);
                        SkillManager.Instance.CommandAddSkill(i, 1004);
                        break;
                    case 3:
                        SkillManager.Instance.CommandAddSkill(i, 1001);
                        SkillManager.Instance.CommandAddSkill(i, 1002);
                        SkillManager.Instance.CommandAddSkill(i, 1007);
                        SkillManager.Instance.CommandAddSkill(i, 1004);
                        break;
                }
            }

            EcoSimManager.Instance._transformAccess = new TransformAccessArray(transforms);
        }

        private float Clamp01(float v) => math.clamp(v, 0f, 1f);

        // ===================================================================================
        // [v4.6 NEW] 单位生命周期管理 API (Lifecycle API)
        // ===================================================================================

        /// <summary>
        /// [API] 在指定位置生成一个新单位
        /// </summary>
        /// <param name="position">出生点</param>
        /// <param name="faction">阵营</param>
        /// <returns>新单位的索引 (如果满了返回 -1)</returns>
        public int CommandSpawnUnit(Vector3 position, FactionType faction)
        {
            if (EcoSimManager.Instance.entityCount >= EcoSimManager.Instance.AllStates.Length)
            {
                Debug.LogError("EcoSim: Max capacity reached! Cannot spawn more units.");
                return -1;
            }

            int newIndex = EcoSimManager.Instance.entityCount; // 分配新索引
            var uidGen = new SnowflakeGenerator(EcoSimManager.Instance.SnowflakeState);
            long newUID = uidGen.NextID(System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());



            // 1. 初始化 State
            var state = new EntityState
            {
                EntityUID = newUID,
                Position = position,
                TargetPosition = position,
                HomePosition = position, // 默认以出生点为家
                CurrentAction = ActionType.Idle,
                CurrentHealth = 100, // 初始值，稍后覆盖
                Direction = new float3(0, 0, 1),
                TargetID = -1,
                FocusTargetID = -1,
                OccupiedBuildingID = -1,
                ActiveItemSlot = -1,
                TeleportMode = 1, // 强制瞬移到出生点

                FatherUID = 0,
                MotherUID = 0,
                SpouseUID = 0,
                MasterUID = 0,
            };
            // 初始化 CD
            for (int k = 0; k < 8; k++) state.SkillCooldowns.Add(0f);

            // 2. 初始化 Stats
            var stats = new EntityStats
            {
                UnitID= newIndex,
                UnitUID = newUID,
                Faction = faction,
                MaxHealth = 100,
                MaxMana = 100,
                MaxStamina = 100,
                MaxHunger = 100,
                MoveSpeed = 5.0f,
                InventoryStartIndex = newIndex * EcoSimManager.Instance.slotsPerEntity, // 关键：分配背包内存段
                InventoryCapacity = EcoSimManager.Instance.slotsPerEntity,
                // 默认属性
                Aggressiveness = 0.5f,
                Diligence = 0.5f,
                Greed = 0.5f,
                SurvivalInstinct = 0.5f
            };

            // 3. 初始化 NavData
            var nav = new AgentNavData
            {
                IsStopped = true,
                HasPath = false,
                Destination = position,
                Waypoints = new FixedList512Bytes<float3>()
            };

            // 4. 初始化 Memory
            var mem = new EntityCombatMemory { PrimaryAggressorID = -1 };

            // 5. 写入 NativeArray
            EcoSimManager.Instance.AllStates[newIndex] = state;
            EcoSimManager.Instance.AllStats[newIndex] = stats;
            EcoSimManager.Instance.AllNavData[newIndex] = nav;
            EcoSimManager.Instance.AllMemories[newIndex] = mem;

            // 6. 清空该单位的背包 (防止复用脏数据)
            ItemManager.Instance.CommandClearInventory(newIndex);

            // [v16.0 NEW] 清空该单位的记忆缓冲区
            int memStart = newIndex * EcoSimManager.MEMORY_CAPACITY;
            for (int m = 0; m < EcoSimManager.MEMORY_CAPACITY; m++)
            {
                EcoSimManager.Instance.GlobalMemoryBuffer[memStart + m] = new MemoryFragment { UID = 0 };
            }

            // 7. 增加计数
            EcoSimManager.Instance.entityCount++;

            // 8. (可选) 创建 GameObject 表现层
            // 如果您使用了 TransformAccessArray，这里需要相应处理
            // 注意：TransformAccessArray 很难动态扩容，通常建议预先实例化好 Pool
            // 这里假设您有额外的逻辑处理 View，或者我们在 Update 里只同步活跃的

            return newIndex;
        }

        /// <summary>
        /// [API] 删除指定单位 (Swap Back Remove)
        /// 注意：这会改变原本在 entityCount-1 位置的单位的索引！
        /// </summary>
        public void CommandRemoveUnit(int indexToRemove)
        {
            if (indexToRemove < 0 || indexToRemove >= EcoSimManager.Instance.entityCount) return;

            int lastIndex = EcoSimManager.Instance.entityCount - 1;

            // 1. 如果删除的不是最后一个，需要搬运数据
            if (indexToRemove != lastIndex)
            {
                // 将 Last 的数据覆盖到 ToRemove
                EcoSimManager.Instance.AllStates[indexToRemove] = EcoSimManager.Instance.AllStates[lastIndex];
                EcoSimManager.Instance.AllStats[indexToRemove] = EcoSimManager.Instance.AllStats[lastIndex];
                EcoSimManager.Instance.AllNavData[indexToRemove] = EcoSimManager.Instance.AllNavData[lastIndex];
                EcoSimManager.Instance.AllMemories[indexToRemove] = EcoSimManager.Instance.AllMemories[lastIndex];

                // 【关键】背包数据搬运
                // 背包是平铺在 AllInventories 里的，必须一段一段拷过来
                int destStart = indexToRemove * EcoSimManager.Instance.slotsPerEntity;
                int srcStart = lastIndex * EcoSimManager.Instance.slotsPerEntity;
                for (int i = 0; i < EcoSimManager.Instance.slotsPerEntity; i++)
                {
                    EcoSimManager.Instance.AllInventories[destStart + i] = EcoSimManager.Instance.AllInventories[srcStart + i];
                }


                // 更新 Stats 里的 InventoryStartIndex 指针
                var stats = EcoSimManager.Instance.AllStats[indexToRemove];
                stats.InventoryStartIndex = destStart; // 指向新家
                EcoSimManager.Instance.AllStats[indexToRemove] = stats;

                // 【注意】如果有外部系统（如 View GameObject）引用了 index，
                // 需要通知它们：原先的 Unit(lastIndex) 现在变成了 Unit(indexToRemove)
                // 这部分逻辑依赖于您的表现层实现，这里仅处理数据层

                // [v16.0 NEW] 搬运记忆数据
                // 将 LastIndex 的 256 条记忆搬运到 IndexToRemove
                int destMemStart = indexToRemove * EcoSimManager.MEMORY_CAPACITY;
                int srcMemStart = lastIndex * EcoSimManager.MEMORY_CAPACITY;
                // 利用 NativeArray.Copy (如果可以用) 或者循环赋值
                // 这里手动循环更安全
                for (int m = 0; m < EcoSimManager.MEMORY_CAPACITY; m++)
                {
                    EcoSimManager.Instance.GlobalMemoryBuffer[destMemStart + m] =
                        EcoSimManager.Instance.GlobalMemoryBuffer[srcMemStart + m];
                }
            }

            // 2. 减少计数
            EcoSimManager.Instance.entityCount--;

            // 3. (可选) 清理 Last 位置的数据 (非必须，因为下次 Spawn 会覆盖)
        }

        /// <summary>
        /// [API] 重置单位状态 (满血复活/传送到指定点)
        /// </summary>
        public void CommandRefreshUnit(int index, Vector3 respawnPos)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;

            var state = EcoSimManager.Instance.AllStates[index];
            var stats = EcoSimManager.Instance.AllStats[index];

            // 恢复数值
            state.CurrentHealth = stats.MaxHealth;
            state.CurrentMana = stats.MaxMana;
            state.CurrentStamina = stats.MaxStamina;
            state.CurrentHunger = stats.MaxHunger;
            state.CurrentAction = ActionType.Idle;

            // 传送
            state.Position = respawnPos;
            state.TargetPosition = respawnPos;
            state.TeleportMode = 1; // 强制瞬移

            // 清除仇恨
            var mem = EcoSimManager.Instance.AllMemories[index];
            mem.Clear();
            EcoSimManager.Instance.AllMemories[index] = mem;

            // 停止导航
            var nav = EcoSimManager.Instance.AllNavData[index];
            nav.IsStopped = true;
            nav.HasPath = false;
            nav.Waypoints.Clear();
            EcoSimManager.Instance.AllNavData[index] = nav;

            EcoSimManager.Instance.AllStates[index] = state;
        }

        // ===================================================================================
        // [v4.6 NEW] 属性修改 API (Attribute API)
        // ===================================================================================

        /// <summary>
        /// [API] 修改单位基础属性
        /// </summary>
        public void CommandModifyStats(int index, float maxHp, float maxMana, float moveSpeed, float basePower)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;

            var stats = EcoSimManager.Instance.AllStats[index];

            stats.MaxHealth = maxHp;
            stats.MaxMana = maxMana;
            stats.MoveSpeed = moveSpeed;
            stats.BasePower = basePower;

            // 同时也修正当前值，防止溢出
            var state = EcoSimManager.Instance.AllStates[index];
            if (state.CurrentHealth > maxHp) state.CurrentHealth = maxHp;
            if (state.CurrentMana > maxMana) state.CurrentMana = maxMana;

            EcoSimManager.Instance.AllStats[index] = stats;
            EcoSimManager.Instance.AllStates[index] = state;
        }

        /// <summary>
        /// [API] 修改单位性格 (0.0 ~ 1.0)
        /// </summary>
        public void CommandModifyPersonality(int index, float aggro, float diligence, float greed, float survival)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;

            var stats = EcoSimManager.Instance.AllStats[index];
            stats.Aggressiveness = math.clamp(aggro, 0f, 1f);
            stats.Diligence = math.clamp(diligence, 0f, 1f);
            stats.Greed = math.clamp(greed, 0f, 1f);
            stats.SurvivalInstinct = math.clamp(survival, 0f, 1f);

            EcoSimManager.Instance.AllStats[index] = stats;
        }

        /// <summary>
        /// [API] 修改当前状态值 (如加血、扣蓝)
        /// </summary>
        public void CommandModifyCurrentValues(int index, float hpDelta, float manaDelta, float hungerDelta)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;

            var state = EcoSimManager.Instance.AllStates[index];
            var stats = EcoSimManager.Instance.AllStats[index];

            state.CurrentHealth = math.clamp(state.CurrentHealth + hpDelta, 0, stats.MaxHealth);
            state.CurrentMana = math.clamp(state.CurrentMana + manaDelta, 0, stats.MaxMana);
            state.CurrentHunger = math.clamp(state.CurrentHunger + hungerDelta, 0, stats.MaxHunger);

            // 如果血量归零，触发死亡
            if (state.CurrentHealth <= 0 && state.CurrentAction != ActionType.Dead)
            {
                state.CurrentAction = ActionType.Dead;
                // 可以在这里处理掉落逻辑
            }

            EcoSimManager.Instance.AllStates[index] = state;
        }


        public void CommandAttackPosition(int entityIndex, ActionType actionType, Vector3 targetPos)
        {
            // 1. 获取 State
            var state = EcoSimManager.Instance.AllStates[entityIndex];

            // 2. 强制中断当前行为 (包括清除记忆，因为这是新命令)
            state.HasMemory = false;
            state.OccupiedBuildingID = -1; // 需配合 FreeSlot 逻辑

            // 3. 设置状态
            state.CurrentAction = actionType;
            state.TargetPosition = targetPos;
            state.TargetID = -1;

            // 4. 写回
            EcoSimManager.Instance.AllStates[entityIndex] = state;
        }
    }
}
