using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using static EcoSim.EcoSimManager;

namespace EcoSim
{
    /// <summary>
    /// [v15.3 UPDATE] 社交关系管理助手
    /// 适配 v14+ 架构：使用 UID 进行操作，底层使用 HashMap<long, Record>
    /// 注意：此 Helper 主要用于主线程逻辑 (UI, Spawn, Debug)
    /// </summary>
    public static class SocialGraphHelper
    {
        // 基础好感度配置表 (保持不变)
        private static int GetBaseAffection(SocialRelationType type)
        {
            switch (type)
            {
                case SocialRelationType.Husband:
                case SocialRelationType.Wife:
                case SocialRelationType.Lover:
                    return 255;
                case SocialRelationType.Enemy:
                    return -255;
                case SocialRelationType.Father:
                case SocialRelationType.Mother:
                case SocialRelationType.Child:
                    return 200;
                case SocialRelationType.Master:
                    return 150;
                case SocialRelationType.Apprentice:
                case SocialRelationType.Friend:
                    return 100;
                default:
                    return 0;
            }
        }

        // 检查关系是否具有唯一性约束 (保持不变)
        private static bool IsUniqueRelation(SocialRelationType type)
        {
            return type == SocialRelationType.Father ||
                   type == SocialRelationType.Mother ||
                   type == SocialRelationType.Husband ||
                   type == SocialRelationType.Wife ||
                   type == SocialRelationType.Master;
        }

        /// <summary>
        /// [API] 添加或更新社交关系
        /// </summary>
        /// <param name="subjectUID">主体 UID (非 Index)</param>
        /// <param name="targetUID">目标 UID (非 Index)</param>
        /// <param name="type">关系类型</param>
        /// <param name="affectionOverride">可选：覆盖默认好感度</param>
        public static void AddOrUpdateRelation(long subjectUID, long targetUID, SocialRelationType type, int affectionOverride = -999)
        {
            var map = EcoSimManager.Instance.GlobalSocialMap;

            // 0. 准备数据
            long key = SocialKeyHelper.GetKey(subjectUID, targetUID);
            int finalAffection = (affectionOverride == -999) ? GetBaseAffection(type) : affectionOverride;
            finalAffection = math.clamp(finalAffection, -255, 255);

            // 1. 处理唯一性约束 (需要先清理旧的“唯一”关系)
            if (IsUniqueRelation(type))
            {
                // 由于 HashMap 不支持遍历查找 "谁是我之前的老婆"，我们必须从 EntityState 中读取缓存
                ProcessUniqueConstraintRemoval(subjectUID, type);
            }

            // 2. 直接写入 Map (O(1) 覆盖更新)
            // v14.2 后的 Map 支持直接索引器写入
            var record = new SocialRecord
            {
                TargetEntityUID = targetUID,
                Type = type,
                Affection = finalAffection
            };

            // 如果 Key 已存在，这会直接覆盖旧数据
            if (map.ContainsKey(key))
            {
                map[key] = record;
            }
            else
            {
                map.Add(key, record);
            }

            // 3. [重要] 如果是核心关系，同步更新 EntityState
            // 这样 Job 系统能快速读取，且下次 Update 时能正确处理唯一性
            UpdateStateCoreFields(subjectUID, targetUID, type);
        }

        /// <summary>
        /// [API] 设置对某人的好感度 (不改变关系类型)
        /// </summary>
        public static void SetAffection(long subjectUID, long targetUID, int newAffection)
        {
            var map = EcoSimManager.Instance.GlobalSocialMap;
            long key = SocialKeyHelper.GetKey(subjectUID, targetUID);
            newAffection = math.clamp(newAffection, -255, 255);

            if (map.TryGetValue(key, out SocialRecord record))
            {
                // 直接修改值并写回
                record.Affection = newAffection;
                map[key] = record;
            }
            else
            {
                // 如果关系不存在，创建一个陌生人关系
                map.Add(key, new SocialRecord
                {
                    TargetEntityUID = targetUID,
                    Type = SocialRelationType.None,
                    Affection = newAffection
                });
            }
        }

        /// <summary>
        /// [API] 移除与某人的关系 (设为 None)
        /// </summary>
        public static void RemoveRelation(long subjectUID, long targetUID)
        {
            var map = EcoSimManager.Instance.GlobalSocialMap;
            long key = SocialKeyHelper.GetKey(subjectUID, targetUID);

            if (map.TryGetValue(key, out SocialRecord record))
            {
                // 策略：不物理删除 Key，而是将类型设为 None，好感度归零（或保留）
                // 物理删除会导致 Key 冲突处理复杂化，且容易导致 State 和 Map 不一致
                record.Type = SocialRelationType.None;
                record.Affection = 0; // 或者保留恩怨？视设计而定
                map[key] = record;
            }

            // 同时清理 State 缓存
            UpdateStateCoreFields(subjectUID, 0, SocialRelationType.None);
        }

        /// <summary>
        /// [Query] 获取对某人的好感度
        /// </summary>
        public static int GetAffection(long subjectUID, long targetUID)
        {
            var map = EcoSimManager.Instance.GlobalSocialMap;
            long key = SocialKeyHelper.GetKey(subjectUID, targetUID);

            if (map.TryGetValue(key, out SocialRecord record))
            {
                return record.Affection;
            }
            return 0;
        }

        /// <summary>
        /// [Query] 获取某人的特定关系目标
        /// v15.3 优化：直接读取 EntityState，不再遍历 Map
        /// </summary>
        public static long GetRelationTarget(long subjectUID, SocialRelationType type)
        {
            // 需要先通过 UID 找到 Index
            if (!EcoSimManager.Instance.GlobalUIDMap.TryGetValue(subjectUID, out int index))
                return -1;

            var state = EcoSimManager.Instance.AllStates[index];

            switch (type)
            {
                case SocialRelationType.Father: return state.FatherUID;
                case SocialRelationType.Mother: return state.MotherUID;
                case SocialRelationType.Husband:
                case SocialRelationType.Wife: return state.SpouseUID;
                case SocialRelationType.Master: return state.MasterUID;
                default:
                    // 对于非核心字段（如 Friend, Enemy），HashMap 结构不支持反向查询（GetTargetByType）。
                    // 如果必须查询“我的所有朋友”，需要遍历整个 Map (极慢) 或 维护额外的列表。
                    // 目前暂不支持非核心关系的 O(1) 反查。
                    return -1;
            }
        }

        // --- 内部辅助 ---

        // 处理唯一性约束：如果我要设置新配偶，需先将旧配偶设为前任(None)
        private static void ProcessUniqueConstraintRemoval(long subjectUID, SocialRelationType newType)
        {
            // 1. 获取当前状态
            if (!EcoSimManager.Instance.GlobalUIDMap.TryGetValue(subjectUID, out int index)) return;
            var state = EcoSimManager.Instance.AllStates[index];
            long oldTargetUID = 0;

            // 2. 查找旧目标
            if ((newType == SocialRelationType.Husband || newType == SocialRelationType.Wife) && state.SpouseUID != 0)
                oldTargetUID = state.SpouseUID;
            else if (newType == SocialRelationType.Master && state.MasterUID != 0)
                oldTargetUID = state.MasterUID;
            else if (newType == SocialRelationType.Father && state.FatherUID != 0)
                oldTargetUID = state.FatherUID;
            else if (newType == SocialRelationType.Mother && state.MotherUID != 0)
                oldTargetUID = state.MotherUID;

            // 3. 如果存在旧目标，解除关系
            if (oldTargetUID != 0)
            {
                long oldKey = SocialKeyHelper.GetKey(subjectUID, oldTargetUID);
                var map = EcoSimManager.Instance.GlobalSocialMap;
                if (map.TryGetValue(oldKey, out SocialRecord oldRec))
                {
                    oldRec.Type = SocialRelationType.None; // 降级为路人
                    // oldRec.Affection -= 50; // 可选：离婚扣好感
                    map[oldKey] = oldRec;
                }
            }
        }

        // 同步更新 EntityState 中的缓存字段
        private static void UpdateStateCoreFields(long subjectUID, long targetUID, SocialRelationType type)
        {
            if (!EcoSimManager.Instance.GlobalUIDMap.TryGetValue(subjectUID, out int index)) return;

            // 注意：直接修改 NativeArray 是主线程操作，如果在 Job 运行时调用可能会有竞争风险。
            // 建议仅在 Job 完成后的 Update 阶段调用此 Helper。
            var state = EcoSimManager.Instance.AllStates[index];
            bool changed = false;

            if (type == SocialRelationType.Husband || type == SocialRelationType.Wife)
            {
                state.SpouseUID = targetUID;
                changed = true;
            }
            else if (type == SocialRelationType.Master)
            {
                state.MasterUID = targetUID;
                changed = true;
            }
            else if (type == SocialRelationType.Father)
            {
                state.FatherUID = targetUID;
                changed = true;
            }
            else if (type == SocialRelationType.Mother)
            {
                state.MotherUID = targetUID;
                changed = true;
            }
            // 处理移除关系的情况
            else if (type == SocialRelationType.None)
            {
                if (state.SpouseUID == targetUID) { state.SpouseUID = 0; changed = true; }
                if (state.MasterUID == targetUID) { state.MasterUID = 0; changed = true; }
                // 父母通常不移除，除非特殊逻辑
            }

            if (changed)
            {
                EcoSimManager.Instance.AllStates[index] = state;
            }
        }
    }
}
