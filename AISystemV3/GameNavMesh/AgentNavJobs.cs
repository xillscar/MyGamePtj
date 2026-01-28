using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Experimental.AI;

namespace EcoSim
{
    // ===================================================================================
    // VERSION v9.0 FIXED - TicketedPathfindingJob
    // 修复: v8.0 中漏斗算法交叉判定逻辑反转导致的 Zig-Zag 路径问题
    // 改进: 严格遵循 Recast/ProjectDawn 的 Local Vector 逻辑，确保 3D 路径平滑拉直
    // ===================================================================================
    [BurstCompile]
    public unsafe struct TicketedPathfindingJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityState> States;
        public NativeArray<AgentNavData> NavData;

        [NativeDisableUnsafePtrRestriction] public NavMeshQuery* Queries;

        [NativeDisableParallelForRestriction]
        public NativeArray<int> BudgetCounter;

        public float3 Extents;

        public void Execute(int index)
        {
            var state = States[index];
            var nav = NavData[index];

            if (state.CurrentAction == ActionType.Dead || state.CurrentAction == ActionType.Sleep)
            {
                nav.HasPath = false;
                NavData[index] = nav;
                return;
            }

            float distToTarget = math.distancesq(state.TargetPosition, nav.LastPathTarget);
            bool needsPath = (distToTarget > 1.0f) || (!nav.HasPath && math.distancesq(state.Position, state.TargetPosition) > 1.0f);

            if (!needsPath) return;

            int* counterPtr = (int*)BudgetCounter.GetUnsafePtr();
            int budgetLeft = System.Threading.Interlocked.Decrement(ref counterPtr[0]);
            if (budgetLeft < 0) return;

            var query = Queries[index];
            nav.LastPathTarget = state.TargetPosition;
            nav.Destination = state.TargetPosition;
            nav.IsStopped = false;

            NavMeshLocation startLoc = query.MapLocation(state.Position, new float3(Extents.x, 10f, Extents.z), 0);
            NavMeshLocation endLoc = query.MapLocation(state.TargetPosition, new float3(Extents.x, 10f, Extents.z), 0);

            bool pathFound = false;

            if (query.IsValid(startLoc) && query.IsValid(endLoc))
            {
                var status = query.BeginFindPath(startLoc, endLoc, -1);
                if (status == PathQueryStatus.InProgress || status == PathQueryStatus.Success)
                {
                    query.UpdateFindPath(1024, out int performed);
                    var finalStatus = query.EndFindPath(out int pathSize);

                    if (finalStatus == PathQueryStatus.Success)
                    {
                        BuildPath3D(ref query, ref nav, startLoc, endLoc, pathSize);
                        pathFound = true;
                    }
                }
            }

            if (!pathFound)
            {
                nav.StuckCount++;
                if (nav.StuckCount > 5)
                {
                    nav.NeedsRescue = true;
                    nav.StuckCount = 0;
                    nav.HasPath = false;
                    nav.IsStopped = true;
                }
            }
            else
            {
                nav.StuckCount = 0;
                nav.NeedsRescue = false;
            }

            nav.HasPath = pathFound;
            if (query.IsValid(startLoc)) nav.CurrentLocation = startLoc;
            NavData[index] = nav;
        }

        // ========================================================================================
        // [v9.0] 3D Funnel Algorithm (String Pulling)
        // 逻辑完全对齐 Recast/PathUtils。使用局部空间向量。
        // ========================================================================================
        private void BuildPath3D(ref NavMeshQuery query, ref AgentNavData nav, NavMeshLocation start, NavMeshLocation end, int pathSize)
        {
            var pathPolys = new NativeArray<PolygonId>(pathSize, Allocator.Temp);
            query.GetPathResult(pathPolys);

            nav.Waypoints.Clear();
            nav.Waypoints.Add((float3)start.position); // 添加起点

            if (pathSize > 1)
            {
                Vector3 startPos = start.position;
                Vector3 endPos = end.position;

                Vector3 apex = startPos;
                int apexIndex = 0;

                // [Fix] left 和 right 始终存储为相对于当前 Apex 的**局部向量**
                // 这样每次 Apex 变更后，逻辑重置，避免坐标系混乱
                Vector3 left = Vector3.zero;
                Vector3 right = Vector3.zero;

                int leftIndex = -1;
                int rightIndex = -1;

                // 预获取起点多边形的矩阵
                var startMatrix = query.PolygonWorldToLocalMatrix(pathPolys[0]);
                // 将 Apex 转换到局部空间 (初始 Apex = startPos)
                Vector3 localApex = startMatrix.MultiplyPoint(apex);

                for (int i = 1; i <= pathSize; ++i)
                {
                    Vector3 vl, vr;

                    // 获取世界坐标下的门户点
                    if (i == pathSize)
                    {
                        vl = vr = endPos;
                    }
                    else
                    {
                        query.GetPortalPoints(pathPolys[i - 1], pathPolys[i], out vl, out vr);
                    }

                    // 1. 获取当前 Apex 所在多边形的矩阵
                    // 注意：如果是循环回退(Rewind)后的第一次迭代，apexIndex 已经更新，矩阵也会更新
                    var polyWorldToLocal = query.PolygonWorldToLocalMatrix(pathPolys[apexIndex]);

                    // 2. 将所有点转换到当前多边形的局部空间
                    // 注意：LocalApex 每次循环都要重新算，因为 ApexIndex 可能没变，但我们为了代码清晰，每次都算
                    localApex = polyWorldToLocal.MultiplyPoint(apex);
                    Vector3 localVl = polyWorldToLocal.MultiplyPoint(vl);
                    Vector3 localVr = polyWorldToLocal.MultiplyPoint(vr);

                    // 3. 计算相对于 Apex 的局部方向向量
                    localVl = localVl - localApex;
                    localVr = localVr - localApex;

                    // 4. [Un-twist] 确保左右顺序 (Recast 核心逻辑)
                    // Perp2D < 0 意味着 vr 在 vl 的左边(或 vl 在 vr 的右边)，顺序反了
                    if (Perp2D(localVl, localVr) < 0)
                    {
                        Vector3 temp = localVl; localVl = localVr; localVr = temp;
                        // 同时交换世界坐标点，因为它们可能成为新的拐点
                        Vector3 tempW = vl; vl = vr; vr = tempW;
                    }

                    // --- 处理左侧 (Update Left) ---

                    // A. 检查是否与右边交叉 (Crossing Check)
                    // 仅当右边已经初始化(rightIndex != -1)时才检查
                    // Perp2D(right, newLeft) < 0 意味着 newLeft 在 right 的左边 (Safe)
                    // Perp2D(right, newLeft) >= 0 意味着 newLeft 在 right 的右边 (Crossing!)
                    if (rightIndex != -1 && Perp2D(right, localVl) >= 0)
                    {
                        // 交叉了！右边成为新拐点
                        Vector3 newCornerWorld = apex + TransformLocalVectorToWorld(query, pathPolys[apexIndex], right);

                        // 为了避免浮点误差，其实我们应该在外层保存 right 对应的世界坐标点
                        // 但为了遵循 Local Vector 逻辑，我们这里通过还原计算，或者更简单的：
                        // 在更新 right 的时候，我们其实知道它对应的世界坐标是 vr。
                        // 这里简化处理：我们用一种更稳健的方式 -> 回退时我们其实知道是哪个点导致了 rightIndex

                        // 修正：上面的 Transform 太麻烦，我们在循环中直接记录 rightIndex，
                        // 我们需要回到 rightIndex 那个时刻的世界坐标吗？
                        // 其实，right 向量本身就是局部向量。
                        // 让我们用最笨但最稳的方法：重新算一下那个点的世界坐标太慢。
                        // 实际上，ProjectDawn 的实现是计算 termPos (Local) 然后转 World。

                        var polyLocalToWorld = query.PolygonLocalToWorldMatrix(pathPolys[apexIndex]);
                        var termPosLocal = localApex + right;
                        var termPosWorld = polyLocalToWorld.MultiplyPoint(termPosLocal);

                        // 添加拐点
                        if (math.distancesq((float3)nav.Waypoints[nav.Waypoints.Length - 1], (float3)termPosWorld) > 0.01f)
                        {
                            nav.Waypoints.Add((float3)termPosWorld);
                        }

                        // [Restart]
                        apex = termPosWorld;
                        apexIndex = rightIndex;

                        // 重置
                        left = Vector3.zero;
                        right = Vector3.zero;
                        leftIndex = -1;
                        rightIndex = -1;

                        i = apexIndex;
                        continue;
                    }

                    // B. 检查是否缩窄 (Narrowing Check)
                    // Perp2D(oldLeft, newLeft) >= 0 意味着 newLeft 在 oldLeft 的右边 (Inside/Narrower)
                    if (leftIndex == -1 || Perp2D(left, localVl) >= 0)
                    {
                        left = localVl; // 更新为局部向量
                        leftIndex = i;
                    }

                    // --- 处理右侧 (Update Right) ---

                    // A. 检查是否与左边交叉
                    // Perp2D(left, newRight) <= 0 意味着 newRight 在 left 的右边 (Safe)
                    // Perp2D(left, newRight) > 0 意味着 newRight 在 left 的左边 (Crossing!)
                    // 注意：这里用 > 0 还是 >= 0 取决于边界处理，通常用 > 0
                    if (leftIndex != -1 && Perp2D(left, localVr) <= 0) // <= 0 means Left is to the Right (Negative) of Left ??
                    {
                        // Wait, logic check:
                        // Left(0,1), Right(1,1). Perp = 1 (Positive). Right is Positive of Left.
                        // So if Perp(Left, NewRight) < 0 (Negative), NewRight is LEFT of Left. -> Crossing.

                        // Code fix:
                        // If Perp(left, localVr) < 0 --> Crossing!
                    }

                    // Let's rewrite Right Crossing strictly:
                    // We want NewRight to be to the Right (Positive) of Left Wall.
                    // So Perp(left, localVr) should be >= 0.
                    // If Perp(left, localVr) < 0, it means NewRight is to the Left of Left Wall. -> Crossing.
                    if (leftIndex != -1 && Perp2D(left, localVr) < 0)
                    {
                        // 交叉了！左边成为新拐点
                        var polyLocalToWorld = query.PolygonLocalToWorldMatrix(pathPolys[apexIndex]);
                        var termPosLocal = localApex + left;
                        var termPosWorld = polyLocalToWorld.MultiplyPoint(termPosLocal);

                        if (math.distancesq((float3)nav.Waypoints[nav.Waypoints.Length - 1], (float3)termPosWorld) > 0.01f)
                        {
                            nav.Waypoints.Add((float3)termPosWorld);
                        }

                        apex = termPosWorld;
                        apexIndex = leftIndex;

                        left = Vector3.zero;
                        right = Vector3.zero;
                        leftIndex = -1;
                        rightIndex = -1;

                        i = apexIndex;
                        continue;
                    }

                    // B. 检查是否缩窄
                    // Perp2D(oldRight, newRight) <= 0 意味着 newRight 在 oldRight 的左边 (Inside/Narrower)
                    if (rightIndex == -1 || Perp2D(right, localVr) <= 0)
                    {
                        right = localVr; // 更新为局部向量
                        rightIndex = i;
                    }
                }
            }

            // 添加终点
            if (nav.Waypoints.Length < nav.Waypoints.Capacity)
            {
                float3 finalPt = (float3)end.position;
                if (math.distancesq(nav.Waypoints[nav.Waypoints.Length - 1], finalPt) > 0.01f)
                {
                    nav.Waypoints.Add(finalPt);
                }
            }

            // 1. 获取原始路径
            int pathCount = nav.Waypoints.Length;// query.GetPathResult(nav.Waypoints.Length); // 存入临时 buffer

            // 把 pathBuffer 转成 list 方便处理
            NativeList<float3> rawPoints = new NativeList<float3>(pathCount, Allocator.Temp);
            for (int i = 0; i < pathCount; i++) rawPoints.Add(nav.Waypoints[i]);

            // 2. [v7.0 新增] 生成平滑路径
            // 注意：nav.Waypoints 需要有足够的容量！建议在 AgentNavData 初始化时设大一点 (比如 64 或 128)
            nav.Waypoints.Clear();

            // 调用刚才的工具类
            // 如果 rawPoints 只是普通的 list，需要稍微包装一下
            NativeList<float3> smoothPoints = new NativeList<float3>(64, Allocator.Temp);
            PathSmoother.SmoothPath(ref rawPoints, ref smoothPoints);

            // 3. 将平滑后的点填回 Agent 数据
            for (int i = 0; i < smoothPoints.Length; i++)
            {
                // 保护：不要超过 FixedList 容量
                if (nav.Waypoints.Length < nav.Waypoints.Capacity)
                {
                    nav.Waypoints.Add(smoothPoints[i]);
                }
            }

            //nav.WaypointIndex = 0;
            //nav.HasPath = true;

            rawPoints.Dispose();
            smoothPoints.Dispose();

            nav.WaypointIndex = (nav.Waypoints.Length > 1) ? 1 : 0;
            pathPolys.Dispose();
        }

        // 辅助：从局部向量还原世界向量 (仅用于 Debug 或特殊计算，主逻辑已用 Matrix 完成)
        private Vector3 TransformLocalVectorToWorld(NavMeshQuery query, PolygonId polyId, Vector3 localVec)
        {
            // 向量变换不需要位移，但 Matrix4x4.MultiplyVector 可以处理
            var m = query.PolygonLocalToWorldMatrix(polyId);
            return m.MultiplyVector(localVec);
        }

        // 2D 叉积 (XZ 平面)
        // > 0: v 在 u 的右侧 (Unity Left-Handed: Z-Forward, X-Right. ZxX = Y(Up). Rotation Y+ is Right)
        // < 0: v 在 u 的左侧
        private float Perp2D(Vector3 u, Vector3 v)
        {
            return u.z * v.x - u.x * v.z;
        }
    }

    // ===================================================================================
    // VERSION v19.0 FINAL - SteeringMovementJob
    // 集成：RVO避障 + 伪物理引擎 (重力/击退/惯性) + 玩家控制 + 状态机
    // ===================================================================================
    [BurstCompile]
    public unsafe struct SteeringMovementJob : IJobParallelFor
    {
        // [读写] 当前帧的状态 (NextStates)
        public NativeArray<EntityState> States;

        // [只读] 上一帧的完整快照 (AllStates)，用于安全的 RVO 邻居查询
        [ReadOnly] public NativeArray<EntityState> ReadOnlyStates;

        public NativeArray<AgentNavData> NavData;
        [ReadOnly] public NativeArray<EntityStats> Stats;

        [ReadOnly] public NativeArray<SkillData> SkillDatabase;
        [ReadOnly] public NativeArray<int> SkillIndexMap;

        // 空间分区数据
        [ReadOnly] public NativeArray<SpatialBucket> SpatialBuckets;
        [ReadOnly] public NativeArray<int> SortedIndices;
        [ReadOnly] public NativeArray<int> GridIDs;

        [NativeDisableUnsafePtrRestriction] public NavMeshQuery* Queries;

        public float2 StopDistance;
        public float Dt;
        public float CellSize;
        public int GridWidth;
        public float3 Extents;

        public void Execute(int index)
        {
            var state = States[index];
            var nav = NavData[index];
            var stats = Stats[index];
            var query = Queries[index];

            // 初始化质量 (防止除以零)
            if (state.Mass <= 0.01f) state.Mass = 1.0f;

            // =======================================================================
            // 1. 物理积分层 (Physics Integration Layer)
            // =======================================================================

            // A. 应用本帧瞬间外力 (Impulse)
            if (math.lengthsq(state.ExternalForce) > 0.001f)
            {
                // F = ma => dv = F/m
                state.AccumulatedVelocity += (state.ExternalForce / state.Mass);
                state.ExternalForce = float3.zero; // 力已消费
            }

            // B. 环境规则应用 (根据你的描述重写)
            // -------------------------------------------------------

            // [v20.2 FIX] 统一重力逻辑
            // 只要不是飞行模式，且当前不是“稳稳站在地上”，就应该受重力
            // 对于玩家控制，我们需要实时计算是否由 Airborne -> Grounded
            bool applyGravity = (state.PhysState == PhysicsState.Floating)
                                || (state.PhysState == PhysicsState.Launched)
                                || (state.PhysState == PhysicsState.Knockdown)
                                || (!state.IsFlying && state.PhysState != PhysicsState.Grounded)
                                // [新增] 玩家控制且非飞行时，默认开启重力，由后续落地检测来关闭
                                || (state.IsPlayerControlled && !state.IsFlying);

            if (applyGravity)
            {
                state.AccumulatedVelocity.y -= 9.81f * Dt;
            }
            float damping = 10.0f; // 默认高阻尼(地面摩擦)

            switch (state.PhysState)
            {
                case PhysicsState.None:
                case PhysicsState.Grounded:
                    // 正常状态：受重力(如果脚下没地)，高摩擦
                    // 检测是否悬空交给后面的 NavMesh 贴地逻辑，这里暂不加重力以防抖动
                    damping = 8.0f;
                    break;

                case PhysicsState.Sliding: // [击退]
                    // 地面滑行：无重力(强制贴地)，高摩擦，不可控
                    applyGravity = false;
                    damping = 5.0f; // 滑行阻力，数值越小滑得越远

                    // 计时器结束 -> 恢复正常
                    state.PhysStateTimer -= Dt;
                    if (state.PhysStateTimer <= 0) state.PhysState = PhysicsState.Grounded;
                    break;

                case PhysicsState.Launched: // [击飞/爆炸]
                    // 抛物线：有重力，低空气阻力
                    applyGravity = true;
                    damping = 0.5f; // 空气阻力很小

                    // 落地检测在后文的 MoveLocation 中处理，落地后自动切回 Grounded
                    break;

                case PhysicsState.Floating: // [浮空]
                    // 滞空：无重力，极高阻尼(迅速停在空中)
                    applyGravity = false;
                    damping = 20.0f; // 强行刹车，定在空中

                    // 计时器处理
                    state.PhysStateTimer -= Dt;
                    if (state.PhysStateTimer <= 0)
                    {
                        // 时间到 -> 切换为 Launched (开始受重力下落)
                        state.PhysState = PhysicsState.Launched;
                        // 可以给一个微小的向下速度让它自然坠落
                        state.AccumulatedVelocity.y = -1.0f;
                    }
                    break;

                case PhysicsState.Knockdown: // [击倒]
                    // 原地不动：速度强制清零
                    state.AccumulatedVelocity = float3.zero;
                    applyGravity = true; // 依然受重力(如果在空中的话)

                    state.PhysStateTimer -= Dt;
                    if (state.PhysStateTimer <= 0) state.PhysState = PhysicsState.Grounded;
                    break;
            }

            // C. 应用重力
            if (applyGravity)
            {
                state.AccumulatedVelocity.y -= 9.81f * Dt;
            }
            else if (state.PhysState != PhysicsState.Launched && state.PhysState != PhysicsState.Floating)
            {
                // 如果不是抛射或浮空，强制清除垂直速度，防止积累
                state.AccumulatedVelocity.y = 0;
            }

            // D. 应用阻尼 (摩擦力)
            float dampingFactor = math.clamp(1.0f - damping * Dt, 0f, 1f);
            state.AccumulatedVelocity.x *= dampingFactor;
            state.AccumulatedVelocity.z *= dampingFactor;

            // 浮空状态下，Y轴也受强阻尼(刹车)
            if (state.PhysState == PhysicsState.Floating)
            {
                state.AccumulatedVelocity.y *= dampingFactor;
            }

            // [修正] 控制权检查
            bool isPhysicsControlled = (state.PhysState == PhysicsState.Knockdown ||
                                state.PhysState == PhysicsState.Sliding ||
                                state.PhysState == PhysicsState.Floating);

            // 主动移动向量 (来自 AI 或 Player)
            float3 activeMoveVec = float3.zero;

            // 只有在【非受控】状态下才处理主动移动
            if (!isPhysicsControlled)
            {
                if (state.IsPlayerControlled)
                {
                    // --- 玩家控制 ---
                    float3 inputDir = state.PlayerInputDirection;
                    float speed = stats.MoveSpeed;
                    if (state.IsFlying) speed *= 2.0f; // 飞行加速

                    activeMoveVec = inputDir * speed * Dt;

                    // 玩家跳跃 (伪物理触发)
                    if (state.PlayerInputJump && state.PhysState == PhysicsState.Grounded && !state.IsFlying)
                    {
                        state.AccumulatedVelocity.y = 10.0f; // 起跳瞬时速度
                        state.PhysState = PhysicsState.Launched;
                    }

                    // 玩家飞行姿态
                    if (state.IsFlying && math.lengthsq(inputDir) > 0.01f)
                        state.Direction = math.normalize(inputDir);
                    else if (!state.IsFlying && math.lengthsq(new float3(inputDir.x, 0, inputDir.z)) > 0.01f)
                        state.Direction = math.normalize(new float3(inputDir.x, 0, inputDir.z));
                }
                else
                {
                    // --- AI 控制 (RVO) ---

                    // 1. 处理位置同步与传送
                    if (HandleTeleport(ref state, ref nav, ref query))
                    {
                        States[index] = state; NavData[index] = nav; return;
                    }

                    // 2. 状态唤醒
                    if (nav.HasPath && nav.Waypoints.Length > 0 && nav.IsStopped)
                    {
                        if (nav.WaypointIndex < nav.Waypoints.Length)
                        {
                            nav.IsStopped = false;
                        }
                    }


                    // 停止状态处理 (Idle RVO)
                    if (!nav.HasPath || nav.IsStopped || nav.Waypoints.Length == 0)
                    {
                        // [Fix] 即使是 Idle，也要计算强分离力
                        // 传入 desiredVel = 0，让 CalculateRVOVelocity 纯粹计算排斥
                        float3 bestVelIdle = CalculateRVOVelocity(float3.zero, state.Position, index, Stats[index].MoveSpeed);

                        // 只有当挤压力足够大时才移动
                        if (math.lengthsq(bestVelIdle) > 0.01f)
                        {
                            NavMeshLocation newLoc = query.MoveLocation(nav.CurrentLocation, state.Position + bestVelIdle * Dt, -1);
                            if (query.IsValid(newLoc))
                            {
                                state.Position = newLoc.position;
                                nav.CurrentLocation = newLoc;
                            }
                        }

                        UpdateRotation(ref state, ref nav, float3.zero);

                        States[index] = state;
                        NavData[index] = nav;
                        return;
                    }

                    // 3. 移动逻辑
                    if (nav.HasPath && !nav.IsStopped && nav.Waypoints.Length > 0)
                    {
                        // [修复] 安全检查: 防止索引越界 (IndexOutOfRange Fix)
                        if (nav.WaypointIndex >= nav.Waypoints.Length)
                        {
                            // 如果索引越界，说明已经到达终点但状态未正确更新
                            nav.IsStopped = true;
                            // 此时不应继续执行移动逻辑，直接返回或跳过
                            States[index] = state;
                            NavData[index] = nav;
                            return;
                        }

                        // --- A. 基础数据 ---
                        float3 currentWaypoint = nav.Waypoints[nav.WaypointIndex];
                        float distToWaypoint = math.distance(state.Position, currentWaypoint);
                        bool isFinalPoint = nav.WaypointIndex >= nav.Waypoints.Length - 1;

                        // --- B. 防卡死检测 (Stuck Detection) ---
                        nav.StuckTimer += Dt;
                        if (nav.StuckTimer > 1.0f) // 每秒检查一次
                        {
                            float movedDist = math.distance(state.Position, nav.LastPosition);
                            // 如果1秒内移动极少，且并不是因为到达终点而停止
                            if (movedDist < 0.2f && !nav.IsStopped)
                            {
                                // 策略1: 拐角卡死 -> 如果离路点很近，直接跳过 (Skip)
                                if (distToWaypoint < 3.0f && !isFinalPoint)
                                {
                                    nav.WaypointIndex++;
                                    nav.WaypointTimer = 0;
                                    // 更新目标为下一个点
                                    if (nav.WaypointIndex < nav.Waypoints.Length)
                                        currentWaypoint = nav.Waypoints[nav.WaypointIndex];
                                }
                                // 策略2: 死路/完全卡死 -> 强制重寻路 (Repath)
                                else
                                {
                                    nav.Waypoints.Clear();
                                    nav.WaypointIndex = 0;
                                    // 设置一个无效的目标，强迫 PathJob 下一帧重新计算
                                    nav.LastPathTarget = new float3(-9999, -9999, -9999);
                                    nav.HasPath = false;
                                    nav.StuckTimer = 0;
                                    // 此时可以直接返回，等待下一帧
                                    NavData[index] = nav;
                                    return;
                                }
                            }
                            nav.LastPosition = state.Position;
                            nav.StuckTimer = 0;
                        }

                        // --- C. 路点超时 (Waypoint Timeout) ---
                        // 如果试图去同一个路点花了太久(5秒)，可能那个点在障碍物里
                        nav.WaypointTimer += Dt;
                        if (nav.WaypointTimer > 5.0f && !isFinalPoint)
                        {
                            nav.WaypointIndex++;
                            nav.WaypointTimer = 0;
                            if (nav.WaypointIndex < nav.Waypoints.Length)
                                currentWaypoint = nav.Waypoints[nav.WaypointIndex];
                        }

                        // [v6.2 修复] 防吞点判定
                        // 如果是中间点，使用 0.6f (略大于 Agent 半径 0.5f 即可)
                        // 1.5f 太大了，会导致 Agent 在离拐角还有 1.5米时就提前切弯，导致撞墙或路径跳变
                        float stopRadius = isFinalPoint ? StopDistance.x : StopDistance.y;

                        // 特殊处理：如果这是刚计算出的路径，且我们还在 index 0 (起点)
                        // 且距离非常近，我们希望立即跳过它，不要等下一帧
                        if (nav.WaypointIndex == 0 && distToWaypoint < 0.1f)
                        {
                            nav.WaypointIndex++;
                            nav.WaypointTimer = 0;
                            if (nav.WaypointIndex >= nav.Waypoints.Length)
                            {
                                // 路径极短（起点即终点）
                                nav.HasPath = false;
                                nav.IsStopped = true;
                                States[index] = state; NavData[index] = nav; return;
                            }
                            // 立即切换到下一个有效点
                            currentWaypoint = nav.Waypoints[nav.WaypointIndex];
                            distToWaypoint = math.distance(state.Position, currentWaypoint);
                            // 重新计算是否是终点
                            isFinalPoint = nav.WaypointIndex >= nav.Waypoints.Length - 1;
                            stopRadius = isFinalPoint ? StopDistance.x : StopDistance.y;
                        }

                        if (state.CurrentAction == ActionType.Combat)
                        {
                            if (state.SelectedSkillIndex != -1)
                                stopRadius = GetSkill(Stats[index].SkillIDs[state.SelectedSkillIndex]).MinRange;
                            else
                                stopRadius = 1.0f;
                        }

                        if (distToWaypoint < stopRadius)
                        {
                            nav.WaypointIndex++;
                            nav.WaypointTimer = 0;
                            if (nav.WaypointIndex >= nav.Waypoints.Length)
                            {
                                nav.IsStopped = true;
                                if (state.CurrentAction != ActionType.Combat && math.distance(state.Position, state.TargetPosition) < 2.0f)
                                    state.Position = currentWaypoint;
                            }
                            else
                            {
                                currentWaypoint = nav.Waypoints[nav.WaypointIndex];
                            }
                        }

                        // D. 计算速度
                        if (!nav.IsStopped)
                        {
                            float3 desiredDir = math.normalize(currentWaypoint - state.Position);

                            // 体力惩罚
                            float maxSpeed = stats.MoveSpeed;
                            if (state.CurrentStamina <= 0.0f) maxSpeed *= 0.2f;

                            float3 desiredVel = desiredDir * maxSpeed;

                            // 计算 RVO + 分离力
                            // 注意：CalculateRVOVelocity 返回的是速度向量，需要乘 Dt 变位移
                            float3 bestVel = CalculateRVOVelocity(desiredVel, state.Position, index, maxSpeed);
                            activeMoveVec = bestVel * Dt;

                            UpdateRotation(ref state, ref nav, activeMoveVec);
                        }
                    }
                    else
                    {
                        // Idle 状态下的分离力 (防止重叠)
                        float3 pushVel = CalculateRVOVelocity(float3.zero, state.Position, index, stats.MoveSpeed);
                        activeMoveVec = pushVel * Dt;

                        UpdateRotation(ref state, ref nav, float3.zero);
                    }
                }
            }

            // =======================================================================
            // 3. 最终位移合成与碰撞 (Final Integration)
            // =======================================================================

            // 总位移 = 主动位移 + 被动物理惯性位移
            float3 physicsMoveVec = state.AccumulatedVelocity * Dt;
            float3 finalPos = state.Position + activeMoveVec + physicsMoveVec;

            // [v20.0 FIX START] 完全重写 碰撞与边界处理 逻辑
            // 区分 地面移动(受NavMesh约束) 和 空中移动(受物理与重力主导)

            if (state.IsPlayerControlled)
            {
                if (state.IsFlying)
                {
                    // 飞行模式：简单的防穿地
                    NavMeshLocation groundHit = query.MapLocation(finalPos, new float3(1, 100, 1), 0);
                    if (query.IsValid(groundHit))
                    {
                        float groundY = groundHit.position.y;
                        if (finalPos.y < groundY + 0.5f) finalPos.y = groundY + 0.5f;
                    }
                    state.Position = finalPos;
                    state.PhysState = PhysicsState.Floating; // 飞行总是浮空
                }
                else
                {
                    // [地面模式]: 必须手动计算落地，更新 Grounded 状态

                    // 1. 尝试水平移动 (使用 NavMesh 防止穿墙)
                    float3 targetHorizPos = new float3(finalPos.x, state.Position.y, finalPos.z);
                    NavMeshLocation newLoc = query.MoveLocation(nav.CurrentLocation, targetHorizPos, -1);

                    float nextX = state.Position.x;
                    float nextZ = state.Position.z;

                    if (query.IsValid(newLoc))
                    {
                        nav.CurrentLocation = newLoc;
                        nextX = newLoc.position.x;
                        nextZ = newLoc.position.z;
                    }

                    // 2. 垂直落地检测 (Raycast/MapLocation)
                    // 我们在“脚下”和“预估落点”寻找地面高度
                    float currentVerticalY = finalPos.y; // 包含重力下落后的高度

                    NavMeshLocation groundHit = query.MapLocation(new float3(nextX, currentVerticalY, nextZ), new float3(1.0f, 5.0f, 1.0f), 0);

                    bool isGrounded = false;

                    if (query.IsValid(groundHit))
                    {
                        float groundY = groundHit.position.y;

                        // 判定阈值：如果脚底接近地面，且垂直速度向下或为0
                        // 0.2f 是吸附容差
                        if (currentVerticalY <= groundY + 0.2f && state.AccumulatedVelocity.y <= 0.1f)
                        {
                            isGrounded = true;
                            currentVerticalY = groundY; // 修正高度 (贴地)
                            state.AccumulatedVelocity.y = 0; // 消除垂直动能
                        }
                    }

                    // 3. 更新状态
                    if (isGrounded)
                    {
                        state.PhysState = PhysicsState.Grounded;
                    }
                    else
                    {
                        state.PhysState = PhysicsState.Launched;
                    }

                    state.Position = new float3(nextX, currentVerticalY, nextZ);
                }
            }
            else
            {
                // 判定是否处于脱离 NavMesh 导航的状态 (飞行 或 滞空/击飞)
                bool isAirborneMovement = state.IsFlying || state.PhysState == PhysicsState.Floating || state.PhysState == PhysicsState.Launched;

                if (isAirborneMovement)
                {
                    // [空中模式]
                    // 1. 直接应用物理位移 (允许越过 NavMesh 的缺口)
                    state.Position = finalPos;

                    // 2. 落地检测 (Raycast / MapLocation)
                    // 检测当前位置正下方是否有 NavMesh 地面
                    NavMeshLocation groundHit = query.MapLocation(state.Position, new float3(1.0f, 10.0f, 1.0f), 0);

                    if (query.IsValid(groundHit))
                    {
                        float groundY = groundHit.position.y;

                        // 简单落地判定：如果脚底低于地面
                        if (state.Position.y <= groundY + 0.1f)
                        {
                            // [落地]
                            // 如果不是飞行模式，则吸附地面并切换状态
                            if (!state.IsFlying)
                            {
                                state.Position.y = groundY;
                                state.PhysState = PhysicsState.Grounded;
                                state.AccumulatedVelocity = float3.zero; // 落地动能消除 (或保留部分x,z作为滑行)
                                nav.CurrentLocation = groundHit; // 重新同步 NavMesh 位置
                            }
                            else
                            {
                                // 飞行模式下的防穿地
                                state.Position.y = math.max(state.Position.y, groundY + 0.5f);
                            }
                        }
                    }
                    // 如果下方没有 NavMesh (比如飞到了深渊上方)，则不做处理，让它继续掉落或飞行
                }
                else
                {
                    // [地面模式] (PhysicsState.Grounded)
                    // 严格贴合 NavMesh 移动，防止穿墙

                    // MoveLocation 会自动处理贴地，所以我们传入 targetHorizPos (保持Y不变或者设为当前Y)
                    float3 targetHorizPos = new float3(finalPos.x, state.Position.y, finalPos.z);

                    // 使用 extents 稍微大一点以容错
                    NavMeshLocation newLoc = query.MoveLocation(nav.CurrentLocation, targetHorizPos, -1);

                    if (query.IsValid(newLoc))
                    {
                        // 成功在 NavMesh 上移动
                        state.Position = newLoc.position;
                        nav.CurrentLocation = newLoc;

                        // 地面状态下，强制垂直速度为 0 (防止微小重力累积)
                        state.AccumulatedVelocity.y = 0;
                    }
                    else
                    {
                        // 移动失败 (卡住)，回退位置
                        // 可选：在这里记录 Stuck 状态
                    }
                }
            }
            // 写回
            States[index] = state;
            NavData[index] = nav;
        }

        // =======================================================================
        // HELPERS (保持不变)
        // =======================================================================

        private bool HandleTeleport(ref EntityState state, ref AgentNavData nav, ref NavMeshQuery query)
        {
            if (state.TeleportMode != 0)
            {
                NavMeshLocation targetLoc = default;
                bool valid = false;

                if (state.TeleportMode == 2) // ToHome
                {
                    targetLoc = nav.CachedHomeLocation;
                    valid = query.IsValid(targetLoc);
                }
                else // Arbitrary
                {
                    targetLoc = query.MapLocation(state.TargetPosition, Extents, 0); // 修正：这里用 TargetPosition 或 Position 取决于上下文
                    if (!valid) targetLoc = query.MapLocation(state.Position, Extents, 0);
                    valid = query.IsValid(targetLoc);
                }

                if (valid)
                {
                    nav.CurrentLocation = targetLoc;
                    state.Position = targetLoc.position;
                    nav.HasPath = false;
                    nav.IsStopped = true;
                    nav.Waypoints.Clear();

                    // [Fix] 重置物理状态
                    state.PhysState = PhysicsState.Grounded;
                    state.AccumulatedVelocity = float3.zero;
                    state.ExternalForce = float3.zero;

                    state.TeleportMode = 0;
                    return true;
                }
                state.TeleportMode = 0;
            }
            return false;
        }

        private float3 CalculateRVOVelocity(float3 desiredVel, float3 myPos, int myIndex, float maxSpeed)
        {
            float3 bestVel = float3.zero;
            float minPenalty = float.MaxValue;

            // [v16.4] 强分离力 (Hard Separation)
            float3 separationForce = float3.zero;

            int myGridID = GridIDs[myIndex];
            if (myGridID >= 0 && myGridID < GridWidth)
            {
                var bucket = SpatialBuckets[myGridID];
                int start = bucket.StartIndex;
                int end = start + bucket.Count;
                int checkCount = 0;

                for (int i = start; i < end; i++)
                {
                    if (checkCount++ > 15) break; // 性能保护

                    int otherIdx = SortedIndices[i];
                    if (otherIdx == myIndex) continue;

                    var otherState = ReadOnlyStates[otherIdx];
                    if (otherState.CurrentAction == ActionType.Dead) continue;

                    float3 toOther = otherState.Position - myPos;
                    float distSq = math.lengthsq(toOther);

                    // 个人空间 (Personal Space)
                    float personalSpace = 1.2f;

                    if (distSq < personalSpace * personalSpace)
                    {
                        float dist = math.sqrt(distSq);
                        float3 pushDir = (dist < 0.001f) ? new float3(1, 0, 0) : -math.normalize(toOther);

                        float penetration = personalSpace - dist;
                        float strength = 15.0f * (penetration / personalSpace);

                        separationForce += pushDir * strength;
                    }
                }
            }

            // 如果太挤了，优先弹开
            if (math.lengthsq(separationForce) > 0.5f)
            {
                return separationForce * 2.0f;
            }

            float3 finalDesiredVel = desiredVel + separationForce;

            // RVO 采样
            for (int i = 0; i < 8; i++)
            {
                float3 candidate;
                if (i == 0)
                {
                    candidate = finalDesiredVel;
                }
                else
                {
                    float angle = (i % 2 == 0 ? 1 : -1) * (i + 1) / 2 * 20.0f;
                    float radians = math.radians(angle);
                    float sin = math.sin(radians);
                    float cos = math.cos(radians);

                    float3 rotated = new float3(
                        finalDesiredVel.x * cos - finalDesiredVel.z * sin,
                        0,
                        finalDesiredVel.x * sin + finalDesiredVel.z * cos
                    );
                    if (i > 4) rotated *= 0.5f;
                    candidate = rotated;
                }

                float penalty = RVOSolver.EvaluateVelocity(
                    candidate, myPos, 0.5f, myIndex,
                    ReadOnlyStates, SortedIndices, SpatialBuckets, myGridID, GridWidth, CellSize
                );

                penalty += math.distance(candidate, finalDesiredVel) * 1.5f;

                if (penalty < minPenalty)
                {
                    minPenalty = penalty;
                    bestVel = candidate;
                }
            }

            // 叠加分离力
            bestVel += separationForce;

            if (math.lengthsq(bestVel) > maxSpeed * maxSpeed)
                bestVel = math.normalize(bestVel) * maxSpeed;

            return bestVel;
        }

        internal SkillData GetSkill(int index)
        {
            SkillData data = new SkillData();
            data.ID = -1;
            if (index >= 0 && index < SkillIndexMap.Length)
            {
                int realIndex = SkillIndexMap[index];
                if (realIndex != -1) data = SkillDatabase[realIndex];
            }
            return data;
        }

        private void UpdateRotation(ref EntityState state, ref AgentNavData nav, float3 actualMove)
        {
            float3 lookDir = float3.zero;
            float3 desiredMoveDir = float3.zero;
            if (nav.HasPath && nav.Waypoints.Length > nav.WaypointIndex)
            {
                desiredMoveDir = math.normalize(nav.Waypoints[nav.WaypointIndex] - state.Position);
            }

            if (state.CurrentAction == ActionType.Combat)
            {
                int faceID = (state.FocusTargetID != -1) ? state.FocusTargetID : state.TargetID;
                if (faceID != -1 && faceID < ReadOnlyStates.Length)
                {
                    float3 targetPos = ReadOnlyStates[faceID].Position;
                    float3 dir = math.normalize(targetPos - state.Position);
                    lookDir = dir;
                }
                else
                {
                    lookDir = (math.lengthsq(actualMove) > 0.0001f) ? math.normalize(actualMove) : desiredMoveDir;
                }
            }
            else
            {
                lookDir = (math.lengthsq(actualMove) > 0.0001f) ? math.normalize(actualMove) : desiredMoveDir;
            }

            if (math.lengthsq(lookDir) > 0.001f)
            {
                float3 flatDir = new float3(lookDir.x, 0, lookDir.z);
                if (math.lengthsq(flatDir) > 0.01f)
                {
                    float turnSpeed = (state.CurrentAction == ActionType.Combat) ? 20.0f : 10.0f;
                    state.Direction = math.lerp(state.Direction, math.normalize(flatDir), Dt * turnSpeed);
                    state.Direction = math.normalize(state.Direction);
                }
            }
        }
    }
}
