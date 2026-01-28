using EcoSim;
using System.Collections;
using System.Collections.Generic;
using TheGame.Manager;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace EcoSim
{
    /// <summary>
    /// [v9.2 NEW] 主线程 UI 操作主类
    /// 提供对 Skill, Buff, Inventory, Equipment 的查询与操作 API
    /// 注意：所有方法必须在主线程调用，且建议在 LateUpdate 或 Job 完成后调用
    /// </summary>
    public static class GameUIViewHelper
    {
        // =================================================================================
        // 1. 技能 (Skill) 助手
        // =================================================================================
        public static class SkillHelper
        {
            public struct SkillViewInfo
            {
                public int SkillID;
                public long SkillUID;
                public string Name;
                public float CurrentCD;
                public float MaxCD;
                public float ManaCost;
                public bool IsReady;
            }

            /// <summary>
            /// 查询单位所有技能
            /// </summary>
            public static List<SkillViewInfo> GetSkills(int entityIndex)
            {
                var list = new List<SkillViewInfo>();
                if (!SafetyCheck(entityIndex)) return list;

                var stats = EcoSimManager.Instance.AllStats[entityIndex];
                var state = EcoSimManager.Instance.AllStates[entityIndex];

                for (int i = 0; i < stats.SkillIDs.Length; i++)
                {
                    int id = stats.SkillIDs[i];
                    long uid = (i < stats.SkillUIDs.Length) ? stats.SkillUIDs[i] : 0;

                    if (id < 0 || id >= EcoSimManager.Instance.SkillIndexMap.Length) continue;
                    var data = SkillManager.Instance.GetSkill(id);

                    // 获取冷却时间
                    // [v8.0+] 冷却存储在 SkillCoolDownUIDs 中
                    float currentCD = 0f;
                    if (uid != 0)
                    {
                        for (int k = 0; k < state.SkillCoolDownUIDs.Length; k++)
                        {
                            if (state.SkillCoolDownUIDs[k] == uid)
                            {
                                currentCD = state.SkillCoolDownTimers[k];
                                break;
                            }
                        }
                    }

                    list.Add(new SkillViewInfo
                    {
                        SkillID = id,
                        SkillUID = uid,
                        Name = $"Skill_{id}", // 实际项目中应查表 ItemDatabase/Localization
                        CurrentCD = currentCD,
                        MaxCD = data.CooldownTime,
                        ManaCost = data.ManaCost,
                        IsReady = currentCD <= 0 && state.CurrentMana >= data.ManaCost
                    });
                }
                return list;
            }

            /// <summary>
            /// 命令：学习技能
            /// </summary>
            public static void CommandLearnSkill(int entityIndex, int skillID)
            {
                SkillManager.Instance.CommandAddSkill(entityIndex, skillID);
            }

            /// <summary>
            /// 命令：遗忘技能
            /// </summary>
            public static void CommandForgetSkill(int entityIndex, int skillID)
            {
                SkillManager.Instance.CommandRemoveSkill(entityIndex, skillID);
            }
        }

        // =================================================================================
        // 2. Buff 助手
        // =================================================================================
        public static class BuffHelper
        {
            public struct BuffViewInfo
            {
                public int BuffID;
                public long UID;
                public string Name;
                public float TimeRemaining;
                public float TotalDuration;
                public int StackCount;
                public int SourceID;
            }

            /// <summary>
            /// 查询单位当前所有 Buff
            /// </summary>
            public static List<BuffViewInfo> GetBuffs(int entityIndex)
            {
                var list = new List<BuffViewInfo>();
                if (!SafetyCheck(entityIndex)) return list;

                var state = EcoSimManager.Instance.AllStates[entityIndex];

                // 假设 Manager 中有 BuffDatabase 引用
                // 如果没有公开，需在 Manager 中添加 public NativeArray<BuffData> BuffDatabase;
                // 这里暂时用占位符替代查表名称

                for (int i = 0; i < state.ActiveBuffs.Length; i++)
                {
                    var buff = state.ActiveBuffs[i];
                    list.Add(new BuffViewInfo
                    {
                        BuffID = buff.BuffID,
                        UID = buff.UID,
                        Name = $"Buff_{buff.BuffID}",
                        TimeRemaining = buff.Timer,
                        TotalDuration = 0, // 如果需要显示进度条，需去 BuffDatabase 查 CooldownTime
                        StackCount = buff.StackCount,
                        SourceID = buff.SourceID
                    });
                }
                return list;
            }

            /// <summary>
            /// 命令：移除指定 Buff (通常用于调试或净化技能)
            /// </summary>
            public static void CommandRemoveBuff(int entityIndex, long buffUID)
            {
                if (!SafetyCheck(entityIndex)) return;
                var state = EcoSimManager.Instance.AllStates[entityIndex];

                for (int i = 0; i < state.ActiveBuffs.Length; i++)
                {
                    if (state.ActiveBuffs[i].UID == buffUID)
                    {
                        state.ActiveBuffs.RemoveAt(i);
                        break;
                    }
                }
                EcoSimManager.Instance.AllStates[entityIndex] = state;
            }
        }


        /// <summary>
        /// [v9.6 NEW] 背包核心算法库 (Burst Compatible)
        /// 只处理 NativeArray 数据，没有任何 Manager 依赖
        /// </summary>
        public static class InventoryCore
        {
            // [Add] 添加物品 (纯逻辑，不负责生成实例数据)
            public static bool TryAddItem(
                ref NativeArray<InventorySlot> inventories,
                int startIdx,
                int capacity,
                int itemID,
                int count,
                int maxStack,
                long predefinedUID) // [优化] UID 由外部传入，确保与实例数据对应
            {
                if (count <= 0) return true;
                int remaining = count;

                // Phase 1: 堆叠 (Stacking) - 要求 UID 相同才能堆叠
                // 注意：在 v9.4+ 全动态属性系统中，只有 UID 相同的物品（即完全同一批次/同属性）才能堆叠
                // 如果是不同 UID 的同类物品（比如两把不同的剑），不能堆叠
                for (int i = 0; i < capacity; i++)
                {
                    int idx = startIdx + i;
                    var slot = inventories[idx];

                    if (slot.ItemID == itemID && slot.Count < maxStack)//if (slot.ItemID == itemID && slot.UID == predefinedUID && slot.Count < maxStack)
                    {
                        int space = maxStack - slot.Count;
                        int toAdd = math.min(space, remaining);
                        slot.Count += toAdd;
                        inventories[idx] = slot;
                        remaining -= toAdd;
                        if (remaining <= 0) return true;
                    }
                }

                // Phase 2: 空位 (Empty Slot)
                if (remaining > 0)
                {
                    for (int i = 0; i < capacity; i++)
                    {
                        int idx = startIdx + i;
                        var slot = inventories[idx];

                        if (slot.ItemID == 0)
                        {
                            int toAdd = math.min(remaining, maxStack);
                            slot.ItemID = itemID;
                            slot.Count = toAdd;
                            slot.UID = predefinedUID;
                            inventories[idx] = slot;
                            remaining -= toAdd;
                            if (remaining <= 0) return true;
                        }
                    }
                }

                return remaining < count;
            }

            // [Remove] 移除物品
            public static int RemoveItem(
                ref NativeArray<InventorySlot> inventories,
                int startIdx,
                int capacity,
                long targetUID,
                int countToRemove)
            {
                int remaining = countToRemove;
                for (int i = 0; i < capacity; i++)
                {
                    if (remaining <= 0) break;
                    int idx = startIdx + i;
                    var slot = inventories[idx];

                    if (slot.UID == targetUID)
                    {
                        if (slot.Count > remaining)
                        {
                            slot.Count -= remaining;
                            inventories[idx] = slot;
                            remaining = 0;
                        }
                        else
                        {
                            remaining -= slot.Count;
                            inventories[idx] = new InventorySlot(); // 清空
                        }
                    }
                }
                return countToRemove - remaining;
            }

            // [Swap] 交换格子
            public static void SwapSlot(
                ref NativeArray<InventorySlot> inventories,
                int idxA,
                int idxB)
            {
                var temp = inventories[idxA];
                inventories[idxA] = inventories[idxB];
                inventories[idxB] = temp;
            }
        }

        /// <summary>
        /// [v9.6 NEW] 背包业务助手 (Main Thread Only)
        /// 包含 UI 查询、指令封装、实例生成
        /// </summary>
        public static class InventoryGameHelper
        {
            // 复用您的 ViewInfo 结构
            public struct InventoryViewInfo
            {
                public int SlotIndex;
                public int ItemID;
                public long UID;
                public string Name;
                public int Count;
                public int MaxStack;
                public string IconPath;
                public bool IsEquipable;

                // 详细属性
                public int[] StatIDs;
                public int[] StatValues;
                public int[] FixIDs;
                public int[] FixValues;
            }

            // ========================================================================
            // 查询 API (Query)
            // ========================================================================

            /// <summary>
            /// 获取单个格子的道具详情
            /// </summary>
            public static InventoryViewInfo GetItemDetail(int entityIndex, int slotIndex)
            {
                if (!SafetyCheck(entityIndex)) return default;

                var stats = EcoSimManager.Instance.AllStats[entityIndex];
                int absIdx = stats.InventoryStartIndex + slotIndex;

                // 越界检查
                if (slotIndex < 0 || slotIndex >= stats.InventoryCapacity) return default;

                var slot = EcoSimManager.Instance.AllInventories[absIdx];
                if (slot.ItemID == 0) return default;

                return CreateViewInfo(slot, slotIndex);
            }

            /// <summary>
            /// 获取背包全部道具
            /// </summary>
            public static List<InventoryViewInfo> GetAllItems(int entityIndex)
            {
                var list = new List<InventoryViewInfo>();
                if (!SafetyCheck(entityIndex)) return list;

                var stats = EcoSimManager.Instance.AllStats[entityIndex];
                int start = stats.InventoryStartIndex;
                int cap = stats.InventoryCapacity;

                for (int i = 0; i < cap; i++)
                {
                    var slot = EcoSimManager.Instance.AllInventories[start + i];
                    if (slot.ItemID != 0)
                    {
                        list.Add(CreateViewInfo(slot, i));
                    }
                }
                return list;
            }

            // 私有方法：构建 ViewInfo (包含查表逻辑)
            private static InventoryViewInfo CreateViewInfo(InventorySlot slot, int relativeIndex)
            {
                var itemData = ItemManager.Instance.GetItem(slot.ItemID);
                var globalItemMap = EcoSimManager.Instance.GlobalEquipmentMap;

                var info = new InventoryViewInfo
                {
                    SlotIndex = relativeIndex,
                    ItemID = slot.ItemID,
                    UID = slot.UID,
                    Count = slot.Count,
                    Name = itemData.Name.ToString(),
                    MaxStack = itemData.MaxStack,
                    IconPath = itemData.IconPath.ToString(),
                    IsEquipable = itemData.Type == ItemType.Equipment
                };

                // 优先查实例数据 (v9.4 逻辑)
                if (slot.UID != 0 && globalItemMap.TryGetValue(slot.UID, out EquipmentInstanceData instanceData))
                {
                    info.StatIDs = ToArray(instanceData.FinalValueIDs);
                    info.StatValues = ToArray(instanceData.FinalValueParams);
                    info.FixIDs = ToArray(instanceData.FixIDs);
                    info.FixValues = ToArray(instanceData.FixParams);
                }
                else
                {
                    // 兜底查配置表
                    info.StatIDs = ToArray(itemData.ValueID);
                    info.StatValues = ToArray(itemData.ValueParam);
                    info.FixIDs = new int[0];
                    info.FixValues = new int[0];
                }

                return info;
            }

            // ========================================================================
            // 操作 API (Command)
            // ========================================================================

            /// <summary>
            /// [Command] 给单位添加物品 (自动生成实例数据)
            /// </summary>
            public static bool CommandAddItem(int entityIndex, int itemID, int count)
            {
                if (!SafetyCheck(entityIndex)) return false;

                var stats = EcoSimManager.Instance.AllStats[entityIndex];
                if (itemID < 0 || itemID >= EcoSimManager.Instance.ItemIndexMap.Length) return false;

                var itemData = ItemManager.Instance.GetItem(itemID);
                int maxStack = itemData.MaxStack > 0 ? itemData.MaxStack : 1;

                // 1. 生成新的唯一 UID
                long currentTs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var uidGen = new SnowflakeGenerator(EcoSimManager.Instance.SnowflakeState);
                long newUID = uidGen.NextID(currentTs);

                // 2. 生成实例数据 (随机属性) 并存入全局 Map
                // 注意：因为所有物品现在都是动态属性，每次 Add 都要生成
                var rng = new Unity.Mathematics.Random((uint)newUID); // 使用 UID 做种子

                // 调用之前定义的 EquipmentHelper (建议改名为 ItemHelper)
                var instanceData = EquipmentHelper.CreateItemInstance(itemID, newUID, ref EcoSimManager.Instance.ItemDatabase, ref rng);

                // 写入全局 Map
                EcoSimManager.Instance.GlobalEquipmentMap.TryAdd(newUID, instanceData);

                // 3. 放入背包
                return InventoryCore.TryAddItem(
                    ref EcoSimManager.Instance.AllInventories,
                    stats.InventoryStartIndex,
                    stats.InventoryCapacity,
                    itemID,
                    count,
                    maxStack,
                    newUID // 传入刚生成的 UID
                );
            }

            /// <summary>
            /// [Command] 移除物品
            /// </summary>
            public static void CommandRemoveItem(int entityIndex, long itemUID, int count)
            {
                if (!SafetyCheck(entityIndex)) return;
                var stats = EcoSimManager.Instance.AllStats[entityIndex];

                InventoryCore.RemoveItem(
                    ref EcoSimManager.Instance.AllInventories,
                    stats.InventoryStartIndex,
                    stats.InventoryCapacity,
                    itemUID,
                    count
                );

                // 注意：如果物品被彻底移除，理论上应该从 GlobalEquipmentMap 中移除数据以节省内存
                // 但考虑到这可能影响到正在飞行的投射物或未结算的逻辑，通常保留或延迟清理。
            }

            /// <summary>
            /// [Command] 交换格子位置
            /// </summary>
            public static void CommandSwapSlot(int entityIndex, int slotA, int slotB)
            {
                if (!SafetyCheck(entityIndex)) return;
                var stats = EcoSimManager.Instance.AllStats[entityIndex];
                int cap = stats.InventoryCapacity;

                if (slotA < 0 || slotA >= cap || slotB < 0 || slotB >= cap) return;

                int start = stats.InventoryStartIndex;
                InventoryCore.SwapSlot(
                    ref EcoSimManager.Instance.AllInventories,
                    start + slotA,
                    start + slotB
                );
            }

            // ========================================================================
            // Helpers
            // ========================================================================
            private static bool SafetyCheck(int index)
            {
                if (EcoSimManager.Instance == null) return false;
                if (!EcoSimManager.Instance.AllStates.IsCreated) return false;
                if (index < 0 || index >= EcoSimManager.Instance.entityCount) return false;
                return true;
            }

            private static int[] ToArray(FixedList128Bytes<int> list)
            {
                var arr = new int[list.Length];
                for (int i = 0; i < list.Length; i++) arr[i] = list[i];
                return arr;
            }

            private static int[] ToArray(FixedList64Bytes<int> list)
            {
                var arr = new int[list.Length];
                for (int i = 0; i < list.Length; i++) arr[i] = list[i];
                return arr;
            }
        }


        // =================================================================================
        // 4. 装备 (Equipment) 助手
        // =================================================================================
        public static class EquipmentHelper
        {
            // 复用您提供的结构体
            public struct EquipmentViewInfo
            {
                public bool IsValid;
                public string ItemName;
                public long UID;
                public int ItemID;       // [补充] 方便逻辑判断
                public int[] StatIDs;    // 属性枚举ID
                public int[] StatValues; // 最终数值 (Base + Fix)
                public int[] FixIDs;     // 随机词条ID
                public int[] FixValues;  // 随机词条数值
            }

            /// <summary>
            /// [v9.0] 生成一件新装备实例 (主线程或Job中调用)
            /// </summary>
            public static EquipmentInstanceData CreateItemInstance(
                int itemID,
                long newUID,
                ref NativeArray<ItemData> itemDB,
                ref Unity.Mathematics.Random rng)
            {
                var itemData = itemDB[itemID];
                var instance = new EquipmentInstanceData
                {
                    UID = newUID,
                    ItemID = itemID,
                    FixIDs = new FixedList64Bytes<int>(),
                    FixParams = new FixedList64Bytes<int>(),
                    FinalValueIDs = new FixedList128Bytes<int>(),
                    FinalValueParams = new FixedList128Bytes<int>()
                };

                instance.MaxStack= itemData.MaxStack;
                instance.Dura = itemData.MaxDurability;
                instance.MaxDura = itemData.MaxDurability;
                // 1. 随机生成 Fix 属性 (示例逻辑)
                // 假设每个装备有 50% 概率获得 1-2 个随机词条
                if (rng.NextFloat() > 0.5f)
                {
                    // 示例：随机增加攻击力 (UnitData.Eq_BasePower = 105)
                    instance.FixIDs.Add((int)UnitData.Eq_BasePower);
                    instance.FixParams.Add(rng.NextInt(1, 10)); // 随机加 1~9 点
                }

                // 2. 计算最终数值 (Base + Fix)
                // 先复制基础数值
                for (int i = 0; i < itemData.ValueID.Length; i++)
                {
                    int statID = itemData.ValueID[i];
                    int finalVal = itemData.ValueParam[i];

                    // 查找是否有对应的 Fix 修正
                    for (int k = 0; k < instance.FixIDs.Length; k++)
                    {
                        if (instance.FixIDs[k] == statID)
                        {
                            finalVal += instance.FixParams[k];
                        }
                    }

                    instance.FinalValueIDs.Add(statID);
                    instance.FinalValueParams.Add(finalVal);
                }

                // 将纯 Fix 的属性(没有基础值的)也加进去
                for (int k = 0; k < instance.FixIDs.Length; k++)
                {
                    bool foundBase = false;
                    for (int i = 0; i < itemData.ValueID.Length; i++)
                    {
                        if (itemData.ValueID[i] == instance.FixIDs[k]) { foundBase = true; break; }
                    }
                    if (!foundBase)
                    {
                        instance.FinalValueIDs.Add(instance.FixIDs[k]);
                        instance.FinalValueParams.Add(instance.FixParams[k]);
                    }
                }

                return instance;
            }


            /// <summary>
            /// [UI API] 获取指定单位、指定部位的装备详情 (包含您的原有逻辑)
            /// </summary>
            public static EquipmentViewInfo GetUnitEquipmentInfo(int entityIndex, EquipSlot slot)
            {
                var result = new EquipmentViewInfo { IsValid = false };
                if (!SafetyCheck(entityIndex)) return result;

                var state = EcoSimManager.Instance.AllStates[entityIndex];
                int slotIndex = (int)slot;

                // 越界检查
                if (state.EquippedUIDs.Length < 14) return result;
                if (slotIndex <= 0 || slotIndex >= 14) return result;

                long uid = state.EquippedUIDs[slotIndex];
                if (uid == 0) return result;

                if (EcoSimManager.Instance.GlobalEquipmentMap.TryGetValue(uid, out EquipmentInstanceData data))
                {
                    result.IsValid = true;
                    result.UID = uid;
                    result.ItemID = data.ItemID;

                    // Name
                    if (data.ItemID >= 0 && data.ItemID < EcoSimManager.Instance.ItemIndexMap.Length)
                    {
                        var itemConfig = ItemManager.Instance.GetItem(data.ItemID);
                        result.ItemName = itemConfig.Name.ToString();
                    }

                    // Stats
                    int count = data.FinalValueIDs.Length;
                    result.StatIDs = new int[count];
                    result.StatValues = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        result.StatIDs[i] = data.FinalValueIDs[i];
                        result.StatValues[i] = data.FinalValueParams[i];
                    }

                    // Fixes
                    int fixCount = data.FixIDs.Length;
                    result.FixIDs = new int[fixCount];
                    result.FixValues = new int[fixCount];
                    for (int i = 0; i < fixCount; i++)
                    {
                        result.FixIDs[i] = data.FixIDs[i];
                        result.FixValues[i] = data.FixParams[i];
                    }
                }
                return result;
            }

            /// <summary>
            /// 命令：穿戴装备 (From Inventory -> To Equipment Slot)
            /// </summary>
            public static void CommandEquip(int entityIndex, long itemUID, EquipSlot targetSlot)
            {
                if (!SafetyCheck(entityIndex)) return;

                // 调用 Manager 的指令队列
                // 注意：这里我们假设物品还在背包里，或者在 LogicJob 中会处理背包扣除
                // 通常建议：逻辑层 EquipmentChangeJob 负责处理属性，但物品移动（背包->装备栏）
                // 需要在这里或者 Job 里明确处理。
                // [v9.1] 体系中，CommandEquipItem 只是发起了属性变更。
                // 建议：UI 层先检查背包是否有该 UID，然后发起指令。

                ItemManager.Instance.CommandEquipItem(entityIndex, itemUID, targetSlot);
            }

            /// <summary>
            /// 命令：脱下装备 (From Equipment Slot -> To Inventory)
            /// </summary>
            public static void CommandUnequip(int entityIndex, EquipSlot slot)
            {
                if (!SafetyCheck(entityIndex)) return;
                ItemManager.Instance.CommandUnequipItem(entityIndex, slot);
            }
        }

        // =================================================================================
        // 私有辅助方法
        // =================================================================================
        private static bool SafetyCheck(int index)
        {
            if (EcoSimManager.Instance == null) return false;
            if (!EcoSimManager.Instance.AllStates.IsCreated) return false;
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return false;
            return true;
        }
    }
}
