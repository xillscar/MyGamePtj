using UnityEngine;

namespace EcoSim
{
    public class ResourceMarker : MonoBehaviour
    {
        public int EntityID;
        public ResourceType Type;
        public int Value = 10;
        public int Amount = 100;
        public float RestTime;

        private EcoSimManager _manager;

        [Header("RunTime")]
        public int RAmount;
        public float RRestTime;
        public bool RRestBool;

        public void Init(int id, EcoSimManager manager)
        {
            EntityID = id;
            _manager = manager;
        }

        public void Update()
        {
            if (_manager == null || !_manager.AllStates.IsCreated) return;

            var res = _manager.AllResources[EntityID];

            RAmount = res.AmountLeft;
            RRestBool = res.IsRestBool;
            RRestTime = res.TmpRestTime;
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(transform.position, Vector3.one * 1.0f);
        }
    }
}