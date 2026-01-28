using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Experimental.AI; // 核心命名空间

namespace EcoSim
{
    // 用于存储导航状态的 Native 结构
    // [新增] 导航专用数据
    public struct AgentNavData
    {
        public NavMeshLocation CurrentLocation; // 当前在 NavMesh 上的多边形位置
        public NavMeshLocation CachedHomeLocation;
        public byte StuckCount;             // [v1.9 NEW] 连续寻路失败次数
        public bool NeedsRescue;            // [v1.9 NEW] 请求脱困救援
        public float3 Destination;              // 当前寻路的目标
        public float3 LastPathTarget;           // 上一次计算路径的目标（用于去重）

        // 路径点缓存 (512字节约能存 40 个 float3，足够单次寻路)
        public FixedList512Bytes<float3> Waypoints;

        public int WaypointIndex;               // 当前走到了第几个点
        public bool HasPath;                    // 是否有有效路径
        public bool IsStopped;                  // 逻辑上是否停止

        public float3 LastPosition; // 上一秒的位置
        public float StuckTimer;    // 卡死计时器
        public float WaypointTimer; // 试图到达当前路点的计时器
    }
}
