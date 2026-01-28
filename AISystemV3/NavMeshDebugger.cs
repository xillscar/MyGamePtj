using UnityEngine;
using UnityEngine.AI;

public class NavMeshDebugger : MonoBehaviour
{
    void OnDrawGizmos()
    {
        // 在障碍物位置采样 NavMesh
        NavMeshHit hit;
        Vector3 testPos = transform.position;

        if (NavMesh.SamplePosition(testPos, out hit, 1.0f, NavMesh.AllAreas))
        {
            // 如果障碍物中心能采样到 NavMesh，说明烘焙有问题
            Gizmos.color = Color.red;
            Gizmos.DrawSphere(hit.position, 0.3f);
            Debug.LogWarning($"障碍物位置 {testPos} 存在 NavMesh！烘焙有问题！");
        }
        else
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawSphere(testPos, 0.3f);
        }
    }
}
