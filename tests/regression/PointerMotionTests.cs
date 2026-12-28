using System;
using System.Drawing;
using Portal;

internal static class PointerMotionTests
{
    private static int checks;
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
        checks++;
        Console.WriteLine("PASS " + description);
    }
    private static void Equal(Point actual, int x, int y, string description)
    { Check(actual.X == x && actual.Y == y, description); }

    private static void Run()
    {
        var motion = new PointerMotion();
        Equal(motion.Scale(100, -100, 96d / 160d * 0.8d), 48, -48, "160-to-96 DPI with 0.8 user speed scales both directions to 0.48");
        motion.Reset();
        Equal(motion.Scale(1, -1, 0.5), 0, 0, "first half-pixel event is retained, not rounded away from zero");
        Equal(motion.Scale(1, -1, 0.5), 1, -1, "two half-pixel events produce one pixel symmetrically");
        motion.Reset();
        Equal(motion.Scale(1, 1, 0.5), 0, 0, "reversal setup retains independent fractions");
        Equal(motion.Scale(-1, 1, 0.5), 0, 1, "reversal cancels X fraction while Y continues");
        Equal(motion.Scale(-2, 0, 0.5), -1, 0, "reverse movement has no forward residue");
        motion.Reset();
        Equal(motion.Scale(-1, 1, 0.75), 0, 0, "negative and positive subpixels truncate toward zero");
        Equal(motion.Scale(0, 0, 8), 0, 0, "zero event does not create movement or discard fractional state");
        Equal(motion.Scale(-1, 1, 0.25), -1, 1, "retained fractions combine with later motion");
        motion.Reset();
        motion.Scale(1, -1, 0.5);
        motion.Reset();
        Equal(motion.Scale(1, -1, 0.5), 0, 0, "reset discards old session fractions");
        motion.Reset();
        long x = 0, y = 0;
        for (int i = 0; i < 100000; i++) { Point p = motion.Scale(1, -1, 0.375); x += p.X; y += p.Y; }
        Check(x == 37500 && y == -37500, "100000-event fractional drag retains every accumulated whole pixel");
        for (int i = 0; i < 100000; i++) { Point p = motion.Scale(-1, 1, 0.375); x += p.X; y += p.Y; }
        Check(x == 0 && y == 0, "equal long reverse drag returns to origin");
        motion.Reset();
        x = 0; y = 0;
        for (int i = 0; i < 100000; i++) { Point p = motion.Scale(1, -1, 96d / 160d * 0.8d); x += p.X; y += p.Y; }
        Check(Math.Abs(x - 48000) <= 1 && Math.Abs(y + 48000) <= 1 && x == -y,
            "non-binary DPI factor stays symmetric and within one fractional pixel over a long drag");
        motion.Reset();
        Equal(motion.Scale(8, -8, 0), 1, -1, "zero factor clamps to 0.125");
        Equal(motion.Scale(8, -8, -100), 1, -1, "negative factor cannot invert movement");
        Equal(motion.Scale(2, -2, 100), 16, -16, "large factor clamps to 8");
        Equal(motion.Scale(3, -3, Double.NaN), 3, -3, "NaN uses neutral factor without poisoning state");
        Equal(motion.Scale(2, -2, Double.PositiveInfinity), 16, -16, "positive infinity clamps safely");
        Equal(motion.Scale(8, -8, Double.NegativeInfinity), 1, -1, "negative infinity clamps safely");
        Equal(motion.Scale(Int32.MaxValue, Int32.MinValue, 0.125), 12500, -12500, "input integer extremes clamp before multiplication");
        Equal(motion.Scale(100000, -100000, 8), 100000, -100000, "output saturates within 100000 per axis");
        Equal(motion.Scale(0, 0, 1), 0, 0, "saturation leaves no queued phantom movement");
        motion.Reset();
        motion.Scale(1, -1, 0.5);
        Equal(motion.Scale(100000, -100000, 1), 100000, -100000, "saturation discards even fractional excess");
        Equal(motion.Scale(1, -1, 0.5), 0, 0, "small event after saturation starts with clean remainder");
        motion.Reset();
        Equal(motion.Scale(1, -1, 0.999), 0, 0, "values below an integer are not rounded up");
        Equal(motion.Scale(1, -1, 1.001), 2, -2, "opposite signed remainders accumulate consistently");
    }

    private static int Main()
    {
        try { Run(); Console.WriteLine("TOTAL PASS " + checks + "; pure arithmetic, no mouse input, UI, clipboard or network."); return 0; }
        catch (Exception error) { Console.Error.WriteLine("FAIL " + error.Message); return 1; }
    }
}
