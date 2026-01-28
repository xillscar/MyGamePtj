using System.Collections.Generic;
using UnityEngine;

namespace EcoSim
{
    [System.Serializable]
    public struct ShopItemConfig
    {
        public int ItemID;
        public int InitialStock;
        public int MaxStock;
        [Range(0.1f, 100.0f)]
        public float PriceMultiplier; // 允许该商店价格浮动
        [Tooltip("常驻商品：必定出现在货架上，不会被随机替换")]
        public bool IsPermanent; // [New]
    }

    public class BuildingMarker : MonoBehaviour
    {
        public BuildingType Type;
        public FactionType OwnerFaction;
        public float Radius = 5.0f;
        public int MaxCapacity = 20;

        // 经济参数
        [Header("花费")]
        public int EntryCost = 0;
        [Header("工资")]
        public int HourlyWage = 0;
        [Header("消耗时间")]
        public float CostTime = 0f;


        [Header("Shop Configuration")]
        [Tooltip("运行时货架能摆放的商品种类数量")]
        public int ShelfCapacity = 5; // [v3.4 NEW] 新增字段
        // [v3.3 NEW] 商店专用配置
        [Header("Shop Configuration")]
        public List<ShopItemConfig> ShopItems = new List<ShopItemConfig>();

        private void OnDrawGizmosSelected()//OnDrawGizmos()
        {
            // 简单的可视化，方便在 Scene 窗口看
            switch (Type)
            {
                case BuildingType.House: Gizmos.color = Color.green; break;
                case BuildingType.Workplace: Gizmos.color = Color.yellow; break;
                case BuildingType.Restaurant: Gizmos.color = Color.red; break;
                case BuildingType.Shop: Gizmos.color = Color.blue; break;
            }
            Gizmos.DrawWireSphere(transform.position, Radius);
            Gizmos.DrawIcon(transform.position, "build_icon.png", true); // 可选
        }
    }
}
