using TheGame.Manager;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace EcoSim
{
    /// <summary>
    /// [v9.1 COMPLETE] 装备变更处理 Job
    /// 功能: 处理穿脱指令，并同步更新属性、Buff和技能
    /// </summary>
    [BurstCompile]
    public struct EquipmentChangeJob : IJob
    {
        // 指令队列
        public NativeQueue<EquipmentChangeCommand> CommandQueue;

        // 读写数据
        public NativeArray<EntityState> States;
        public NativeArray<EntityStats> Stats;

        // 只读数据
        [ReadOnly] public NativeParallelHashMap<long, EquipmentInstanceData> EquipmentMap;
        [ReadOnly] public NativeArray<ItemData> ItemDB;
        [ReadOnly] public NativeArray<int> ItemIndexMap;
        [ReadOnly] public NativeArray<BuffData> BuffDB;
        [ReadOnly] public NativeArray<int> BuffIndexMap;

        public void Execute()
        {
            while (CommandQueue.TryDequeue(out EquipmentChangeCommand cmd))
            {
                if (cmd.EntityIndex < 0 || cmd.EntityIndex >= States.Length) continue;

                var state = States[cmd.EntityIndex];
                var stats = Stats[cmd.EntityIndex];

                ProcessSingleCommand(cmd, ref state, ref stats);

                // 写回
                States[cmd.EntityIndex] = state;
                Stats[cmd.EntityIndex] = stats;
            }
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
                    data = ItemDB[realIndex];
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
                    data = BuffDB[realIndex];
                }
            }
            return data;
        }

        private void ProcessSingleCommand(EquipmentChangeCommand cmd, ref EntityState state, ref EntityStats stats)
        {
            // 0. 确保 EquippedUIDs 已初始化 (14个槽位)
            if (state.EquippedUIDs.Length < 14)
            {
                // 填充默认值
                int needed = 14 - state.EquippedUIDs.Length;
                for (int i = 0; i < needed; i++) state.EquippedUIDs.Add(0);
            }

            int slotIdx = (int)cmd.Slot;
            if (slotIdx <= 0 || slotIdx >= 14) return; // 0 是 None

            long currentEquippedUID = state.EquippedUIDs[slotIdx];

            // 1. 始终先尝试脱下旧装备 (无论是脱下指令，还是穿新装备顶替)
            if (currentEquippedUID != 0)
            {
                // 尝试从全局表获取数据
                if (EquipmentMap.TryGetValue(currentEquippedUID, out EquipmentInstanceData oldEquip))
                {
                    // A. 移除属性 (乘以 -1)
                    ApplyStats(ref stats, ref oldEquip, -1);

                    // B. 移除关联 Buff
                    RemoveEquipmentBuffs(ref state, currentEquippedUID);

                    // C. 移除关联技能
                    RemoveEquipmentSkills(ref stats, currentEquippedUID);
                }

                // 清空槽位
                state.EquippedUIDs[slotIdx] = 0;
            }

            // 2. 如果是穿装备指令，且 UID 有效
            if (!cmd.IsUnequip && cmd.ItemUID != 0)
            {
                if (EquipmentMap.TryGetValue(cmd.ItemUID, out EquipmentInstanceData newEquip))
                {
                    // A. 添加属性 (乘以 1)
                    ApplyStats(ref stats, ref newEquip, 1);

                    // B. 激活关联 Buff
                    AddEquipmentBuffs(ref state, ref newEquip);

                    // C. 获得关联技能
                    AddEquipmentSkills(ref stats, ref newEquip);

                    // 记录槽位
                    state.EquippedUIDs[slotIdx] = cmd.ItemUID;
                }
            }
        }


        // --- 辅助逻辑 ---

        private void ApplyStats(ref EntityStats stats, ref EquipmentInstanceData equip, int sign)
        {
            for (int i = 0; i < equip.FinalValueIDs.Length; i++)
            {
                UnitData uData = (UnitData)equip.FinalValueIDs[i];
                int finalVal = equip.FinalValueParams[i] * sign; // sign=1加, -1减

                // 使用与 Buff 相同的属性修改 Switch (需复用代码，这里简化写出关键部分)
                switch (uData)
                {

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
                }
            }
        }

        private void AddEquipmentBuffs(ref EntityState state, ref EquipmentInstanceData equip)
        {
            if (equip.ItemID < 0 || equip.ItemID >= ItemIndexMap.Length) return;
            var itemData = GetItem(equip.ItemID);

            for (int i = 0; i < itemData.BuffID.Length; i++)
            {
                int buffID = itemData.BuffID[i];
                if (buffID > 0)
                {
                    // 传入装备 UID 作为 SourceUID，方便脱下时移除
                    TryAddPersistentBuff(ref state, buffID, equip.UID);
                }
            }
        }

        private void RemoveEquipmentBuffs(ref EntityState state, long equipUID)
        {
            // 倒序遍历，移除所有 UID 匹配的 Buff
            for (int i = state.ActiveBuffs.Length - 1; i >= 0; i--)
            {
                if (state.ActiveBuffs[i].UID == equipUID)
                {
                    state.ActiveBuffs.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// 添加常驻型 Buff (用于装备)
        /// </summary>
        private void TryAddPersistentBuff(ref EntityState state, int buffID, long sourceUID)
        {
            if (buffID < 0 || buffID >= BuffIndexMap.Length) return;
            // 装备 Buff 持续时间设为极大值，仅依赖脱下操作来移除
            float infiniteDuration = 999999f;

            // 检查是否已存在 (避免重复穿戴同一件导致的 Bug，虽然理论上不可能)
            for (int i = 0; i < state.ActiveBuffs.Length; i++)
            {
                if (state.ActiveBuffs[i].UID == sourceUID) return;
            }

            if (state.ActiveBuffs.Length < state.ActiveBuffs.Capacity)
            {
                state.ActiveBuffs.Add(new BuffRuntimeData
                {
                    BuffID = buffID,
                    UID = sourceUID, // 绑定装备UID
                    Timer = infiniteDuration,
                    TickTimer = 0,
                    SourceID = -1, // -1 表示系统/装备来源
                    StackCount = 1
                });
            }
        }

        private void AddEquipmentSkills(ref EntityStats stats, ref EquipmentInstanceData equip)
        {
            if (equip.ItemID < 0 || equip.ItemID >= ItemIndexMap.Length) return;
            var itemData = GetItem(equip.ItemID);

            for (int i = 0; i < itemData.SkillID.Length; i++)
            {
                int skillID = itemData.SkillID[i];
                if (skillID > 0)
                {
                    if (stats.SkillIDs.Length < stats.SkillIDs.Capacity)
                    {
                        stats.SkillIDs.Add(skillID);
                        stats.SkillUIDs.Add(equip.UID); // 绑定装备UID
                    }
                }
            }
        }

        private void RemoveEquipmentSkills(ref EntityStats stats, long equipUID)
        {
            // 倒序遍历，平行移除 ID 和 UID
            for (int i = stats.SkillIDs.Length - 1; i >= 0; i--)
            {
                // 如果 SkillUIDs 长度不够（数据异常），防御性跳过
                if (i >= stats.SkillUIDs.Length) continue;

                if (stats.SkillUIDs[i] == equipUID)
                {
                    stats.SkillIDs.RemoveAt(i);
                    stats.SkillUIDs.RemoveAt(i);
                }
            }
        }
    }
}