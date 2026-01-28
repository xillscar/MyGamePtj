using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace EcoSim
{
    // -----------------------------------------------------------------------
    // 4. 最终伤害结算
    // -----------------------------------------------------------------------
    [BurstCompile]
    public struct DamageResolutionJob : IJob
    {
        [ReadOnly] public NativeArray<SkillData> SkillDB;     // 需要传入技能库
        [ReadOnly] public NativeArray<int> SkillIndexMap;
        [ReadOnly] public NativeArray<BuffData> BuffDatabase; // [v8.1 NEW] 需要传入 Buff 库
        [ReadOnly] public NativeArray<int> BuffIndexMap;
        // [v8.2 NEW] 引入雪花状态，用于生成 Buff UID
        [NativeDisableContainerSafetyRestriction] public NativeArray<long> SnowflakeState;
        public long CurrentEpochMillis;
        public NativeQueue<AttackEvent> AttackQueue;
        public NativeArray<EntityState> State;
        public NativeArray<EntityCombatMemory> Memories;
        [ReadOnly] public NativeArray<EntityStats> Stats;

        // [v16.0 NEW] 引入记忆 Buffer 和 时间
        public NativeArray<MemoryFragment> MemoryBuffer;
        public float AbsoluteWorldTime;

        public float CurrentTime;
        public uint TimeSeed;
        public void Execute()
        {
            // 创建生成器实例
            var uidGen = new SnowflakeGenerator(SnowflakeState);
            while (AttackQueue.TryDequeue(out AttackEvent attack))
            {
                if (attack.TargetID < 0 || attack.TargetID >= State.Length) continue;
                var TgState = State[attack.TargetID];
                var MyState = State[attack.AttackerID];

                var TgStats = Stats[attack.TargetID];
                var MyStats = Stats[attack.AttackerID];

                if (TgStats.Faction == MyStats.Faction) continue;

                if (TgState.CurrentAction == ActionType.Dead) continue;

                var vStats = Stats[attack.TargetID];
                var vMem = Memories[attack.TargetID];
                var rng = new Unity.Mathematics.Random(TimeSeed);
                float dmg = 0f;
                NativeArray<float> vs = new NativeArray<float>(attack.DmgParam.Length, Allocator.Temp);

                // [v8.2 UPDATE] 技能 Buff 激活逻辑
                if (attack.SourceSkillID > 0 && attack.SourceSkillID < SkillIndexMap.Length)
                {
                    var skillData = GetSkill(attack.SourceSkillID);
                    // 遍历技能配置的所有 BuffID
                    for (int k = 0; k < skillData.BuffID.Length; k++)
                    {
                        int bID = skillData.BuffID[k];
                        if (bID > 0)
                        {
                            ApplyBuffWithStacking(ref TgState, bID, attack.AttackerID, ref uidGen);
                        }
                    }
                }


                for (int i = 0; i < attack.DmgParam.Length; i++)
                {
                    switch((UnitData)attack.DmgID[i])
                    {
                        case UnitData.Dm_Health:
                            float endpb = MyStats.Pub_BasePower * ((float)attack.DmgParam[i] / 100f);
                            vs[i] = Mathf.Clamp(endpb - endpb * GetTgDefRate(TgStats),1,float.MaxValue);// attack.Damage*(((float)attack.DmgParam[i] * GetTgDefRate(TgStats)) / 100f);
                            break;
                        case UnitData.Dm_BasePd1:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd1 - TgStats.Pub_BasePd1), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd2:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd2 - TgStats.Pub_BasePd2), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd3:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd3 - TgStats.Pub_BasePd3), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd4:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd4 - TgStats.Pub_BasePd4), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd5:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd5 - TgStats.Pub_BasePd5), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd6:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd6 - TgStats.Pub_BasePd6), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd7:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd7 - TgStats.Pub_BasePd7), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                        case UnitData.Dm_BasePd8:
                            vs[i] = Mathf.Clamp((MyStats.Pub_BasePd8 - TgStats.Pub_BasePd8), 0, float.MaxValue) * (attack.DmgParam[i] / 100f);
                            break;
                    }
                    dmg += vs[i];
                }
                if (CheckCrit_Resist(ref rng, MyStats.Pub_BaseCriticalHit, TgStats.Pub_BaseCriticalHitDef))
                    dmg = dmg + (dmg * MyStats.Pub_BaseCriticalHitRate);
                if (dmg > 0)
                {
                    TgState.CurrentHealth -= dmg;
                    TgState.LastCombatTime = CurrentTime;
                    vMem.RegisterHit(attack.AttackerID, dmg, CurrentTime);

                    // [v16.0 NEW] 生成被攻击记忆
                    // 只有伤害比较显著(>10)才值得记忆，避免被 DoT 刷屏
                    if (dmg > 10.0f)
                    {
                        // 1. 获取攻击者信息
                        long attackerUID = 0;
                        if (attack.AttackerID >= 0 && attack.AttackerID < State.Length)
                        {
                            attackerUID = State[attack.AttackerID].EntityUID;
                        }

                        // 2. 评估重要度: 伤害越高，越难忘
                        // 假设 100点伤害 = 100分
                        float importance = math.clamp(dmg, 10f, 100f);

                        // 3. 构建记忆
                        var mem = MemoryUtils.Create(
                            uidGen.NextID(CurrentEpochMillis), // 新记忆ID
                            AbsoluteWorldTime,                 // 绝对时间
                            MemoryType.Combat,                 // 类型
                            importance,                        // 重要度
                            attackerUID,                       // 凶手UID
                            attack.SourceSkillID,              // 用什么打的我?
                            -dmg,                              // 负值代表受击
                            TgState.Position                   // 发生地点
                        );
                        mem.MetaTag = 1; // 1 = 受击, 2 = 攻击别人

                        // 4. 写入记忆库
                        MemoryUtils.AddMemory(ref MemoryBuffer, attack.TargetID, mem, AbsoluteWorldTime);
                    }
                }
                else
                {
                    TgState.CurrentHealth -= dmg;
                    if (TgState.CurrentHealth > vStats.MaxHealth) TgState.CurrentHealth = vStats.MaxHealth;
                }
                vs.Dispose();


                if (TgState.CurrentHealth <= 0)
                {
                    TgState.CurrentHealth = 0;
                    TgState.CurrentAction = ActionType.Dead;
                    TgState.TargetID = -1;
                    TgState.ActiveItemSlot = -1;
                    vMem.Clear();

                    if (attack.AttackerID >= 0 && attack.AttackerID < State.Length)
                    {
                        var atkState = State[attack.AttackerID];
                        atkState.Money += TgState.Money;
                        State[attack.AttackerID] = atkState;
                    }
                    TgState.Money = 0;
                }

                // [v19.0] 应用物理反馈
                if (math.lengthsq(attack.ImpactVec) > 0.1f)
                {
                    TgState.ExternalForce += attack.ImpactVec;
                }

                // [v21.0 SETUP] 物理效果映射
                if (!TgState.IsSuperArmor)
                {
                    // 1. 力的大小和方向计算
                    if (math.lengthsq(attack.ImpactVec) > 0.1f)
                    {
                        TgState.ExternalForce += attack.ImpactVec;
                    }

                    // 2. 状态映射
                    switch (attack.Status)
                    {
                        case PhysicsState.Sliding: // [击退]
                            // 设定状态，让 SteeringJob 处理滑行
                            TgState.PhysState = PhysicsState.Sliding;
                            TgState.PhysStateTimer = attack.StatusTime > 0 ? attack.StatusTime : 0.5f;
                            TgState.CurrentAction = ActionType.Idle; // 打断

                            // 修正：击退必须贴地，如果 ImpactVec 有向上的力，强制压平
                            // (除非你希望击退也能把人打飞一点点，那就不压平)
                            // TgState.ExternalForce.y = 0; 
                            break;

                        case PhysicsState.Launched: // [击飞/爆炸]
                            TgState.PhysState = PhysicsState.Launched;
                            // 击飞没有固定时间，落地即止。Timer可用于“最短滞空保护时间”
                            TgState.PhysStateTimer = 0.2f;
                            TgState.CurrentAction = ActionType.Idle;

                            // 修正：如果力太小或没有向上分量，补一个，否则飞不起来
                            if (TgState.ExternalForce.y < 2.0f) TgState.ExternalForce.y += 5.0f;
                            break;

                        case PhysicsState.Floating: // [浮空]
                            TgState.PhysState = PhysicsState.Floating;
                            // 这里的 StatusTime 就是“滞空多久后开始下落”
                            TgState.PhysStateTimer = attack.StatusTime > 0 ? attack.StatusTime : 1.5f;
                            TgState.CurrentAction = ActionType.Idle;

                            // 浮空通常伴随一个初始的上挑力，然后停住
                            // 如果 ImpactVec 很小，这里可以手动给一个向上的初速度让它离地
                            if (TgState.ExternalForce.y < 5.0f) TgState.ExternalForce.y = 8.0f;
                            break;

                        case PhysicsState.Knockdown: // [击倒]
                            TgState.PhysState = PhysicsState.Knockdown;
                            TgState.PhysStateTimer = attack.StatusTime > 0 ? attack.StatusTime : 2.0f;
                            TgState.CurrentAction = ActionType.Idle;
                            // 击倒不应该有位移，清空之前的力 (除非你想做“击飞落地后变成击倒”)
                            // 但这里是直接击倒，所以清空
                            TgState.ExternalForce = float3.zero;
                            break;
                    }
                }

                State[attack.TargetID] = TgState;
                Memories[attack.TargetID] = vMem;
            }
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


        private float GetTgDefRate(EntityStats tg)
        {
            int lv = tg.UnitLevel;
            float def = tg.Pub_Defense;
            float maxDef = 1000f + (1000f * lv) + (((float)(lv * lv * lv) / 3f) * 531f);
            return def / maxDef;

        }

        private bool CheckCrit_Resist(ref Unity.Mathematics.Random rng, float attackerCrit, float defenderCritResist)
        {
            // 实际暴击率 = 攻击暴击 - 防御抗暴
            float finalRate = attackerCrit - defenderCritResist;

            // 也可以设定一个最低暴击率 (比如 5%)
            finalRate = math.max(0f, finalRate);

            return rng.NextFloat() < finalRate;
        }

        /// <summary>
        /// [v8.2 CORE] 处理 Buff 的添加、堆叠与 ID 生成
        /// </summary>
        private void ApplyBuffWithStacking(ref EntityState state, int buffID, int sourceID, ref SnowflakeGenerator uidGen)
        {
            if (buffID < 0 || buffID >= BuffIndexMap.Length) return;
            var config = GetBuff(buffID);
            float duration = config.CooldownTime > 0 ? config.CooldownTime : 10.0f;
            int maxStack = config.MaxStack > 0 ? config.MaxStack : 1;

            // 1. 尝试查找已存在的同类 Buff
            int existingIndex = -1;
            for (int i = 0; i < state.ActiveBuffs.Length; i++)
            {
                // 判定标准：BuffID 相同
                // (如果需求是“不同施法者不能堆叠”，则需加上 && state.ActiveBuffs[i].SourceID == sourceID)
                // 这里假设同一种 Buff 无论谁放的都能堆叠 (如燃烧)
                if (state.ActiveBuffs[i].BuffID == buffID)
                {
                    existingIndex = i;
                    break;
                }
            }

            // 2. 堆叠逻辑
            if (existingIndex != -1 && config.IsStackable)
            {
                // A. 存在且可堆叠 -> 增加层数，刷新时间，不生成新 UID
                var existing = state.ActiveBuffs[existingIndex];

                // 刷新时间
                existing.Timer = duration;
                // 增加层数 (不超过上限)
                existing.StackCount = math.min(existing.StackCount + 1, maxStack);
                // 更新来源 (可选：更新为最新的施法者)
                existing.SourceID = sourceID;

                state.ActiveBuffs[existingIndex] = existing;
            }
            else
            {
                // B. 不存在 或 不可堆叠 -> 创建新实例
                // 注意：如果不可堆叠且已存在，通常逻辑是 "刷新" 或 "共存多个"。
                // 这里我们采用 RPG 常见逻辑：不可堆叠则刷新时间 (类似上面逻辑)，
                // 只有当完全没有时才 New。
                // 如果您希望不可堆叠的 Buff 可以共存多个实例 (比如多个回春术)，则去掉 else if 的判断直接 Add。

                if (existingIndex != -1 && !config.IsStackable)
                {
                    // 不可堆叠但已存在 -> 刷新时间 (保持原 UID)
                    var existing = state.ActiveBuffs[existingIndex];
                    existing.Timer = duration;
                    existing.SourceID = sourceID;
                    state.ActiveBuffs[existingIndex] = existing;
                }
                else if (state.ActiveBuffs.Length < state.ActiveBuffs.Capacity)
                {
                    // 完全新建 -> 生成唯一 UID
                    long newUID = uidGen.NextID(CurrentEpochMillis);

                    state.ActiveBuffs.Add(new BuffRuntimeData
                    {
                        BuffID = buffID,
                        UID = newUID, // [v8.2] 全新身份证
                        Timer = duration,
                        TickTimer = 0,
                        SourceID = sourceID,
                        StackCount = 1 // 初始 1 层
                    });
                }
            }
        }
    }

}
