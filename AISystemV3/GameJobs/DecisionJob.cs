using System.Drawing;
using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Rendering;
using static EcoSim.EcoSimManager;

namespace EcoSim
{
    // ===================================================================================
    // VERSION v11.0 COMPLETE - DecisionJob
    // 功能: 战斗选敌、威胁评估、战略指令、拟人化日常调度
    // ===================================================================================
    [BurstCompile]
    public struct DecisionJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> States;
        [ReadOnly] public NativeParallelHashMap<long, int> GlobalUIDMap;

        [WriteOnly] public NativeArray<EntityState> OutStates;
        [ReadOnly] public NativeArray<EntityStats> Stats;
        [ReadOnly] public NativeArray<SkillData> SkillDB;
        [ReadOnly] public NativeArray<int> SkillIndexMap;

        [ReadOnly] public NativeArray<SpatialBucket> SpatialBuckets;
        [ReadOnly] public NativeArray<int> SortedIndices;
        [ReadOnly] public NativeArray<int> GridIDs;
        public int GridWidth;

        [ReadOnly] public NativeArray<EntityCombatMemory> Memories;
        [ReadOnly] public NativeArray<InventorySlot> Inventories;

        [ReadOnly] public NativeArray<ItemData> ItemDatabaseDB;
        [ReadOnly] public NativeArray<int> ItemIndexMap;

        [ReadOnly] public NativeArray<BuildingData> AllBuildingsDB;
        [ReadOnly] public NativeArray<int> OccupancyDB;
        [ReadOnly] public NativeArray<ResourceNode> AllResourcesDB;

        // [v13.0 NEW] 社交关系表引用
        [ReadOnly] public NativeParallelHashMap<long, SocialRecord> SocialMap;
        // [v15.1 NEW] 社交事件写入队列
        public NativeQueue<SocialInteractionEvent>.ParallelWriter SocialQueue;

        // [v16.0 NEW] 全局记忆缓冲区引用
        [ReadOnly] public NativeArray<MemoryFragment> GlobalMemoryBuffer;
        public float AbsoluteWorldTime; // 用于判断记忆时效

        public float logicDt;
        public float CellSize;
        public float2 ThinkingTIme;
        public uint TimeSeed;
        public float CurrentTime;
        public float3 PublicCenter;
        public float PublicRadius;
        public float WorldTimeOfDay;

        public void Execute(int index)
        {
            var state = States[index];
            if (state.CurrentAction == ActionType.Dead) { OutStates[index] = state; return; }

            var myStats = Stats[index];
            var rng = new Unity.Mathematics.Random(TimeSeed + (uint)index * 1000);
            // 0. 频率控制 (紧急情况除外)
            bool isEmergency = (state.CurrentHealth < myStats.MaxHealth * 0.3f) || (state.CurrentHunger < 10f);
            if (CurrentTime < state.NextDecisionTime && !isEmergency && state.CurrentAction != ActionType.Idle && !IsStrategicAction(state.CurrentAction))
            {
                OutStates[index] = state;
                return;
            }
            state.NextDecisionTime = CurrentTime + rng.NextFloat(ThinkingTIme.x, ThinkingTIme.y);

            // 1. 并行物品使用 (不打断)
            TryUseItemParallel(index, ref state, ref myStats);

            // [v10.0] 战略指令优先权处理
            if (IsStrategicAction(state.CurrentAction))
            {
                if (ProcessStrategicLogic(index, ref state, ref myStats, ref rng))
                {
                    OutStates[index] = state;
                    return;
                }
            }

            // 2. 战斗决策 (含威胁评估) [v11.0 Refined]
            if (DecideCombat(index, ref state, ref myStats, ref rng))
            {
                OutStates[index] = state;
                return;
            }

            // 3. [v13.0 NEW] 社交决策模块
            // 只有在非战斗、非紧急、非忙碌状态下进行
            if (DecideSocialBehavior(index, ref state, ref myStats, ref rng))
            {
                OutStates[index] = state;
                return;
            }


            // 4. 智能生活决策 (保持 v10.0 逻辑)
            // 注意：DecideSmartLife 内部的 IsBusy 需要更新，包含 Socializing
            if (DecideSmartLife(index, ref state, ref myStats, ref rng))
            {
                OutStates[index] = state;
                return;
            }

            OutStates[index] = state;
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
                    data = ItemDatabaseDB[realIndex];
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
        // MODULE: 威胁度评估 (Threat Assessment) [v11.0 NEW]
        // ===================================================================================
        private float CalculateThreatScore(
            ref EntityState myState, ref EntityStats myStats,
            ref EntityState enemyState, ref EntityStats enemyStats)
        {
            // 1. 基础阶层判定 (Level Tiers)
            int myTier = myStats.UnitLevel / 10;
            int enemyTier = enemyStats.UnitLevel / 10;
            int tierDelta = enemyTier - myTier;

            float baseThreat = 0f;

            if (tierDelta <= 0)
            {
                // 同阶或更低
                if (enemyStats.UnitLevel > myStats.UnitLevel)
                    baseThreat = (enemyStats.UnitLevel - myStats.UnitLevel) * 2.0f; // 略高一点点
                else
                    baseThreat = 0f; // 没威胁
            }
            else if (tierDelta == 1)
            {
                baseThreat = 40.0f + (enemyStats.UnitLevel - myStats.UnitLevel); // 较高威胁
            }
            else if (tierDelta == 2)
            {
                baseThreat = 75.0f; // 高危
            }
            else // tierDelta >= 3
            {
                baseThreat = 120.0f; // 极度危险 (恐惧)
            }

            // 2. 状态修正
            // 对方血量越低，威胁越小 (痛打落水狗)
            float enemyHpPct = enemyState.CurrentHealth / math.max(1, enemyStats.MaxHealth);
            if (enemyHpPct < 0.2f) baseThreat *= 0.5f;

            // 自己血量越低，威胁感放大 (惊弓之鸟)
            float myHpPct = myState.CurrentHealth / math.max(1, myStats.MaxHealth);
            if (myHpPct < 0.3f) baseThreat *= 1.5f;

            // 距离修正 (远的不可怕)
            float dist = math.distance(myState.Position, enemyState.Position);
            if (dist > 15.0f) baseThreat *= 0.8f;

            // 3. 性格修正
            // 胆小鬼 (SurvivalInstinct 高) 觉得谁都可怕; 狂战士 (Aggressiveness 高) 无视威胁
            float cowardFactor = 1.0f + (myStats.SurvivalInstinct * 0.5f);
            float braveFactor = 1.0f - (myStats.Aggressiveness * 0.5f);

            return baseThreat * cowardFactor * braveFactor;
        }

        // ===================================================================================
        // [v17.0 FINAL] 战斗决策核心逻辑
        // 集成：双层记忆 + Big5性格 + 特质掩码 + 战术行为库
        // ===================================================================================
        private bool DecideCombat(int index, ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            // --- 1. 上下文变量初始化 ---
            int bestEnemyID = -1;
            int bestAllyID = -1;       // 最需要治疗的队友
            int nearestAllyID = -1;    // 最近的队友 (用于寻求庇护)
            int mostDangerousID = -1;  // 威胁度最高的敌人

            float maxThreatScore = -1f;   // 最高威胁分 (决定是否逃跑)
            float maxTargetScore = -999f; // 最高攻击价值分 (决定打谁)

            float minAllyHpPct = 1.0f;
            float minAllyDist = 999f;

            // [v17.0] 预缓存性格特质 (位运算加速)
            bool isCoward = (stats.TraitsMask & (int)PersonalityTrait.Coward) != 0;
            bool isBerserker = (stats.TraitsMask & (int)PersonalityTrait.Berserker) != 0;
            bool isVengeful = (stats.TraitsMask & (int)PersonalityTrait.Vengeful) != 0;
            bool isCruel = (stats.TraitsMask & (int)PersonalityTrait.Cruel) != 0;
            bool isLoyal = (stats.TraitsMask & (int)PersonalityTrait.Loyal) != 0;

            // ---------------------------------------------------------
            // [Phase 1] 短时记忆反射 (Reflex - L1 Cache)
            // ---------------------------------------------------------
            // 如果正在挨打，产生即时生理反应，无视性格分析，优先锁定
            var shortTermMem = Memories[index];
            if (shortTermMem.IsActive && shortTermMem.PrimaryAggressorID != -1 && shortTermMem.PrimaryAggressorID < States.Length)
            {
                var aggressorState = States[shortTermMem.PrimaryAggressorID];
                // 只有当凶手还活着且在视距内(30m)
                if (aggressorState.CurrentAction != ActionType.Dead &&
                    math.distancesq(state.Position, aggressorState.Position) < 30.0f * 30.0f)
                {
                    bestEnemyID = shortTermMem.PrimaryAggressorID;
                    maxTargetScore = 200.0f; // 给予基础高分 (但允许被深仇大恨超越)

                    // 即使是反射，也要计算威胁度以便决定是否逃跑
                    var aggStats = Stats[shortTermMem.PrimaryAggressorID];
                    maxThreatScore = CalculateThreatScore(ref state, ref stats, ref aggressorState, ref aggStats);
                    mostDangerousID = shortTermMem.PrimaryAggressorID;
                }
            }

            // ---------------------------------------------------------
            // [Phase 2] 环境扫描与长时记忆融合 (Cognition - L2 Cache)
            // ---------------------------------------------------------
            int myGridID = GridIDs[index];
            var bucket = SpatialBuckets[myGridID];
            int start = bucket.StartIndex;
            int end = start + bucket.Count;

            // 为了性能，建议在这里加一个最大扫描数量限制 (如 maxCheck = 20)

            for (int i = start; i < end; i++)
            {
                int nID = SortedIndices[i];
                if (nID == index) continue;

                var nState = States[nID];
                if (nState.CurrentAction == ActionType.Dead) continue;

                // 距离过滤
                float distSq = math.distancesq(state.Position, nState.Position);
                if (distSq > 20.0f * 20.0f) continue;
                float dist = math.sqrt(distSq);

                var nStats = Stats[nID];
                bool isHostile = (nStats.Faction != FactionType.Neutral && nStats.Faction != stats.Faction);

                if (isHostile)
                {
                    // A. 记忆检索 (Memory Lookup)
                    // ---------------------------
                    float memoryAggro = 0f; // 仇恨修正 (我想打他)
                    float memoryFear = 0f;  // 恐惧修正 (我怕他)

                    // [v16.1] 传入 AbsoluteWorldTime 计算时间衰减
                    MemoryUtils.GetCombatMemoryFactor(
                        ref GlobalMemoryBuffer,
                        index,
                        nState.EntityUID,
                        AbsoluteWorldTime,
                        out memoryAggro,
                        out memoryFear
                    );

                    // B. 威胁度计算 (Threat Logic)
                    // ----------------------------
                    float baseThreat = CalculateThreatScore(ref state, ref stats, ref nState, ref nStats);

                    // [v17.0] 性格修正威胁感知
                    float traitThreatMod = 1.0f;
                    if (isCoward) traitThreatMod = 1.5f;     // 懦夫觉得谁都可怕
                    if (isBerserker) traitThreatMod = 0.5f;  // 狂战觉得谁都不怕

                    // [v17.0] 神经质(稳定性低) 容易放大恐惧记忆
                    float stabilityMod = 1.0f + (1.0f - stats.Stability) * 0.5f;

                    // 最终威胁 = (基础 + 记忆恐惧) * 性格系数
                    float finalThreat = (baseThreat + memoryFear) * traitThreatMod * stabilityMod;

                    if (finalThreat > maxThreatScore)
                    {
                        maxThreatScore = finalThreat;
                        mostDangerousID = nID;
                    }

                    // C. 攻击价值计算 (Target Logic)
                    // ----------------------------
                    // 只有当恐惧未达到阈值时，才考虑将其作为攻击目标
                    // 阈值受生存本能影响：本能越高，越不敢打
                    float engageThreshold = 120.0f - (stats.SurvivalInstinct * 40.0f);
                    if (isBerserker) engageThreshold += 100.0f; // 狂战几乎不怂

                    if (finalThreat < engageThreshold)
                    {
                        // 基础分：距离近、血量低 = 高分
                        float baseScore = (20.0f - dist) * 2.0f + (1.0f - (nState.CurrentHealth / nStats.MaxHealth)) * 50.0f;

                        // [v17.0] 记仇修正
                        float revengeFactor = isVengeful ? 2.5f : 1.0f;

                        // 记忆中的仇恨值 * 好战度 * 记仇倍率
                        float memoryScore = memoryAggro * (0.5f + stats.Aggressiveness) * revengeFactor;

                        float traitScore = 0f;
                        // [v17.0] 残忍：痛打落水狗
                        if (isCruel && (nState.CurrentHealth / nStats.MaxHealth) < 0.3f)
                            traitScore += 80.0f;

                        // [v17.0] 荣誉：不打弱者 (除非有仇)
                        if (stats.Honor > 0.8f && (nState.CurrentHealth / nStats.MaxHealth) < 0.2f && memoryAggro <= 0)
                            traitScore -= 500.0f;

                        float finalScore = baseScore + memoryScore + traitScore;

                        if (nState.PhysState == PhysicsState.Knockdown || nState.PhysState == PhysicsState.Floating)
                        {
                            finalScore += 50.0f; // 优先攻击被控住的敌人
                        }

                        if (finalScore > maxTargetScore)
                        {
                            maxTargetScore = finalScore;
                            bestEnemyID = nID;
                        }
                    }
                }
                else if (nStats.Faction == stats.Faction) // 队友
                {
                    // [v17.0] 忠诚修正
                    float helpWeight = isLoyal ? 2.0f : 1.0f;
                    float hpPct = nState.CurrentHealth / nStats.MaxHealth;

                    // 忠诚者在队友80%血时就关注，普通人在50%时关注
                    if (hpPct < (0.5f * helpWeight))
                    {
                        if (hpPct < minAllyHpPct) { minAllyHpPct = hpPct; bestAllyID = nID; }
                    }
                    if (dist < minAllyDist) { minAllyDist = dist; nearestAllyID = nID; }
                }
            }

            // ---------------------------------------------------------
            // [Phase 3] 战术执行 (Action)
            // ---------------------------------------------------------

            // 1. 逃跑 / 寻求庇护 (Flee Logic)
            // -------------------------------
            bool panic = (maxThreatScore > 100.0f) ||
                         (state.CurrentHealth < stats.MaxHealth * 0.3f && maxThreatScore > 60.0f);

            // 懦夫更容易恐慌
            if (isCoward && maxThreatScore > 50.0f) panic = true;
            // 狂战极难恐慌
            if (isBerserker && state.CurrentHealth > stats.MaxHealth * 0.1f) panic = false;

            bool needHelp = (maxThreatScore > 50.0f && state.CurrentHealth < stats.MaxHealth * 0.5f);

            if (panic && mostDangerousID != -1)
            {
                if (IsLifeAction(state.CurrentAction)) SaveContext(ref state);
                state.CurrentAction = ActionType.Combat;
                state.CurrentTactic = TacticalManeuver.Retreat;
                state.TargetID = mostDangerousID;

                // 计算逃跑向量
                float3 enemyPos = States[mostDangerousID].Position;
                float3 dirToEnemy = math.normalize(enemyPos - state.Position);
                float3 dirToHome = math.normalize(state.HomePosition - state.Position);

                // [智能逃跑]：如果家的方向安全(不朝向敌人)，往家跑；否则单纯反向狂奔
                if (math.dot(dirToEnemy, dirToHome) < 0.5f)
                    state.TargetPosition = state.HomePosition;
                else
                    state.TargetPosition = state.Position - dirToEnemy * 20.0f;

                return true;
            }
            else if (needHelp && nearestAllyID != -1)
            {
                if (IsLifeAction(state.CurrentAction)) SaveContext(ref state);

                state.CurrentAction = ActionType.Combat;
                state.CurrentTactic = TacticalManeuver.SeekAlly;
                state.TargetID = nearestAllyID;

                // [战术] 躲到队友身后 (Human Shield)
                float3 allyPos = States[nearestAllyID].Position;
                float3 dangerPos = (mostDangerousID != -1) ? States[mostDangerousID].Position : state.Position;
                float3 dirFromDanger = math.normalize(allyPos - dangerPos);

                state.TargetPosition = allyPos + dirFromDanger * 3.0f;
                return true;
            }

            // 2. 进攻决策 (Engage Logic)
            // --------------------------
            if (bestEnemyID != -1 || state.CurrentAction == ActionType.Combat)
            {
                // 粘性目标逻辑：如果没有更好的新目标，继续锁定当前目标
                if (bestEnemyID == -1 && state.TargetID != -1)
                {
                    if (state.TargetID < States.Length && States[state.TargetID].CurrentAction != ActionType.Dead)
                        bestEnemyID = state.TargetID;
                    else
                        return false; // 目标丢失/死亡 -> 脱战
                }

                if (bestEnemyID != -1)
                {
                    // --- 技能评分与选择 ---
                    int bestSkillIndex = -1;
                    float bestSkillScore = -9999f;
                    int finalTargetID = -1;

                    for (int k = 0; k < stats.SkillIDs.Length; k++)
                    {
                        int skillID = stats.SkillIDs[k];
                        if (skillID < 0 || skillID >= SkillIndexMap.Length) continue;
                        var skill = GetSkill(skillID);
                        if (state.CurrentMana < skill.ManaCost) continue;

                        float currentCD = (state.SkillCooldowns.Length > k) ? state.SkillCooldowns[k] : 0;
                        if (currentCD > 0) continue;

                        float score = 0.0f;
                        int potentialTarget = -1;

                        // A. 治疗 (Heal)
                        if (skill.Category == SkillCategory.Heal)
                        {
                            float myHpPct = state.CurrentHealth / stats.MaxHealth;
                            // 优先自救
                            if (myHpPct < 0.7f && (skill.CheckType == DamageCheckType.TargetSingle || skill.CheckType == DamageCheckType.SelfRadius))
                            {
                                score += 100.0f + (1.0f - myHpPct) * 300.0f;
                                potentialTarget = index;
                            }
                            // 其次救队友 (忠诚者权重更高)
                            else if (bestAllyID != -1 && minAllyHpPct < 0.6f)
                            {
                                float loyalMod = isLoyal ? 1.5f : 1.0f;
                                score += (1.0f - minAllyHpPct) * 200.0f * loyalMod;
                                potentialTarget = bestAllyID;
                            }
                        }
                        // B. 伤害 (Damage)
                        else if (skill.Category == SkillCategory.Damage)
                        {
                            // 基础分：好战加成
                            score += 50.0f * (0.5f + stats.Aggressiveness * 1.5f);

                            // 距离合适加分
                            float distToEnemy = math.distance(state.Position, States[bestEnemyID].Position);
                            if (distToEnemy <= skill.MaxRange && distToEnemy >= skill.MinRange) score += 30.0f;

                            // [v17.0] 记仇加分：如果对方是仇人，大招(高蓝耗)权重增加
                            if (maxTargetScore > 200.0f && isVengeful)
                                score += skill.ManaCost * 3.0f;

                            potentialTarget = bestEnemyID;
                        }
                        // C. 闪避/防御 (Evasion/Buff)
                        else if ((skill.Category == SkillCategory.Evasion || skill.Category == SkillCategory.Buff))
                        {
                            float distToEnemy = math.distance(state.Position, States[bestEnemyID].Position);
                            if (distToEnemy < 4.0f) score += 150.0f; // 贴脸时开防御
                            if (maxThreatScore > 50.0f) score += 50.0f * (1.0f + stats.SurvivalInstinct); // 威胁大时开
                            potentialTarget = index;
                        }

                        if (state.SelectedSkillIndex == k) score += 5.0f; // 保持动作连贯

                        if (score > bestSkillScore)
                        {
                            bestSkillScore = score;
                            bestSkillIndex = k;
                            finalTargetID = potentialTarget;
                        }
                    }

                    // --- 战术执行 (Execution) ---
                    if (bestSkillIndex != -1 && finalTargetID != -1)
                    {
                        if (IsLifeAction(state.CurrentAction)) SaveContext(ref state);

                        state.CurrentAction = ActionType.Combat;
                        state.TargetID = finalTargetID;
                        state.SelectedSkillIndex = bestSkillIndex;
                        state.FocusTargetID = bestEnemyID;

                        var skill = GetSkill(stats.SkillIDs[bestSkillIndex]);
                        bool isRangedSkill = (skill.AttackType == SkillAttackType.Ranged);

                        // [v16.2 & v17.0] 智能战术选择
                        // 结合职业、性格特质、威胁度来决定 "怎么走"
                        CombatBehaviorUtils.SelectCombatBehavior(
                            stats.UnitClass,
                            stats.Aggressiveness,
                            stats.SurvivalInstinct,
                            maxThreatScore,
                            skill.MaxRange,
                            isRangedSkill,
                            ref state.CurrentStrategy,
                            ref state.CurrentMovePattern,
                            ref state.StrafeDir,
                            ref rng
                        );

                        // [v17.0] 特质强制修正 (Traits Override)
                        // ------------------------------------
                        // 战术家：强制使用更复杂的走位
                        if ((stats.TraitsMask & (int)PersonalityTrait.Tactician) != 0)
                        {
                            if (state.CurrentMovePattern == MovementPattern.Linear)
                                state.CurrentMovePattern = MovementPattern.ZigZag;
                        }

                        // 狂战士：强制直线冲锋
                        if (isBerserker && state.CurrentStrategy == CombatStrategy.Assault)
                        {
                            state.CurrentMovePattern = MovementPattern.Linear;
                        }

                        // [v16.2] 计算具体坐标 (DecisionJob 只做低频计算，高频更新交给 ActionJob)
                        // 这里调用一次是为了初始化 TargetPosition，防止切状态瞬间发呆
                        float3 targetEntityPos = (finalTargetID == index) ? state.Position : States[finalTargetID].Position;

                        // 判断是否近战对决 (Melee vs Melee)
                        bool isMeleeVsMelee = false;
                        if (!isRangedSkill && math.distance(state.Position, targetEntityPos) < 3.0f)
                        {
                            // 简单判断：如果我也在近战距离，且对方是敌人
                            if (finalTargetID != index) isMeleeVsMelee = true;
                        }

                        state.TargetPosition = CombatBehaviorUtils.CalculateTacticalPosition(
                            state.Position,
                            targetEntityPos,
                            0.5f,
                            state.CurrentStrategy,
                            state.CurrentMovePattern,
                            skill.MaxRange,
                            0.1f, // dt (此处仅作初始化)
                            ref state.CombatTimer,
                            ref state.StrafeDir,
                            (int)state.EntityUID,
                            isMeleeVsMelee // [v16.3] 传入近战标记
                        );

                        // 更新兼容字段
                        if (state.CurrentStrategy == CombatStrategy.Kite) state.CurrentTactic = TacticalManeuver.Kite;
                        else if (state.CurrentStrategy == CombatStrategy.Assault) state.CurrentTactic = TacticalManeuver.Charge;
                        else state.CurrentTactic = TacticalManeuver.Orbit;

                        return true;
                    }
                }
            }

            // 3. 脱战逻辑 (Disengage)
            // -----------------------
            // 如果处于战斗状态，但既不需要逃跑，也找不到敌人打，且没有队友需要奶 -> 退出战斗
            if (state.CurrentAction == ActionType.Combat)
            {
                state.CurrentAction = ActionType.Idle;
                return false;
            }

            return false;
        }

        // ===================================================================================
        // MODULE 3: 战略指令逻辑 [v10.0]
        // ===================================================================================
        private bool ProcessStrategicLogic(int index, ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            // 扫描敌人 (注意：这里我们仍然需要简单的感知，或者复用 CalculateThreat)
            // 为了保持战略指令的“坚决性”，我们只在敌人非常近时才切换，或者敌人威胁极大时

            int bestEnemyID = ScanForEnemy(index, state.Position, stats.Faction, 20.0f);

            switch (state.CurrentAction)
            {
                case ActionType.CommandAttackMove:
                    if (bestEnemyID != -1)
                    {
                        SaveContext(ref state);
                        SwitchToCombat(ref state, bestEnemyID);
                        return true;
                    }
                    break;

                case ActionType.CommandDefend:
                    float distToDefend = math.distance(state.Position, state.TargetPosition);
                    if (bestEnemyID != -1 && distToDefend < 15.0f * 1.5f) // 防御圈内
                    {
                        SaveContext(ref state);
                        SwitchToCombat(ref state, bestEnemyID);
                        return true;
                    }
                    break;

                case ActionType.CommandOccupy:
                    if (bestEnemyID != -1 && (stats.Aggressiveness > 0.4f || state.CurrentHealth < stats.MaxHealth * 0.9f))
                    {
                        SaveContext(ref state);
                        SwitchToCombat(ref state, bestEnemyID);
                        return true;
                    }
                    break;
            }
            return true;
        }

        private int ScanForEnemy(int myIndex, float3 myPos, FactionType myFaction, float range)
        {
            int myGridID = GridIDs[myIndex];
            var bucket = SpatialBuckets[myGridID];
            int bestEnemy = -1;
            float minDist = range;
            int start = bucket.StartIndex;
            int end = start + bucket.Count;

            for (int i = start; i < end; i++)
            {
                int otherID = SortedIndices[i];
                if (otherID == myIndex) continue;
                var otherState = States[otherID];
                if (otherState.CurrentAction == ActionType.Dead) continue;
                var otherStats = Stats[otherID];
                if (otherStats.Faction == FactionType.Neutral || otherStats.Faction == myFaction) continue;

                float dist = math.distance(myPos, otherState.Position);
                if (dist < minDist)
                {
                    minDist = dist;
                    bestEnemy = otherID;
                }
            }
            return bestEnemy;
        }


        // ===================================================================================
        // [v17.0 FINAL] 社交行为决策逻辑
        // 集成：关系网络 + Big5性格 + 特质掩码 + 交互类型选择
        // ===================================================================================
        private bool DecideSocialBehavior(int index, ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            // 0. 状态检查 (Busy Check)
            // -----------------------
            // 如果已经在进行社交行为，保持状态
            if (state.CurrentAction == ActionType.Socializing ||
                state.CurrentAction == ActionType.WaitingForSocial ||
                state.CurrentAction == ActionType.Following)
                return true;

            // 如果当前在进行高优先级的忙碌行为(如战斗/工作)，通常不被打断
            // (IsBusy 在外部调用前可能已经检查过，但这里再次确认更安全，或者依赖调用者的逻辑)
            // 假设 DecisionJob 的调用顺序保证了这里只有在 idle/adventure 时进入

            // [v17.0] 独狼特质 (Loner) 修正
            // 独狼极度厌恶社交，95% 概率直接跳过社交判定
            bool isLoner = (stats.TraitsMask & (int)PersonalityTrait.Loner) != 0;
            if (isLoner && rng.NextFloat() < 0.95f) return false;

            // ---------------------------------------------------------
            // 1. 被动响应逻辑 (Passive Response)
            // 检查周围是否有人正在对我发起社交 (WaitingForSocial && TargetID == Me)
            // ---------------------------------------------------------
            int requestID = ScanForSocialRequest(index, state.Position);
            if (requestID != -1)
            {
                // 获取发起者信息 (需要读 Stats)
                // requestID 是 Index，可以直接读
                var reqStats = Stats[requestID];

                // 决策：要不要理他？

                // A. 仇恨检查
                // 查 SocialMap 需要 UID
                long reqUID = States[requestID].EntityUID;
                long keyToReq = SocialKeyHelper.GetKey(state.EntityUID, reqUID);
                int affection = GetAffection(keyToReq); // 查好感度

                // 如果好感度极低 (<-50)，拒绝回应 (直接无视)
                if (affection < -50) return false;

                // B. 状态检查
                // 自己太饿或太累时，即使想社交也力不从心
                // 除非对方是极重要的人 (Lover/Family)
                SocialRelationType relation = GetRelation(keyToReq);
                bool isImportant = (relation == SocialRelationType.Lover || relation == SocialRelationType.Husband || relation == SocialRelationType.Wife);

                if (!isImportant && (state.CurrentHunger < 20 || state.CurrentStamina < 20))
                    return false;

                // C. 性格修正
                // 魅力者(Charismatic) 或 荣誉者(Honor) 更有礼貌，更容易回应
                float acceptChance = 0.8f; // 基础很高
                if ((stats.TraitsMask & (int)PersonalityTrait.Charismatic) != 0) acceptChance = 1.0f;
                if (stats.Honor > 0.7f) acceptChance = 1.0f;
                if (isLoner) acceptChance = 0.2f; // 独狼很难回应

                if (rng.NextFloat() < acceptChance)
                {
                    // 接受社交！
                    state.CurrentAction = ActionType.Socializing;
                    state.TargetID = requestID;
                    state.ActionProgress = 0;
                    state.LastSocialTime = CurrentTime;
                    state.Direction = math.normalize(States[requestID].Position - state.Position);

                    // 被动方不需要设置 ReservedSlotIndex，意图由对方携带
                    return true;
                }
            }

            // ---------------------------------------------------------
            // 2. 主动发起逻辑 (Active Initiate)
            // 如果没人找我，我要不要找别人？
            // ---------------------------------------------------------

            // A. 冷却时间计算 (Cooldown)
            float baseCool = 60.0f; // 默认 1 分钟一次

            // 社交性(Sociality) 影响频率：高社交 -> 20s, 低社交 -> 120s
            float socialCool = math.lerp(120f, 20f, stats.Sociality);

            // 特质修正
            if ((stats.TraitsMask & (int)PersonalityTrait.Charismatic) != 0) socialCool *= 0.5f; // 话痨
            if (isLoner) socialCool *= 3.0f; // 自闭

            if (CurrentTime - state.LastSocialTime > socialCool)
            {
                // B. 寻找目标
                // 搜索视距内(30m)最适合的目标
                int targetID = FindBestSocialTarget(index, state.Position, ref state, ref stats, ref rng);

                if (targetID != -1)
                {
                    long targetUID = States[targetID].EntityUID;
                    long key = SocialKeyHelper.GetKey(state.EntityUID, targetUID);

                    int affection = GetAffection(key);
                    SocialRelationType relation = GetRelation(key);

                    // C. 决定交互类型 (Interaction Logic - Full Spectrum)
                    // ===================================================
                    SocialInteractionType interaction = SocialInteractionType.None;

                    // [前置检查] 负面情绪与破裂 (BreakUp / Divorce)
                    // ---------------------------------------------
                    // 如果好感度极低，且当前关系是亲密关系，考虑决裂
                    if (affection < -20)
                    {
                        // 1. 离婚判定 (夫妻关系)
                        if ((relation == SocialRelationType.Husband || relation == SocialRelationType.Wife) && affection < -80)
                        {
                            // 荣誉感高的人会容忍更久 (阈值更低)
                            float tolerance = (stats.Honor > 0.7f) ? 0.2f : 0.8f;
                            // 残忍/神经质(Low Stability)的人更容易离
                            if (stats.Stability < 0.4f) tolerance += 0.3f;

                            if (rng.NextFloat() < tolerance) interaction = SocialInteractionType.Divorce;
                        }
                        // 2. 分手判定 (恋人关系)
                        else if (relation == SocialRelationType.Lover && affection < -50)
                        {
                            if (rng.NextFloat() < 0.7f) interaction = SocialInteractionType.BreakUp;
                        }
                        // 3. 绝交判定 (朋友关系)
                        else if (relation == SocialRelationType.Friend && affection < -40)
                        {
                            if (rng.NextFloat() < 0.6f) interaction = SocialInteractionType.BreakUp;
                        }
                    }

                    // 如果没有触发决裂，继续正常的正向/中性交互
                    if (interaction == SocialInteractionType.None)
                    {
                        // [v17.0] 残忍特质优先判断：羞辱 (Insult)
                        // ------------------------------------
                        bool isCruel = (stats.TraitsMask & (int)PersonalityTrait.Cruel) != 0;
                        if (isCruel && (affection < 0 || rng.NextFloat() < 0.05f))
                        {
                            interaction = SocialInteractionType.Insult;
                        }
                        else
                        {
                            // [核心] 基于关系的交互树
                            switch (relation)
                            {
                                case SocialRelationType.Husband:
                                case SocialRelationType.Wife:
                                case SocialRelationType.Lover:
                                    // 亲密关系：约会、送礼、闲聊
                                    if (rng.NextFloat() < 0.3f) interaction = SocialInteractionType.AskForDate; // 约会
                                    else if (rng.NextFloat() < 0.2f) interaction = SocialInteractionType.Gift;  // 送礼
                                    else if (relation == SocialRelationType.Lover && affection > 180 && rng.NextFloat() < 0.05f)
                                        interaction = SocialInteractionType.Propose; // 求婚
                                    else
                                        interaction = SocialInteractionType.Chat; // 日常
                                    break;

                                case SocialRelationType.Friend:
                                    // 朋友关系：表白、约会、送礼
                                    bool diffSex = (stats.UnitSex != Stats[targetID].UnitSex);

                                    // 表白判定：异性 + 高好感 + (魅力高 or 勇气高)
                                    if (diffSex && affection > 100 && rng.NextFloat() < 0.1f)
                                        interaction = SocialInteractionType.ConfessLove;

                                    // 约会判定：朋友也可以约饭
                                    else if (affection > 60 && rng.NextFloat() < 0.2f)
                                        interaction = SocialInteractionType.AskForDate;

                                    else if (rng.NextFloat() < 0.1f)
                                        interaction = SocialInteractionType.Gift;

                                    else
                                        interaction = SocialInteractionType.Chat;
                                    break;

                                case SocialRelationType.Enemy:
                                    // 敌人：羞辱
                                    if (affection < -50)
                                        interaction = SocialInteractionType.Insult;
                                    // 如果好感意外回正了(比如救了一命)，可以尝试和解(暂用Chat代替)
                                    else if (affection > 0)
                                        interaction = SocialInteractionType.Chat;
                                    break;

                                default: // 陌生人/无关系
                                    // 1. 拜师判定 (Apprentice)
                                    // 对方等级远高于我 + 好感尚可 + 我有勤奋/上进心
                                    bool isStronger = Stats[targetID].UnitLevel > stats.UnitLevel + 10;
                                    if (isStronger && affection > 20 && stats.Diligence > 0.6f && rng.NextFloat() < 0.1f)
                                    {
                                        interaction = SocialInteractionType.Apprentice;
                                    }
                                    // 2. 结交判定
                                    else if (affection > 40)
                                        interaction = SocialInteractionType.AskForFriend;
                                    // 3. 闲聊/玩笑
                                    else if ((stats.TraitsMask & (int)PersonalityTrait.Charismatic) != 0 && rng.NextFloat() < 0.3f)
                                        interaction = SocialInteractionType.Joke;
                                    else
                                        interaction = SocialInteractionType.Chat;
                                    break;
                            }
                        }
                    }

                    // [后置修正] 荣誉与性格约束
                    // -----------------------
                    // 荣誉高的人，忍住不辱骂
                    if (stats.Honor > 0.8f && interaction == SocialInteractionType.Insult)
                    {
                        interaction = SocialInteractionType.None;
                    }

                    // 独狼(Loner) 即使好感够了，也极少主动发起 约会/求婚/结交
                    if ((stats.TraitsMask & (int)PersonalityTrait.Loner) != 0)
                    {
                        if (interaction == SocialInteractionType.AskForDate ||
                            interaction == SocialInteractionType.Propose ||
                            interaction == SocialInteractionType.AskForFriend)
                        {
                            if (rng.NextFloat() < 0.8f) interaction = SocialInteractionType.Chat; // 退化为闲聊
                        }
                    }
                }
            }

            // ---------------------------------------------------------
            // 3. 自动跟随逻辑 (Follow Logic - Child/Apprentice)
            // ---------------------------------------------------------
            int guardianID = GetGuardianID(index);
            if (guardianID != -1 && guardianID < States.Length)
            {
                // 只有当监护人活着
                if (States[guardianID].CurrentAction != ActionType.Dead)
                {
                    float dist = math.distance(state.Position, States[guardianID].Position);
                    // 距离判定：太远了(50m内)才跟，太近(3m)不跟防止拥挤
                    if (dist < 50.0f && dist > 3.0f)
                    {
                        state.CurrentAction = ActionType.Following;
                        state.TargetID = guardianID;
                        return true;
                    }
                }
            }

            return false;
        }

        // --- 辅助方法: 寻找最佳社交目标 ---
        private int FindBestSocialTarget(int myIndex, float3 myPos, ref EntityState myState, ref EntityStats myStats, ref Unity.Mathematics.Random rng)
        {
            int myGridID = GridIDs[myIndex];
            var bucket = SpatialBuckets[myGridID];
            int start = bucket.StartIndex;
            int end = start + bucket.Count;

            int bestTarget = -1;
            float bestScore = -999f;

            for (int i = start; i < end; i++)
            {
                int nID = SortedIndices[i];
                if (nID == myIndex) continue;

                var nState = States[nID];
                if (nState.CurrentAction == ActionType.Dead || IsBusy(nState.CurrentAction)) continue;
                // 距离过滤
                float distSq = math.distancesq(myPos, nState.Position);
                if (distSq > 30.0f * 30.0f) continue;

                long key = SocialKeyHelper.GetKey(myState.EntityUID, nState.EntityUID);
                int affection = GetAffection(key);

                // 评分逻辑
                // 1. 优先找熟人 (Affection 高)
                // 2. 性格好战者优先找仇人 (Affection 低)
                // 3. 随机扰动

                float score = affection;
                if (myStats.Aggressiveness > 0.8f) score = -affection; // 战狂喜欢找茬

                score += rng.NextFloat(0, 20); // 随机性

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = nID;
                }
            }
            return bestTarget;
        }


        // ===================================================================================
        // [v17.0 FINAL] 智能生活决策逻辑
        // 集成：基础生理需求 + 经济循环 + Big5性格 + 特质掩码
        // ===================================================================================
        private bool DecideSmartLife(int index, ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            // ---------------------------------------------------------
            // 1. 阈值计算与特质修正 (Threshold Setup)
            // ---------------------------------------------------------

            // 基础阈值
            float hungerThreshold = 40.0f;  // 低于此值感到饿
            float staminaThreshold = 40.0f; // 低于此值感到累

            // [v17.0] 特质修正
            bool isWorkaholic = (stats.TraitsMask & (int)PersonalityTrait.Workaholic) != 0;
            bool isGlutton = (stats.TraitsMask & (int)PersonalityTrait.Glutton) != 0;
            bool isMinimalist = (stats.TraitsMask & (int)PersonalityTrait.Minimalist) != 0;
            bool isLoner = (stats.TraitsMask & (int)PersonalityTrait.Loner) != 0;

            if (isWorkaholic)
            {
                staminaThreshold = 15.0f; // 工作狂累到极限才肯睡
                hungerThreshold = 20.0f;  // 废寝忘食
            }
            if (isGlutton)
            {
                hungerThreshold = 70.0f;  // 稍微有点空腹感就想吃
            }

            // 状态判断
            bool isStarving = state.CurrentHunger <= 10.0f; // 极度饥饿 (生存危机)
            bool isExhausted = state.CurrentStamina <= 10.0f; // 极度疲劳

            bool isHungry = state.CurrentHunger <= hungerThreshold;
            bool isTired = state.CurrentStamina <= staminaThreshold;

            // 破产判定：极简主义者对没钱不敏感，贪婪者(Greed高)觉得少于100就是破产
            int brokeLimit = isMinimalist ? 5 : (int)(stats.Greed * 50.0f) + 10;
            bool isBroke = state.Money < brokeLimit;

            bool isBusy = IsBusy(state.CurrentAction);
            bool isDay = WorldTimeOfDay >= 6.0f && WorldTimeOfDay < 20.0f;

            // ---------------------------------------------------------
            // 2. 紧急生存逻辑 (Emergency Survival)
            // 优先级最高，无论是否忙碌，除非在战斗
            // ---------------------------------------------------------

            // A. 极度疲劳 -> 强制睡觉 (哪怕在野外)
            if (isExhausted)
            {
                if (TrySleep(ref state, ref stats, ref rng)) return true;
                // 如果找不到床，就在原地 Idle (模拟打盹)
                state.CurrentAction = ActionType.Idle;
                return true;
            }

            // B. 极度饥饿 -> 必须进食
            if (isStarving)
            {
                // 有钱就去餐厅
                if (state.Money >= 5)
                {
                    if (TryGoToRestaurant(ref state, ref stats, ref rng)) return true;
                }
                // 没钱或没餐厅 -> 被迫去打工或采集 (Desperate Mode)
                if (TryDesperateSurvival(ref state, ref stats, ref rng)) return true;
            }

            // ---------------------------------------------------------
            // 3. 忍耐力判定 (Endurance Check)
            // 如果当前在忙(比如正在工作)，根据性格决定是否中断
            // ---------------------------------------------------------

            // 忍耐力 = 勤奋度 + 稳定性(Stability)
            float tolerance = stats.Diligence * 0.7f + stats.Stability * 0.3f;
            if (isWorkaholic) tolerance = 1.0f; // 工作狂永不中断

            bool canEndure = isBusy && (rng.NextFloat() < tolerance);

            if (!canEndure)
            {
                // 忍不了了，处理次级需求
                if (isTired)
                {
                    if (TrySleep(ref state, ref stats, ref rng)) return true;
                }
                if (isHungry && !isBroke)
                {
                    // 贪吃鬼必定去吃，普通人可能再忍忍
                    if (isGlutton || rng.NextFloat() < 0.8f)
                    {
                        if (TryGoToRestaurant(ref state, ref stats, ref rng)) return true;
                    }
                }
            }

            // ---------------------------------------------------------
            // 4. 采集行为检查 (Harvest Check)
            // ---------------------------------------------------------

            if (state.CurrentAction == ActionType.Adventure)
            {
                // 采集欲望 = 贪婪 + 勤奋
                float harvestDesire = stats.Greed + (stats.Diligence * 0.5f);
                int start = stats.InventoryStartIndex;
                int cap = stats.InventoryCapacity;

                // 只有当背包没满时才考虑采集
                if (CountOccupiedSlots(start, cap) < cap && rng.NextFloat() < harvestDesire)
                {
                    int resID = FindNearbyResource(state.Position, 20.0f);
                    if (resID != -1)
                    {
                        SetGoal(ref state, ActionType.GoToHarvest, resID, ref rng, AllResourcesDB[resID].Position);
                        return true;
                    }
                }
            }

            // ---------------------------------------------------------
            // 5. 记忆恢复 (Memory Resume)
            // 如果之前被打断了(SavedContext)，尝试恢复
            // ---------------------------------------------------------

            if (isDay && state.HasMemory)
            {
                // 勤奋的人更容易记起之前没干完的活
                if (rng.NextFloat() < stats.Diligence + 0.2f)
                {
                    // 恢复记忆中的状态
                    state.CurrentAction = state.SavedAction;
                    state.TargetID = state.SavedTargetID;
                    state.TargetPosition = state.SavedTargetPosition;
                    state.ActionProgress = state.SavedProgress;

                    state.HasMemory = false; // 清除记忆
                    return true;
                }
                // 懒人忘了就忘了
                state.HasMemory = false;
            }

            // 如果当前在忙，且通过了忍耐判定，则继续当前行为
            if (isBusy) return false;

            // ---------------------------------------------------------
            // 6. 自由时间决策 (Free Time Logic)
            // ---------------------------------------------------------

            if (isDay)
            {
                // A. 购物需求 (Shopping)
                // ----------------------
                // 贪婪者或有钱人更喜欢购物
                bool wantShop = (stats.Greed > 0.6f && state.Money > 50) || state.Money > 200;
                // 极简主义者很少购物
                if (isMinimalist) wantShop = false;

                if (wantShop || CheckShoppingNeeds(ref state, ref stats, ref rng))
                {
                    // 尝试去商店
                    if (TryGoToShop(ref state, ref stats, ref rng)) return true;
                }

                // B. 工作 vs 冒险 (Work vs Adventure)
                // -----------------------------------
                // 好奇心(Curiosity) 驱动冒险
                float adventureScore = stats.Curiosity * 2.0f;
                if (isLoner) adventureScore += 0.5f; // 独狼喜欢闲逛

                // 勤奋度(Diligence) + 贪婪(Greed) 驱动工作
                float workScore = stats.Diligence * 1.5f + stats.Greed * 0.5f;

                // 缺钱时工作权重暴增
                if (state.Money < 50) workScore += 2.0f;
                if (isWorkaholic) workScore += 3.0f; // 绝对工作狂

                // 随机扰动 (Mood Swing)
                adventureScore += rng.NextFloat(0, 0.5f);
                workScore += rng.NextFloat(0, 0.5f);

                if (workScore > adventureScore)
                {
                    if (TryFindJob(ref state, ref stats, ref rng)) return true;
                    // 找不到工作只能去冒险
                    GoAdventure(ref state, ref rng);
                }
                else
                {
                    GoAdventure(ref state, ref rng);
                }
                return true;
            }
            else // Night Time
            {
                // C. 夜间活动 (Night Life)
                // ------------------------
                // 风险偏好者(Greed/Aggro高) 或 好奇心强的人 喜欢夜游
                bool isRiskTaker = stats.Greed > 0.7f || stats.Aggressiveness > 0.6f || stats.Curiosity > 0.8f;

                if (isRiskTaker && !isTired)
                {
                    GoAdventure(ref state, ref rng);
                    return true;
                }

                // 正常人睡觉
                if (TrySleep(ref state, ref stats, ref rng)) return true;

                // 没地方睡就闲逛
                state.CurrentAction = ActionType.Idle;
                return true;
            }
        }

        // ===================================================================================
        // HELPERS
        // ===================================================================================
        private void TryUseItemParallel(int index, ref EntityState state, ref EntityStats stats)
        {
            if (state.ActiveItemSlot != -1 || state.CurrentAction == ActionType.Dead || state.CurrentAction == ActionType.Sleep) return;
            int start = stats.InventoryStartIndex;
            int cap = stats.InventoryCapacity;
            if (state.CurrentHealth < stats.MaxHealth * 0.5f) { int slot = FindItemInInventory(start, cap, ItemSubType.Potion); if (slot != -1) { state.ActiveItemSlot = slot; state.ItemUseTimer = 0; return; } }
            if (state.CurrentHunger < stats.MaxHunger * 0.3f) { int slot = FindItemInInventory(start, cap, ItemSubType.Food); if (slot != -1) { state.ActiveItemSlot = slot; state.ItemUseTimer = 0; return; } }
            if (state.CurrentMana < stats.MaxMana * 0.3f) { int slot = FindItemInInventory(start, cap, ItemSubType.Mana); if (slot != -1) { state.ActiveItemSlot = slot; state.ItemUseTimer = 0; return; } }
        }

        private bool TrySleep(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            if (state.CurrentAction == ActionType.Sleep || state.CurrentAction == ActionType.GoToSleep) return true;
            int houseID = FindBestBuilding(state.Position, stats.Faction, BuildingType.House, 0);
            if (houseID != -1) { SetGoal(ref state, ActionType.GoToSleep, houseID, ref rng); return true; }
            return false;
        }

        private bool TryGoToRestaurant(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            if (state.CurrentAction == ActionType.GoToEat || state.CurrentAction == ActionType.EatAtRestaurant) return true;
            if (state.Money >= 5) { int restID = FindBestBuilding(state.Position, stats.Faction, BuildingType.Restaurant, state.Money); if (restID != -1) { SetGoal(ref state, ActionType.GoToEat, restID, ref rng); return true; } }
            return false;
        }

        private bool TryGoToShop(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            int shopID = FindBestBuilding(state.Position, stats.Faction, BuildingType.Shop, 0);
            if (shopID != -1) { SetGoal(ref state, ActionType.GoToShop, shopID, ref rng); return true; }
            return false;
        }

        private bool TryDesperateSurvival(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            bool isDay = WorldTimeOfDay >= 6.0f && WorldTimeOfDay < 20.0f;
            if (isDay) { if (TryFindJob(ref state, ref stats, ref rng)) return true; }
            int resID = FindNearbyResource(state.Position, 100.0f);
            if (resID != -1) { SetGoal(ref state, ActionType.GoToHarvest, resID, ref rng, AllResourcesDB[resID].Position); return true; }
            return false;
        }

        private bool TryFindJob(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            int workID = FindBestBuilding(state.Position, stats.Faction, BuildingType.Workplace, 0);
            if (workID != -1) { SetGoal(ref state, ActionType.GoToWork, workID, ref rng); return true; }
            return false;
        }

        private bool CheckShoppingNeeds(ref EntityState state, ref EntityStats stats, ref Unity.Mathematics.Random rng)
        {
            int start = stats.InventoryStartIndex;
            int cap = stats.InventoryCapacity;
            int occupied = CountOccupiedSlots(start, cap);
            if (occupied >= cap * 0.9f) return TryGoToShop(ref state, ref stats, ref rng);
            if (state.Money > 100 && FindItemInInventory(start, cap, ItemSubType.Potion) == -1) return TryGoToShop(ref state, ref stats, ref rng);
            return false;
        }

        private void SwitchToCombat(ref EntityState state, int enemyID)
        {
            state.CurrentAction = ActionType.Combat;
            state.TargetID = enemyID;
            state.FocusTargetID = enemyID;
        }

        private bool IsStrategicAction(ActionType action)
        {
            return action == ActionType.CommandAttackMove || action == ActionType.CommandOccupy || action == ActionType.CommandDefend;
        }

        private void SaveContext(ref EntityState state)
        {
            state.HasMemory = true;
            state.SavedAction = state.CurrentAction;
            state.SavedTargetID = state.TargetID;
            state.SavedTargetPosition = state.TargetPosition;
            state.SavedProgress = state.ActionProgress;
            state.MemoryTimestamp = CurrentTime;
        }

        private void SetGoal(ref EntityState state, ActionType action, int targetID, ref Unity.Mathematics.Random rng, float3 overridePos = default)
        {
            state.CurrentAction = action;
            state.TargetID = targetID;
            float3 basePos = overridePos;
            if (overridePos.Equals(default(float3))) { if (targetID >= 0 && targetID < AllBuildingsDB.Length) basePos = AllBuildingsDB[targetID].Position; }
            state.TargetPosition = GetJitteredPos(basePos, 2.0f, ref rng);
        }

        private void GoAdventure(ref EntityState state, ref Unity.Mathematics.Random rng)
        {
            if (state.CurrentAction == ActionType.Adventure)
                return;
            state.CurrentAction = ActionType.Adventure;
            float angle = rng.NextFloat(0, math.PI * 2);
            float dist = rng.NextFloat(0, PublicRadius);
            state.TargetPosition = PublicCenter + new float3(math.cos(angle) * dist, 0, math.sin(angle) * dist);
        }

        private int FindBestBuilding(float3 myPos, FactionType myFaction, BuildingType type, int money)
        {
            int bestID = -1;
            float minScore = float.MaxValue;
            for (int i = 0; i < AllBuildingsDB.Length; i++)
            {
                var b = AllBuildingsDB[i];
                if (b.Type != type || b.OwnerFaction != myFaction || money < b.EntryCost) continue;
                if (OccupancyDB[b.ID] >= b.MaxCapacity) continue;
                float distSq = math.distancesq(myPos, b.Position);
                if (distSq < minScore) { minScore = distSq; bestID = b.ID; }
            }
            return bestID;
        }

        private int FindNearbyResource(float3 myPos, float radius)
        {
            int bestID = -1;
            float minDSq = radius * radius;
            for (int i = 0; i < AllResourcesDB.Length; i++)
            {
                var r = AllResourcesDB[i];
                if (r.IsRestBool) continue;
                float dSq = math.distancesq(myPos, r.Position);
                if (dSq < minDSq) { minDSq = dSq; bestID = r.ID; }
            }
            return bestID;
        }

        private int FindItemInInventory(int start, int cap, ItemSubType subType)
        {
            for (int i = 0; i < cap; i++)
            {
                int id = Inventories[start + i].ItemID;
                if (id != 0 && GetItem(id).SubType == subType) return i;
            }
            return -1;
        }

        private int CountOccupiedSlots(int start, int cap)
        {
            int count = 0;
            for (int i = 0; i < cap; i++) if (Inventories[start + i].ItemID != 0) count++;
            return count;
        }

        private float3 GetJitteredPos(float3 center, float radius, ref Unity.Mathematics.Random rng)
        {
            float2 circle = rng.NextFloat2Direction() * rng.NextFloat(0, radius * 0.8f);
            return center + new float3(circle.x, 0, circle.y);
        }

        private bool IsLifeAction(ActionType action)
        {
            return action == ActionType.Work || action == ActionType.EatAtRestaurant || action == ActionType.Sleep ||
                   action == ActionType.Queueing || action == ActionType.GoToWork ||
                   action == ActionType.GoToEat || action == ActionType.GoToSleep ||
                   action == ActionType.GoToHarvest || action == ActionType.Harvest;
        }


        // --- 社交辅助方法 ---

        // 扫描周围是否有 WaitingForSocial 且 Target 是我的单位
        private int ScanForSocialRequest(int myIndex, float3 myPos)
        {
            int myGridID = GridIDs[myIndex];
            var bucket = SpatialBuckets[myGridID];
            int start = bucket.StartIndex;
            int end = start + bucket.Count;

            for (int i = start; i < end; i++)
            {
                int nID = SortedIndices[i];
                if (nID == myIndex) continue;
                var nState = States[nID];

                // 核心判定：对方状态是 Waiting，且目标是我
                if (nState.CurrentAction == ActionType.WaitingForSocial && nState.TargetID == myIndex)
                {
                    float dist = math.distance(myPos, nState.Position);
                    if (dist < 5.0f) // 只有走得够近才理他
                    {
                        return nID;
                    }
                }
            }
            return -1;
        }


        // 补全 GetRelation 辅助方法
        private SocialRelationType GetRelation(long key)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord rec)) return rec.Type;
            return SocialRelationType.None;
        }


        // 简单封装查表 (注意：ParallelMultiHashMap 遍历)
        private int GetAffection(long key)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord rec)) return rec.Affection;
            return 0;
        }

        private int GetGuardianID(int subjectID)
        {
            // [v14.3 UPDATE] 直接从 State 读取缓存的 UID，然后转 Index
            var state = States[subjectID];

            // 优先级：母亲 > 父亲 > 师傅> 好友
            long targetUID = 0;
            if (state.MotherUID != 0) targetUID = state.MotherUID;
            else if (state.FatherUID != 0) targetUID = state.FatherUID;
            else if (state.MasterUID != 0) targetUID = state.MasterUID;
            else if (state.MasterUID != 0) targetUID = state.MasterUID;

            if (targetUID != 0)
            {
                // [v14.3] 需要从 UID 反查 Index
                // 此时我们需要 GlobalUIDMap。
                // *注意*: DecisionJob 的定义中还没有 GlobalUIDMap 字段，需要添加！

                // 这里假设我们在 DecisionJob 定义中添加了 [ReadOnly] public NativeParallelHashMap<long, int> UIDMap;
                if (GlobalUIDMap.TryGetValue(targetUID, out int targetIndex))
                {
                    return targetIndex;
                }
            }
            return -1;
        }

        // 更新 IsBusy 包含新状态
        private bool IsBusy(ActionType action)
        {
            return IsLifeAction(action) ||
                   action == ActionType.GoToShop || action == ActionType.Trade ||
                   action == ActionType.Socializing || action == ActionType.WaitingForSocial ||
                   IsStrategicAction(action); // 战略状态也是忙碌
        }
    }
}
