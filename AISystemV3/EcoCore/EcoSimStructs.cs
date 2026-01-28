using System;
using Unity.Collections;
using Unity.Mathematics;

namespace EcoSim
{
    // ===================================================================================
    // ENUMS
    // ===================================================================================
    public enum ActionType : byte
    {
        Idle = 0,
        Combat = 3,
        Dead = 6,
        // [v2.2 Update] 生活状态细分
        GoToSleep = 10,   // 正在回家路上
        Sleep = 11,       // 正在睡觉

        GoToEat = 12,     // 去餐厅
        EatAtRestaurant = 13, // 在餐厅吃 (原 Eat 改名以区分)

        GoToWork = 14,
        Work = 15,

        Adventure = 16,
        Queueing = 17,

        GoToHarvest = 18,
        Harvest = 19,

        // [v3.2 NEW] 交易与消费
        GoToShop = 20,    // 去商店
        Trade = 21,       // 正在交易 (买/卖)
                          // [v10.0 NEW] 战略指令
        CommandAttackMove = 30, // 进攻坐标 (A-Click: 移动并攻击沿途敌人)
        CommandOccupy = 31,     // 占领坐标 (移动到点 -> 读条/驻扎 -> 完成)
        CommandDefend = 32,      // 防御坐标 (坚守阵地，追击敌人后会返回)

        // [v13.0 NEW] 社交行为
        WaitingForSocial = 40,  // 请求社交/等待回应 (看着对方)
        Socializing = 41,       // 正在社交 (聊天/互动中)
        Following = 42          // 跟随模式 (用于亲子/师徒)
    }

    public enum FactionType : byte
    {
        Neutral = 0,
        Human = 1,
        Orc = 2,
        Undead = 3,
        Zone=4,
    }

    public enum TacticalManeuver : byte
    {
        None = 0,
        Charge = 1,   // 直线冲锋 (近战追击)
        Kite = 2,     // 风筝/后撤 (远程保命)
        Orbit = 3,    // 绕圈/侧翼 (近战缠斗)
        Chase = 4,    // 追击 (远程拉近距离)
        Retreat = 5,  // 彻底逃跑 (战略撤退)
        SeekAlly = 6  // 寻找队友 (尚未实现)
    }

    public enum SkillMainType : byte
    {
        None = 0,
        Active,
        Passive,
    }
    public enum SkillCategory : byte
    {
        Damage = 0,
        Heal=1,
        Buff = 2,
        Debuff = 3,
        Evasion = 4
    }

    public enum SkillAttackType : byte
    {
        Melee = 0,
        Ranged = 1
    }

    public enum DamageCheckType : byte
    {
        TargetSingle = 0,
        SelfRadius = 1,
        SelfCone = 2,
        SelfRect = 3,
        TargetRadius = 4
    }

    public enum BuffType : byte
    {
        None=0,
        Single=1,
        Continuous,
    }

    public enum BuffSubType : byte
    {
        None=0,
        Increase,
        Decrease,
    }

    // [v2.1 NEW] 建筑类型
    public enum BuildingType : byte
    {
        House = 0,      // 住房 (休息/恢复体力)
        Workplace = 1,  // 工作处 (赚工资)
        Restaurant = 2, // 餐厅 (花费工资/高效回饥饿)
        Shop = 3        // 商店 (买卖物品)
    }

    // [v2.1 NEW] 资源类型
    public enum ResourceType : byte
    {
        Tree = 0,
        Ore = 1,
        Herb = 2
    }

    // [v3.1 NEW] 物品主类型
    public enum ItemType : byte
    {
        None = 0,
        Consumable = 1, // 消耗品
        Material = 2,   // 材料
        Equipment = 3,  // 装备
        Quest = 4       // 任务物品
    }

    // [v3.1 NEW] 物品次类型
    public enum ItemSubType : byte
    {
        None = 0,
        Potion = 1,
        Mana=2,
        Stamina=3,
        Food = 4,
        Wood = 10,
        Ore,
        Herb,
        Weapon = 100,
        Armor,
    }

    // [v3.1 NEW] 稀有度
    public enum ItemRarity : byte
    {
        Common = 0,
        Uncommon = 1,
        Rare = 2,
        Epic = 3,
        Legendary = 4
    }

    // [v9.0 NEW] 装备槽位定义 (13个部位)
    public enum EquipSlot : byte
    {
        None = 0,
        Weapon = 1,
        Artifact1 = 2, Artifact2 = 3, Artifact3 = 4,
        Head = 5,
        UpperBody = 6,
        LowerBody = 7,
        Shoes = 8,
        Necklace = 9,
        Ring1 = 10, Ring2 = 11,
        Bangle1 = 12, Bangle2 = 13
    }

    // [v3.1 NEW] 物品约束 (位掩码)
    [Flags]
    public enum ItemFlags : byte
    {
        None = 0,
        Storable = 1 << 0,  // 可存仓库
        Tradeable = 1 << 1, // 可交易
        Destructible = 1 << 2, // 可删除
        Shop=1<<3,//可出售商店
        Mark=1<<4,//可等级市场
    }

    // [v16.0 NEW] 记忆类型定义
    public enum MemoryType : int
    {
        None = 0,
        Combat = 1,       // 战斗记忆 (被谁打了, 打了谁)
        Social = 2,       // 社交记忆 (谁对我好, 谁侮辱了我)
        Economic = 3,     // 经济记忆 (哪里东西便宜, 哪里能打工)
        Location = 4,     // 地点记忆 (资源点, 危险区域)
        Event = 5         // 特殊事件 (参加了婚礼, 目睹了死亡)
    }


    // [v16.2 NEW] 宏观战略 (决定距离和目标点性质)
    public enum CombatStrategy : byte
    {
        Assault = 0,    // 强袭 (贴脸)
        Skirmish = 1,   // 游击 (射程边缘)
        Kite = 2,       // 风筝 (反向拉开)
        Turtle = 3,     // 龟缩 (原地/微调)
        Intercept = 4,  // 拦截 (预判)
        Bait = 5        // 诱敌 (进退切换)
    }

    // [v16.2 NEW] 微观走位 (决定路径几何形状)
    public enum MovementPattern : byte
    {
        Linear = 0,      // 直线 (最快)
        Orbit = 1,       // 环绕 (标准圆)
        ZigZag = 2,      // 之字形 (高频横移)
        Pendulum = 3,    // 钟摆 (扇形横移)
        Spiral = 4,      // 螺旋 (进/出)
        Hook = 5,        // 侧切 (末端变向)
        Chaos = 6        // 随机噪点
    }


    /// <summary>
    /// [v14.0 NEW] 社交交互类型
    /// </summary>
    public enum SocialInteractionType : byte
    {
        None = 0,
        Chat = 1,           // 闲聊 (+好感)
        Joke = 2,           // 讲笑话 (大幅+好感 或 小幅-好感)
        Gift = 3,           // 送礼 (根据价值+好感)
        Insult = 4,         // 侮辱 (-好感)

        AskForFriend = 10,  // 请求结交
        AskForDate = 11,    // 请求约会
        ConfessLove = 12,   // 表白 (成为恋人)
        Propose = 13,       // 求婚 (成为夫妻)

        BreakUp = 20,       // 分手/绝交
        Divorce = 21,       // 离婚

        // 特殊
        Apprentice = 30     // 拜师
    }

    // [v12.0 NEW] 社交关系类型
    public enum SocialRelationType : byte
    {
        None = 0,
        Father = 1,     // 唯一
        Mother = 2,     // 唯一
        Child = 3,      // 多个
        Husband = 4,    // 唯一
        Wife = 5,       // 唯一
        Master = 6,     // 唯一
        Apprentice = 7, // 多个
        Friend = 8,     // 多个
        Lover = 9,      // 多个
        Enemy = 10      // 多个
    }


    // [v17.0 NEW] 性格特质标签 (Bitmask)
    [System.Flags]
    public enum PersonalityTrait : int
    {
        None = 0,

        // --- 战斗特质 ---
        Vengeful = 1 << 0,   // 记仇：仇恨记忆衰减极慢，优先攻击仇人
        Coward = 1 << 1,   // 懦弱：极易逃跑，受击时恐惧倍增
        Berserker = 1 << 2,   // 狂暴：血越少越猛，免疫恐惧
        Tactician = 1 << 3,   // 战术家：更倾向于使用复杂走位 (Flank/Trap)

        // --- 社交特质 ---
        Loner = 1 << 4,   // 独狼：厌恶社交，喜欢独自行动
        Charismatic = 1 << 5,// 魅力：容易交朋友，容易被选为队长
        Loyal = 1 << 6,   // 忠诚：优先保护队友/配偶，不轻易背叛
        Cruel = 1 << 7,   // 残忍：喜欢侮辱敌人，喜欢补刀

        // --- 生活特质 ---
        Workaholic = 1 << 8, // 工作狂：Diligence 极高，忍受低体力
        Glutton = 1 << 9,   // 贪吃：饿得快，钱优先买吃的
        Minimalist = 1 << 10 // 极简：存不住钱，或者是欲望低？(待定)
    }

    // [v21.0 REFACTOR] 物理受击状态重定义.
    public enum PhysicsState : byte
    {
        None = 0,       // 正常受控
        Grounded = 1,   // 正常贴地 (同 None，但在某些逻辑区分)

        Sliding = 2,    // [击退] 地面滑行 (高阻尼，无重力，受NavMesh约束)
        Launched = 3,   // [击飞] 抛射/爆炸 (低阻尼，有重力，无视NavMesh)
        Floating = 4,   // [浮空] 反重力悬停 (零重力，速度归零，时间结束后转为Launched)
        Knockdown = 5   // [击倒] 原地无法行动 (速度清零)
    }

    // [v19.0 NEW] 物理力场类型 (用于区分阻尼和叠加方式)
    public enum ForceType : byte
    {
        None=0,
        Impulse = 1,    // 瞬间冲击 (击退/击飞) - 衰减快
        Continuous = 2, // 持续推力 (风/传送带) - 不衰减
        Attraction = 3, // 引力/斥力 (黑洞) - 基于距离
        Gravity = 4     // 重力 - 仅垂直
    }

    public enum UnitData : int
    {
        MaxHealth = 1,
        MaxMana,
        MaxStamina,
        MaxHunger,
        Defense,
        BasePower,
        MoveSpeed,
        BaseStr,
        BaseVit,
        BaseDex,
        BaseInt,
        BaseCriticalHit,
        BaseCriticalHitDef,
        BaseCriticalHitRate,
        BasePd1,
        BasePd2,
        BasePd3,
        BasePd4,
        BasePd5,
        BasePd6,
        BasePd7,
        BasePd8,


        Eq_MaxHealth = 100,
        Eq_MaxMana,
        Eq_MaxStamina,
        Eq_MaxHunger,
        Eq_Defense,
        Eq_BasePower,
        Eq_MoveSpeed,
        Eq_BaseStr,
        Eq_BaseVit,
        Eq_BaseDex,
        Eq_BaseInt,
        Eq_BaseCriticalHit,
        Eq_BaseCriticalHitDef,
        Eq_BaseCriticalHitRate,
        Eq_BasePd1,
        Eq_BasePd2,
        Eq_BasePd3,
        Eq_BasePd4,
        Eq_BasePd5,
        Eq_BasePd6,
        Eq_BasePd7,
        Eq_BasePd8,

        Buff_MaxHealth = 200,
        Buff_MaxMana,
        Buff_MaxStamina,
        Buff_MaxHunger,
        Buff_Defense,
        Buff_BasePower,
        Buff_MoveSpeed,
        Buff_BaseStr,
        Buff_BaseVit,
        Buff_BaseDex,
        Buff_BaseInt,
        Buff_BaseCriticalHit,
        Buff_BaseCriticalHitDef,
        Buff_BaseCriticalHitRate,
        Buff_BasePd1,
        Buff_BasePd2,
        Buff_BasePd3,
        Buff_BasePd4,
        Buff_BasePd5,
        Buff_BasePd6,
        Buff_BasePd7,
        Buff_BasePd8,

        Item_MaxHealth = 300,
        Item_MaxMana,
        Item_MaxStamina,
        Item_MaxHunger,
        Item_Defense,
        Item_BasePower,
        Item_MoveSpeed,
        Item_BaseStr,
        Item_BaseVit,
        Item_BaseDex,
        Item_BaseInt,
        Item_BaseCriticalHitDef,
        Item_BaseCriticalHit,
        Item_BaseCriticalHitRate,
        Item_BasePd1,
        Item_BasePd2,
        Item_BasePd3,
        Item_BasePd4,
        Item_BasePd5,
        Item_BasePd6,
        Item_BasePd7,
        Item_BasePd8,

        Lv_MaxHealth = 400,
        Lv_MaxMana,
        Lv_MaxStamina,
        Lv_MaxHunger,
        Lv_Defense,
        Lv_BasePower,
        Lv_MoveSpeed,
        Lv_BaseStr,
        Lv_BaseVit,
        Lv_BaseDex,
        Lv_BaseInt,
        Lv_BaseCriticalHit,
        Lv_BaseCriticalHitDef,
        Lv_BaseCriticalHitRate,
        Lv_BasePd1,
        Lv_BasePd2,
        Lv_BasePd3,
        Lv_BasePd4,
        Lv_BasePd5,
        Lv_BasePd6,
        Lv_BasePd7,
        Lv_BasePd8,

        Dm_MaxHealth = 500,
        Dm_MaxMana,
        Dm_MaxStamina,
        Dm_MaxHunger,
        Dm_Health = 500,
        Dm_Mana,
        Dm_Stamina,
        Dm_Hunger,
        Dm_Defense,
        Dm_BasePower,
        Dm_MoveSpeed,
        Dm_BaseStr,
        Dm_BaseVit,
        Dm_BaseDex,
        Dm_BaseInt,
        Dm_BaseCriticalHit,
        Dm_BaseCriticalHitDef,
        Dm_BaseCriticalHitRate,
        Dm_BasePd1,
        Dm_BasePd2,
        Dm_BasePd3,
        Dm_BasePd4,
        Dm_BasePd5,
        Dm_BasePd6,
        Dm_BasePd7,
        Dm_BasePd8,
    }


    // ===================================================================================
    // struct
    // ===================================================================================

    // [v9.4 UPDATE] 通用物品实例数据
    // 适用于：装备、药水、材料等所有动态物品
    public struct EquipmentInstanceData
    {
        public long UID;
        public int ItemID;
        public int MaxStack;
        public float Dura;
        public float MaxDura;

        // 随机词条 (Fix)
        public FixedList64Bytes<int> FixIDs;
        public FixedList64Bytes<int> FixParams;

        // 最终数值 (对于药水，这里存的就是实际回血量；对于装备，就是攻击力)
        public FixedList128Bytes<int> FinalValueIDs;
        public FixedList128Bytes<int> FinalValueParams;
    }

    // [v9.1 NEW] 装备变更指令
    public struct EquipmentChangeCommand
    {
        public int EntityIndex;
        public long ItemUID;   // 0 表示仅脱下
        public EquipSlot Slot;
        public bool IsUnequip; // true=脱下, false=穿上
    }

    // [v12.0 NEW] 社交记录 (存入 Map 的值)
    public struct SocialRecord
    {
        public long TargetEntityUID;      // 对方是谁
        public SocialRelationType Type; // 关系类型
        public int Affection;           // 好感度 (-255 ~ 255)
    }


    /// <summary>
    /// [v14.0 NEW] 社交事件 (用于 Job -> MainThread 通讯)
    /// AI 在 DecisionJob/ActionJob 中产生此事件，SocialResolutionJob 消费此事件并更新 Map
    /// </summary>
    public struct SocialInteractionEvent
    {
        public int InitiatorIndex;  // 发起者当前 Index (用于快速定位 State)
        public long InitiatorUID;   // 发起者 UID (用于双重校验)

        public int TargetIndex;     // 目标当前 Index
        public long TargetUID;      // 目标 UID (核心校验依据)

        public SocialInteractionType InteractionType;
        public int ValueParam;      // 参数 (如: 礼物ID, 或者直接的好感度变化值)

        // 可选：记录发生地点或时间
        public float Timestamp;
    }
    /// <summary>
    //配置指南:
    //击退: UpliftModifier = 0, InflictStatus = None(默认触发 Sliding) 或 Sliding(显式指定硬直时间)。
    //击飞: UpliftModifier > 0 (如 0.5), InflictStatus = None(默认触发 Launched)。
    //浮空: UpliftModifier > 0 (给个初速度), InflictStatus = Floating, StatusDuration = 2.0。
    //击倒: ImpactForce = 0 (或者很小), InflictStatus = Knockdown, StatusDuration = 3.0。
    /// </summary>
    public struct SkillData
    {
        public int ID;
        public long UID;
        public SkillMainType MainType;
        public SkillCategory Category;
        public SkillAttackType AttackType;
        public DamageCheckType CheckType;

        // 消耗与数值
        public float ManaCost;
        public float CooldownTime;
        public int HitNum; //几个实体
        public int DmgNum; //伤害几次
        public FixedList128Bytes<int> DmgID;  //对应 UnitData
        public FixedList128Bytes<int> DmgParam;        // 物品数值 (如回血量、攻击力)

        // 智能走位参数
        public float MinRange;
        public float MaxRange;

        // AoE 参数
        public float EffectRadius;
        public float EffectAngle;
        public float2 EffectRectSize;

        public FixedList64Bytes<int> BuffID;

        // 投射物参数
        public bool IsHoming;//是否追踪
        public float ProjectileSpeed;
        public float MaxLifeTime;
        public float TurnRate;
        public float3 LocalSize;

        // [v19.0 -> v21.2 UPDATE] 物理效果配置
        public ForceType PhysicsForceType; // 力场类型 (Impulse=击退/飞, Attraction=吸附)

        public float ImpactForce;          // 力的大小 (如 20.0f)

        // [关键] 升力系数
        // > 0 : 产生垂直分量，触发 Launched (击飞)
        // = 0 : 纯水平分量，触发 Sliding (击退)
        public float UpliftModifier;

        public float EffectRadiusPhysics;  // 物理影响半径

        // 状态效果 (用于 Floating 和 Knockdown)
        public PhysicsState InflictStatus; // 命中附加状态: None, Floating, Knockdown
        public float StatusDuration;       // 状态持续时间 (浮空时间 / 倒地时间 / 滑行硬直)

        // 特效 ID
        public int LaunchEffectID;
        public int HitEffectID;
    }

    public struct BuffData
    {
        public int ID;
        public long UID;
        public BuffType BType;
        public BuffSubType BSubType;
        public float BuffTime;//单次的时候默认是1,持续的时候代表间隔时间
        public float CooldownTime;

        // [v8.2 NEW] 堆叠参数
        public bool IsStackable;    // 是否可堆叠
        public int MaxStack;        // 最大层数 (默认为 1)

        public FixedList128Bytes<int> ValueID;  //对应 UnitData
        public FixedList128Bytes<int> ValueParam;        // 物品数值 (如回血量、攻击力)
        public int BuffEffectID;
    }

    // [v7.0 NEW] Buff 运行时数据
    public struct BuffRuntimeData
    {
        public int BuffID;       // 对应的 BuffData ID
        public long UID;         // [v8.0 NEW] Buff实例唯一ID (通常继承自来源 Item/Skill 的 UID)
        public float Timer;      // 剩余持续时间
        public float TickTimer;  // 周期跳字计时器 (用于持续性 Buff)
        public int SourceID;     // 施加者 ID (用于伤害结算归属)
        // [v8.2 NEW] 当前层数
        public int StackCount;
    }

    public struct EntityCombatMemory
    {
        public bool IsActive;
        public int PrimaryAggressorID;
        public float DamageReceived;
        public float LastHitTime;

        public void RegisterHit(int attackerID, float damage, float time)
        {
            IsActive = true;
            if (attackerID != PrimaryAggressorID)
            {
                if (damage > DamageReceived * 0.5f || PrimaryAggressorID == -1)
                {
                    PrimaryAggressorID = attackerID;
                    DamageReceived = damage;
                }
            }
            else
            {
                DamageReceived += damage;
            }
            LastHitTime = time;
        }

        public void Clear()
        {
            IsActive = false;
            PrimaryAggressorID = -1;
            DamageReceived = 0;
            LastHitTime = 0;
        }
    }

    public struct EntityStats
    {
        public FactionType Faction;

        public int UnitID;
        public long UnitUID;
        public int UnitClass;//职业
        public int UnitSex;//性别
        public int UnitAge;//年龄
        public int UnitMaxAge;//最大存活年龄
        public int UnitLevel;
        //========基础Start======
        public float MaxHealth { get; set; }
        public float MaxMana { get; set; }
        public float MaxStamina { get; set; }
        public float MaxHunger { get; set; }
        public float Defense { get; set; }
        public float BasePower { get; set; }
        public float MoveSpeed { get; set; }

        public float BaseStr { get; set; }
        public float BaseVit { get; set; }
        public float BaseDex { get; set; }
        public float BaseInt { get; set; }

        public float BaseCriticalHit { get; set; }

        public float BaseCriticalHitDef { get; set; }
        public float BaseCriticalHitRate { get; set; }

        public float BasePd1 { get; set; }
        public float BasePd2 { get; set; }
        public float BasePd3 { get; set; }
        public float BasePd4 { get; set; }
        public float BasePd5 { get; set; }
        public float BasePd6 { get; set; }
        public float BasePd7 { get; set; }
        public float BasePd8 { get; set; }
        //========基础End======

        //========装备Start======
        public float Eq_MaxHealth { get; set; }
        public float Eq_MaxMana { get; set; }
        public float Eq_MaxStamina { get; set; }
        public float Eq_MaxHunger { get; set; }
        public float Eq_Defense { get; set; }
        public float Eq_BasePower { get; set; }
        public float Eq_MoveSpeed { get; set; }
        public float Eq_BaseStr { get; set; }
        public float Eq_BaseVit { get; set; }
        public float Eq_BaseDex { get; set; }
        public float Eq_BaseInt { get; set; }
        public float Eq_BaseCriticalHit { get; set; }

        public float Eq_BaseCriticalHitDef { get; set; }
        public float Eq_BaseCriticalHitRate { get; set; }
        public float Eq_BasePd1 { get; set; }
        public float Eq_BasePd2 { get; set; }
        public float Eq_BasePd3 { get; set; }
        public float Eq_BasePd4 { get; set; }
        public float Eq_BasePd5 { get; set; }
        public float Eq_BasePd6 { get; set; }
        public float Eq_BasePd7 { get; set; }
        public float Eq_BasePd8 { get; set; }
        //========装备End======

        //========Buff Start======
        public float Buff_MaxHealth { get; set; }
        public float Buff_MaxMana { get; set; }
        public float Buff_MaxStamina { get; set; }
        public float Buff_MaxHunger { get; set; }
        public float Buff_Defense { get; set; }
        public float Buff_BasePower { get; set; }
        public float Buff_MoveSpeed { get; set; }
        public float Buff_BaseStr { get; set; }
        public float Buff_BaseVit { get; set; }
        public float Buff_BaseDex { get; set; }
        public float Buff_BaseInt { get; set; }
        public float Buff_BaseCriticalHit { get; set; }

        public float Buff_BaseCriticalHitDef { get; set; }
        public float Buff_BaseCriticalHitRate { get; set; }
        public float Buff_BasePd1 { get; set; }
        public float Buff_BasePd2 { get; set; }
        public float Buff_BasePd3 { get; set; }
        public float Buff_BasePd4 { get; set; }
        public float Buff_BasePd5 { get; set; }
        public float Buff_BasePd6 { get; set; }
        public float Buff_BasePd7 { get; set; }
        public float Buff_BasePd8 { get; set; }
        //========Buff End======

        //========道具Start======
        public float Item_MaxHealth { get; set; }
        public float Item_MaxMana { get; set; }
        public float Item_MaxStamina { get; set; }
        public float Item_MaxHunger { get; set; }
        public float Item_Defense { get; set; }
        public float Item_BasePower { get; set; }
        public float Item_MoveSpeed { get; set; }
        public float Item_BaseStr { get; set; }
        public float Item_BaseVit { get; set; }
        public float Item_BaseDex { get; set; }
        public float Item_BaseInt { get; set; }
        public float Item_BaseCriticalHit { get; set; }

        public float Item_BaseCriticalHitDef { get; set; }
        public float Item_BaseCriticalHitRate { get; set; }
        public float Item_BasePd1 { get; set; }
        public float Item_BasePd2 { get; set; }
        public float Item_BasePd3 { get; set; }
        public float Item_BasePd4 { get; set; }
        public float Item_BasePd5 { get; set; }
        public float Item_BasePd6 { get; set; }
        public float Item_BasePd7 { get; set; }
        public float Item_BasePd8 { get; set; }
        //========道具End======

        //========自身成长Start======
        public float Lv_MaxHealth { get; set; }
        public float Lv_MaxMana { get; set; }
        public float Lv_MaxStamina { get; set; }
        public float Lv_MaxHunger { get; set; }
        public float Lv_Defense { get; set; }
        public float Lv_BasePower { get; set; }
        public float Lv_MoveSpeed { get; set; }
        public float Lv_BaseStr { get; set; }
        public float Lv_BaseVit { get; set; }
        public float Lv_BaseDex { get; set; }
        public float Lv_BaseInt { get; set; }
        public float Lv_BaseCriticalHit { get; set; }
        public float Lv_BaseCriticalHitDef { get; set; }
        public float Lv_BaseCriticalHitRate { get; set; }
        public float Lv_BasePd1 { get; set; }
        public float Lv_BasePd2 { get; set; }
        public float Lv_BasePd3 { get; set; }
        public float Lv_BasePd4 { get; set; }
        public float Lv_BasePd5 { get; set; }
        public float Lv_BasePd6 { get; set; }
        public float Lv_BasePd7 { get; set; }
        public float Lv_BasePd8 { get; set; }
        //========自身成长End======


        //========最终 Start======
        public float Pub_MaxHealth => MaxHealth + Eq_MaxHealth + Buff_MaxHealth + Item_MaxHealth+ Lv_MaxHealth;
        public float Pub_MaxMana => MaxMana + Eq_MaxMana + Buff_MaxMana + Item_MaxMana+ Lv_MaxMana;
        public float Pub_MaxStamina => MaxStamina + Eq_MaxStamina + Buff_MaxStamina + Item_MaxStamina+ Lv_MaxStamina;
        public float Pub_MaxHunger => MaxHunger + Eq_MaxHunger + Buff_MaxHunger + Item_MaxHunger+ Lv_MaxHunger;
        public float Pub_Defense => Defense + Eq_Defense + Buff_Defense + Item_Defense+ Lv_Defense;
        public float Pub_BasePower => BasePower + Eq_BasePower + Buff_BasePower + Item_BasePower+ Lv_BasePower;
        public float Pub_MoveSpeed => MoveSpeed + Eq_MoveSpeed + Buff_MoveSpeed + Item_MoveSpeed+ Lv_MoveSpeed;
        public float Pub_BaseStr => BaseStr + Eq_BaseStr + Buff_BaseStr + Item_BaseStr+ Lv_BaseStr;
        public float Pub_BaseVit => BaseVit + Eq_BaseVit + Buff_BaseVit + Item_BaseVit+ Lv_BaseVit;
        public float Pub_BaseDex => BaseDex + Eq_BaseDex + Buff_BaseDex + Item_BaseDex+ Lv_BaseDex;
        public float Pub_BaseInt => BaseInt + Eq_BaseInt + Buff_BaseInt + Item_BaseInt + Lv_BaseInt;
        public float Pub_BaseCriticalHit => BaseCriticalHit + Eq_BaseCriticalHit + Buff_BaseCriticalHit + Item_BaseCriticalHit + Lv_BaseCriticalHit;
        public float Pub_BaseCriticalHitDef => BaseCriticalHitDef + Eq_BaseCriticalHitDef + Buff_BaseCriticalHitDef + Item_BaseCriticalHitDef + Lv_BaseCriticalHitDef;
        public float Pub_BaseCriticalHitRate => BaseCriticalHitRate + Eq_BaseCriticalHitRate + Buff_BaseCriticalHitRate + Item_BaseCriticalHitRate + Lv_BaseCriticalHitRate;
        public float Pub_BasePd1 => BasePd1 + Eq_BasePd1 + Buff_BasePd1 + Item_BasePd1 + Lv_BasePd1;
        public float Pub_BasePd2 => BasePd2 + Eq_BasePd2 + Buff_BasePd2 + Item_BasePd2 + Lv_BasePd2;
        public float Pub_BasePd3 => BasePd3 + Eq_BasePd3 + Buff_BasePd3 + Item_BasePd3 + Lv_BasePd3;
        public float Pub_BasePd4 => BasePd4 + Eq_BasePd4 + Buff_BasePd4 + Item_BasePd4 + Lv_BasePd4;
        public float Pub_BasePd5 => BasePd5 + Eq_BasePd5 + Buff_BasePd5 + Item_BasePd5 + Lv_BasePd5;
        public float Pub_BasePd6 => BasePd6 + Eq_BasePd6 + Buff_BasePd6 + Item_BasePd6 + Lv_BasePd6;
        public float Pub_BasePd7 => BasePd7 + Eq_BasePd7 + Buff_BasePd7 + Item_BasePd7 + Lv_BasePd7;
        public float Pub_BasePd8 => BasePd8 + Eq_BasePd8 + Buff_BasePd8 + Item_BasePd8 + Lv_BasePd8;
        //========最终 End======

        // [v2.0 Update] 性格特征 (0.0 ~ 1.0)
        public float Aggressiveness;    // 好战性: 影响战斗欲望和追击距离
        public float Diligence;         // 勤奋度: 影响工作评分和被打断后的恢复意愿
        public float Greed;             // 贪婪: 影响拾取物品和交易的权重 (预留)
        public float SurvivalInstinct;  // 生存本能: 影响逃跑阈值和喝药频率

        // [v17.0 NEW] 扩展性格维度 (0.0 ~ 1.0)
        public float Sociality;    // 社交性：决定结交频率、组队倾向
        public float Honor;        // 荣誉感：决定是否偷袭、是否救人、是否遵守规则
        public float Stability;    // 情绪稳定性：决定面对压力(饥饿/战斗)时的行为方差
        public float Curiosity;    // 好奇心：决定探索半径、对新事物的兴趣

        // [v17.0 NEW] 特质掩码
        public int TraitsMask;     // 存储 PersonalityTrait 位

        public int InventoryStartIndex;
        public int InventoryCapacity;

        public FixedList512Bytes<int> SkillIDs;
        // [v8.0 NEW] 技能实例 UID (与 SkillIDs 平行对应)
        // 用于区分同一技能的不同来源 (如：自带的火球术 vs 装备赋予的火球术)
        public FixedList4096Bytes<long> SkillUIDs;
        public int DropID;
    }

    public struct EntityState
    {
        public long EntityUID;
        public float CurrentHealth;
        public float CurrentMana;
        public float CurrentStamina;
        public float CurrentHunger;
        public int Money;

        public float3 Position;
        public float3 Rotation;
        public float3 Direction;
        public float3 TargetPosition;
        public float3 HomePosition;

        public ActionType CurrentAction;
        public TacticalManeuver CurrentTactic;
        public int TargetID;
        public int FocusTargetID;


        // [v18.0] 玩家控制与物理状态
        public bool IsPlayerControlled;
        public bool IsFlying;           // 飞行模式开关
        public float VerticalVelocity;  // Y轴速度 (用于跳跃/坠落)

        // 玩家输入缓存
        public float3 PlayerInputDirection; // 3D 向量
        public bool PlayerInputJump;        // 跳跃/上升键
        public bool PlayerInputCrouch;      // 下蹲/下降键
        public bool PlayerInputAttack;

        // [v19.0] 物理系统核心数据
        public PhysicsState PhysState;
        public float PhysStateTimer; // 状态持续时间 (如击倒2秒)

        // 累积的外力向量 (Velocity Accumulator)
        // 我们不再只用一个 ExternalVelocity，而是将其拆分以便分别处理
        public float3 ExternalForce;      // 当前帧受到的总力 (会每帧清零)
        public float3 AccumulatedVelocity;// 累积的惯性速度 (会随阻尼衰减)

        // 质量 (影响受力效果，默认1.0)
        public float Mass;

        // 标记：是否免疫控制 (霸体)
        public bool IsSuperArmor;


        public int SelectedSkillIndex;
        public FixedList512Bytes<float> SkillCooldowns;

        public int ActiveItemSlot;
        public float ItemUseTimer;
        public bool IsAttacking;
        public float LastCombatTime;
        public float NextThreatEvalTime;
        public float ActionProgress;
        public float NextDecisionTime;

        // ==========================================
        // [NEW] 上下文记忆槽 (Context Memory Slots)
        // ==========================================
        public bool HasMemory;              // 是否有挂起的记忆
        public ActionType SavedAction;      // 记忆的行为 (如: Work)
        public int SavedTargetID;           // 记忆的目标ID
        public float3 SavedTargetPosition;  // 记忆的目标位置 (重要: 资源点是静止的)
        public float SavedProgress;         // 记忆的进度 (挖矿挖了一半)

        // 用于判断记忆是否过期的简单时间戳（可选，防止恢复10分钟前的行为）
        public float MemoryTimestamp;
        public float TacticalParam;
        public byte TeleportMode;

        public int OccupiedBuildingID;

        public int ReservedSlotIndex;

        // [v16.2 NEW] 战斗行为状态
        public CombatStrategy CurrentStrategy;
        public MovementPattern CurrentMovePattern;

        // 战术辅助变量 (复用性设计)
        public float CombatTimer;     // 通用计时器 (用于正弦波/阶段切换)
        public int StrafeDir;         // 侧移方向: 1 或 -1
        public float MovePhase;       // 0.0~1.0, 用于 Hook/Bait 的阶段插值


        //各种行为独立计时
        public float AutoGTime1;
        public float AutoGTime2;
        public float DiedGTime;

        // [v13.0 NEW] 上次社交时间 (避免话痨)
        public float LastSocialTime;

        // [v8.0 UPDATE] 物品独立冷却系统 (改为存储 UID)
        public FixedList512Bytes<long> ItemCoolDownUIDs;
        public FixedList512Bytes<float> ItemCoolDownTimers;

        // [v8.0 UPDATE] 技能冷却 (改为存储 UID)
        // 注意：原先是根据 Index 存储，现在为了精确控制，我们显式存储 UID
        public FixedList512Bytes<long> SkillCoolDownUIDs;
        public FixedList512Bytes<float> SkillCoolDownTimers;

        // [v7.0 NEW] 物品公共冷却 (防止瞬间连续吃药)
        public float ItemGlobalCooldown;

        // [v8.0 UPDATE] 运行时 Buff 列表 (已在 BuffRuntimeData 中包含 UID)
        public FixedList512Bytes<BuffRuntimeData> ActiveBuffs;

        // [v9.0 NEW] 已穿戴装备的 UID 列表
        // 索引对应 EquipSlot 枚举 (0号位不用，长度设为 14)
        public FixedList128Bytes<long> EquippedUIDs;

        public long FatherUID;
        public long MotherUID;
        public long SpouseUID;  // 配偶
        public long MasterUID;  // 师傅
    }

    public struct AttackEvent
    {
        public int AttackerID;
        public int TargetID;
        public float Damage;
        public FixedList128Bytes<int> DmgID;  //对应 UnitData
        public FixedList128Bytes<int> DmgParam;        // 物品数值 (如回血量、攻击力)
        public bool IsRanged;
        // [v8.1 NEW] 来源技能信息 (用于施加 Buff)
        public int SourceSkillID;   // 技能配置ID (0 = 普攻/无技能)
        public long SourceSkillUID; // 技能实例UID

        // [v19.0] 物理参数传递
        public float3 ImpactVec;    // 推力向量 (方向 * 力度)
        public PhysicsState Status; // 附加状态
        public float StatusTime;
    }

    public struct ProjectileSpawnEvent
    {
        public int AttackerID;
        public int TargetID;
        public int SkillID;
        public long SkillUID; // [v8.1 NEW]
        public float BaseDamage;
        public float3 StartPos;
        public float3 TargetPos;
    }

    // [v2.1 NEW] 建筑数据
    public struct BuildingData
    {
        public int ID;
        public BuildingType Type;
        public FactionType OwnerFaction; // 归属种族
        public float3 Position;
        public float Radius;             // 建筑占地半径

        public int MaxCapacity;          // 最大容纳人数
        public int SlotStartIndex;
        public int CurrentOccupants;     // 当前人数 (需要在 Job 中原子更新)

        // 经济参数
        public int EntryCost;            // 进入花费 (吃饭/住宿费)
        public int HourlyWage;           // 工资 (仅工作处有效)
        public float CostTime;           // 消耗时间
    }


    // [v2.1 NEW] 资源节点数据
    public struct ResourceNode
    {
        public int ID;
        public ResourceType Type;
        public float3 Position;
        public int Value;        // 采集价值
        public int AmountLeft;   // 剩余数量
        public float RestTime;
        public float TmpRestTime;
        public bool IsRestBool;
        public int TmpAmountLeft;
    }

    // [v3.1 NEW] 核心物品数据结构 (Blittable for DOTS)
    // 注意：字符串在 Job 中处理较麻烦，通常使用 FixedString 或 ID 索引外部配置
    // 这里为了 Job 兼容性，路径使用 FixedString64Bytes
    public struct ItemData
    {
        public int ID;                  // 物品数据ID (Database Index)
        public int UID;                 // 物品唯一ID (Logic Type ID)
        public FixedString32Bytes Name; // 物品识别名称

        public ItemType Type;
        public ItemSubType SubType;
        public int Level;
        public ItemRarity Rarity;
        public float CooldownTime;
        public int ItemUpgradeLevel;

        public FixedList128Bytes<int> ValueID; //对应 UnitData
        public FixedList128Bytes<int> ValueParam;        // 物品数值 (如回血量、攻击力)

        public FixedList128Bytes<int> FixID; //对应 UnitData
        public FixedList128Bytes<int> FixParam;        // 物品数值 (如回血量、攻击力)

        public FixedList64Bytes<int> SkillID;
        public FixedList64Bytes<int> BuffID;

        public float MaxDurability;     // 最大耐久

        public int MaxStack;            // 最大堆叠数
        public EquipSlot Slot;          // 挂载点
        public ItemFlags Flags;         // 约束规则

        public int SellPrice;           // 玩家卖给商店的价格
        public int BuyPrice;            // 玩家从商店买的价格

        public FixedString64Bytes PrefabPath; // 实体路径
        public FixedString64Bytes IconPath;   // 图标路径
    }

    // [v3.5 UPDATE] 背包槽位结构
    public struct InventorySlot
    {
        public int ItemID; // 对应 ItemDatabase 的 Index
        public int Count;  // 堆叠数量
        public long UID;   // [v3.5 NEW] 物品实例唯一ID
    }

    // [v3.1 NEW] 商店库存项
    // 运行时货架项 (AI 交互的对象)
    public struct ShopInventoryItem
    {
        public int ItemID;
        public int StockCount;      // 当前库存
        public int MaxStock;        // 最大库存库存
        public float PriceMultiplier; // 价格波动系数 (预留)
    }

    // [v3.4 NEW] 商店商品池配置项 (从 BuildingMarker 烘焙而来)
    // 静态配置项 (Restock Job 的参考源)
    public struct ShopProductPoolItem
    {
        public int ItemID;
        public int MinStock; // 随机库存下限
        public int MaxStock; // 随机库存上限
        public float PriceMultiplier;
        public bool IsPermanent; // [New] 是否常驻
    }

    // [v3.4 UPDATE] 商店数据
    public struct ShopData
    {
        public int BuildingID;

        // 运行时货架 (Shelf)
        public int ShelfStartIndex;   // 在 GlobalShopInventory 中的起始
        public int ShelfCapacity;     // 货架格子数 (例如 5)

        // 潜在商品池 (Pool)
        public int PoolStartIndex;    // 在 GlobalShopProductPool 中的起始
        public int PoolCount;         // 商品池大小 (例如 10)

        public float NextRestockTime;
    }

    // [v16.0 NEW] 记忆碎片 (64 Bytes Aligned)
    // 满足 Cache Line 友好性，高性能读写
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct MemoryFragment
    {
        public long UID;             // 8 bytes: 记忆本身的唯一ID
        public float Timestamp;      // 4 bytes: 发生时的绝对游戏时间 (AbsoluteHours)
        public float Importance;     // 4 bytes: 重要度 (-100 ~ 100)
        public MemoryType Type;      // 4 bytes: 类型
        public int MetaTag;          // 4 bytes: 额外标记 (如: "复仇", "喜欢")

        public long SubjectUID;      // 8 bytes: 关联对象的UID
        public int DataID;           // 4 bytes: 关联配置ID (ItemID/SkillID/BuildingID)
        public float ValueParam;     // 4 bytes: 数值 (伤害量/价格/好感度变动)

        public float3 Position;      // 12 bytes: 发生地点
        public int Padding;          // 4 bytes: 填充位 (凑整 64 bytes)
    }
    public struct ExplosionEvent
    {
        public float3 Position;
        public float Radius;
        public float Force;
        public float Uplift;
        public ForceType Type; // Impulse or Attraction
    }
}
