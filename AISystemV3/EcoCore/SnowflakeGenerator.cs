using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using System.Threading;

namespace EcoSim
{
    public struct SnowflakeGenerator
    {
        // 存储上次生成的状态: [Timestamp (41 bits) | Sequence (22 bits)]
        // 使用 NativeArray 是为了在 Job 间共享引用
        [NativeDisableContainerSafetyRestriction]
        private NativeArray<long> _state;

        // 构造函数
        public SnowflakeGenerator(NativeArray<long> stateBacking)
        {
            _state = stateBacking;
        }

        // ========================================================================
        // 生成下一个 UID (线程安全，无锁)
        // ========================================================================
        // currentTimestamp: 从主线程传入的当前毫秒时间戳 (System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        // ========================================================================
        public unsafe long NextID(long currentTimestamp)
        {
            long* statePtr = (long*)_state.GetUnsafePtr();
            long original, newValue;
            long returnedID;

            // CAS 自旋循环
            do
            {
                original = Interlocked.Read(ref statePtr[0]);

                long lastTimestamp = original >> 22;      // 高41位
                long lastSequence = original & 0x3FFFFF;  // 低22位 (0 ~ 4,194,303)

                long newTimestamp = currentTimestamp;
                long newSequence;

                // 1. 如果时间前进了：重置序列号
                if (newTimestamp > lastTimestamp)
                {
                    newSequence = 0;
                }
                // 2. 如果是同一毫秒 (或时钟回拨)：序列号自增
                else
                {
                    // 强制使用旧时间戳 (防止时钟回拨导致 ID 重复)
                    newTimestamp = lastTimestamp;
                    newSequence = lastSequence + 1;

                    // 极端保护：如果这一毫秒生成超过 400万个，借用下一毫秒
                    // (在游戏里几乎不可能发生，除非 TimeScale 极大)
                    if (newSequence > 0x3FFFFF)
                    {
                        newTimestamp++;
                        newSequence = 0;
                    }
                }

                // 组合新状态
                newValue = (newTimestamp << 22) | newSequence;

                // 组合返回的 UID (标准雪花格式: Time | Seq)
                // 这里我们直接把 internal state 当做 UID，因为它本身就是 Time 有序的
                returnedID = newValue;

            }
            // 尝试原子更新：如果 _state 还是 original，则更新为 newValue，否则重试
            while (Interlocked.CompareExchange(ref statePtr[0], newValue, original) != original);

            return returnedID;
        }
    }
}
