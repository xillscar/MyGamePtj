using EcoSim;
using System.Collections.Generic;
using TheGame.Manager; // 需要 List
using UnityEngine;
using static EcoSim.EcoSimManager;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class EntityDebugView : MonoBehaviour
{
    public bool isShow;
    [Header("ID Info")]
    public int EntityID;
    public long EntityUID;
    public FactionType Faction;

    [Header("Live State")]
    public float Health;
    public float Mana;
    public float Hunger;
    public float Stamina;
    public int Money;

    [Header("AI State")]
    public ActionType CurrentAction;
    public TacticalManeuver CurrentTactic;
    public int TargetID;
    public string TargetInfo;

    [Header("Combat Memory")]
    public int HatedEnemyID;
    public float DamageReceived;

    // [v16.0 NEW] 社交关系可视化
    [Header("Social Network")]
    public string Father;
    public string Mother;
    public string Spouse;
    public string Master;

    [Tooltip("Shows relation with current TargetID")]
    public string RelationWithTarget;
    public int AffectionWithTarget;

    // [v3.0.2 NEW] 技能与背包可视化
    [Header("Data Visualization")]
    public List<string> SkillNames = new List<string>();
    public List<string> InventoryItems = new List<string>();

    [Header(" Action")]
    public float ActionProgress;

    private EcoSimManager _manager;

    public void Init(int id, EcoSimManager manager)
    {
        EntityID = id;
        _manager = manager;
    }

    private void Update()
    {
        if (_manager == null || !_manager.AllStates.IsCreated) return;

        if (!isShow) return;

        var state = _manager.AllStates[EntityID];
        var stats = _manager.AllStats[EntityID];
        var memory = _manager.AllMemories[EntityID];

        ActionProgress = state.ActionProgress;

        EntityUID = state.EntityUID;

        Faction = stats.Faction;
        Health = state.CurrentHealth;
        Mana = state.CurrentMana;
        Hunger = state.CurrentHunger;
        Stamina = state.CurrentStamina;
        Money = state.Money;

        CurrentAction = state.CurrentAction;
        CurrentTactic = state.CurrentTactic;

        // Target Info Sync
        TargetID = state.TargetID;
        if (TargetID != -1)
        {
            if (TargetID < _manager.AllStates.Length)
            {
                var tState = _manager.AllStates[TargetID];
                TargetInfo = $"ID:{TargetID} (Dist: {Vector3.Distance(transform.position, tState.Position):F1}m)";

                // [v16.0 NEW] 实时查询与目标的社交状态
                long targetUID = tState.EntityUID;
                AffectionWithTarget = SocialGraphHelper.GetAffection(EntityUID, targetUID);

                // 简单的反查关系 (通过 UID 组合键)
                // 注意：GetRelationType 需要 Helper 支持，或者这里手动查 Map
                long key = SocialKeyHelper.GetKey(EntityUID, targetUID);
                if (_manager.GlobalSocialMap.TryGetValue(key, out SocialRecord rec))
                {
                    RelationWithTarget = rec.Type.ToString();
                }
                else
                {
                    RelationWithTarget = "Stranger";
                }
            }
        }
        else
        {
            TargetInfo = "None";
            RelationWithTarget = "N/A";
            AffectionWithTarget = 0;
        }

        // [v16.0 NEW] 核心关系显示
        Father = UIDToString(state.FatherUID);
        Mother = UIDToString(state.MotherUID);
        Spouse = UIDToString(state.SpouseUID);
        Master = UIDToString(state.MasterUID);

        HatedEnemyID = memory.PrimaryAggressorID;
        DamageReceived = memory.DamageReceived;

        // --------------------------------------------------------
        // [v3.0.2 NEW] 更新技能列表显示
        // --------------------------------------------------------
        // 为了性能，可以考虑只在 Init 或者每隔几秒更新一次，但这里为了实时性先每帧更新
        if (SkillNames.Count != stats.SkillIDs.Length)
        {
            SkillNames.Clear();
            for (int i = 0; i < stats.SkillIDs.Length; i++)
            {
                int skillID = stats.SkillIDs[i];
                // 简单的 ID -> Name 映射，实际项目中可以查 SkillDB
                string skillName = GetSkillName(skillID);
                SkillNames.Add($"[{skillID}] {skillName}");
            }
        }

        // --------------------------------------------------------
        // [v3.0.2 NEW] 更新背包列表显示
        // --------------------------------------------------------
        InventoryItems.Clear();
        int start = stats.InventoryStartIndex;
        int cap = stats.InventoryCapacity;

        if (_manager.AllInventories.IsCreated)
        {
            for (int i = 0; i < cap; i++)
            {
                var slot = _manager.AllInventories[start + i];
                if (slot.ItemID != 0)
                {
                    // 获取物品名
                    string name = "Unknown";
                    if (_manager.ItemDatabase.IsCreated && slot.ItemID < _manager.ItemIndexMap.Length)
                    {
                        name = ItemManager.Instance.GetItem(slot.ItemID).Name.ToString();
                    }
                    InventoryItems.Add($"Slot {i}: {name} x{slot.Count}");
                }
                else
                {
                    InventoryItems.Add($"Slot {i}: [Empty]");
                }
            }
        }
    }

    // 辅助方法：技能 ID 转名称 (硬编码映射，仅用于 Debug)
    // [v16.0] 辅助：将 UID 转为易读的字符串 (尝试找 Index)
    private string UIDToString(long uid)
    {
        if (uid == 0) return "None";

        // 尝试从 GlobalUIDMap 反查 Index，方便调试
        if (_manager.GlobalUIDMap.IsCreated && _manager.GlobalUIDMap.TryGetValue(uid, out int index))
        {
            return $"Unit_{index} (UID:{uid})";
        }
        return $"UID:{uid} (Dead/Gone)";
    }

    [ContextMenu("Dump All Social Relations")]
    public void DumpSocialRelations()
    {
        if (!_manager.GlobalSocialMap.IsCreated) return;

        Debug.Log($"--- Social Relations for Unit {EntityID} (UID: {EntityUID}) ---");

        // 只能遍历整个 Map (非常慢，仅用于 Debug)
        var kv = _manager.GlobalSocialMap.GetEnumerator();
        int count = 0;
        while (kv.MoveNext())
        {
            long key = kv.Current.Key;
            SocialRecord record = kv.Current.Value;

            // 解析 Key 看看是不是自己
            // Key = (SubjectUID_Hash << 32) | TargetUID_Hash ... 这种 hash 没法反解
            // 哎呀！v14.3 我们把 Key 改成了 CombinedHash，导致无法通过 Key 反推 SubjectUID 了。
            // 这意味着我们无法遍历“找出所有属于我的记录”。

            // [修正]: 如果是 v14.2 之前的 (Index << 32 | TargetIndex)，我们可以解析高位。
            // 但 v14.3 改为 UID Hash 后，的确无法遍历了。

            // [替代方案]: 只能利用 Record 中的 TargetEntityUID，
            // 我们可以遍历所有 Entity，查 GetAffection(MyUID, TheirUID)。

            // 让我们遍历前 100 个单位试试
            // 这种 Debug 方式比较低效，但在 DOTS HashMap 设计下也只能这样。
        }

        // 替代实现：扫描当前存活的所有单位
        for (int i = 0; i < _manager.entityCount; i++)
        {
            if (i == EntityID) continue;
            var otherState = _manager.AllStates[i];
            long otherUID = otherState.EntityUID;

            // 查好感
            long key = SocialKeyHelper.GetKey(EntityUID, otherUID);
            if (_manager.GlobalSocialMap.TryGetValue(key, out SocialRecord rec))
            {
                if (rec.Affection != 0 || rec.Type != SocialRelationType.None)
                {
                    Debug.Log($"-> With Unit {i}: {rec.Type}, Affection: {rec.Affection}");
                    count++;
                }
            }
        }
        Debug.Log($"--- Found {count} relations ---");
    }


    private string GetSkillName(int id)
    {
        switch (id)
        {
            case 0: return "Basic Attack";
            case 1: return "Fireball";
            case 2: return "Whirlwind";
            case 3: return "Dash";
            case 4: return "Heal";
            case 5: return "Magic Bullet";
            default: return "Unknown";
        }
    }

#if UNITY_EDITOR
    void OnDrawGizmos()
    {
        // 检查当前选中的物体是否包含我自己
        if (Selection.Contains(gameObject))
        {
            if (!isShow)
            {
                isShow = true;
                OnSelected(); // 触发选中逻辑
            }
        }
        else
        {
            if (isShow)
            {
                isShow = false;
                OnDeselected(); // 触发取消选中逻辑
            }
        }
    }
#endif

    void OnSelected()
    {
        Debug.Log(gameObject.name + " 被选中了！");
    }

    void OnDeselected()
    {
        Debug.Log(gameObject.name + " 取消选中了！");
    }
}
