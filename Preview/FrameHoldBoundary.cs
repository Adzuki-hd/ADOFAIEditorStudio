using System;

namespace ADOFAIEditorStudio.Preview
{
    internal static class FrameHoldBoundary
    {
        /// <summary>
        /// 返回严格早于原生 double 事件起点的最大 float。
        /// 求值器接收 float 时间；直接转换若向上舍入，会把远端/透明事件提前算进上一张正常帧。
        /// </summary>
        internal static float TimeBefore(double start)
        {
            if (double.IsNaN(start) || double.IsInfinity(start) || start <= 0d)
            {
                return float.NaN;
            }

            float candidate = (float)start;
            if (float.IsPositiveInfinity(candidate))
            {
                candidate = float.MaxValue;
            }
            if (float.IsNaN(candidate) || candidate <= 0f)
            {
                return float.NaN;
            }

            if ((double)candidate >= start)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(candidate), 0);
                bits--;
                candidate = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
            }

            return candidate > 0f && !float.IsNaN(candidate) && !float.IsInfinity(candidate)
                ? candidate
                : float.NaN;
        }
    }
}
