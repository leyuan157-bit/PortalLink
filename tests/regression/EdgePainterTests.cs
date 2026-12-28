using System;
using System.Collections.Generic;
using System.Drawing;
using Portal;

// Calls the production painter only on an in-memory Bitmap. No Form, application
// entry point, timer, network, clipboard, hook, or native input is instantiated.
internal static class EdgePainterTests
{
    private static int checks, failures;
    private static readonly List<string> failed = new List<string>();
    private static void Check(bool condition, string description)
    {
        checks++;
        if (!condition) { failures++; if (failed.Count < 12) failed.Add(description); }
    }
    private static Color[] Render(double seconds, bool connected, bool hover, double progress)
    {
        const int height = 320;
        int width = hover ? 24 : 12;
        using (Bitmap bitmap = new Bitmap(width, height))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            EdgePainter.Draw(graphics, width, height, seconds, hover, progress, connected);
            var core = new List<Color>();
            for (int y = 4; y < height; y += 8)
            {
                // Ignore hover chevrons and the progress bar; sample the brightest
                // pixel across the narrow animated color core at each height.
                if (Math.Abs(y - height / 2) <= 32) continue;
                Color best = Color.Black;
                int maximum = -1;
                for (int x = Math.Max(3, width / 2 - 4); x <= Math.Min(width - 1, width / 2 + 4); x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    int value = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    if (value > maximum) { maximum = value; best = pixel; }
                }
                core.Add(best);
            }
            return core.ToArray();
        }
    }
    private static bool HasRainbow(Color[] core)
    {
        var sectors = new HashSet<int>();
        int colored = 0;
        foreach (Color color in core)
        {
            if (color.GetSaturation() > .35 && Math.Max(color.R, Math.Max(color.G, color.B)) > 100)
            { colored++; sectors.Add((int)(color.GetHue() / 60)); }
        }
        return colored >= core.Length * .8 && sectors.Count >= 3;
    }
    private static void LongRunningStates()
    {
        // Include a value just before the old 1000/.12 phase crosses zero and
        // one just after RGB first leaves its legal range, plus real long runs.
        double[] times = { 0, 1.7, 8333, 8334.25, 8340, 86400, 604800, 2592000 };
        foreach (double seconds in times)
        foreach (bool connected in new[] { false, true })
        foreach (bool hover in new[] { false, true })
        foreach (double progress in new[] { -1.0, .5, 1.0 })
        {
            string label = "seconds=" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " connected=" + connected + " hover=" + hover + " progress=" + progress.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try { Check(HasRainbow(Render(seconds, connected, hover, progress)), "rainbow remains colored: " + label); }
            catch (Exception error) { Check(false, "render threw " + error.GetType().Name + ": " + label); }
        }
    }
    private static void RepeatingColorAndConnectionState()
    {
        foreach (bool connected in new[] { false, true })
        foreach (double days in new[] { 1.0, 7.0, 30.0 })
        {
            // At the painter's current rate, a whole day is an integer number of
            // hue cycles. The wave may be elsewhere, but the color at each height
            // should retain the startup phase rather than reversing or flattening.
            try
            {
                Color[] first = Render(1.7, connected, false, -1);
                Color[] later = Render(1.7 + days * 86400, connected, false, -1);
                bool same = first.Length == later.Length;
                for (int i = 0; i < first.Length && same; i++)
                    same = Math.Abs(first[i].R - later[i].R) <= 2 && Math.Abs(first[i].G - later[i].G) <= 2 && Math.Abs(first[i].B - later[i].B) <= 2;
                Check(same, "whole-day color phase remains unchanged: days=" + days + " connected=" + connected);
            }
            catch (Exception error) { Check(false, "phase render threw " + error.GetType().Name + ": days=" + days + " connected=" + connected); }
        }
        foreach (double seconds in new[] { 1.7, 8340.0, 2592000.0 })
        {
            try
            {
                Color[] online = Render(seconds, true, false, -1), offline = Render(seconds, false, false, -1);
                bool dimmer = online.Length == offline.Length;
                for (int i = 0; i < online.Length && dimmer; i++)
                    dimmer = Math.Max(offline[i].R, Math.Max(offline[i].G, offline[i].B)) < Math.Max(online[i].R, Math.Max(online[i].G, online[i].B));
                Check(dimmer, "disconnected color remains dimmer: seconds=" + seconds);
            }
            catch (Exception error) { Check(false, "connection-state render threw " + error.GetType().Name + ": seconds=" + seconds); }
        }
    }
    private static int Main()
    {
        LongRunningStates(); RepeatingColorAndConnectionState();
        foreach (string message in failed) Console.Error.WriteLine("FAIL " + message);
        Console.WriteLine("Edge painter: " + (checks - failures) + "/" + checks + " passed; " + failures
            + " failed. Bitmap/Graphics only; no windows, hooks, clipboard or input.");
        return failures == 0 ? 0 : 1;
    }
}
