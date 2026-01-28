using System.IO;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace EcoSim
{
    public static class ConfigLoader
    {
        /// <summary>
        /// 从 StreamingAssets 加载二进制配置
        /// </summary>
        /// <param name="filename">例如 "Items.bin"</param>
        public static unsafe NativeArray<T> LoadConfig<T>(string filename) where T : struct
        {
            string path = Application.streamingAssetsPath + "/BinaryConfigs/" + filename;

            if (!File.Exists(path))
            {
                Debug.LogError($"Config not found: {path}");
                return new NativeArray<T>(0, Allocator.Persistent);
            }

            // 读取所有字节
            byte[] bytes = File.ReadAllBytes(path);

            // 解析 Header (前4字节是 Count)
            // 简单起见，我们手动从 byte[] 提取 int
            int count = System.BitConverter.ToInt32(bytes, 0);

            // 创建 NativeArray
            var array = new NativeArray<T>(count, Allocator.Persistent);

            // 核心：直接内存拷贝 (跳过前4个字节的Header)
            int structSize = UnsafeUtility.SizeOf<T>();
            int dataSize = count * structSize;

            // 安全检查
            if (bytes.Length < 4 + dataSize)
            {
                Debug.LogError($"Config file corrupted: {filename}");
                return array;
            }

            // 锁定 C# byte[] 的内存地址
            fixed (byte* sourcePtr = bytes)
            {
                void* destPtr = array.GetUnsafePtr();
                // sourcePtr + 4 跳过 Header
                UnsafeUtility.MemCpy(destPtr, sourcePtr + 4, dataSize);
            }

            Debug.Log($"Loaded {count} entries from {filename}");
            return array;
        }
    }
}
