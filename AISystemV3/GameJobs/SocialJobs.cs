using System.Collections;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static EcoSim.EcoSimManager;

namespace EcoSim
{
    /// <summary>
    /// [v14.1] 社交事件结算 Job
    /// 处理队列中的事件，更新 GlobalSocialMap
    /// </summary>
    [BurstCompile]
    public struct SocialResolutionJob : IJob
    {
        public NativeQueue<SocialInteractionEvent> SocialQueue;
        public NativeParallelHashMap<long, SocialRecord> SocialMap;

        // [v15.0 NEW] 为了修改 EntityState 中的核心关系字段 (FatherUID等)，我们需要读写 State
        // 注意：这是单线程 Job，在帧尾执行，此时修改 State 是安全的
        public NativeArray<EntityState> States;
        public NativeParallelHashMap<long, int> UIDMap; // 用于通过 UID 找回 Index 修改 State

        public uint TimeSeed;
        public float Dt;

        public void Execute()
        {
            var rng = new Unity.Mathematics.Random(TimeSeed);

            while (SocialQueue.TryDequeue(out SocialInteractionEvent evt))
            {
                // 0. 基础校验 (防止单位已死亡或消失)
                if (!UIDMap.TryGetValue(evt.InitiatorUID, out int initIdx) ||
                    !UIDMap.TryGetValue(evt.TargetUID, out int targetIdx))
                {
                    continue;
                }

                // 获取 Key (基于 UID 的稳定 Hash)
                long keyInitToTarget = SocialKeyHelper.GetKey(evt.InitiatorUID, evt.TargetUID);
                long keyTargetToInit = SocialKeyHelper.GetKey(evt.TargetUID, evt.InitiatorUID);

                // 获取当前好感度
                int affectionInitToTarget = GetAffection(keyInitToTarget);
                int affectionTargetToInit = GetAffection(keyTargetToInit);

                // --- 逻辑分发 ---
                switch (evt.InteractionType)
                {
                    case SocialInteractionType.Chat:
                        // 基础加分：5点。随机波动 0~3
                        int baseScore = 5 + rng.NextInt(0, 4);
                        // 如果对方已经喜欢你，加分更多
                        if (affectionTargetToInit > 50) baseScore += 2;

                        UpdateAffection(keyInitToTarget, evt.TargetUID, baseScore);
                        UpdateAffection(keyTargetToInit, evt.InitiatorUID, baseScore);
                        break;

                    case SocialInteractionType.Gift:
                        // 礼物价值决定加分 (ValueParam 存价值)
                        int giftScore = math.clamp(evt.ValueParam / 10, 1, 50);
                        UpdateAffection(keyInitToTarget, evt.TargetUID, 5); // 送礼者加一点满足感
                        UpdateAffection(keyTargetToInit, evt.InitiatorUID, giftScore); // 收礼者大幅加分
                        break;

                    case SocialInteractionType.Insult:
                        UpdateAffection(keyInitToTarget, evt.TargetUID, -10);
                        UpdateAffection(keyTargetToInit, evt.InitiatorUID, -30); // 对方更生气
                        // 如果好感度过低，自动确立敌对关系
                        if (GetAffection(keyTargetToInit) < -100)
                        {
                            SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.Enemy);
                            SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.Enemy);
                        }
                        break;

                    case SocialInteractionType.AskForFriend:
                        // 门槛：双方好感 > 30
                        if (affectionInitToTarget > 30 && affectionTargetToInit > 30)
                        {
                            SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.Friend);
                            SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.Friend);
                            // 结交成功，额外加分
                            UpdateAffection(keyInitToTarget, evt.TargetUID, 10);
                            UpdateAffection(keyTargetToInit, evt.InitiatorUID, 10);
                        }
                        else
                        {
                            // 拒绝：发起者略微受伤
                            UpdateAffection(keyInitToTarget, evt.TargetUID, -5);
                        }
                        break;

                    case SocialInteractionType.ConfessLove:
                        // 门槛：好友且好感 > 100
                        bool isFriend = GetRelation(keyTargetToInit) == SocialRelationType.Friend;
                        if (isFriend && affectionTargetToInit > 100 && affectionInitToTarget > 80)
                        {
                            // 成功！
                            SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.Lover);
                            SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.Lover);
                        }
                        else
                        {
                            // 失败：好感大幅下降 (尴尬)
                            UpdateAffection(keyInitToTarget, evt.TargetUID, -20);
                            UpdateAffection(keyTargetToInit, evt.InitiatorUID, -10);
                        }
                        break;

                    case SocialInteractionType.Propose:
                        // 门槛：恋人且好感 > 180
                        bool isLover = GetRelation(keyTargetToInit) == SocialRelationType.Lover;
                        if (isLover && affectionTargetToInit > 180)
                        {
                            // 1. 更新 Map 关系
                            SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.Husband); // 假设发起者是男? 这里不分性别，统称配偶逻辑需细化
                            SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.Wife); // 简化处理

                            // 2. [v15.0 NEW] 更新 EntityState 核心字段
                            var s1 = States[initIdx];
                            s1.SpouseUID = evt.TargetUID;
                            States[initIdx] = s1;

                            var s2 = States[targetIdx];
                            s2.SpouseUID = evt.InitiatorUID;
                            States[targetIdx] = s2;
                        }
                        break;

                    case SocialInteractionType.BreakUp:
                        // 强制解除关系 -> 变成 Stranger (None) 或 Enemy
                        SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.None);
                        SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.None);

                        // 清理 State 字段
                        var st1 = States[initIdx];
                        if (st1.SpouseUID == evt.TargetUID) { st1.SpouseUID = 0; States[initIdx] = st1; }

                        var st2 = States[targetIdx];
                        if (st2.SpouseUID == evt.InitiatorUID) { st2.SpouseUID = 0; States[targetIdx] = st2; }

                        // 好感清零或变负
                        UpdateAffection(keyInitToTarget, evt.TargetUID, -50); // 设为负数而不是减去
                        // 实际上 Update 是增量，这里需要一个 SetAffection。
                        // 既然结构体没提供 Set，就用 Update 减个大数模拟，或者添加 Set 方法。
                        break;
                    case SocialInteractionType.Apprentice:
                        // 判定：好感度 > 50 且 对方等级比我高
                        // (这里无法直接读等级，假设逻辑已在 DecisionJob 判定过，这里只管执行)

                        // 1. 更新 Map 关系
                        SetRelation(keyInitToTarget, evt.TargetUID, SocialRelationType.Master);
                        SetRelation(keyTargetToInit, evt.InitiatorUID, SocialRelationType.Apprentice);

                        // 2. [赋值点] 更新 EntityState 缓存
                        var sApprentice = States[initIdx];
                        sApprentice.MasterUID = evt.TargetUID; // 记录师傅
                        States[initIdx] = sApprentice;

                        // 师傅的 State 不需要存 "徒弟UID"，因为徒弟是“多对一”，
                        // 师傅想找徒弟时需要遍历 Map 或由徒弟主动跟随。
                        break;
                }
            }
        }

        // --- Helpers ---

        private void UpdateAffection(long key, long targetUID, int delta)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord record))
            {
                if (record.TargetEntityUID != targetUID) record = new SocialRecord { TargetEntityUID = targetUID };
            }
            else
            {
                record = new SocialRecord { TargetEntityUID = targetUID };
            }
            record.Affection = math.clamp(record.Affection + delta, -255, 255);
            SocialMap[key] = record;
        }

        private int GetAffection(long key)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord rec)) return rec.Affection;
            return 0;
        }

        private SocialRelationType GetRelation(long key)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord rec)) return rec.Type;
            return SocialRelationType.None;
        }

        private void SetRelation(long key, long targetUID, SocialRelationType type)
        {
            if (SocialMap.TryGetValue(key, out SocialRecord rec))
            {
                rec.Type = type;
                rec.TargetEntityUID = targetUID; // 确保 UID 正确
                SocialMap[key] = rec;
            }
            else
            {
                // 新关系初始好感
                SocialMap[key] = new SocialRecord { TargetEntityUID = targetUID, Type = type, Affection = 50 };
            }
        }
    }
}
