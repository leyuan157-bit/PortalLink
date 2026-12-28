using System;
using System.Drawing;

namespace Portal
{
    // One instance per receiving input stream; callers reset on session or
    // speed changes. Fractions represent receiver pixels, independently per axis.
    internal sealed class PointerMotion
    {
        private const int Limit = 100000;
        private double remainderX, remainderY;

        internal Point Scale(int dx, int dy, double factor)
        {
            if (Double.IsNaN(factor)) factor = 1d;
            factor = Math.Max(0.125d, Math.Min(8d, factor));
            return new Point(ScaleAxis(dx, factor, ref remainderX), ScaleAxis(dy, factor, ref remainderY));
        }

        internal void Reset()
        {
            remainderX = remainderY = 0d;
        }

        private static int ScaleAxis(int movement, double factor, ref double remainder)
        {
            movement = Math.Max(-Limit, Math.Min(Limit, movement));
            double total = movement * factor + remainder;
            // Discard saturation excess so later zero/small movements cannot
            // release a backlog of motion from one oversized input event.
            if (total >= Limit) { remainder = 0d; return Limit; }
            if (total <= -Limit) { remainder = 0d; return -Limit; }
            int whole = (int)Math.Truncate(total);
            remainder = total - whole;
            return whole;
        }
    }
}
