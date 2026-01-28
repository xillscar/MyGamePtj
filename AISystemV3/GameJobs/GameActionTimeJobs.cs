using System.Collections;
using System.Collections.Generic;
using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace EcoSim
{
    /// <summary>
    /// 道具类CD统一计算Job
    /// 在这里全部道具的CD计时
    /// </summary>
    [BurstCompile]
    public struct ItemActionTimeJob : IJobParallelFor
    {
        public NativeArray<EntityState> States;
        public float Dt;

        public void Execute(int index)
        {
            var state = States[index];

            // 1. GCD
            if (state.ItemGlobalCooldown > 0)
                state.ItemGlobalCooldown = math.max(0, state.ItemGlobalCooldown - Dt);

            // 2. 独立 UID 冷却
            for (int i = state.ItemCoolDownUIDs.Length - 1; i >= 0; i--)
            {
                float timer = state.ItemCoolDownTimers[i];
                timer -= Dt;

                if (timer <= 0)
                {
                    state.ItemCoolDownUIDs.RemoveAt(i);
                    state.ItemCoolDownTimers.RemoveAt(i);
                }
                else
                {
                    state.ItemCoolDownTimers[i] = timer;
                }
            }

            States[index] = state;
        }
    }

    /// <summary>
    /// Buff类统一计算Job
    /// 在这里时间buff的CD计时,buff的属性生效计时(单次,持续)
    /// </summary>
    [BurstCompile]
    public struct BuffActionTimeJob : IJobParallelFor
    {
        public NativeArray<EntityState> States;
        public NativeArray<EntityStats> Stats; // 注意：这里移除了 ReadOnly，因为我们需要修改 Stats (例如 Buff 增加最大血量)
        [ReadOnly] public NativeArray<BuffData> BuffDatabase;
        [ReadOnly] public NativeArray<int> BuffIndexMap;
        public float Dt;

        public void Execute(int index)
        {
            var state = States[index];
            var stats = Stats[index];

            if (state.CurrentAction == ActionType.Dead)
            {
                if (state.ActiveBuffs.Length > 0) state.ActiveBuffs.Clear();
                States[index] = state;
                // Stats 不需要清空，因为那是基础属性
                return;
            }

            for (int i = state.ActiveBuffs.Length - 1; i >= 0; i--)
            {
                var buffRuntime = state.ActiveBuffs[i];
                buffRuntime.Timer -= Dt;

                if (buffRuntime.BuffID >= 0 && buffRuntime.BuffID < BuffIndexMap.Length)
                {
                    var buffData = GetBuff(buffRuntime.BuffID);

                    // 处理持续性效果 (Tick)
                    if (buffData.BType == BuffType.Continuous)
                    {
                        buffRuntime.TickTimer += Dt;
                        float interval = buffData.BuffTime > 0 ? buffData.BuffTime : 1.0f;

                        if (buffRuntime.TickTimer >= interval)
                        {
                            buffRuntime.TickTimer -= interval;
                            // 触发一次效果 (加/减)
                            // 1 = Increase (加), 2 = Decrease (减)
                            int mode = (buffData.BSubType == BuffSubType.Decrease) ? 2 : 1;

                            for (int k = 0; k < buffData.ValueID.Length; k++)
                            {
                                ApplyValueChange(ref state, ref stats, (UnitData)buffData.ValueID[k], mode, buffData.ValueParam[k]);
                            }
                        }
                    }
                    else if(buffData.BType == BuffType.Single)
                    {
                        int mode = (buffData.BSubType == BuffSubType.Decrease) ? 2 : 1;

                        for (int k = 0; k < buffData.ValueID.Length; k++)
                        {
                            ApplyValueChange(ref state, ref stats, (UnitData)buffData.ValueID[k], mode, buffData.ValueParam[k]);
                        }
                    }
                }

                if (buffRuntime.Timer <= 0)
                {
                    // [可选] Buff 结束时的回滚逻辑可以在这里写
                    // 例如：如果 Buff 增加了临时力量，结束时要减回去
                    var buffData = GetBuff(buffRuntime.BuffID);
                    if (buffData.BType == BuffType.Single)
                    {
                        int mode = (buffData.BSubType == BuffSubType.Decrease) ? 2 : 1;

                        for (int k = 0; k < buffData.ValueID.Length; k++)
                        {
                            ApplyValueChange(ref state, ref stats, (UnitData)buffData.ValueID[k], mode, buffData.ValueParam[k]);
                        }
                    }
                    state.ActiveBuffs.RemoveAt(i);
                }
                else
                {
                    state.ActiveBuffs[i] = buffRuntime;
                }
            }

            States[index] = state;
            Stats[index] = stats; // 写回 Stats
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

        /// <summary>
        /// [Burst Helper] 内部属性修改方法
        /// 替代了原有的 CommandModifyCurrentValues，直接操作 ref 数据
        /// </summary>
        private void ApplyValueChange(ref EntityState state, ref EntityStats stats, UnitData vt, int mode, float val)
        {
            // 如果是减法模式，将值取反，然后统一做加法
            float finalVal = (mode == 2) ? -val : val;
            finalVal = finalVal / 100f;
            switch (vt)
            {
                case UnitData.Dm_Health: // 假设 Dm_Health 是直接加血
                    state.CurrentHealth = math.clamp(state.CurrentHealth + finalVal, 0, stats.Pub_MaxHealth);
                    break;
                case UnitData.Dm_Mana:
                    state.CurrentMana = math.clamp(state.CurrentMana + finalVal, 0, stats.Pub_MaxMana);
                    break;
                case UnitData.Dm_Stamina:
                    state.CurrentStamina = math.clamp(state.CurrentStamina + finalVal, 0, stats.Pub_MaxStamina);
                    break;
                case UnitData.Dm_Hunger:
                    state.CurrentHunger = math.clamp(state.CurrentHunger + finalVal, 0, stats.Pub_MaxHunger);
                    break;

                case UnitData.MaxHealth:
                    stats.MaxHealth += finalVal;
                    break;
                case UnitData.MaxMana:
                    stats.MaxMana += finalVal;
                    break;
                case UnitData.MaxStamina:
                    stats.MaxStamina += finalVal;
                    break;
                case UnitData.MaxHunger:
                    stats.MaxHunger += finalVal;
                    break;
                case UnitData.Defense:
                    stats.Defense += finalVal;
                    break;
                case UnitData.BasePower:
                    stats.BasePower += finalVal;
                    break;
                case UnitData.MoveSpeed:
                    stats.MoveSpeed += finalVal;
                    break;

                case UnitData.BaseStr:
                    stats.BaseStr += finalVal;
                    break;
                case UnitData.BaseVit:
                    stats.BaseVit += finalVal;
                    break;
                case UnitData.BaseDex:
                    stats.BaseDex += finalVal;
                    break;
                case UnitData.BaseInt:
                    stats.BaseInt += finalVal;
                    break;

                case UnitData.BaseCriticalHit:
                    stats.BaseCriticalHit += finalVal;
                    break;
                case UnitData.BaseCriticalHitDef:
                    stats.BaseCriticalHitDef += finalVal;
                    break;
                case UnitData.BaseCriticalHitRate:
                    stats.BaseCriticalHitRate += finalVal;
                    break;

                case UnitData.BasePd1:
                    stats.BasePd1 += finalVal;
                    break;
                case UnitData.BasePd2:
                    stats.BasePd2 += finalVal;
                    break;
                case UnitData.BasePd3:
                    stats.BasePd3 += finalVal;
                    break;
                case UnitData.BasePd4:
                    stats.BasePd4 += finalVal;
                    break;
                case UnitData.BasePd5:
                    stats.BasePd5 += finalVal;
                    break;
                case UnitData.BasePd6:
                    stats.BasePd6 += finalVal;
                    break;
                case UnitData.BasePd7:
                    stats.BasePd7 += finalVal;
                    break;
                case UnitData.BasePd8:
                    stats.BasePd8 += finalVal;
                    break;

                case UnitData.Eq_MaxHealth:
                    stats.Eq_MaxHealth += finalVal;
                    break;
                case UnitData.Eq_MaxMana:
                    stats.Eq_MaxMana += finalVal;
                    break;
                case UnitData.Eq_MaxStamina:
                    stats.Eq_MaxStamina += finalVal;
                    break;
                case UnitData.Eq_MaxHunger:
                    stats.Eq_MaxHunger += finalVal;
                    break;
                case UnitData.Eq_Defense:
                    stats.Eq_Defense += finalVal;
                    break;
                case UnitData.Eq_BasePower:
                    stats.Eq_BasePower += finalVal;
                    break;
                case UnitData.Eq_MoveSpeed:
                    stats.Eq_MoveSpeed += finalVal;
                    break;
                case UnitData.Eq_BaseStr:
                    stats.Eq_BaseStr += finalVal;
                    break;
                case UnitData.Eq_BaseVit:
                    stats.Eq_BaseVit += finalVal;
                    break;
                case UnitData.Eq_BaseDex:
                    stats.Eq_BaseDex += finalVal;
                    break;
                case UnitData.Eq_BaseInt:
                    stats.Eq_BaseInt += finalVal;
                    break;
                case UnitData.Eq_BaseCriticalHit:
                    stats.Eq_BaseCriticalHit += finalVal;
                    break;
                case UnitData.Eq_BaseCriticalHitDef:
                    stats.Eq_BaseCriticalHitDef += finalVal;
                    break;
                case UnitData.Eq_BaseCriticalHitRate:
                    stats.Eq_BaseCriticalHitRate += finalVal;
                    break;
                case UnitData.Eq_BasePd1:
                    stats.Eq_BasePd1 += finalVal;
                    break;
                case UnitData.Eq_BasePd2:
                    stats.Eq_BasePd2 += finalVal;
                    break;
                case UnitData.Eq_BasePd3:
                    stats.Eq_BasePd3 += finalVal;
                    break;
                case UnitData.Eq_BasePd4:
                    stats.Eq_BasePd4 += finalVal;
                    break;
                case UnitData.Eq_BasePd5:
                    stats.Eq_BasePd5 += finalVal;
                    break;
                case UnitData.Eq_BasePd6:
                    stats.Eq_BasePd6 += finalVal;
                    break;
                case UnitData.Eq_BasePd7:
                    stats.Eq_BasePd7 += finalVal;
                    break;
                case UnitData.Eq_BasePd8:
                    stats.Eq_BasePd8 += finalVal;
                    break;

                case UnitData.Buff_MaxHealth:
                    stats.Buff_MaxHealth += finalVal;
                    break;
                case UnitData.Buff_MaxMana:
                    stats.Buff_MaxMana += finalVal;
                    break;
                case UnitData.Buff_MaxStamina:
                    stats.Buff_MaxStamina += finalVal;
                    break;
                case UnitData.Buff_MaxHunger:
                    stats.Buff_MaxHunger += finalVal;
                    break;
                case UnitData.Buff_Defense:
                    stats.Buff_Defense += finalVal;
                    break;
                case UnitData.Buff_BasePower:
                    stats.Buff_BasePower += finalVal;
                    break;
                case UnitData.Buff_MoveSpeed:
                    stats.Buff_MoveSpeed += finalVal;
                    break;
                case UnitData.Buff_BaseStr:
                    stats.Buff_BaseStr += finalVal;
                    break;
                case UnitData.Buff_BaseVit:
                    stats.Buff_BaseVit += finalVal;
                    break;
                case UnitData.Buff_BaseDex:
                    stats.Buff_BaseDex += finalVal;
                    break;
                case UnitData.Buff_BaseInt:
                    stats.Buff_BaseInt += finalVal;
                    break;
                case UnitData.Buff_BaseCriticalHit:
                    stats.Buff_BaseCriticalHit += finalVal;
                    break;
                case UnitData.Buff_BaseCriticalHitDef:
                    stats.Buff_BaseCriticalHitDef += finalVal;
                    break;
                case UnitData.Buff_BaseCriticalHitRate:
                    stats.Buff_BaseCriticalHitRate += finalVal;
                    break;
                case UnitData.Buff_BasePd1:
                    stats.Buff_BasePd1 += finalVal;
                    break;
                case UnitData.Buff_BasePd2:
                    stats.Buff_BasePd2 += finalVal;
                    break;
                case UnitData.Buff_BasePd3:
                    stats.Buff_BasePd3 += finalVal;
                    break;
                case UnitData.Buff_BasePd4:
                    stats.Buff_BasePd4 += finalVal;
                    break;
                case UnitData.Buff_BasePd5:
                    stats.Buff_BasePd5 += finalVal;
                    break;
                case UnitData.Buff_BasePd6:
                    stats.Buff_BasePd6 += finalVal;
                    break;
                case UnitData.Buff_BasePd7:
                    stats.Buff_BasePd7 += finalVal;
                    break;
                case UnitData.Buff_BasePd8:
                    stats.Buff_BasePd8 += finalVal;
                    break;

                case UnitData.Item_MaxHealth:
                    stats.Item_MaxHealth += finalVal;
                    break;
                case UnitData.Item_MaxMana:
                    stats.Item_MaxMana += finalVal;
                    break;
                case UnitData.Item_MaxStamina:
                    stats.Item_MaxStamina += finalVal;
                    break;
                case UnitData.Item_MaxHunger:
                    stats.Item_MaxHunger += finalVal;
                    break;
                case UnitData.Item_Defense:
                    stats.Item_Defense += finalVal;
                    break;
                case UnitData.Item_BasePower:
                    stats.Item_BasePower += finalVal;
                    break;
                case UnitData.Item_MoveSpeed:
                    stats.Item_MoveSpeed += finalVal;
                    break;
                case UnitData.Item_BaseStr:
                    stats.Item_BaseStr += finalVal;
                    break;
                case UnitData.Item_BaseVit:
                    stats.Item_BaseVit += finalVal;
                    break;
                case UnitData.Item_BaseDex:
                    stats.Item_BaseDex += finalVal;
                    break;
                case UnitData.Item_BaseInt:
                    stats.Item_BaseInt += finalVal;
                    break;
                case UnitData.Item_BaseCriticalHit:
                    stats.Item_BaseCriticalHit += finalVal;
                    break;
                case UnitData.Item_BaseCriticalHitDef:
                    stats.Item_BaseCriticalHitDef += finalVal;
                    break;
                case UnitData.Item_BaseCriticalHitRate:
                    stats.Item_BaseCriticalHitRate += finalVal;
                    break;
                case UnitData.Item_BasePd1:
                    stats.Item_BasePd1 += finalVal;
                    break;
                case UnitData.Item_BasePd2:
                    stats.Item_BasePd2 += finalVal;
                    break;
                case UnitData.Item_BasePd3:
                    stats.Item_BasePd3 += finalVal;
                    break;
                case UnitData.Item_BasePd4:
                    stats.Item_BasePd4 += finalVal;
                    break;
                case UnitData.Item_BasePd5:
                    stats.Item_BasePd5 += finalVal;
                    break;
                case UnitData.Item_BasePd6:
                    stats.Item_BasePd6 += finalVal;
                    break;
                case UnitData.Item_BasePd7:
                    stats.Item_BasePd7 += finalVal;
                    break;
                case UnitData.Item_BasePd8:
                    stats.Item_BasePd8 += finalVal;
                    break;

                case UnitData.Lv_MaxHealth:
                    stats.Lv_MaxHealth += finalVal;
                    break;
                case UnitData.Lv_MaxMana:
                    stats.Lv_MaxMana += finalVal;
                    break;
                case UnitData.Lv_MaxStamina:
                    stats.Lv_MaxStamina += finalVal;
                    break;
                case UnitData.Lv_MaxHunger:
                    stats.Lv_MaxHunger += finalVal;
                    break;
                case UnitData.Lv_Defense:
                    stats.Lv_Defense += finalVal;
                    break;
                case UnitData.Lv_BasePower:
                    stats.Lv_BasePower += finalVal;
                    break;
                case UnitData.Lv_MoveSpeed:
                    stats.Lv_MoveSpeed += finalVal;
                    break;
                case UnitData.Lv_BaseStr:
                    stats.Lv_BaseStr += finalVal;
                    break;
                case UnitData.Lv_BaseVit:
                    stats.Lv_BaseVit += finalVal;
                    break;
                case UnitData.Lv_BaseDex:
                    stats.Lv_BaseDex += finalVal;
                    break;
                case UnitData.Lv_BaseInt:
                    stats.Lv_BaseInt += finalVal;
                    break;
                case UnitData.Lv_BaseCriticalHit:
                    stats.Lv_BaseCriticalHit += finalVal;
                    break;
                case UnitData.Lv_BaseCriticalHitDef:
                    stats.Lv_BaseCriticalHitDef += finalVal;
                    break;
                case UnitData.Lv_BaseCriticalHitRate:
                    stats.Lv_BaseCriticalHitRate += finalVal;
                    break;
                case UnitData.Lv_BasePd1:
                    stats.Lv_BasePd1 += finalVal;
                    break;
                case UnitData.Lv_BasePd2:
                    stats.Lv_BasePd2 += finalVal;
                    break;
                case UnitData.Lv_BasePd3:
                    stats.Lv_BasePd3 += finalVal;
                    break;
                case UnitData.Lv_BasePd4:
                    stats.Lv_BasePd4 += finalVal;
                    break;
                case UnitData.Lv_BasePd5:
                    stats.Lv_BasePd5 += finalVal;
                    break;
                case UnitData.Lv_BasePd6:
                    stats.Lv_BasePd6 += finalVal;
                    break;
                case UnitData.Lv_BasePd7:
                    stats.Lv_BasePd7 += finalVal;
                    break;
                case UnitData.Lv_BasePd8:
                    stats.Lv_BasePd8 += finalVal;
                    break;
            }
        }

        /// <summary>
        /// 全UnitData的增减公开类
        /// </summary>
        /// <param name="index"></param>
        /// <param name="vt"></param>
        /// <param name="ct"></param>
        /// <param name="vd"></param>
        public void CommandModifyCurrentValues(int index, UnitData vt, int ct, float vd)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;
            var state = EcoSimManager.Instance.AllStates[index];
            var stats = EcoSimManager.Instance.AllStats[index];
            if (ct == 1)
            {
                switch (vt)
                {
                    case UnitData.MaxHealth:
                        stats.MaxHealth += vd;
                        break;
                    case UnitData.MaxMana:
                        stats.MaxMana += vd;
                        break;
                    case UnitData.MaxStamina:
                        stats.MaxStamina += vd;
                        break;
                    case UnitData.MaxHunger:
                        stats.MaxHunger += vd;
                        break;
                    case UnitData.Defense:
                        stats.Defense += vd;
                        break;
                    case UnitData.BasePower:
                        stats.BasePower += vd;
                        break;
                    case UnitData.MoveSpeed:
                        stats.MoveSpeed += vd;
                        break;

                    case UnitData.BaseStr:
                        stats.BaseStr += vd;
                        break;
                    case UnitData.BaseVit:
                        stats.BaseVit += vd;
                        break;
                    case UnitData.BaseDex:
                        stats.BaseDex += vd;
                        break;
                    case UnitData.BaseInt:
                        stats.BaseInt += vd;
                        break;

                    case UnitData.BaseCriticalHit:
                        stats.BaseCriticalHit += vd;
                        break;
                    case UnitData.BaseCriticalHitDef:
                        stats.BaseCriticalHitDef += vd;
                        break;
                    case UnitData.BaseCriticalHitRate:
                        stats.BaseCriticalHitRate += vd;
                        break;

                    case UnitData.BasePd1:
                        stats.BasePd1 += vd;
                        break;
                    case UnitData.BasePd2:
                        stats.BasePd2 += vd;
                        break;
                    case UnitData.BasePd3:
                        stats.BasePd3 += vd;
                        break;
                    case UnitData.BasePd4:
                        stats.BasePd4 += vd;
                        break;
                    case UnitData.BasePd5:
                        stats.BasePd5 += vd;
                        break;
                    case UnitData.BasePd6:
                        stats.BasePd6 += vd;
                        break;
                    case UnitData.BasePd7:
                        stats.BasePd7 += vd;
                        break;
                    case UnitData.BasePd8:
                        stats.BasePd8 += vd;
                        break;

                    case UnitData.Eq_MaxHealth:
                        stats.Eq_MaxHealth += vd;
                        break;
                    case UnitData.Eq_MaxMana:
                        stats.Eq_MaxMana += vd;
                        break;
                    case UnitData.Eq_MaxStamina:
                        stats.Eq_MaxStamina += vd;
                        break;
                    case UnitData.Eq_MaxHunger:
                        stats.Eq_MaxHunger += vd;
                        break;
                    case UnitData.Eq_Defense:
                        stats.Eq_Defense += vd;
                        break;
                    case UnitData.Eq_BasePower:
                        stats.Eq_BasePower += vd;
                        break;
                    case UnitData.Eq_MoveSpeed:
                        stats.Eq_MoveSpeed += vd;
                        break;
                    case UnitData.Eq_BaseStr:
                        stats.Eq_BaseStr += vd;
                        break;
                    case UnitData.Eq_BaseVit:
                        stats.Eq_BaseVit += vd;
                        break;
                    case UnitData.Eq_BaseDex:
                        stats.Eq_BaseDex += vd;
                        break;
                    case UnitData.Eq_BaseInt:
                        stats.Eq_BaseInt += vd;
                        break;
                    case UnitData.Eq_BaseCriticalHit:
                        stats.Eq_BaseCriticalHit += vd;
                        break;
                    case UnitData.Eq_BaseCriticalHitDef:
                        stats.Eq_BaseCriticalHitDef += vd;
                        break;
                    case UnitData.Eq_BaseCriticalHitRate:
                        stats.Eq_BaseCriticalHitRate += vd;
                        break;
                    case UnitData.Eq_BasePd1:
                        stats.Eq_BasePd1 += vd;
                        break;
                    case UnitData.Eq_BasePd2:
                        stats.Eq_BasePd2 += vd;
                        break;
                    case UnitData.Eq_BasePd3:
                        stats.Eq_BasePd3 += vd;
                        break;
                    case UnitData.Eq_BasePd4:
                        stats.Eq_BasePd4 += vd;
                        break;
                    case UnitData.Eq_BasePd5:
                        stats.Eq_BasePd5 += vd;
                        break;
                    case UnitData.Eq_BasePd6:
                        stats.Eq_BasePd6 += vd;
                        break;
                    case UnitData.Eq_BasePd7:
                        stats.Eq_BasePd7 += vd;
                        break;
                    case UnitData.Eq_BasePd8:
                        stats.Eq_BasePd8 += vd;
                        break;

                    case UnitData.Buff_MaxHealth:
                        stats.Buff_MaxHealth += vd;
                        break;
                    case UnitData.Buff_MaxMana:
                        stats.Buff_MaxMana += vd;
                        break;
                    case UnitData.Buff_MaxStamina:
                        stats.Buff_MaxStamina += vd;
                        break;
                    case UnitData.Buff_MaxHunger:
                        stats.Buff_MaxHunger += vd;
                        break;
                    case UnitData.Buff_Defense:
                        stats.Buff_Defense += vd;
                        break;
                    case UnitData.Buff_BasePower:
                        stats.Buff_BasePower += vd;
                        break;
                    case UnitData.Buff_MoveSpeed:
                        stats.Buff_MoveSpeed += vd;
                        break;
                    case UnitData.Buff_BaseStr:
                        stats.Buff_BaseStr += vd;
                        break;
                    case UnitData.Buff_BaseVit:
                        stats.Buff_BaseVit += vd;
                        break;
                    case UnitData.Buff_BaseDex:
                        stats.Buff_BaseDex += vd;
                        break;
                    case UnitData.Buff_BaseInt:
                        stats.Buff_BaseInt += vd;
                        break;
                    case UnitData.Buff_BaseCriticalHit:
                        stats.Buff_BaseCriticalHit += vd;
                        break;
                    case UnitData.Buff_BaseCriticalHitDef:
                        stats.Buff_BaseCriticalHitDef += vd;
                        break;
                    case UnitData.Buff_BaseCriticalHitRate:
                        stats.Buff_BaseCriticalHitRate += vd;
                        break;
                    case UnitData.Buff_BasePd1:
                        stats.Buff_BasePd1 += vd;
                        break;
                    case UnitData.Buff_BasePd2:
                        stats.Buff_BasePd2 += vd;
                        break;
                    case UnitData.Buff_BasePd3:
                        stats.Buff_BasePd3 += vd;
                        break;
                    case UnitData.Buff_BasePd4:
                        stats.Buff_BasePd4 += vd;
                        break;
                    case UnitData.Buff_BasePd5:
                        stats.Buff_BasePd5 += vd;
                        break;
                    case UnitData.Buff_BasePd6:
                        stats.Buff_BasePd6 += vd;
                        break;
                    case UnitData.Buff_BasePd7:
                        stats.Buff_BasePd7 += vd;
                        break;
                    case UnitData.Buff_BasePd8:
                        stats.Buff_BasePd8 += vd;
                        break;

                    case UnitData.Item_MaxHealth:
                        stats.Item_MaxHealth += vd;
                        break;
                    case UnitData.Item_MaxMana:
                        stats.Item_MaxMana += vd;
                        break;
                    case UnitData.Item_MaxStamina:
                        stats.Item_MaxStamina += vd;
                        break;
                    case UnitData.Item_MaxHunger:
                        stats.Item_MaxHunger += vd;
                        break;
                    case UnitData.Item_Defense:
                        stats.Item_Defense += vd;
                        break;
                    case UnitData.Item_BasePower:
                        stats.Item_BasePower += vd;
                        break;
                    case UnitData.Item_MoveSpeed:
                        stats.Item_MoveSpeed += vd;
                        break;
                    case UnitData.Item_BaseStr:
                        stats.Item_BaseStr += vd;
                        break;
                    case UnitData.Item_BaseVit:
                        stats.Item_BaseVit += vd;
                        break;
                    case UnitData.Item_BaseDex:
                        stats.Item_BaseDex += vd;
                        break;
                    case UnitData.Item_BaseInt:
                        stats.Item_BaseInt += vd;
                        break;
                    case UnitData.Item_BaseCriticalHit:
                        stats.Item_BaseCriticalHit += vd;
                        break;
                    case UnitData.Item_BaseCriticalHitDef:
                        stats.Item_BaseCriticalHitDef += vd;
                        break;
                    case UnitData.Item_BaseCriticalHitRate:
                        stats.Item_BaseCriticalHitRate += vd;
                        break;
                    case UnitData.Item_BasePd1:
                        stats.Item_BasePd1 += vd;
                        break;
                    case UnitData.Item_BasePd2:
                        stats.Item_BasePd2 += vd;
                        break;
                    case UnitData.Item_BasePd3:
                        stats.Item_BasePd3 += vd;
                        break;
                    case UnitData.Item_BasePd4:
                        stats.Item_BasePd4 += vd;
                        break;
                    case UnitData.Item_BasePd5:
                        stats.Item_BasePd5 += vd;
                        break;
                    case UnitData.Item_BasePd6:
                        stats.Item_BasePd6 += vd;
                        break;
                    case UnitData.Item_BasePd7:
                        stats.Item_BasePd7 += vd;
                        break;
                    case UnitData.Item_BasePd8:
                        stats.Item_BasePd8 += vd;
                        break;

                    case UnitData.Lv_MaxHealth:
                        stats.Lv_MaxHealth += vd;
                        break;
                    case UnitData.Lv_MaxMana:
                        stats.Lv_MaxMana += vd;
                        break;
                    case UnitData.Lv_MaxStamina:
                        stats.Lv_MaxStamina += vd;
                        break;
                    case UnitData.Lv_MaxHunger:
                        stats.Lv_MaxHunger += vd;
                        break;
                    case UnitData.Lv_Defense:
                        stats.Lv_Defense += vd;
                        break;
                    case UnitData.Lv_BasePower:
                        stats.Lv_BasePower += vd;
                        break;
                    case UnitData.Lv_MoveSpeed:
                        stats.Lv_MoveSpeed += vd;
                        break;
                    case UnitData.Lv_BaseStr:
                        stats.Lv_BaseStr += vd;
                        break;
                    case UnitData.Lv_BaseVit:
                        stats.Lv_BaseVit += vd;
                        break;
                    case UnitData.Lv_BaseDex:
                        stats.Lv_BaseDex += vd;
                        break;
                    case UnitData.Lv_BaseInt:
                        stats.Lv_BaseInt += vd;
                        break;
                    case UnitData.Lv_BaseCriticalHit:
                        stats.Lv_BaseCriticalHit += vd;
                        break;
                    case UnitData.Lv_BaseCriticalHitDef:
                        stats.Lv_BaseCriticalHitDef += vd;
                        break;
                    case UnitData.Lv_BaseCriticalHitRate:
                        stats.Lv_BaseCriticalHitRate += vd;
                        break;
                    case UnitData.Lv_BasePd1:
                        stats.Lv_BasePd1 += vd;
                        break;
                    case UnitData.Lv_BasePd2:
                        stats.Lv_BasePd2 += vd;
                        break;
                    case UnitData.Lv_BasePd3:
                        stats.Lv_BasePd3 += vd;
                        break;
                    case UnitData.Lv_BasePd4:
                        stats.Lv_BasePd4 += vd;
                        break;
                    case UnitData.Lv_BasePd5:
                        stats.Lv_BasePd5 += vd;
                        break;
                    case UnitData.Lv_BasePd6:
                        stats.Lv_BasePd6 += vd;
                        break;
                    case UnitData.Lv_BasePd7:
                        stats.Lv_BasePd7 += vd;
                        break;
                    case UnitData.Lv_BasePd8:
                        stats.Lv_BasePd8 += vd;
                        break;
                }
            }
            else if (ct == 2)
            {
                switch (vt)
                {
                    case UnitData.MaxHealth:
                        stats.MaxHealth -= vd;
                        break;
                    case UnitData.MaxMana:
                        stats.MaxMana -= vd;
                        break;
                    case UnitData.MaxStamina:
                        stats.MaxStamina -= vd;
                        break;
                    case UnitData.MaxHunger:
                        stats.MaxHunger -= vd;
                        break;
                    case UnitData.Defense:
                        stats.Defense -= vd;
                        break;
                    case UnitData.BasePower:
                        stats.BasePower -= vd;
                        break;
                    case UnitData.MoveSpeed:
                        stats.MoveSpeed -= vd;
                        break;

                    case UnitData.BaseStr:
                        stats.BaseStr -= vd;
                        break;
                    case UnitData.BaseVit:
                        stats.BaseVit -= vd;
                        break;
                    case UnitData.BaseDex:
                        stats.BaseDex -= vd;
                        break;
                    case UnitData.BaseInt:
                        stats.BaseInt -= vd;
                        break;

                    case UnitData.BaseCriticalHit:
                        stats.BaseCriticalHit -= vd;
                        break;
                    case UnitData.BaseCriticalHitDef:
                        stats.BaseCriticalHitDef -= vd;
                        break;
                    case UnitData.BaseCriticalHitRate:
                        stats.BaseCriticalHitRate -= vd;
                        break;

                    case UnitData.BasePd1:
                        stats.BasePd1 -= vd;
                        break;
                    case UnitData.BasePd2:
                        stats.BasePd2 -= vd;
                        break;
                    case UnitData.BasePd3:
                        stats.BasePd3 -= vd;
                        break;
                    case UnitData.BasePd4:
                        stats.BasePd4 -= vd;
                        break;
                    case UnitData.BasePd5:
                        stats.BasePd5 -= vd;
                        break;
                    case UnitData.BasePd6:
                        stats.BasePd6 -= vd;
                        break;
                    case UnitData.BasePd7:
                        stats.BasePd7 -= vd;
                        break;
                    case UnitData.BasePd8:
                        stats.BasePd8 -= vd;
                        break;

                    case UnitData.Eq_MaxHealth:
                        stats.Eq_MaxHealth -= vd;
                        break;
                    case UnitData.Eq_MaxMana:
                        stats.Eq_MaxMana -= vd;
                        break;
                    case UnitData.Eq_MaxStamina:
                        stats.Eq_MaxStamina -= vd;
                        break;
                    case UnitData.Eq_MaxHunger:
                        stats.Eq_MaxHunger -= vd;
                        break;
                    case UnitData.Eq_Defense:
                        stats.Eq_Defense -= vd;
                        break;
                    case UnitData.Eq_BasePower:
                        stats.Eq_BasePower -= vd;
                        break;
                    case UnitData.Eq_MoveSpeed:
                        stats.Eq_MoveSpeed -= vd;
                        break;
                    case UnitData.Eq_BaseStr:
                        stats.Eq_BaseStr -= vd;
                        break;
                    case UnitData.Eq_BaseVit:
                        stats.Eq_BaseVit -= vd;
                        break;
                    case UnitData.Eq_BaseDex:
                        stats.Eq_BaseDex -= vd;
                        break;
                    case UnitData.Eq_BaseInt:
                        stats.Eq_BaseInt -= vd;
                        break;
                    case UnitData.Eq_BaseCriticalHit:
                        stats.Eq_BaseCriticalHit -= vd;
                        break;
                    case UnitData.Eq_BaseCriticalHitDef:
                        stats.Eq_BaseCriticalHitDef -= vd;
                        break;
                    case UnitData.Eq_BaseCriticalHitRate:
                        stats.Eq_BaseCriticalHitRate -= vd;
                        break;
                    case UnitData.Eq_BasePd1:
                        stats.Eq_BasePd1 -= vd;
                        break;
                    case UnitData.Eq_BasePd2:
                        stats.Eq_BasePd2 -= vd;
                        break;
                    case UnitData.Eq_BasePd3:
                        stats.Eq_BasePd3 -= vd;
                        break;
                    case UnitData.Eq_BasePd4:
                        stats.Eq_BasePd4 -= vd;
                        break;
                    case UnitData.Eq_BasePd5:
                        stats.Eq_BasePd5 -= vd;
                        break;
                    case UnitData.Eq_BasePd6:
                        stats.Eq_BasePd6 -= vd;
                        break;
                    case UnitData.Eq_BasePd7:
                        stats.Eq_BasePd7 -= vd;
                        break;
                    case UnitData.Eq_BasePd8:
                        stats.Eq_BasePd8 -= vd;
                        break;

                    case UnitData.Buff_MaxHealth:
                        stats.Buff_MaxHealth -= vd;
                        break;
                    case UnitData.Buff_MaxMana:
                        stats.Buff_MaxMana -= vd;
                        break;
                    case UnitData.Buff_MaxStamina:
                        stats.Buff_MaxStamina -= vd;
                        break;
                    case UnitData.Buff_MaxHunger:
                        stats.Buff_MaxHunger -= vd;
                        break;
                    case UnitData.Buff_Defense:
                        stats.Buff_Defense -= vd;
                        break;
                    case UnitData.Buff_BasePower:
                        stats.Buff_BasePower -= vd;
                        break;
                    case UnitData.Buff_MoveSpeed:
                        stats.Buff_MoveSpeed -= vd;
                        break;
                    case UnitData.Buff_BaseStr:
                        stats.Buff_BaseStr -= vd;
                        break;
                    case UnitData.Buff_BaseVit:
                        stats.Buff_BaseVit -= vd;
                        break;
                    case UnitData.Buff_BaseDex:
                        stats.Buff_BaseDex -= vd;
                        break;
                    case UnitData.Buff_BaseInt:
                        stats.Buff_BaseInt -= vd;
                        break;
                    case UnitData.Buff_BaseCriticalHit:
                        stats.Buff_BaseCriticalHit -= vd;
                        break;
                    case UnitData.Buff_BaseCriticalHitDef:
                        stats.Buff_BaseCriticalHitDef -= vd;
                        break;
                    case UnitData.Buff_BaseCriticalHitRate:
                        stats.Buff_BaseCriticalHitRate -= vd;
                        break;
                    case UnitData.Buff_BasePd1:
                        stats.Buff_BasePd1 -= vd;
                        break;
                    case UnitData.Buff_BasePd2:
                        stats.Buff_BasePd2 -= vd;
                        break;
                    case UnitData.Buff_BasePd3:
                        stats.Buff_BasePd3 -= vd;
                        break;
                    case UnitData.Buff_BasePd4:
                        stats.Buff_BasePd4 -= vd;
                        break;
                    case UnitData.Buff_BasePd5:
                        stats.Buff_BasePd5 -= vd;
                        break;
                    case UnitData.Buff_BasePd6:
                        stats.Buff_BasePd6 -= vd;
                        break;
                    case UnitData.Buff_BasePd7:
                        stats.Buff_BasePd7 -= vd;
                        break;
                    case UnitData.Buff_BasePd8:
                        stats.Buff_BasePd8 -= vd;
                        break;

                    case UnitData.Item_MaxHealth:
                        stats.Item_MaxHealth -= vd;
                        break;
                    case UnitData.Item_MaxMana:
                        stats.Item_MaxMana -= vd;
                        break;
                    case UnitData.Item_MaxStamina:
                        stats.Item_MaxStamina -= vd;
                        break;
                    case UnitData.Item_MaxHunger:
                        stats.Item_MaxHunger -= vd;
                        break;
                    case UnitData.Item_Defense:
                        stats.Item_Defense -= vd;
                        break;
                    case UnitData.Item_BasePower:
                        stats.Item_BasePower -= vd;
                        break;
                    case UnitData.Item_MoveSpeed:
                        stats.Item_MoveSpeed -= vd;
                        break;
                    case UnitData.Item_BaseStr:
                        stats.Item_BaseStr -= vd;
                        break;
                    case UnitData.Item_BaseVit:
                        stats.Item_BaseVit -= vd;
                        break;
                    case UnitData.Item_BaseDex:
                        stats.Item_BaseDex -= vd;
                        break;
                    case UnitData.Item_BaseInt:
                        stats.Item_BaseInt -= vd;
                        break;
                    case UnitData.Item_BaseCriticalHit:
                        stats.Item_BaseCriticalHit -= vd;
                        break;
                    case UnitData.Item_BaseCriticalHitDef:
                        stats.Item_BaseCriticalHitDef -= vd;
                        break;
                    case UnitData.Item_BaseCriticalHitRate:
                        stats.Item_BaseCriticalHitRate -= vd;
                        break;
                    case UnitData.Item_BasePd1:
                        stats.Item_BasePd1 -= vd;
                        break;
                    case UnitData.Item_BasePd2:
                        stats.Item_BasePd2 -= vd;
                        break;
                    case UnitData.Item_BasePd3:
                        stats.Item_BasePd3 -= vd;
                        break;
                    case UnitData.Item_BasePd4:
                        stats.Item_BasePd4 -= vd;
                        break;
                    case UnitData.Item_BasePd5:
                        stats.Item_BasePd5 -= vd;
                        break;
                    case UnitData.Item_BasePd6:
                        stats.Item_BasePd6 -= vd;
                        break;
                    case UnitData.Item_BasePd7:
                        stats.Item_BasePd7 -= vd;
                        break;
                    case UnitData.Item_BasePd8:
                        stats.Item_BasePd8 -= vd;
                        break;

                    case UnitData.Lv_MaxHealth:
                        stats.Lv_MaxHealth -= vd;
                        break;
                    case UnitData.Lv_MaxMana:
                        stats.Lv_MaxMana -= vd;
                        break;
                    case UnitData.Lv_MaxStamina:
                        stats.Lv_MaxStamina -= vd;
                        break;
                    case UnitData.Lv_MaxHunger:
                        stats.Lv_MaxHunger -= vd;
                        break;
                    case UnitData.Lv_Defense:
                        stats.Lv_Defense -= vd;
                        break;
                    case UnitData.Lv_BasePower:
                        stats.Lv_BasePower -= vd;
                        break;
                    case UnitData.Lv_MoveSpeed:
                        stats.Lv_MoveSpeed -= vd;
                        break;
                    case UnitData.Lv_BaseStr:
                        stats.Lv_BaseStr -= vd;
                        break;
                    case UnitData.Lv_BaseVit:
                        stats.Lv_BaseVit -= vd;
                        break;
                    case UnitData.Lv_BaseDex:
                        stats.Lv_BaseDex -= vd;
                        break;
                    case UnitData.Lv_BaseInt:
                        stats.Lv_BaseInt -= vd;
                        break;
                    case UnitData.Lv_BaseCriticalHit:
                        stats.Lv_BaseCriticalHit -= vd;
                        break;
                    case UnitData.Lv_BaseCriticalHitDef:
                        stats.Lv_BaseCriticalHitDef -= vd;
                        break;
                    case UnitData.Lv_BaseCriticalHitRate:
                        stats.Lv_BaseCriticalHitRate -= vd;
                        break;
                    case UnitData.Lv_BasePd1:
                        stats.Lv_BasePd1 -= vd;
                        break;
                    case UnitData.Lv_BasePd2:
                        stats.Lv_BasePd2 -= vd;
                        break;
                    case UnitData.Lv_BasePd3:
                        stats.Lv_BasePd3 -= vd;
                        break;
                    case UnitData.Lv_BasePd4:
                        stats.Lv_BasePd4 -= vd;
                        break;
                    case UnitData.Lv_BasePd5:
                        stats.Lv_BasePd5 -= vd;
                        break;
                    case UnitData.Lv_BasePd6:
                        stats.Lv_BasePd6 -= vd;
                        break;
                    case UnitData.Lv_BasePd7:
                        stats.Lv_BasePd7 -= vd;
                        break;
                    case UnitData.Lv_BasePd8:
                        stats.Lv_BasePd8 -= vd;
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Skill类CD统一计算Job
    /// 在这里统计计算全部技能的cd计时
    /// </summary>
    [BurstCompile]
    public struct SKillActionTimeJob : IJobParallelFor
    {
        public NativeArray<EntityState> States;
        public float Dt;

        public void Execute(int index)
        {
            var state = States[index];

            // 倒序遍历基于 UID 的技能冷却列表
            for (int i = state.SkillCoolDownUIDs.Length - 1; i >= 0; i--)
            {
                float timer = state.SkillCoolDownTimers[i];
                timer -= Dt;

                if (timer <= 0)
                {
                    // 冷却结束，移除该 UID 的记录
                    state.SkillCoolDownUIDs.RemoveAt(i);
                    state.SkillCoolDownTimers.RemoveAt(i);
                }
                else
                {
                    state.SkillCoolDownTimers[i] = timer;
                }
            }

            States[index] = state;
        }
    }

    /// <summary>
    /// 游戏公共事件时间统一计算Job
    /// 在这里计算游戏其他事件的cd计时
    /// </summary>
    [BurstCompile]
    public struct GameActionTimeJob : IJobParallelFor
    {
        public void Execute(int index)
        {

        }
    }
}
