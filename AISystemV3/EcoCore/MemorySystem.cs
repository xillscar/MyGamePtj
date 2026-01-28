using Unity.Collections;
using Unity.Mathematics;

namespace EcoSim
{
    /// <summary>
    /// [v16.0 NEW] 记忆系统核心算法库
    /// 包含：记忆写入(带权重淘汰)、记忆遗忘、记忆查询
    /// </summary>
    public static class MemoryUtils
    {
        /// <summary>
        /// 写入一条新记忆
        /// </summary>
        /// <param name="buffer">全局 buffer</param>
        /// <param name="entityIndex">单位索引</param>
        /// <param name="newMem">要写入的记忆</param>
        /// <param name="currentTime">当前绝对时间(小时)</param>
        public static void AddMemory(ref NativeArray<MemoryFragment> buffer, int entityIndex, MemoryFragment newMem, float currentTime)
        {
            int startIdx = entityIndex * EcoSimManager.MEMORY_CAPACITY;
            int endIdx = startIdx + EcoSimManager.MEMORY_CAPACITY;

            int emptySlot = -1;
            int victimSlot = -1;
            float minWeight = float.MaxValue;

            // 7天有效期 (168小时)
            float expireThreshold = currentTime - (7f * 24f);

            // 1. 扫描槽位
            // 寻找空位，同时评估最该被遗忘的记忆 (Victim)
            for (int i = startIdx; i < endIdx; i++)
            {
                var mem = buffer[i];

                // A. 发现空位或已过期记忆 -> 直接作为空位使用
                if (mem.UID == 0 || mem.Timestamp < expireThreshold)
                {
                    emptySlot = i;
                    break; // 找到空位直接跳出，性能最优
                }

                // B. 计算保留权重
                // 权重 = 基础重要度 * 时间衰减因子
                // (时间越久，权重越低，越容易被遗忘)
                float ageHours = currentTime - mem.Timestamp;
                float decay = math.max(0.1f, 1.0f - (ageHours / 168.0f)); // 7天线性衰减
                float weight = mem.Importance * decay;

                if (weight < minWeight)
                {
                    minWeight = weight;
                    victimSlot = i;
                }
            }

            // 2. 写入逻辑
            if (emptySlot != -1)
            {
                // 有空位，直接写
                buffer[emptySlot] = newMem;
            }
            else if (victimSlot != -1)
            {
                // 没空位，比较新记忆和最差旧记忆的权重
                // 只有新记忆比旧记忆更重要时才覆盖
                // 新记忆因为是刚发生的，Decay为1，所以直接比 Importance
                if (newMem.Importance > minWeight)
                {
                    buffer[victimSlot] = newMem;
                }
            }
        }

        /// <summary>
        /// [Helper] 快速构建一个记忆片段
        /// </summary>
        public static MemoryFragment Create(long uid, float time, MemoryType type, float importance, long subjectUID = 0, int dataID = 0, float value = 0, float3 pos = default)
        {
            return new MemoryFragment
            {
                UID = uid,
                Timestamp = time,
                Type = type,
                Importance = importance,
                SubjectUID = subjectUID,
                DataID = dataID,
                ValueParam = value,
                Position = pos,
                MetaTag = 0,
                Padding = 0
            };
        }

        /// <summary>
        /// 查询最近的一条特定类型的记忆
        /// </summary>
        public static bool TryGetRecentMemory(ref NativeArray<MemoryFragment> buffer, int entityIndex, MemoryType type, float currentTime, out MemoryFragment result)
        {
            int startIdx = entityIndex * EcoSimManager.MEMORY_CAPACITY;
            int endIdx = startIdx + EcoSimManager.MEMORY_CAPACITY;

            float bestTime = -1f;
            int bestIdx = -1;
            float expireThreshold = currentTime - (7f * 24f);

            for (int i = startIdx; i < endIdx; i++)
            {
                var mem = buffer[i];
                if (mem.UID != 0 && mem.Type == type && mem.Timestamp > expireThreshold)
                {
                    if (mem.Timestamp > bestTime)
                    {
                        bestTime = mem.Timestamp;
                        bestIdx = i;
                    }
                }
            }

            if (bestIdx != -1)
            {
                result = buffer[bestIdx];
                return true;
            }

            result = default;
            return false;
        }

        /// <summary>
        /// [v16.1 FIX] 获取战斗记忆修正系数 (包含时间衰减)
        /// </summary>
        /// <param name="buffer">全局记忆Buffer</param>
        /// <param name="myIndex">我的索引</param>
        /// <param name="targetUID">目标的UID</param>
        /// <param name="currentTime">当前绝对时间(小时) -- [必须参数]</param>
        /// <param name="aggroMod">输出: 仇恨修正</param>
        /// <param name="fearMod">输出: 恐惧修正</param>
        public static void GetCombatMemoryFactor(
            ref NativeArray<MemoryFragment> buffer,
            int myIndex,
            long targetUID,
            float currentTime, // <--- 这里必须传入
            out float aggroMod,
            out float fearMod
        )
        {
            aggroMod = 0f;
            fearMod = 0f;

            int start = myIndex * EcoSimManager.MEMORY_CAPACITY;
            int end = start + EcoSimManager.MEMORY_CAPACITY;

            // 7天 = 168小时，超过这个时间的记忆视为无效
            float expireThreshold = currentTime - 168.0f;

            for (int i = start; i < end; i++)
            {
                var mem = buffer[i];

                // 1. 基础校验 (UID非0，类型是Combat，对象匹配)
                if (mem.UID == 0 || mem.Type != MemoryType.Combat || mem.SubjectUID != targetUID) continue;

                // 2. 这里的 Timestamp 是记忆发生时的绝对时间
                // 如果记忆发生时间 < 过期阈值，说明已经超过7天，忽略之
                if (mem.Timestamp < expireThreshold) continue;

                // 3. [关键] 计算时间衰减
                // age = 记忆到现在过了多少小时
                float age = currentTime - mem.Timestamp;
                // decay = 衰减系数 (0 ~ 1)。刚发生是1，7天后是0。
                // 加上 math.max(0, ...) 防止时间倒流等极端情况
                float decay = math.clamp(1.0f - (age / 168.0f), 0f, 1f);

                // 4. 应用衰减
                float effectiveImportance = mem.Importance * decay;

                if (mem.ValueParam < 0)
                {
                    // 受击 (Value < 0) -> 产生恐惧 + 仇恨
                    fearMod += effectiveImportance;
                    aggroMod += effectiveImportance * 0.5f;
                }
                else
                {
                    // 攻击别人 (Value > 0) -> 减少恐惧
                    fearMod -= effectiveImportance * 0.2f;
                }
            }
        }
    }
}
