using UnityEngine;
using Unity.Collections;

namespace EcoSim
{
    public class EcoSimDebugger : MonoBehaviour
    {
        public EcoSimManager manager;
        private Camera _mainCam;

        private void Start()
        {
            _mainCam = Camera.main;
            if (manager == null) manager = GetComponent<EcoSimManager>();
        }

        private void OnGUI()
        {
            //if (manager == null || _mainCam == null) return;

            //// 获取鼠标位置的 Ray
            //Ray ray = _mainCam.ScreenPointToRay(Input.mousePosition);
            //if (Physics.Raycast(ray, out RaycastHit hit))
            //{
            //    // 找到最近的 Entity (这里通过位置暴力搜索最近的，因为Entity是无Collider的)
            //    // 在实际项目中，可以使用 SpatialGrid 来加速查询，或者给Entity加Collider
            //    // 这里为了简单，直接遍历所有 Entity 找距离最近的

            //    // 注意：因为 NativeArray 不能在 Update/OnGUI 中随意访问（可能会与 Job 冲突）
            //    // 只有当 EcoSimManager 的 Update 完成后（Complete()之后），主线程访问才是安全的
            //    // 由于 EcoSimManager 在 Update 里调用了 Complete()，所以在 OnGUI 里访问是安全的。

            //    int closestIndex = -1;
            //    float minDst = 2.0f; // 鼠标选中半径

            //    var states = manager.GetType().GetField("AllStates").GetValue(manager) as NativeArray<EntityState>?;
            //    var stats = manager.GetType().GetField("AllStats").GetValue(manager) as NativeArray<EntityStats>?;
            //    var memories = manager.GetType().GetField("AllMemories").GetValue(manager) as NativeArray<EntityCombatMemory>?;

            //    if (states.HasValue && states.Value.IsCreated)
            //    {
            //        Vector3 hitPos = hit.point;
            //        for (int i = 0; i < states.Value.Length; i++)
            //        {
            //            float d = Vector3.Distance(hitPos, states.Value[i].Position);
            //            if (d < minDst)
            //            {
            //                minDst = d;
            //                closestIndex = i;
            //            }
            //        }

            //        // 如果找到了鼠标下的单位，显示信息
            //        if (closestIndex != -1)
            //        {
            //            var s = states.Value[closestIndex];
            //            var st = stats.Value[closestIndex];
            //            var mem = memories.Value[closestIndex];

            //            GUILayout.BeginArea(new Rect(20, 20, 300, 500), GUI.skin.box);
            //            GUILayout.Label($"<b>Unit ID: {closestIndex}</b>");
            //            GUILayout.Label($"Faction: {st.Faction}");
            //            GUILayout.Label($"Class: {(st.CanRange ? "Ranger/Mage" : "Warrior")}");
            //            GUILayout.Space(5);
            //            GUILayout.Label($"HP: {s.CurrentHealth:F1} / {st.MaxHealth}");
            //            GUILayout.Label($"MP: {s.CurrentMana:F1} / {st.MaxMana}");
            //            GUILayout.Space(5);
            //            GUILayout.Label($"Action: {s.CurrentAction}");
            //            GUILayout.Label($"<color=yellow>Tactic: {s.CurrentTactic}</color>"); // 战术高亮
            //            GUILayout.Label($"Target ID: {s.TargetID}");
            //            GUILayout.Space(5);
            //            GUILayout.Label("<b>--- Combat Memory ---</b>");
            //            if (mem.IsActive)
            //            {
            //                GUILayout.Label($"Hated Enemy: {mem.PrimaryAggressorID}");
            //                GUILayout.Label($"Dmg Received: {mem.DamageReceived:F1}");
            //            }
            //            else
            //            {
            //                GUILayout.Label("(Peaceful)");
            //            }
            //            GUILayout.Space(5);
            //            GUILayout.Label($"Item Slot: {s.ActiveItemSlot}");
            //            GUILayout.EndArea();

            //            // 在世界坐标画个圈标记选中的单位
            //            DebugExtension.DrawCircle(s.Position, Color.yellow, 1.0f);
            //        }
            //    }
            //}
        }
    }

    // 简单的画圈辅助类
    public static class DebugExtension
    {
        public static void DrawCircle(Vector3 center, Color color, float radius)
        {
            Vector3 prevPos = center + new Vector3(radius, 0, 0);
            for (int i = 0; i <= 30; i++)
            {
                float angle = (float)i / 30 * Mathf.PI * 2;
                Vector3 nextPos = center + new Vector3(Mathf.Cos(angle) * radius, 0, Mathf.Sin(angle) * radius);
                Debug.DrawLine(prevPos, nextPos, color);
                prevPos = nextPos;
            }
        }
    }
}
