using EcoSim;

namespace TheGame.Manager
{
    public class ItemManager : Singleton<ItemManager>
    {
        // Start is called before the first frame update
        internal void Initialize()
        {
            // ID 0: Air
            //EcoSimManager.Instance.ItemDatabase[0] = new ItemData { ID = 0, Name = "Empty", MaxStack = 0 };

            // ID 1: Health Potion
            //EcoSimManager.Instance.ItemDatabase[1] = new ItemData
            //{
            //    ID = 1,
            //    Name = "Health Potion",
            //    Type = ItemType.Consumable,
            //    SubType = ItemSubType.Potion,
            //    Level = 1,
            //    Rarity = ItemRarity.Common,
            //    ValueParam = 50,
            //    MaxStack = 20,
            //    BuyPrice = 7,
            //    SellPrice = 2,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Destructible
            //};

            //// ID 2: Mana Potion
            //EcoSimManager.Instance.ItemDatabase[2] = new ItemData
            //{
            //    ID = 2,
            //    Name = "Mana Potion",
            //    Type = ItemType.Consumable,
            //    SubType = ItemSubType.Potion,
            //    Level = 1,
            //    Rarity = ItemRarity.Common,
            //    ValueParam = 30,
            //    MaxStack = 20,
            //    BuyPrice = 13,
            //    SellPrice = 3,
            //    Flags = ItemFlags.Tradeable
            //};

            //// ID 3: Food
            //EcoSimManager.Instance.ItemDatabase[3] = new ItemData
            //{
            //    ID = 3,
            //    Name = "Bread",
            //    Type = ItemType.Consumable,
            //    SubType = ItemSubType.Food,
            //    ValueParam = 20,
            //    MaxStack = 50,
            //    BuyPrice = 5,
            //    SellPrice = 1,
            //    Flags = ItemFlags.Tradeable
            //};

            //// ID 4: Wood (Material)
            //EcoSimManager.Instance.ItemDatabase[4] = new ItemData
            //{
            //    ID = 4,
            //    Name = "Wood",
            //    Type = ItemType.Material,
            //    SubType = ItemSubType.Wood,
            //    MaxStack = 99,
            //    BuyPrice = 2,
            //    SellPrice = 1,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //// ID 5: Ore (Material)
            //EcoSimManager.Instance.ItemDatabase[5] = new ItemData
            //{
            //    ID = 5,
            //    Name = "Iron Ore",
            //    Type = ItemType.Material,
            //    SubType = ItemSubType.Ore,
            //    MaxStack = 99,
            //    BuyPrice = 5,
            //    SellPrice = 2,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[6] = new ItemData
            //{
            //    ID = 5,
            //    Name = "Herb",
            //    Type = ItemType.Material,
            //    SubType = ItemSubType.Herb,
            //    MaxStack = 99,
            //    BuyPrice = 5,
            //    SellPrice = 2,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};


            //EcoSimManager.Instance.ItemDatabase[7] = new ItemData
            //{
            //    ID = 10000,
            //    Name = "Waepon_1",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[8] = new ItemData
            //{
            //    ID = 10001,
            //    Name = "Waepon_2",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[9] = new ItemData
            //{
            //    ID = 10002,
            //    Name = "Waepon_3",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[10] = new ItemData
            //{
            //    ID = 10003,
            //    Name = "Waepon_4",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[11] = new ItemData
            //{
            //    ID = 10004,
            //    Name = "Waepon_5",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[12] = new ItemData
            //{
            //    ID = 10005,
            //    Name = "Waepon_6",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[13] = new ItemData
            //{
            //    ID = 10006,
            //    Name = "Waepon_7",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[14] = new ItemData
            //{
            //    ID = 10007,
            //    Name = "Waepon_8",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[15] = new ItemData
            //{
            //    ID = 10008,
            //    Name = "Waepon_9",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};

            //EcoSimManager.Instance.ItemDatabase[16] = new ItemData
            //{
            //    ID = 10009,
            //    Name = "Waepon_10",
            //    Type = ItemType.Equipment,
            //    SubType = ItemSubType.Weapon,
            //    MaxStack = 1,
            //    BuyPrice = 100,
            //    SellPrice = 15,
            //    Flags = ItemFlags.Tradeable | ItemFlags.Storable
            //};
        }



        internal ItemData GetItem(int index)
        {
            ItemData data = new ItemData();
            data.ID = -1;
            if (index >= 0 && index < EcoSimManager.Instance.ItemIndexMap.Length)
            {
                // 2. 查表获取真实 Index (极快)
                int realIndex = EcoSimManager.Instance.ItemIndexMap[index];

                if (realIndex != -1)
                {
                    // 3. 拿到数据
                    data = EcoSimManager.Instance.ItemDatabase[realIndex];
                }
            }
            return data;
        }

        // ===================================================================================
        // [v4.5 NEW] 物品管理 API (Inventory API)
        // ===================================================================================


        // [API] 供外部调用
        public void CommandEquipItem(int entityIndex, long itemUID, EquipSlot slot)
        {
            EcoSimManager.Instance._equipmentQueue.Enqueue(new EquipmentChangeCommand
            {
                EntityIndex = entityIndex,
                ItemUID = itemUID,
                Slot = slot,
                IsUnequip = false
            });
        }

        public void CommandUnequipItem(int entityIndex, EquipSlot slot)
        {
            EcoSimManager.Instance._equipmentQueue.Enqueue(new EquipmentChangeCommand
            {
                EntityIndex = entityIndex,
                ItemUID = 0,
                Slot = slot,
                IsUnequip = true // 标记为脱下
            });
        }

        /// <summary>
        /// [API] 清空单位背包
        /// </summary>
        public void CommandClearInventory(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= EcoSimManager.Instance.entityCount) return;

            var stats = EcoSimManager.Instance.AllStats[entityIndex];
            int start = stats.InventoryStartIndex;
            int cap = stats.InventoryCapacity;

            for (int i = 0; i < cap; i++)
            {
                EcoSimManager.Instance.AllInventories[start + i] = new InventorySlot { ItemID = 0, Count = 0, UID = 0 };
            }
        }
    }
}
