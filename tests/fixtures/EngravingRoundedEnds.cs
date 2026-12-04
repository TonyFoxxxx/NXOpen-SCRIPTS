using System;
using System.Collections.Generic;
using P = EngravingCenterlines.P;
using R = EngravingCenterlines.Region;
using B = EngravingCenterlines.Bezier;

public class RoundedEndChecks
{
    static void Cubic(List<P> points, int samples, P b, P c, P d)
    {
        var curve = new B { A = points[points.Count - 1], B = b, C = c, D = d };
        for (int i = 1; i <= samples; i++) points.Add(curve.At(i / (double)samples));
    }

    // Synthetic open hook, diagonal and foot. The two differently rounded
    // ends and the bend have different widths. No font or CAD file is used.
    static List<P> Hook(int n)
    {
        var p = new List<P> { new P(.01, 1.04) };
        Cubic(p, n, new P(-.08,1.04), new P(-.11,1.08), new P(-.12,1.18));
        Cubic(p, n, new P(-.18,1.47), new P(.05,1.69), new P(.36,1.69));
        Cubic(p, n, new P(.78,1.70), new P(1.06,1.45), new P(1.04,1.13));
        Cubic(p, n, new P(1.04,.98), new P(.93,.81), new P(.86,.71));
        p.Add(new P(.56,.27)); p.Add(new P(1.13,.31));
        Cubic(p, n, new P(1.23,.32), new P(1.30,.27), new P(1.32,.17));
        Cubic(p, n, new P(1.35,.07), new P(1.29,.05), new P(1.21,.04));
        p.Add(new P(.29,-.02));
        Cubic(p, n, new P(.15,-.03), new P(.05,.06), new P(.14,.20));
        p.Add(new P(.53,.79));
        Cubic(p, n, new P(.65,.97), new P(.73,1.09), new P(.72,1.19));
        Cubic(p, n, new P(.71,1.33), new P(.58,1.43), new P(.43,1.43));
        Cubic(p, n, new P(.28,1.43), new P(.16,1.34), new P(.19,1.19));
        Cubic(p, n, new P(.22,1.08), new P(.17,1.04), p[0]);
        p.RemoveAt(p.Count - 1);
        return p;
    }

    static void Arc(List<P> p, double x, double y, double r, double first, double last, int n)
    {
        for (int i = 0; i <= n; i++)
        {
            double theta = first + (last - first) * i / n;
            P q = new P(x + r * Math.Cos(theta), y + r * Math.Sin(theta));
            if (p.Count == 0 || (q - p[p.Count - 1]).Length > 1e-12) p.Add(q);
        }
    }

    static void BottomCap(List<P> p, double center, double y, double w, double a, double b, int n)
    {
        Arc(p, center - w + a, y + a, a, Math.PI, 1.5 * Math.PI, n);
        Arc(p, center + w - b, y + b, b, 1.5 * Math.PI, 2 * Math.PI, n);
    }

    static List<P> Hairpin(int n)
    {
        var p = new List<P>();
        const double r = .58, w = .18;
        Arc(p, 0, 0, r + w, 0, Math.PI, 3 * n);
        BottomCap(p, -r, -.54, w, .08, .10, n);
        Arc(p, 0, 0, r - w, Math.PI, 0, 3 * n);
        BottomCap(p, r, -.48, w, .12, .07, n);
        return p;
    }

    static List<P> Tee(int n)
    {
        var p = new List<P> { new P(-1.5,-.13), new P(1.5,-.13), new P(1.5,.13), new P(.15,.13) };
        Arc(p, .06,.30,.09, 0, Math.PI/2, n);
        Arc(p,-.05,.29,.10, Math.PI/2, Math.PI, n);
        p.Add(new P(-.15,.13)); p.Add(new P(-1.5,.13));
        return p;
    }

    // Two thin, straight serifs across broad stems. Their outer walls continue
    // across each junction even though the inner walls stop at the stems.
    static List<P> SerifBowl(int n)
    {
        const double r = .66, w = .15, v = .078, h = 1.50, s = .43;
        var p = new List<P> {
            new P(-r-w,h-v), new P(-r-s,h-v), new P(-r-s,h+v),
            new P(-r+s,h+v), new P(-r+s,h-v), new P(-r+w,h-v)
        };
        Arc(p, 0, 0, r-w, Math.PI, 2*Math.PI, 4*n);
        p.Add(new P(r-w,h-v)); p.Add(new P(r-s,h-v)); p.Add(new P(r-s,h+v));
        p.Add(new P(r+s,h+v)); p.Add(new P(r+s,h-v)); p.Add(new P(r+w,h-v));
        Arc(p, 0, 0, r+w, 2*Math.PI, Math.PI, 4*n);
        return p;
    }

    static P Transform(P p, double unit, double angle, bool mirror)
    {
        double x = mirror ? -p.X : p.X;
        return new P(11 + unit * (x*Math.Cos(angle) - p.Y*Math.Sin(angle)),
                    -6 + unit * (x*Math.Sin(angle) + p.Y*Math.Cos(angle)));
    }

    static double DistanceToPath(List<B> path, P point)
    {
        double best = double.MaxValue;
        foreach (B b in path)
        {
            P a = b.A;
            for (int i = 1; i <= 32; i++)
            {
                P next = b.At(i / 32.0);
                P closest = EngravingCenterlines.Closest(new EngravingCenterlines.Segment(a, next), point);
                best = Math.Min(best, (point - closest).Length);
                a = next;
            }
        }
        return best;
    }

    static void Check(string name, List<P> outline, P[] tips, P[] landmarks, double unit,
        double angle, bool mirror, int shift, double tipError)
    {
        string label = name + " unit=" + unit + " angle=" + angle + " reflected=" + mirror + " start=" + shift;
        try
        {
            var loop = new List<P>();
            for (int i = 0; i < outline.Count; i++)
                loop.Add(Transform(outline[(i+shift)%outline.Count], unit, angle, mirror));
            if (shift != 0) loop.Reverse();
            var face = new R(new List<List<P>> { loop });
            var raw = EngravingCenterlines.Build(face, .002 * unit);
            var routed = EngravingRoutes.Build(raw, face, .02 * unit, .002 * unit);
            EngravingRoutes.Validate(routed, face, .002 * unit, .0002 * unit);
            if (raw.Circles.Count != 0 || raw.Strokes.Count != 2*tips.Length - 3
                || routed.Curves.Count != tips.Length - 1) throw new Exception("Unexpected raw/routed count " + raw.Strokes.Count + "/" + routed.Curves.Count);
            foreach (var stroke in routed.Strokes) if (stroke.Closed) throw new Exception("Unexpected closure");
            foreach (P expected in tips)
            {
                P tip = Transform(expected, unit, angle, mirror);
                double error = double.MaxValue;
                foreach (var path in routed.Curves)
                    error = Math.Min(error, Math.Min((path[0].A-tip).Length, (path[path.Count-1].D-tip).Length));
                if (error > tipError * unit) throw new Exception("Free endpoint error " + error / unit);
            }
            foreach (P expected in landmarks)
            {
                P point = Transform(expected, unit, angle, mirror);
                double distance = double.MaxValue;
                foreach (var path in routed.Curves) distance = Math.Min(distance, DistanceToPath(path, point));
                if (distance > .035 * unit) throw new Exception("Missed stroke at " + expected.X + "," + expected.Y);
            }
        }
        catch (Exception e) { throw new Exception(label, e); }
    }

    public static int Main()
    {
        return ManagedTestHost.Run(delegate {
            int scenarios = 0;
            foreach (int n in new int[] { 9, 24, 48 })
            foreach (double unit in new double[] { 1, 1.0/25.4 })
            foreach (bool mirror in new bool[] { false, true })
            foreach (int shift in new int[] { 0, 7 })
            {
                double angle = shift == 0 ? 0 : .81;
                Check("hook", Hook(n), new P[] { new P(.034,1.195), new P(1.179,.176) },
                    new P[] { new P(.40,1.56), new P(.87,1.17), new P(.65,.64), new P(.94,.16) },
                    unit, angle, mirror, shift, .012);
                // Half of the measured .36-wide stroke from each flat cap.
                Check("hairpin", Hairpin(n), new P[] { new P(-.58,-.36), new P(.58,-.30) },
                    new P[] { new P(0,.58), new P(-.58,-.15), new P(.58,-.12) },
                    unit, angle, mirror, shift, .002);
                // Genuine short arm of width .30, ending .15 back from its .39 cap.
                Check("short T", Tee(n), new P[] { new P(-1.37,0), new P(1.37,0), new P(0,.24) },
                    new P[] { new P(0,.20) }, unit, angle, mirror, shift, .002);
                Check("straight serifs", SerifBowl(n), new P[] { new P(-1.012,1.50), new P(-.308,1.50),
                    new P(.308,1.50), new P(1.012,1.50) }, new P[] { new P(-.72,1.50), new P(-.60,1.50),
                    new P(.72,1.50), new P(.60,1.50), new P(0,-.66) }, unit, angle, mirror, shift, .002);
                scenarios += 4;
            }
            Console.WriteLine(scenarios + " rounded-terminal scenarios passed");
            return 0;
        });
    }
}
