using NUnit.Framework.Interfaces;
using System;
using System.Collections.Generic;
using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using static EcoSim.GameUIViewHelper;

namespace EcoSim
{
    // ===================================================================================
    // VERSION v5.4 FIXED - ActionExecutionJob
    // 修复: ResumeNavigation 中 HasPath 状态设置错误导致的穿墙问题
    // ===================================================================================
    [BurstCompile]
    public struct ActionExecutionJob : IJobParallelFor
    {
        public NativeArray<EntityState> States;
        [ReadOnly] public NativeArray<EntityState> ReadOnlyStates;
        [ReadOnly] public NativeArray<EntityStats> Stats;
        [ReadOnly] public NativeArray<SkillData> SkillDB;
        [ReadOnly] public NativeArray<int> SkillIndexMap;
        // [v7.2 NEW] 新增 Buff 数据库引用，用于查询 Buff 持续时间
        [ReadOnly] public NativeArray<BuffData> BuffDatabase;
        [ReadOnly] public NativeArray<int> BuffIndexMap;

        // [v5.1] 空间分区数据
        [ReadOnly] public NativeArray<SpatialBucket> SpatialBuckets;
        [ReadOnly] public NativeArray<int> SortedIndices;
        [ReadOnly] public NativeArray<int> GridIDs;
        public int GridWidth;

        public NativeArray<AgentNavData> NavData;

        [ReadOnly] public NativeArray<BuildingData> AllBuildingsDB;
        [ReadOnly] public NativeArray<float3> AllBuildingSlots;
        [NativeDisableContainerSafetyRestriction] public NativeArray<int> BuildingSlotStates;
        [NativeDisableContainerSafetyRestriction] public NativeArray<int> Occupancy;
        [NativeDisableContainerSafetyRestriction] public NativeArray<ResourceNode> AllResourcesDB;

        public NativeQueue<AttackEvent>.ParallelWriter AttackQueue;
        public NativeQueue<ProjectileSpawnEvent>.ParallelWriter ProjectileQueue;

        public NativeArray<EntityCombatMemory> Memories;

        [ReadOnly] public NativeArray<ItemData> ItemDatabase;
        [ReadOnly] public NativeArray<int> ItemIndexMap;

        [ReadOnly] public NativeArray<ShopData> AllShops;
        [NativeDisableContainerSafetyRestriction] public NativeArray<ShopInventoryItem> ShopInventory;
        [NativeDisableContainerSafetyRestriction] public NativeArray<InventorySlot> Inventories;

        [NativeDisableContainerSafetyRestriction] public NativeArray<long> SnowflakeState;

        public NativeQueue<SocialInteractionEvent>.ParallelWriter SocialQueue;
        public long CurrentEpochMillis;

        public float logicDt;
        public float CurrentTime;
        public float CellSize;
        public uint Seed;
        public float WorldTimeOfDay;

        public void Execute(int index)
        {
            var state = States[index];
            var stat = Stats[index];
            var nav = NavData[index];
            var rng = new Unity.Mathematics.Random(Seed + (uint)index);

            // [v18.0 NEW] 玩家控制分支
            if (state.IsPlayerControlled)
            {
                // 清除之前的 AI 行为状态
                if (state.CurrentAction != ActionType.Idle && state.CurrentAction != ActionType.Combat)
                {
                    state.CurrentAction = ActionType.Idle;
                }

                // 处理攻击输入
                if (state.PlayerInputAttack)
                {
                    // 强制触发普攻 (这里简化，假设技能0是普攻)
                    state.SelectedSkillIndex = 0;
                    ProcessCombatExecution(index, ref state, ref stat); // 复用战斗逻辑
                }

                // 玩家移动不走 NavMesh 寻路，而是直接驱动物理
                // 所以这里不需要 ResumeNavigation

                // 写回并返回 (跳过后面的 AI 状态机和生理需求)
                States[index] = state;
                NavData[index] = nav;
                return;
            }


            // 1. 自动脱困
            ProcessRescue(index, ref state, ref nav);

            // 2. 状态机行为
            ProcessStateMachine(index, ref state, ref stat, ref nav, ref rng);

            // 3. 生理流逝与阻断 (核心修改)
            ProcessMetabolism(index, ref state, ref stat,ref nav);

            // 4. 并行物品使用
            ProcessItemConsumption(index, ref state, ref stat);

            // 5. 技能冷却与触发
            ProcessCombatExecution(index, ref state, ref stat);

            States[index] = state;
            NavData[index] = nav;
        }

        private ItemData GetItem(int index)
        {
            ItemData data = new ItemData();
            data.ID = -1;
            if (index >= 0 && index < ItemIndexMap.Length)
            {
                // 2. 查表获取真实 Index (极快)
                int realIndex = ItemIndexMap[index];

                if (realIndex != -1)
                {
                    // 3. 拿到数据
                    data = ItemDatabase[realIndex];
                }
            }
            return data;
        }

        internal BuffData GetBuff(int index)
        {
            BuffData data = new BuffData();
            data.ID = -1;
            if (index >= 0 && index < BuffIndexMap.Length)
            {
                // 2. 查表获取真实 Index (极快)
                int realIndex = BuffIndexMap[index];

                if (realIndex != -1)
                {
                    // 3. 拿到数据
                    data = BuffDatabase[realIndex];
                }
            }
            return data;
        }

        internal SkillData GetSkill(int index)
        {
            SkillData data = new SkillData();
            data.ID = -1;
            if (index >= 0 && index < SkillIndexMap.Length)
            {
                // 2. 查表获取真实 Index (极快)
                int realIndex = SkillIndexMap[index];

                if (realIndex != -1)
                {
                    // 3. 拿到数据
                    data = SkillDB[realIndex];
                }
            }
            return data;
        }

        // ===================================================================================
        // SUB-ROUTINES
        // ===================================================================================

        private void ProcessRescue(int index, ref EntityState state, ref AgentNavData nav)
        {
            if (nav.NeedsRescue)
            {
                FreeSlot(ref state);
                state.Position = state.HomePosition;
                state.TargetPosition = state.HomePosition;
                TeleportEntity(ref state, ref nav, 2); // ToHome
                state.CurrentAction = ActionType.Idle;
                state.ActionProgress = 0;
            }
        }

        private void ProcessStateMachine(int index, ref EntityState state, ref EntityStats stat, ref AgentNavData nav, ref Unity.Mathematics.Random rng)
        {
            switch (state.CurrentAction)
            {
                case ActionType.GoToWork:
                case ActionType.GoToEat:
                case ActionType.GoToSleep:
                    if (state.TargetID < 0 || state.TargetID >= AllBuildingsDB.Length)
                    {
                        state.CurrentAction = ActionType.Idle;
                        break;
                    }

                    var targetB = AllBuildingsDB[state.TargetID];

                    // 1. 校验当前坑位是否合法
                    if (state.OccupiedBuildingID != -1)
                    {
                        bool isSlotValid = (state.OccupiedBuildingID >= targetB.SlotStartIndex &&
                                            state.OccupiedBuildingID < targetB.SlotStartIndex + targetB.MaxCapacity);
                        if (!isSlotValid) FreeSlot(ref state);
                    }

                    // 2. 尝试抢坑
                    if (state.OccupiedBuildingID == -1)
                    {
                        int slotIndex = TryReserveSlot(state.TargetID, index);
                        if (slotIndex != -1)
                        {
                            state.OccupiedBuildingID = slotIndex;
                            state.TargetPosition = AllBuildingSlots[slotIndex];
                            ResumeNavigation(ref state, ref nav);
                        }
                        else
                        {
                            state.CurrentAction = ActionType.Queueing;
                            state.ActionProgress = 0;
                            StopNavigation(ref nav);
                        }
                    }

                    // 3. 判定到达
                    if (state.OccupiedBuildingID != -1)
                    {
                        float distToSlot = GDistance(state.Position, state.TargetPosition);
                        if (distToSlot < 0.8f) CommitEntry(ref state, ref nav);
                        else if (nav.IsStopped && distToSlot < 2.0f) CommitEntry(ref state, ref nav);
                    }
                    break;

                case ActionType.Queueing:
                    state.ActionProgress += logicDt;
                    if (state.ActionProgress > 1.0f)
                    {
                        state.ActionProgress = 0;
                        int sIdx = TryReserveSlot(state.TargetID, index);
                        if (sIdx != -1)
                        {
                            state.OccupiedBuildingID = sIdx;
                            state.TargetPosition = AllBuildingSlots[sIdx];
                            // 恢复对应的 GoTo 状态
                            if (state.TargetID >= 0 && state.TargetID < AllBuildingsDB.Length)
                            {
                                var bType = AllBuildingsDB[state.TargetID].Type;
                                if (bType == BuildingType.Workplace) state.CurrentAction = ActionType.GoToWork;
                                else if (bType == BuildingType.Restaurant) state.CurrentAction = ActionType.GoToEat;
                                else if (bType == BuildingType.House) state.CurrentAction = ActionType.GoToSleep;
                                else state.CurrentAction = ActionType.GoToWork;
                            }
                            ResumeNavigation(ref state, ref nav);
                        }
                        else
                        {
                            // 饿了就不排了
                            if (state.CurrentHunger < 5.0f) state.CurrentAction = ActionType.Idle;
                        }
                    }
                    break;

                case ActionType.Work:
                    var b = AllBuildingsDB[state.TargetID];
                    state.ActionProgress += logicDt;
                    if (state.ActionProgress >= b.CostTime)
                    {
                        state.Money += b.HourlyWage;
                        state.ActionProgress = 0;
                    }
                    state.CurrentStamina = math.max(0, state.CurrentStamina - 1.13f * logicDt);
                    state.CurrentHunger = math.max(0, state.CurrentHunger - 1.3f * logicDt);
                    break;

                case ActionType.EatAtRestaurant:
                    state.CurrentHunger = math.min(stat.MaxHunger, state.CurrentHunger + 50.0f * logicDt);
                    state.CurrentStamina = math.min(stat.MaxStamina, state.CurrentStamina + 60.0f * logicDt);
                    state.ActionProgress += logicDt;
                    if (state.CurrentHunger >= stat.MaxHunger || state.ActionProgress > 5.0f)
                    {
                        FreeSlot(ref state);
                        state.CurrentAction = ActionType.Idle;
                        state.ActionProgress = 0;
                    }
                    break;

                case ActionType.Sleep:
                    // [v5.3 FIX] 睡觉回体不受饥饿影响，始终快速回复
                    state.CurrentStamina = math.min(stat.MaxStamina, state.CurrentStamina + 50.0f * logicDt);

                    // 赖床逻辑
                    bool isDay = WorldTimeOfDay >= 6.0f && WorldTimeOfDay < 20.0f;
                    if (state.CurrentStamina >= stat.MaxStamina && isDay)
                    {
                        FreeSlot(ref state);
                        state.CurrentAction = ActionType.Idle;
                    }
                    break;

                case ActionType.GoToHarvest:
                    float distToRes = GDistance(state.Position, state.TargetPosition);
                    if (distToRes < 2.0f)
                    {
                        StopNavigation(ref nav);
                        state.CurrentAction = ActionType.Harvest;
                        state.ActionProgress = 0;
                        float3 dir = state.TargetPosition - state.Position;
                        if (math.lengthsq(dir) > 0.01f) state.Direction = math.normalize(dir);
                    }
                    break;

                case ActionType.Harvest:
                    float harvestTime = 2.0f - (stat.Diligence * 1.0f);
                    state.ActionProgress += logicDt;
                    if (state.ActionProgress >= harvestTime)
                    {
                        state.ActionProgress = 0;
                        bool success = TryHarvestResource(state.TargetID, index, ref state, ref stat);
                        if (!success)
                        {
                            state.CurrentAction = ActionType.Idle;
                            state.NextDecisionTime = CurrentTime + 2.0f;
                            state.TargetID = -1;
                        }
                        state.CurrentStamina = math.max(0, state.CurrentStamina - 3.0f * logicDt);
                    }
                    break;

                case ActionType.Adventure:
                    float distAdv = math.distance(state.Position, state.TargetPosition);
                    if (distAdv < 2.0f)
                    {
                        state.CurrentAction = ActionType.Idle;
                        StopNavigation(ref nav);
                    }
                    break;

                case ActionType.GoToShop:
                    float distShop = math.distance(state.Position, state.TargetPosition);
                    if (distShop < 3.0f)
                    {
                        StopNavigation(ref nav);
                        state.CurrentAction = ActionType.Trade;
                        state.ActionProgress = 0;
                    }
                    break;

                case ActionType.Trade:
                    state.ActionProgress += logicDt;
                    if (state.ActionProgress > 1.0f)
                    {
                        PerformTrade(index, ref state, ref stat);
                        state.ActionProgress = 0;
                        state.CurrentAction = ActionType.Idle;
                    }
                    break;
                // [v10.0 NEW] 战略行为执行
                case ActionType.CommandAttackMove:
                    // 逻辑：不断走向目标点
                    // 如果 DecisionJob 发现了敌人，会切换状态，所以这里只需负责“走”
                    float distAtt = math.distance(state.Position, state.TargetPosition);
                    if (distAtt < 1.0f)
                    {
                        // 到达目的地 -> 事件完成
                        // 转化为由 AI 自由行动 (Defend 或者是 Idle)
                        state.CurrentAction = ActionType.Idle;
                        StopNavigation(ref nav);
                    }
                    else
                    {
                        // 确保导航开启
                        if (nav.IsStopped || math.lengthsq(nav.Destination - state.TargetPosition) > 1.0f)
                        {
                            state.TargetPosition = state.TargetPosition; // 刷新
                            ResumeNavigation(ref state, ref nav);
                        }
                    }
                    break;

                case ActionType.CommandDefend:
                    // 逻辑：坚守。如果被战斗逻辑拉远了，走回来。
                    float distDef = math.distance(state.Position, state.TargetPosition);
                    if (distDef > 2.0f)
                    {
                        // 还没到位，或者跑远了 -> 走回去
                        if (nav.IsStopped) ResumeNavigation(ref state, ref nav);
                    }
                    else
                    {
                        // 到位了 -> 停止移动，调整朝向(可选)，等待 DecisionJob 索敌
                        if (!nav.IsStopped) StopNavigation(ref nav);
                    }
                    // Defend 状态通常不会自动结束，除非收到新命令
                    break;

                case ActionType.CommandOccupy:
                    // 逻辑：走到点 -> 读条 -> 完成
                    float distOcc = math.distance(state.Position, state.TargetPosition);
                    if (distOcc > 2.0f)
                    {
                        // 赶路中
                        if (nav.IsStopped) ResumeNavigation(ref state, ref nav);
                    }
                    else
                    {
                        // 到达 -> 开始占领读条
                        if (!nav.IsStopped) StopNavigation(ref nav);

                        state.ActionProgress += logicDt;
                        float occupyTime = 10.0f; // 假设占领需要 10秒

                        // [视觉反馈] 可以设置 Direction 为旋转扫描等

                        if (state.ActionProgress >= occupyTime)
                        {
                            // 占领完成！
                            state.ActionProgress = 0;
                            // 触发事件逻辑 (比如改变归属权，这里简化为切回 Idle)
                            state.CurrentAction = ActionType.Idle;

                            // 这里可以发一个 EventQueue 给主线程处理占领结果
                        }
                    }
                    break;

                // [v13.0 NEW] 请求社交状态
                case ActionType.WaitingForSocial:
                    if (state.TargetID == -1 || state.TargetID >= ReadOnlyStates.Length)
                    {
                        state.CurrentAction = ActionType.Idle;
                        break;
                    }

                    var targetState = ReadOnlyStates[state.TargetID];

                    // A. 判定是否成功连接 (对方也切换到了 Socializing 并且 Target 是我)
                    if (targetState.CurrentAction == ActionType.Socializing && targetState.TargetID == index)
                    {
                        // 握手成功！我也切换到 Socializing
                        state.CurrentAction = ActionType.Socializing;
                        state.ActionProgress = 0;
                        StopNavigation(ref nav);
                        state.Direction = math.normalize(targetState.Position - state.Position);
                        // 更新时间，防止刚聊完又聊
                        state.LastSocialTime = CurrentTime;
                    }
                    else
                    {
                        // B. 还在等待中：走向对方
                        float dist = math.distance(state.Position, targetState.Position);
                        if (dist > 3.0f)
                        {
                            state.TargetPosition = targetState.Position;
                            if (nav.IsStopped) ResumeNavigation(ref state, ref nav);
                        }
                        else
                        {
                            // 到了附近，停下来等
                            if (!nav.IsStopped) StopNavigation(ref nav);
                            // 面向对方
                            state.Direction = math.normalize(targetState.Position - state.Position);
                        }

                        // C. 超时判定 (对方不理我，或者走开了)
                        state.ActionProgress += logicDt;
                        if (state.ActionProgress > 8.0f) // 等8秒没人理
                        {
                            state.CurrentAction = ActionType.Idle;
                            state.LastSocialTime = CurrentTime; // 算作一次失败的社交，进入CD
                        }
                    }
                    break;

                // [v13.0 NEW] 跟随模式
                case ActionType.Following:
                    if (state.TargetID == -1 || state.TargetID >= ReadOnlyStates.Length)
                    {
                        state.CurrentAction = ActionType.Idle;
                        break;
                    }
                    var leaderPos = ReadOnlyStates[state.TargetID].Position;
                    float distToLeader = math.distance(state.Position, leaderPos);

                    if (distToLeader > 4.0f)
                    {
                        // 保持在 2~4米 距离
                        // 简单的跟随点：Leader 后面一点
                        // 实际上直接设 LeaderPos 让 NavMeshAgent 处理避障即可
                        state.TargetPosition = leaderPos;
                        if (nav.IsStopped) ResumeNavigation(ref state, ref nav);
                    }
                    else
                    {
                        if (!nav.IsStopped) StopNavigation(ref nav);
                    }

                    // 跟随状态下，DecisionJob 可能会打断它 (比如饿了)，所以这里不需要太多退出逻辑
                    break;

                // [v15.1 UPDATE] Socializing 状态逻辑更新
                case ActionType.Socializing:
                    if (state.TargetID != -1 && state.TargetID < ReadOnlyStates.Length)
                    {
                        var tState = ReadOnlyStates[state.TargetID];
                        state.Direction = math.normalize(tState.Position - state.Position);

                        if (tState.CurrentAction != ActionType.Socializing && tState.CurrentAction != ActionType.WaitingForSocial)
                        {
                            state.CurrentAction = ActionType.Idle;
                            break; // 对方跑了，中断
                        }
                    }

                    state.ActionProgress += logicDt;

                    // [v15.1 NEW] 事件触发逻辑
                    // 逻辑：在交互进行到一半 (比如 2.5秒) 时触发事件
                    // 使用 ReservedSlotIndex 中存储的 Type

                    // 为了只触发一次，我们需要一个标记。
                    // 简单做法：触发后将 ReservedSlotIndex 置为 0 (None)。

                    SocialInteractionType intendedType = (SocialInteractionType)state.ReservedSlotIndex;

                    if (state.ActionProgress > 2.0f && intendedType != SocialInteractionType.None)
                    {
                        // 1. 构建事件
                        var evt = new SocialInteractionEvent
                        {
                            InitiatorIndex = index,
                            InitiatorUID = state.EntityUID, // v14.3 已添加字段
                            TargetIndex = state.TargetID,
                            TargetUID = ReadOnlyStates[state.TargetID].EntityUID,
                            InteractionType = intendedType,
                            ValueParam = 100 // 默认参数，如果是 Gift 需要读取物品价值
                        };

                        // 2. 发送
                        // ActionExecutionJob 还没有 SocialQueue 的引用，需要添加！
                        // 暂时注释，等待下一步添加引用
                        SocialQueue.Enqueue(evt); // [TODO: Add SocialQueue to Job]

                        // 3. 清除意图 (防止重复触发)
                        state.ReservedSlotIndex = 0;

                        // 4. 显示特效 (可选)
                        // ProjectileQueue.Enqueue(...) 发射一个爱心或表情符号
                    }

                    if (state.ActionProgress >= 5.0f)
                    {
                        state.CurrentAction = ActionType.Idle;
                        state.CurrentStamina = math.min(stat.MaxStamina, state.CurrentStamina + 5.0f);
                    }
                    break;
                case ActionType.Combat:
                    // [v16.2 NEW] 实时战术走位更新
                    // ---------------------------------------------
                    if (state.TargetID != -1 && state.TargetID < ReadOnlyStates.Length)
                    {
                        var ctargetState = ReadOnlyStates[state.TargetID];
                        var skill = new SkillData();
                        // 获取当前选中技能的射程 (用于计算)
                        float range = 2.0f; // 默认
                        if (state.SelectedSkillIndex != -1 && state.SelectedSkillIndex < stat.SkillIDs.Length)
                        {
                            skill = GetSkill(stat.SkillIDs[state.SelectedSkillIndex]);
                            range = skill.MaxRange;
                        }

                        bool isMeleeCombat = false;
                        float dist = GDistance(state.Position, ReadOnlyStates[state.TargetID].Position, false);
                        if (skill.AttackType== SkillAttackType.Melee) // 我的技能是近战
                        {
                            // 检查对方是否也是近战 (这就需要读对方的状态了)
                            // 这是一个 ReadOnly 访问，是安全的
                            // 简单判断：看对方手里的武器，或者看对方是否在逼近我
                            // 这里简化：如果距离很近(<3m)，且对方也在 Combat 状态，就视为贴身肉搏
                            if (dist <= 3.0f && ReadOnlyStates[state.TargetID].CurrentAction == ActionType.Combat)
                            {
                                isMeleeCombat = true;
                            }
                        }


                        // 每帧调用 Calculate 获得最新的动态坐标
                        state.TargetPosition = CombatBehaviorUtils.CalculateTacticalPosition(
                            state.Position,
                            ctargetState.Position,
                            0.5f,
                            state.CurrentStrategy,
                            state.CurrentMovePattern,
                            range,
                            logicDt, // 真实的帧时间
                            ref state.CombatTimer,
                            ref state.StrafeDir,
                            (int)state.EntityUID,
                            isMeleeCombat
                        );

                        // 确保导航更新
                        if (nav.IsStopped) ResumeNavigation(ref state, ref nav);

                        // 强制朝向目标 (战斗中始终盯着敌人)
                        state.Direction = math.normalize(ctargetState.Position - state.Position);
                    }
                    else
                    {
                        state.CurrentAction = ActionType.Idle; // 目标丢失
                    }
                    break;
            }
        }

        // [v5.3 FIX] 生理流逝逻辑修正
        private void ProcessMetabolism(int index, ref EntityState state, ref EntityStats stat, ref AgentNavData nav)
        {
            if (state.CurrentAction != ActionType.Dead)
            {
                state.AutoGTime1 += logicDt;
                if (state.AutoGTime1 > 1f)
                {
                    state.AutoGTime1 = 0f;
                    // 自然消耗
                    float hungerBurn = (state.CurrentAction == ActionType.Sleep) ? 0.01f : 0.1f;
                    state.CurrentHunger = math.max(0, state.CurrentHunger - hungerBurn);// * logicDt);

                    float staminaBurn = (state.CurrentAction != ActionType.Sleep) ? 0.05f : 0.001f;
                    state.CurrentStamina = math.max(0, state.CurrentStamina - staminaBurn);// * logicDt);
                }

                bool isStarving = (state.CurrentHunger <= 0.001f);
                bool outCombat = (CurrentTime - state.LastCombatTime > 5.0f);

                if (outCombat)
                {
                    state.AutoGTime2 += logicDt;
                    if (state.AutoGTime2 < 3f)
                        return;
                    // [逻辑] 饥饿为0时，阻断 HP/Mana 恢复，并可能扣血
                    if (!isStarving)
                    {
                        state.CurrentHealth = math.min(stat.MaxHealth, state.CurrentHealth + 5.0f);// * logicDt);
                        state.CurrentMana = math.min(stat.MaxMana, state.CurrentMana + 3.0f);// * logicDt);

                        // 自然回体 (非睡觉状态，比如发呆时)
                        // 如果饿了，自然回体也应该停止 (没能量)
                        if (state.CurrentAction != ActionType.Sleep)
                        {
                            state.CurrentStamina = math.min(stat.MaxStamina, state.CurrentStamina + 1.0f);// * logicDt);
                        }
                    }
                    else
                    {
                        // 饿死扣血
                        state.CurrentHealth = math.max(0, state.CurrentHealth - 0.02f);// * logicDt);
                        if (state.CurrentHealth <= 0)
                        {
                            state.CurrentAction = ActionType.Dead;
                            state.CurrentHealth = 0;
                            FreeSlot(ref state);
                        }
                    }
                    state.AutoGTime2 = 0f;
                }

                // 注意：睡觉回体逻辑在 ProcessStateMachine 的 case Sleep 中处理，
                // 那里不受 isStarving 限制，实现了“饿着肚子也能睡回体力”的需求。
            }
            else // Dead
            {
                state.DiedGTime += logicDt;
                if (state.DiedGTime > 30.0f)
                {
                    state.CurrentHealth = stat.MaxHealth;
                    state.CurrentAction = ActionType.Idle;
                    state.DiedGTime = 0;
                    state.Position = state.HomePosition;
                    state.TargetPosition = state.HomePosition;
                    TeleportEntity(ref state, ref nav, 2);
                    FreeSlot(ref state);
                }
            }
        }

        private void ProcessItemConsumption(int index, ref EntityState state, ref EntityStats stat)
        {
            if (state.ActiveItemSlot != -1 && state.CurrentAction != ActionType.Dead)
            {
                state.ItemUseTimer += logicDt;
                if (state.ItemUseTimer >= 1.5f)
                {
                    ConsumeItem(index, ref state, ref stat);
                    state.ActiveItemSlot = -1;
                    state.ItemUseTimer = 0;
                }
            }
        }

        private void ProcessCombatExecution(int index, ref EntityState state, ref EntityStats stat)
        {
            state.IsAttacking = false;

            // [v8.1] 技能 CD 检查已移至 SKillActionTimeJob，这里只负责触发
            int sIdx = state.SelectedSkillIndex;

            // 有效性检查
            if (sIdx != -1 && sIdx < stat.SkillIDs.Length)
            {
                int skillID = stat.SkillIDs[sIdx];
                long skillUID = (sIdx < stat.SkillUIDs.Length) ? stat.SkillUIDs[sIdx] : 0; // 获取 UID

                if (skillID >= 0 && skillID < SkillIndexMap.Length)
                {
                    var skill = GetSkill(skillID);

                    // 1. 检查基于 UID 的冷却
                    bool isReady = true;
                    if (skillUID != 0 && skill.CooldownTime > 0)
                    {
                        for (int i = 0; i < state.SkillCoolDownUIDs.Length; i++)
                        {
                            if (state.SkillCoolDownUIDs[i] == skillUID)
                            {
                                isReady = false; break;
                            }
                        }
                    }

                    if (isReady)
                    {
                        float3 targetPos = state.Position;
                        // 确定目标位置 (用于距离判定)
                        if (state.TargetID != index && state.TargetID != -1 && state.TargetID < ReadOnlyStates.Length)
                        {
                            var tState = ReadOnlyStates[state.TargetID];
                            // 治疗技能允许对死人释放(复活)，否则死人不打
                            if (tState.CurrentAction == ActionType.Dead && skill.Category != SkillCategory.Heal) return;
                            targetPos = tState.Position;
                        }

                        float dist = math.distance(state.Position, targetPos);
                        // 距离判定 (宽松 10%)
                        if (dist <= skill.MaxRange * 1.1f && dist >= skill.MinRange * 0.9f)
                        {
                            if (state.CurrentMana >= skill.ManaCost)
                            {
                                // A. 扣除消耗
                                state.CurrentMana -= skill.ManaCost;

                                // B. 设置冷却 (基于 UID)
                                if (skillUID != 0 && skill.CooldownTime > 0)
                                {
                                    if (state.SkillCoolDownUIDs.Length < state.SkillCoolDownUIDs.Capacity)
                                    {
                                        state.SkillCoolDownUIDs.Add(skillUID);
                                        state.SkillCoolDownTimers.Add(skill.CooldownTime);
                                    }
                                }

                                // C. 标记状态
                                state.IsAttacking = true;
                                state.LastCombatTime = CurrentTime;

                                // D. 执行技能逻辑
                                if (skill.AttackType == SkillAttackType.Ranged)
                                {
                                    // 远程：生成投射物 (携带 UID)
                                    ProjectileQueue.Enqueue(new ProjectileSpawnEvent
                                    {
                                        AttackerID = index,
                                        TargetID = state.TargetID,
                                        SkillID = skillID,
                                        SkillUID = skillUID, // [v8.1] 传递 UID
                                        BaseDamage = stat.Pub_BasePower,
                                        StartPos = state.Position + new float3(0, 1.5f, 0),
                                        TargetPos = targetPos + new float3(0, 1f, 0)
                                    });
                                }
                                else
                                {
                                    // 近战/即时：直接结算
                                    ProcessInstantSkill(index, state.Position, state.Direction, stat.Pub_BasePower, skill, state.TargetID, skillID, skillUID);
                                }
                            }
                        }
                    }
                }
            }
        }

        private void ProcessInstantSkill(int attackerID, float3 myPos, float3 myDir, float basePower, SkillData skill, int mainTargetID, int skillID, long skillUID)
        {
            // 辅助函数：根据技能配置推导物理状态
            PhysicsState DerivePhysicsState(SkillData s)
            {
                // 1. 如果显式配置了特殊状态 (Floating/Knockdown)，直接用
                if (s.InflictStatus != PhysicsState.None) return s.InflictStatus;

                // 2. 否则根据力场推导 (Impulse下)
                if (s.PhysicsForceType == ForceType.Impulse && s.ImpactForce > 0.5f)
                {
                    // 有升力 -> 击飞
                    if (s.UpliftModifier > 0.1f) return PhysicsState.Launched;
                    // 无升力 -> 击退
                    return PhysicsState.Sliding;
                }

                // 3. 无力场 -> 无状态
                return PhysicsState.None;
            }

            // 单体技能
            if (skill.CheckType == DamageCheckType.TargetSingle)
            {
                float3 pushDir = math.normalize(ReadOnlyStates[mainTargetID].Position - myPos);
                float3 forceVec = pushDir * skill.ImpactForce;
                if (skill.UpliftModifier > 0) forceVec.y += skill.ImpactForce * skill.UpliftModifier;

                // 直接入队，结算 Job 会处理 Buff
                AttackQueue.Enqueue(new AttackEvent
                {
                    AttackerID = attackerID,
                    TargetID = mainTargetID,
                    Damage = basePower,
                    DmgID = skill.DmgID,
                    DmgParam = skill.DmgParam,
                    SourceSkillID = skillID,     // [v8.1]
                    SourceSkillUID = skillUID,   // [v8.1]

                    ImpactVec = forceVec,
                    Status = DerivePhysicsState(skill), // [v21.2] 使用推导逻辑
                    StatusTime = skill.StatusDuration,

                    IsRanged = false
                });
            }
            // AOE 技能
            else
            {
                float range = skill.EffectRadius;
                // 如果是矩形或扇形，初步筛选半径用 MaxRange
                if (skill.CheckType == DamageCheckType.SelfRect || skill.CheckType == DamageCheckType.SelfCone) range = skill.MaxRange;

                // 空间哈希查询 (Spatial Hashing)
                int minX = (int)math.floor((myPos.x - range) / CellSize);
                int maxX = (int)math.floor((myPos.x + range) / CellSize);
                int minZ = (int)math.floor((myPos.z - range) / CellSize);
                int maxZ = (int)math.floor((myPos.z + range) / CellSize);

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
                            int nID = SortedIndices[i];
                            if (nID == attackerID) continue; // 不打自己 (除非技能类型允许 Self)

                            var nState = ReadOnlyStates[nID];
                            if (nState.CurrentAction == ActionType.Dead) continue;

                            float3 toTarget = nState.Position - myPos;
                            float distSqr = math.lengthsq(toTarget);
                            bool hit = false;

                            // 精确形状判定
                            if (skill.CheckType == DamageCheckType.SelfRadius || skill.CheckType == DamageCheckType.TargetRadius)
                            {
                                if (distSqr <= skill.EffectRadius * skill.EffectRadius) hit = true;
                            }
                            else if (skill.CheckType == DamageCheckType.SelfCone)
                            {
                                if (distSqr <= skill.MaxRange * skill.MaxRange)
                                {
                                    float dot = math.dot(myDir, math.normalize(toTarget));
                                    // 角度判定
                                    if (dot >= math.cos(math.radians(skill.EffectAngle * 0.5f))) hit = true;
                                }
                            }
                            else if (skill.CheckType == DamageCheckType.SelfRect)
                            {
                                float fwd = math.dot(toTarget, myDir);
                                if (fwd > 0 && fwd <= skill.MaxRange)
                                {
                                    float3 side = toTarget - (myDir * fwd);
                                    if (math.lengthsq(side) <= skill.EffectRectSize.x * 0.5f * skill.EffectRectSize.x * 0.5f) hit = true;
                                }
                            }

                            if (hit)
                            {
                                float3 pushDir = math.normalize(nState.Position - myPos);
                                float3 forceVec = pushDir * skill.ImpactForce;
                                if (skill.UpliftModifier > 0) forceVec.y += skill.ImpactForce * skill.UpliftModifier;

                                AttackQueue.Enqueue(new AttackEvent
                                {
                                    AttackerID = attackerID,
                                    TargetID = nID,
                                    Damage = basePower,
                                    DmgID = skill.DmgID,
                                    DmgParam = skill.DmgParam,
                                    SourceSkillID = skillID,     // [v8.1]
                                    SourceSkillUID = skillUID,   // [v8.1]

                                    ImpactVec = forceVec,
                                    Status = DerivePhysicsState(skill), // [v21.2] 使用推导逻辑
                                    StatusTime = skill.StatusDuration,

                                    IsRanged = false,
                                });
                            }
                        }
                    }
                }
            }
        }

        // --- Helpers ---
        private void StopNavigation(ref AgentNavData nav) { nav.IsStopped = true; nav.HasPath = false; nav.Waypoints.Clear(); nav.WaypointIndex = 0; }

        // [v5.4 FIX] 核心修复: ResumeNavigation 时必须将 HasPath 设为 false，强制 TicketedPathfindingJob 重新计算
        private void ResumeNavigation(ref EntityState state, ref AgentNavData nav) 
        {
            nav.Destination = state.TargetPosition;
            nav.IsStopped = false;

            // [CRITICAL FIX] 之前这里是 true，导致寻路Job以为有路径而跳过计算，
            // 结果 SteeringJob 发现 Waypoints 为空就停止移动，或者因状态错乱导致直线穿墙。
            // 设为 false 后，PathfindingJob 会通过 NeedsPath 检查并重新生成路径。
            nav.HasPath = false;

            nav.WaypointIndex = 0;
            nav.Waypoints.Clear();
            // 重置 LastPathTarget 确保距离检查通过 (Distance > 1.0f)
            nav.LastPathTarget = new float3(-9999, -9999, -9999);
        }
        private void TeleportEntity(ref EntityState state, ref AgentNavData nav, byte mode) { StopNavigation(ref nav); if (mode == 2) state.Position = state.HomePosition; else state.Position = state.TargetPosition; state.TeleportMode = mode; }

        private void CommitEntry(ref EntityState state, ref AgentNavData nav)
        {
            if (state.TargetID < 0 || state.TargetID >= AllBuildingsDB.Length) { FreeSlot(ref state); state.CurrentAction = ActionType.Idle; return; }
            var b = AllBuildingsDB[state.TargetID];
            state.Money = math.max(0, state.Money - b.EntryCost);
            if (state.CurrentAction == ActionType.GoToWork) state.CurrentAction = ActionType.Work;
            else if (state.CurrentAction == ActionType.GoToEat) state.CurrentAction = ActionType.EatAtRestaurant;
            else if (state.CurrentAction == ActionType.GoToSleep) state.CurrentAction = ActionType.Sleep;
            state.ActionProgress = 0;
            TeleportEntity(ref state, ref nav, 1);
        }

        private void FreeSlot(ref EntityState state)
        {
            if (state.OccupiedBuildingID != -1)
            {
                unsafe
                {
                    int* slotsPtr = (int*)BuildingSlotStates.GetUnsafePtr();
                    slotsPtr[state.OccupiedBuildingID] = -1;
                    if (state.TargetID >= 0 && state.TargetID < AllBuildingsDB.Length)
                    {
                        int* occPtr = (int*)Occupancy.GetUnsafePtr();
                        System.Threading.Interlocked.Decrement(ref occPtr[state.TargetID]);
                    }
                }
                state.OccupiedBuildingID = -1;
            }
        }

        private int TryReserveSlot(int buildingID, int myEntityID)
        {
            if (buildingID < 0 || buildingID >= AllBuildingsDB.Length) return -1;
            var b = AllBuildingsDB[buildingID];
            unsafe
            {
                int* slotsPtr = (int*)BuildingSlotStates.GetUnsafePtr();
                for (int i = b.SlotStartIndex; i < b.SlotStartIndex + b.MaxCapacity; i++)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref slotsPtr[i], myEntityID, -1) == -1)
                    {
                        int* occPtr = (int*)Occupancy.GetUnsafePtr();
                        System.Threading.Interlocked.Increment(ref occPtr[buildingID]);
                        return i;
                    }
                }
            }
            return -1;
        }

        private bool TryHarvestResource(int resourceID, int myID, ref EntityState state, ref EntityStats stat)
        {
            if (resourceID < 0 || resourceID >= AllResourcesDB.Length) return false;

            // [Fix] 提前进入 unsafe 块，直接操作内存，避免 Struct 拷贝无效问题
            unsafe
            {
                ResourceNode* ptr = (ResourceNode*)AllResourcesDB.GetUnsafePtr();
                ResourceNode* specificNode = ptr + resourceID;

                // 1. 直接读取内存中的值进行判断
                if (specificNode->AmountLeft <= 0)
                {
                    // [Fix] 直接修改内存，这会立即同步到 AllResourcesDB
                    specificNode->IsRestBool = true;
                    return false;
                }

                int productID = 0;
                // 注意：这里读取 Type 也是直接读内存
                if (specificNode->Type == ResourceType.Tree) productID = GetItem(101).ID;
                else if (specificNode->Type == ResourceType.Ore) productID = GetItem(102).ID;
                else if (specificNode->Type == ResourceType.Herb) productID = GetItem(103).ID;

                if (productID <= 0) return false;

                // 背包检查 (保持原样)
                if (!TryAddItemWithSnowflake(stat.InventoryStartIndex, stat.InventoryCapacity, productID, 1)) return false;

                // 2. 原子扣减
                int originalVal = System.Threading.Interlocked.Decrement(ref specificNode->AmountLeft);
                if (originalVal < 0)
                {
                    System.Threading.Interlocked.Increment(ref specificNode->AmountLeft);
                    return false;
                }

                // 成功采集
                state.Money += specificNode->Value;
            }
            return true;
        }

        private void PerformTrade(int entityIndex, ref EntityState state, ref EntityStats stat)
        {
            if (state.TargetID < 0 || state.TargetID >= AllShops.Length) return;

            // 1. 查找商店数据
            ShopData shop = default;
            bool foundShop = false;
            // 注意：这里遍历 AllShops 可能会慢，如果 AllShops 很大，建议优化查找方式
            // 但目前假设商店很少，暂且保留
            for (int i = 0; i < AllShops.Length; i++)
            {
                if (AllShops[i].BuildingID == state.TargetID)
                {
                    shop = AllShops[i];
                    foundShop = true;
                    break;
                }
            }
            if (!foundShop) return;

            int invStart = stat.InventoryStartIndex;
            int invCap = stat.InventoryCapacity;

            // =========================================================
            // A. 卖出逻辑 (Selling) - 赚钱
            // =========================================================
            for (int i = 0; i < invCap; i++)
            {
                var slot = Inventories[invStart + i];
                if (slot.ItemID == 0) continue;
                var itemData = GetItem(slot.ItemID);

                // 只有材料可以卖，或者贪婪者会卖掉多余的垃圾装备(TODO)
                if ((itemData.Flags & ItemFlags.Tradeable) != 0 && itemData.Type == ItemType.Material)
                {
                    state.Money += itemData.SellPrice * slot.Count;

                    // 清空槽位
                    slot.ItemID = 0; slot.Count = 0; slot.UID = 0;
                    Inventories[invStart + i] = slot;
                }
            }

            // =========================================================
            // B. 买入逻辑 (Buying) - 消费
            // =========================================================

            // --- 1. 计算心理阈值 ---

            // 目标持仓量：生存本能越高，带的药越多 (1 ~ 5)
            int targetHealthPotions = 1 + (int)(stat.SurvivalInstinct * 4.0f);
            int targetMana = 1 + (int)(stat.SurvivalInstinct * 2.0f); // 带 1~3 个
            int targetStam = 1 + (int)(stat.SurvivalInstinct * 2.0f); // 带 1~3 个
            int targetFood = 1 + (int)(stat.SurvivalInstinct * 2.0f); // 食物带 1~3 个

            // 守财奴保留金：贪婪越高，越不想花钱
            // 极度贪婪者(1.0)至少留 50 块，普通人留 5 块
            int reserveCash = (int)(stat.Greed * 50.0f) + 5;

            // --- 2. 统计当前库存 ---
            int hasHealthPotions = CountItemType(invStart, invCap, ItemSubType.Potion); // 假设 Potion 特指红药
            int hasManaPotions = CountItemType(invStart, invCap, ItemSubType.Mana);
            int hasStaminaPotions = CountItemType(invStart, invCap, ItemSubType.Stamina);
            int hasFood = CountItemType(invStart, invCap, ItemSubType.Food);

            // --- 3. 逛商店 (遍历货架) ---
            int shopStart = shop.ShelfStartIndex;
            int shopCap = shop.ShelfCapacity;

            for (int s = 0; s < shopCap; s++)
            {
                // 如果背包满了或者钱不够保留线，停止购物
                if (state.Money <= reserveCash) break;
                // 简单检查背包是否有空位 (粗略)
                bool fullBag = true;
                for (int k = 0; k < invCap; k++) if (Inventories[invStart + k].ItemID == 0) { fullBag = false; break; }
                if (fullBag) break;

                int shopSlotIdx = shopStart + s;
                if (shopSlotIdx >= ShopInventory.Length) break;

                var shopItem = ShopInventory[shopSlotIdx];
                if (shopItem.ItemID == 0 || shopItem.StockCount <= 0) continue;

                var itemData = GetItem(shopItem.ItemID);

                // 决策：买红药
                if (itemData.SubType == ItemSubType.Potion) // 假设这里区分红药
                {
                    if (hasHealthPotions < targetHealthPotions && state.Money >= itemData.BuyPrice)
                    {
                        if (TryBuyItem(ref state, ref stat, shopSlotIdx, itemData.BuyPrice, itemData.ID))
                        {
                            hasHealthPotions++;
                        }
                    }
                }
                // 决策：买魔法药
                else if (itemData.SubType == ItemSubType.Mana)
                {
                    if (hasFood < targetFood && state.Money >= itemData.BuyPrice)
                    {
                        if (TryBuyItem(ref state, ref stat, shopSlotIdx, itemData.BuyPrice, itemData.ID))
                        {
                            hasManaPotions++;
                        }
                    }
                }
                // 决策：买体力药
                else if (itemData.SubType == ItemSubType.Stamina)
                {
                    if (hasFood < targetFood && state.Money >= itemData.BuyPrice)
                    {
                        if (TryBuyItem(ref state, ref stat, shopSlotIdx, itemData.BuyPrice, itemData.ID))
                        {
                            hasStaminaPotions++;
                        }
                    }
                }
                // 决策：买食物
                else if (itemData.SubType == ItemSubType.Food)
                {
                    if (hasFood < targetFood && state.Money >= itemData.BuyPrice)
                    {
                        if (TryBuyItem(ref state, ref stat, shopSlotIdx, itemData.BuyPrice, itemData.ID))
                        {
                            hasFood++;
                        }
                    }
                }
            }
        }

        // 封装购买原子操作
        private bool TryBuyItem(ref EntityState state, ref EntityStats stat, int shopSlotIdx, int price, int itemID)
        {
            unsafe
            {
                ShopInventoryItem* ptr = (ShopInventoryItem*)ShopInventory.GetUnsafePtr();

                // CAS 扣库存
                int oldStock = System.Threading.Interlocked.Decrement(ref (ptr + shopSlotIdx)->StockCount);
                if (oldStock >= 0)
                {
                    state.Money -= price;
                    // 使用之前修复的添加方法
                    TryAddItemWithSnowflake(stat.InventoryStartIndex, stat.InventoryCapacity, itemID, 1);
                    return true;
                }
                else
                {
                    // 失败回滚
                    System.Threading.Interlocked.Increment(ref (ptr + shopSlotIdx)->StockCount);
                    return false;
                }
            }
        }

        // [v9.5 UPDATE] 完全修正后的物品消耗逻辑
        // 移除了所有直接属性修改，完全依赖 Buff 系统驱动
        private void ConsumeItem(int index, ref EntityState state, ref EntityStats stat)
        {
            // 1. 基础校验
            if (state.ActiveItemSlot == -1) return;
            int absIndex = stat.InventoryStartIndex + state.ActiveItemSlot;
            var slot = Inventories[absIndex];

            // 必须要有 UID，因为属性是挂在 UID 上的
            if (slot.ItemID == 0 || slot.UID == 0) return;

            var data = GetItem(slot.ItemID);

            // 2. 设置物品独立冷却 (保持 v8.3 逻辑)
            if (data.CooldownTime > 0)
            {
                bool found = false;
                for (int i = 0; i < state.ItemCoolDownUIDs.Length; i++)
                {
                    if (state.ItemCoolDownUIDs[i] == slot.UID)
                    {
                        state.ItemCoolDownTimers[i] = data.CooldownTime;
                        found = true; break;
                    }
                }
                if (!found && state.ItemCoolDownUIDs.Length < state.ItemCoolDownUIDs.Capacity)
                {
                    state.ItemCoolDownUIDs.Add(slot.UID);
                    state.ItemCoolDownTimers.Add(data.CooldownTime);
                }
            }
            state.ItemGlobalCooldown = 1.0f;

            // 3. [CORE] 激活 Buff (这是产生效果的唯一途径)
            // 无论是即时回血(Single)，还是持续回血(Continuous)，都作为 Buff 添加

            // 创建生成器用于可能的堆叠新UID生成
            var uidGen = new SnowflakeGenerator(SnowflakeState);

            //bool hasBuff = false;
            for (int k = 0; k < data.BuffID.Length; k++)
            {
                int buffID = data.BuffID[k];
                if (buffID > 0)
                {
                    // 关键：传入 slot.UID。
                    // BuffActionTimeJob 将通过这个 UID 去 GlobalItemMap 查找具体的随机回复数值
                    ApplyBuffWithStacking(ref state, buffID, index, slot.UID, ref uidGen);
                    //hasBuff = true;
                }
            }

            // [逻辑自洽检查]
            // 如果物品没有任何 BuffID，它就被白白消耗了（无效果）。
            // 建议在配置表制作时，给药水配置一个 Type=Single 的 InstantHealBuff。

            // 4. 移除物品
            slot.Count--;
            if (slot.Count <= 0)
            {
                slot.ItemID = 0;
                slot.Count = 0;
                slot.UID = 0;
            }
            Inventories[absIndex] = slot;
            state.ActiveItemSlot = -1;
        }

        // [v9.5] 配套的 Buff 施加方法 (参数微调)
        // 增加了 itemUID 参数，用于绑定数据源
        private void ApplyBuffWithStacking(ref EntityState state, int buffID, int sourceEntityID, long itemUID, ref SnowflakeGenerator uidGen)
        {
            if (buffID < 0 || buffID >= BuffIndexMap.Length) return;
            var config = GetBuff(buffID);

            // 如果是 Single 类型，持续时间设为 0 (下一帧执行完即销毁)，或者设为极短值
            float duration = config.CooldownTime > 0 ? config.CooldownTime : (config.BType == BuffType.Single ? 0f : 10.0f);
            int maxStack = config.MaxStack > 0 ? config.MaxStack : 1;

            // A. 查找已存在
            int existingIndex = -1;
            for (int i = 0; i < state.ActiveBuffs.Length; i++)
            {
                if (state.ActiveBuffs[i].BuffID == buffID)
                {
                    existingIndex = i;
                    break;
                }
            }

            // B. 堆叠或新建
            if (existingIndex != -1 && config.IsStackable)
            {
                var existing = state.ActiveBuffs[existingIndex];
                existing.Timer = duration;
                existing.StackCount = math.min(existing.StackCount + 1, maxStack);
                existing.SourceID = sourceEntityID;
                existing.UID = itemUID; // 更新为最新的物品UID (确保数值是最新的)
                state.ActiveBuffs[existingIndex] = existing;
            }
            else
            {
                // 如果不可堆叠但已存在，刷新
                if (existingIndex != -1 && !config.IsStackable)
                {
                    var existing = state.ActiveBuffs[existingIndex];
                    existing.Timer = duration;
                    existing.SourceID = sourceEntityID;
                    existing.UID = itemUID; // 更新 UID
                    state.ActiveBuffs[existingIndex] = existing;
                }
                else if (state.ActiveBuffs.Length < state.ActiveBuffs.Capacity)
                {
                    // 新建 Buff 实例
                    // 注意：这里我们不再生成新的 BuffUID，而是直接绑定 ItemUID 
                    // 这样 BuffActionTimeJob 就能通过这个 UID 找到 GlobalItemMap 里的数值
                    // 或者是：Buff 自身有 UID，同时有一个 ItemSourceUID 字段？
                    // 根据 v8.2 定义，BuffRuntimeData 有 UID 字段。
                    // 我们可以复用 UID 字段存 ItemUID (如果是物品触发的话)，或者存生成的 ID。
                    // 为了支持“随机属性”，必须存 ItemUID。

                    state.ActiveBuffs.Add(new BuffRuntimeData
                    {
                        BuffID = buffID,
                        UID = itemUID, // [关键] 这里存 ItemUID，作为数值查询的 Key
                        Timer = duration,
                        TickTimer = 0,
                        SourceID = sourceEntityID,
                        StackCount = 1
                    });
                }
            }
        }

        private int CountItemType(int start, int cap, ItemSubType subType)
        {
            int count = 0;
            for (int i = 0; i < cap; i++)
            {
                int id = Inventories[start + i].ItemID;
                if (id != 0 && GetItem(id).SubType == subType) count += Inventories[start + i].Count;
            }
            return count;
        }

        private bool TryAddItemWithSnowflake(int startIdx, int cap, int itemID, int count)
        {
            // 1. 安全检查
            if (itemID <= 0) return false;

            // 2. 获取数据
            var itemData = GetItem(itemID);
            int maxStack = itemData.MaxStack > 0 ? itemData.MaxStack : 1;

            // 3. 生成 UID (本地生成)
            var generator = new SnowflakeGenerator(SnowflakeState);
            long newUID = generator.NextID(CurrentEpochMillis);

            // 4. [CRITICAL TODO] 生成实例数据并写入 GlobalItemMap
            // 注意：由于 ActionExecutionJob 是并行 Job，且已经 [ReadOnly] 引用了 GlobalItemMap 用于 ConsumeItem，
            // 这里不能同时拥有 [WriteOnly] 的 Writer。
            // 
            // 临时解决方案：只生成 UID 放入背包，不生成随机词条（属性为默认值）。
            // 完美解决方案：需要将 "获得物品" 的事件写入一个 Queue，由后续的单线程 Job 统一生成实例数据。

            // 5. 调用核心算法放入背包
            return InventoryCore.TryAddItem(
                ref Inventories,
                startIdx,
                cap,
                itemID,
                count,
                maxStack,
                newUID // 传入生成的 UID
            );
        }

        private float3 tmpv1, tmpv2;
        private float GDistance(float3 v1, float3 v2, bool NoY = true)
        {
            if (NoY) { tmpv1 = new float3(v1.x, 0, v1.z); tmpv2 = new float3(v2.x, 0, v2.z); return math.distance(tmpv1, tmpv2); }
            else return math.distance(v1, v2);
        }
    }
}