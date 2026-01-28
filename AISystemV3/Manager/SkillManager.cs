using EcoSim;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.VFX;

namespace TheGame.Manager
{
    // [v6.0 NEW] 纯数据投射物
    public struct ProjectileEntity
    {
        public int ID;             // 唯一ID (用于特效对应)
        public int AttackerID;     // 攻击者
        public int TargetID;       // 锁定目标 (如果是追踪弹)
        public int SkillID;        // 技能来源
        public long SkillUID; // [v8.1 NEW] 存储用于传递给 AttackEvent

        public float3 Position;
        public float3 Velocity;
        public float3 TargetPos;   // 目标位置 (非锁定)

        public int DmgHit;
        public FixedList128Bytes<int> DmgID;  //对应 UnitData
        public FixedList128Bytes<int> DmgParam;        // 物品数值 (如回血量、攻击力)
        public float Damage;
        public float Speed;
        public float LifeTime;
        public float TurnRate;     // 追踪转向率 (0=直线)
        public bool IsHoming;
        public bool IsActive;      // 死亡标记
        public float3 LocalSize;   //投射物尺寸

        // --- 新增/修改字段 ---
        public int MovementMode;      // 0 = 普通/追踪, 1 = 贝塞尔曲线
        public float3 BezierOrigin;   // P0: 曲线起点
        public float3 BezierControl;  // P1: 贝塞尔控制点 (决定曲线高度和弯曲度)
        public float MaxLifeTime;     // 总飞行时间 (用于计算 t)

        public ForceType PhysicsType;
        public float ImpactForce;
        public float Uplift;
        public float PhysicsRadius;

        // 视觉相关
        public int EffectTypeID;   // 对应哪种特效Prefab
    }

    public class SkillManager : Singleton<SkillManager>
    {
        // ===================================================================================
        // [v6.7 MODIFY] 配置结构：支持 VFX Prefab 与 Mesh Instancing 混合使用
        // ===================================================================================
        [System.Serializable]
        public struct ProjectileVisualConfig
        {
            public int EffectID;            // 对应 SkillData.LaunchEffectID

            [Header("VFX Graph Mode (Recommended)")]
            public VisualEffect VFXPrefab;  // 第三方特效预制体 (必须包含 VisualEffect 组件)

            [Header("Legacy Mesh Mode")]
            public Mesh Mesh;               // 备用：飞行的模型
            public Material Material;       // 备用：材质
            public float Scale;             // 缩放
            public Vector3 RotationOffset;  // 朝向修正
        }

        [Header("Projectile System")]
        public ProjectileVisualConfig[] ProjectileVisuals;

        // [v6.7 ADD] 内部类：管理单个特效类型的所有运行时数据
        private class VFXRendererInstance
        {
            public VisualEffect EffectInstance;
            public GraphicsBuffer Buffer;
            public NativeList<Vector4> DataList; // 这一帧要上传的数据
            public int CurrentParticleCount;     // 这一帧的粒子数量

            public void Initialize(VisualEffect prefab, Transform parent)
            {
                EffectInstance = Instantiate(prefab, parent);
                EffectInstance.transform.localPosition = Vector3.zero;
                EffectInstance.transform.localRotation = Quaternion.identity;
                EffectInstance.Play();

                // 初始分配 1024 个粒子的容量 (每个粒子2个Vector4)
                DataList = new NativeList<Vector4>(1024 * 2, Allocator.Persistent);
                CurrentParticleCount = 0;
            }

            public void Cleanup()
            {
                if (Buffer != null) Buffer.Release();
                if (DataList.IsCreated) DataList.Dispose();
                if (EffectInstance != null) Destroy(EffectInstance.gameObject);
            }

            // 检查并扩容 GPU Buffer
            public void EnsureBufferCapacity(int particleCount)
            {
                int requiredSize = particleCount * 2; // Vector4 count
                if (Buffer == null || requiredSize > Buffer.count)
                {
                    if (Buffer != null) Buffer.Release();

                    // 预留 1.5 倍空间，防止频繁重建
                    int newCapacity = math.max(requiredSize, (int)(Buffer == null ? 1024 : Buffer.count * 1.5f));
                    // Stride = 16 (sizeof Vector4)
                    Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, newCapacity, 16);

                    // 绑定到 VFX Graph (只需绑定一次)
                    EffectInstance.SetGraphicsBuffer("ProjectileBuffer", Buffer);
                }
            }
        }

        // 运行时容器：ID -> 渲染实例
        private Dictionary<int, VFXRendererInstance> _vfxRenderers = new Dictionary<int, VFXRendererInstance>();
        private Transform _vfxRoot;

        // 备用：旧版 Instancing 的 Buffer
        private List<Matrix4x4> _matrixBuffer = new List<Matrix4x4>(1023);

        internal void Initialize()
        {
            // [v6.7 ADD] 初始化 VFX 根节点
            if (_vfxRoot == null)
            {
                GameObject go = new GameObject("Projectile_VFX_Root");
                _vfxRoot = go.transform;
                DontDestroyOnLoad(go);
            }

            // 初始化所有配置的特效
            if (ProjectileVisuals != null)
            {
                foreach (var config in ProjectileVisuals)
                {
                    // 1. 初始化 VFX Graph 渲染器
                    if (config.VFXPrefab != null)
                    {
                        if (!_vfxRenderers.ContainsKey(config.EffectID))
                        {
                            var instance = new VFXRendererInstance();
                            instance.Initialize(config.VFXPrefab, _vfxRoot);
                            _vfxRenderers.Add(config.EffectID, instance);
                        }
                    }

                    // 2. 初始化 Mesh Instancing (材质属性)
                    if (config.Material != null && !config.Material.enableInstancing)
                    {
                        config.Material.enableInstancing = true;
                    }
                }
            }
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            // [v6.7 ADD] 清理非托管资源
            foreach (var kvp in _vfxRenderers)
            {
                kvp.Value.Cleanup();
            }
            _vfxRenderers.Clear();
        }

        // ===================================================================================
        // Core Logic
        // ===================================================================================

        internal unsafe void ProcessProjectiles()
        {
            // --------------------------------------------------------
            // 1. 处理生成 (不变)
            // --------------------------------------------------------
            while (EcoSimManager.Instance._projectileQueue.TryDequeue(out ProjectileSpawnEvent pEvent))
            {
                var skill = GetSkill(pEvent.SkillID);
                int projectileCount = skill.HitNum > 0 ? skill.HitNum : 1;

                for (int i = 0; i < projectileCount; i++)
                {
                    var p = new ProjectileEntity
                    {
                        ID = EcoSimManager.Instance._activeProjectiles.Length,
                        AttackerID = pEvent.AttackerID,
                        TargetID = pEvent.TargetID,
                        SkillID = pEvent.SkillID,
                        SkillUID = pEvent.SkillUID,
                        Position = pEvent.StartPos,
                        TargetPos = pEvent.TargetPos,
                        DmgHit = skill.DmgNum,
                        DmgID = skill.DmgID,
                        DmgParam = skill.DmgParam,
                        Damage = pEvent.BaseDamage,
                        Speed = skill.ProjectileSpeed > 0 ? skill.ProjectileSpeed : 20.0f,
                        LifeTime = skill.MaxLifeTime > 0 ? skill.MaxLifeTime : 5.0f,
                        TurnRate = skill.TurnRate,
                        IsHoming = skill.IsHoming,
                        LocalSize = skill.LocalSize,
                        IsActive = true,

                        PhysicsType = skill.PhysicsForceType,
                        ImpactForce = skill.ImpactForce,
                        Uplift = skill.UpliftModifier,
                        PhysicsRadius = skill.EffectRadiusPhysics,

                        EffectTypeID = skill.LaunchEffectID // 关键：用于渲染分流
                    };

                    float3 dir = math.normalize(p.TargetPos - p.Position);
                    if (math.lengthsq(dir) < 0.001f) dir = new float3(0, 0, 1);
                    p.Velocity = dir * p.Speed;

                    EcoSimManager.Instance._activeProjectiles.Add(p);
                }
            }

            if (EcoSimManager.Instance._activeProjectiles.Length == 0)
            {
                // 如果没有投射物，确保所有特效计数归零
                if (_vfxRenderers.Count > 0)
                {
                    foreach (var r in _vfxRenderers.Values) r.EffectInstance.SetInt("ProjectileCount", 0);
                }
                return;
            }

            // --------------------------------------------------------
            // 2. 物理模拟 Job (不变)
            // --------------------------------------------------------
            var projJob = new ProjectileMoveJob
            {
                Projectiles = EcoSimManager.Instance._activeProjectiles.AsDeferredJobArray(),
                UnitStates = EcoSimManager.Instance.AllStates,
                UseVoxelPhysics = EcoSimManager.Instance.UseVoxelPhysics,
                VoxelMap = EcoSimManager.Instance.GlobalVoxelMap,
                MapSize = EcoSimManager.Instance.VoxelMapSize,
                VoxelSize = EcoSimManager.Instance.VoxelSize,
                Queries = (UnityEngine.Experimental.AI.NavMeshQuery*)EcoSimManager.Instance.PreAllocatedQueries.GetUnsafePtr(),
                Extents = new float3(2, 2, 2),
                SpatialBuckets = EcoSimManager.Instance._spatialBuckets,
                SortedIndices = EcoSimManager.Instance._sortedIndices,
                GridWidth = EcoSimManager.Instance._gridWidth,
                CellSize = EcoSimManager.Instance._cellSize,
                ResourceBuckets = EcoSimManager.Instance._resourceBuckets,
                ResourceSortedIndices = EcoSimManager.Instance._resourceSortedIndices,
                ResourcesDB = EcoSimManager.Instance.AllResources,
                AttackQueue = EcoSimManager.Instance._attackQueue.AsParallelWriter(),
                HitEffectQueue = EcoSimManager.Instance._projectileHitQueue.AsParallelWriter(),
                Dt = UnityEngine.Time.deltaTime * EcoSimManager.Instance.TimeScale
            };
            JobHandle projHandle = projJob.Schedule(EcoSimManager.Instance._activeProjectiles.Length, 64);
            projHandle.Complete();

            // --------------------------------------------------------
            // 3. 逻辑后续 (不变)
            // --------------------------------------------------------
            while (EcoSimManager.Instance._projectileHitQueue.TryDequeue(out int hitIndex))
            {
                // 播放命中特效...
            }

            for (int i = EcoSimManager.Instance._activeProjectiles.Length - 1; i >= 0; i--)
            {
                if (!EcoSimManager.Instance._activeProjectiles[i].IsActive)
                {
                    EcoSimManager.Instance._activeProjectiles.RemoveAtSwapBack(i);
                }
            }

            // --------------------------------------------------------
            // 4. 渲染分流 (Render V2)
            // --------------------------------------------------------
            // 如果存在 VFX 渲染器，优先使用 VFX Graph
            if (_vfxRenderers.Count > 0)
            {
                RenderProjectilesV2_Burst();
            }
            else
            {
                // 否则回退到 Mesh Instancing
                RenderProjectiles_Legacy();
            }
        }

        private void RenderProjectilesV2_Burst()
        {
            int totalCount = EcoSimManager.Instance._activeProjectiles.Length;
            if (totalCount == 0) return;

            // 1. 创建临时的 HashMap 用于分类
            // Key: EffectID, Value: Index
            var sortMap = new NativeParallelMultiHashMap<int, int>(totalCount, Allocator.TempJob);

            // 2. 调度分类 Job
            var classifyJob = new ClassifyProjectilesJob
            {
                Projectiles = EcoSimManager.Instance._activeProjectiles.AsDeferredJobArray(),
                Map = sortMap.AsParallelWriter()
            };
            JobHandle classifyHandle = classifyJob.Schedule(totalCount, 64);

            // 我们必须等待分类完成，才能知道每个 ID 有多少粒子，从而调度提取 Job
            classifyHandle.Complete();

            // 3. 为每个活跃的渲染器调度提取 Job
            NativeList<JobHandle> extractHandles = new NativeList<JobHandle>(_vfxRenderers.Count, Allocator.Temp);

            foreach (var kvp in _vfxRenderers)
            {
                int effectID = kvp.Key;
                var renderer = kvp.Value;

                // 清空上一帧数据
                renderer.DataList.Clear();

                // 只有当 HashMap 里确实有这个 ID 的数据时才调度
                if (sortMap.ContainsKey(effectID))
                {
                    var extractJob = new ExtractVFXDataJob
                    {
                        Map = sortMap,
                        AllProjectiles = EcoSimManager.Instance._activeProjectiles.AsDeferredJobArray(),
                        TargetEffectID = effectID,
                        OutputList = renderer.DataList
                    };

                    // 调度 Job
                    extractHandles.Add(extractJob.Schedule());
                }
            }

            // 4. 等待所有提取 Job 完成
            if (extractHandles.Length > 0)
            {
                JobHandle.CompleteAll(extractHandles);
            }
            extractHandles.Dispose();
            sortMap.Dispose();

            // 5. 上传数据到 GPU
            foreach (var kvp in _vfxRenderers)
            {
                var renderer = kvp.Value;
                // 数据长度 / 2 = 粒子数量
                int particleCount = renderer.DataList.Length / 2;
                renderer.CurrentParticleCount = particleCount;

                if (particleCount > 0)
                {
                    renderer.EnsureBufferCapacity(particleCount);

                    // NativeList 可以直接当作 Array 传给 GraphicsBuffer
                    // SetData 是主线程 API，速度很快 (MemCpy)
                    renderer.Buffer.SetData(renderer.DataList.AsArray(), 0, 0, renderer.DataList.Length);

                    renderer.EffectInstance.SetInt("ProjectileCount", particleCount);
                }
                else
                {
                    renderer.EffectInstance.SetInt("ProjectileCount", 0);
                }
            }
        }

        // ===================================================================================
        // Legacy Support (Mesh Instancing)
        // ===================================================================================

        internal void RenderProjectiles_Legacy()
        {
            if (ProjectileVisuals == null || ProjectileVisuals.Length == 0) return;
            if (EcoSimManager.Instance._activeProjectiles.Length == 0) return;

            for (int typeIndex = 0; typeIndex < ProjectileVisuals.Length; typeIndex++)
            {
                var config = ProjectileVisuals[typeIndex];
                // 如果是 VFX 模式配置的，这里跳过
                if (config.VFXPrefab != null) continue;
                if (config.Mesh == null || config.Material == null) continue;

                int targetID = config.EffectID;
                _matrixBuffer.Clear();

                for (int i = 0; i < EcoSimManager.Instance._activeProjectiles.Length; i++)
                {
                    var p = EcoSimManager.Instance._activeProjectiles[i];
                    if (!p.IsActive || p.EffectTypeID != targetID) continue;

                    Quaternion rot = Quaternion.LookRotation(p.Velocity) * Quaternion.Euler(config.RotationOffset);
                    Matrix4x4 mat = Matrix4x4.TRS(p.Position, rot, Vector3.one * config.Scale);
                    _matrixBuffer.Add(mat);

                    if (_matrixBuffer.Count >= 1023)
                    {
                        Graphics.DrawMeshInstanced(config.Mesh, 0, config.Material, _matrixBuffer);
                        _matrixBuffer.Clear();
                    }
                }
                if (_matrixBuffer.Count > 0)
                {
                    Graphics.DrawMeshInstanced(config.Mesh, 0, config.Material, _matrixBuffer);
                }
            }
        }

        // ===================================================================================
        // Helpers & APIs (Unchanged)
        // ===================================================================================

        internal SkillData GetSkill(int index)
        {
            SkillData data = new SkillData();
            data.ID = -1;
            if (index >= 0 && index < EcoSimManager.Instance.SkillIndexMap.Length)
            {
                int realIndex = EcoSimManager.Instance.SkillIndexMap[index];
                if (realIndex != -1) data = EcoSimManager.Instance.SkillDatabase[realIndex];
            }
            return data;
        }

        internal BuffData GetBuff(int index)
        {
            BuffData data = new BuffData();
            data.ID = -1;
            if (index >= 0 && index < EcoSimManager.Instance.BuffIndexMap.Length)
            {
                int realIndex = EcoSimManager.Instance.BuffIndexMap[index];
                if (realIndex != -1) data = EcoSimManager.Instance.BuffDatabase[realIndex];
            }
            return data;
        }

        public bool CommandAddSkill(int entityIndex, int skillID)
        {
            if (entityIndex < 0 || entityIndex >= EcoSimManager.Instance.entityCount) return false;
            var stats = EcoSimManager.Instance.AllStats[entityIndex];
            for (int i = 0; i < stats.SkillIDs.Length; i++) if (stats.SkillIDs[i] == skillID) return false;
            if (stats.SkillIDs.Length >= stats.SkillIDs.Capacity) return false;

            var generator = new SnowflakeGenerator(EcoSimManager.Instance.SnowflakeState);
            long newUID = generator.NextID(EcoSimManager.Instance.currentMillis);

            stats.SkillIDs.Add(skillID);
            stats.SkillUIDs.Add(newUID);
            EcoSimManager.Instance.AllStats[entityIndex] = stats;

            var state = EcoSimManager.Instance.AllStates[entityIndex];
            if (state.SkillCooldowns.Length < stats.SkillIDs.Length)
            {
                state.SkillCooldowns.Add(0f);
                EcoSimManager.Instance.AllStates[entityIndex] = state;
            }
            return true;
        }

        public bool CommandRemoveSkill(int entityIndex, int skillID)
        {
            if (entityIndex < 0 || entityIndex >= EcoSimManager.Instance.entityCount) return false;
            var stats = EcoSimManager.Instance.AllStats[entityIndex];
            int indexToRemove = -1;
            for (int i = 0; i < stats.SkillIDs.Length; i++)
            {
                if (stats.SkillIDs[i] == skillID) { indexToRemove = i; break; }
            }
            if (indexToRemove == -1) return false;

            stats.SkillIDs.RemoveAt(indexToRemove);
            EcoSimManager.Instance.AllStats[entityIndex] = stats;

            var state = EcoSimManager.Instance.AllStates[entityIndex];
            if (indexToRemove < state.SkillCooldowns.Length)
            {
                state.SkillCooldowns.RemoveAt(indexToRemove);
                EcoSimManager.Instance.AllStates[entityIndex] = state;
            }
            return true;
        }

        public void CommandClearSkills(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= EcoSimManager.Instance.entityCount) return;
            var stats = EcoSimManager.Instance.AllStats[entityIndex];
            stats.SkillIDs.Clear();
            EcoSimManager.Instance.AllStats[entityIndex] = stats;
            var state = EcoSimManager.Instance.AllStates[entityIndex];
            state.SkillCooldowns.Clear();
            EcoSimManager.Instance.AllStates[entityIndex] = state;
        }
    }
}
