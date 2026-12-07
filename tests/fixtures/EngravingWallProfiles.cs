using System;
using System.Collections.Generic;
using P = EngravingCenterlines.P;
using B = EngravingCenterlines.Bezier;
using R = EngravingCenterlines.Region;

// Build independent source walls and compare the routed production curves with
// their generating centerline. No font, original path or glyph ID enters Build.
internal class EngravingWallProfiles
{
    const double Half = 0.16;
    const double Tau = 2 * Math.PI;
    static int cases;

    static void Require(bool ok, string why)
    { if (!ok) throw new InvalidOperationException(why); }

    static P Polar(double angle)
    { return new P(Math.Cos(angle), Math.Sin(angle)); }

    static P Normal(P v)
    { return new P(-v.Y, v.X); }

    static List<P> Arc(P center, double radius, double start, double sweep, int count, bool uneven)
    {
        var points = new List<P>();
        for (int i = 0; i <= count; i++)
        {
            double t = (double)i / count;
            if (uneven) t += 0.07 * Math.Sin(Tau * t);
            points.Add(center + Polar(start + sweep * t) * radius);
        }
        return points;
    }

    static void Append(List<P> path, List<P> next)
    {
        foreach (P p in next)
            if (path.Count == 0 || (p - path[path.Count - 1]).Length > 1e-10) path.Add(p);
    }

    static List<P> Side(List<P> path, int side)
    {
        var wall = new List<P>();
        P u = (path[1] - path[0]).Unit();
        wall.Add(path[0] + Normal(u) * (Half * side));
        for (int i = 1; i + 1 < path.Count; i++)
        {
            P v = (path[i + 1] - path[i]).Unit();
            double turn = Math.Atan2(P.Cross(u, v), P.Dot(u, v));
            if (turn * side < -0.13)
            {
                P normal = Normal(u) * side;
                Append(wall, Arc(path[i], Half, Math.Atan2(normal.Y, normal.X), turn, 30, false));
            }
            else wall.Add(path[i] + Normal(u + v) * (Half * side / (1 + P.Dot(u, v))));
            u = v;
        }
        wall.Add(path[path.Count - 1] + Normal(u) * (Half * side));
        return wall;
    }

    static void EndCap(List<P> wall, P center, bool uneven)
    {
        P normal = wall[wall.Count - 1] - center;
        Append(wall, Arc(center, Half, Math.Atan2(normal.Y, normal.X), -Math.PI, 40, uneven));
    }

    static List<List<P>> Tube(List<P> spine, bool uneven)
    {
        var left = Side(spine, 1);
        var right = Side(spine, -1);
        EndCap(left, spine[spine.Count - 1], uneven);
        right.Reverse();
        Append(left, right);
        EndCap(left, spine[0], !uneven);
        left.RemoveAt(left.Count - 1);
        return new List<List<P>> { left };
    }

    static List<P> Spine(string shape, bool uneven)
    {
        if (shape == "arc") return Arc(new P(), 0.8, 0.2 * Math.PI, 1.55 * Math.PI, 100, uneven);
        if (shape == "arc-diagonal-base")
        {
            var p = Arc(new P(), 0.45, Math.PI, -(Math.PI + 0.64), 114, uneven);
            P a = p[p.Count - 1];
            p.Add(a - Normal(a.Unit()) * 1.14);
            p.Add(p[p.Count - 1] + new P(0.83, 0));
            return p;
        }
        if (shape == "angled-stem-bowl")
        {
            var p = new List<P> { new P(.45, .76), new P(-.34, .76), new P(-.34, .015) };
            Append(p, Arc(new P(.01, -.47), .485, Math.PI / 2, -Math.PI, 120, uneven));
            p.Add(p[p.Count - 1] - new P(.47, 0));
            return p;
        }
        var s = Arc(new P(), .48, 1.3 * Math.PI, -1.2 * Math.PI, 100, uneven);
        P first = s[s.Count - 1];
        P center = first + first.Unit() * .68;
        P r = first - center;
        Append(s, Arc(center, .68, Math.Atan2(r.Y, r.X), 1.05 * Math.PI, 101, !uneven));
        return s;
    }

    static List<P> FullLoop(P center, double radius, bool uneven)
    {
        var loop = Arc(center, radius, .33, Tau, 146, uneven);
        loop.RemoveAt(loop.Count - 1);
        return loop;
    }

    static List<List<P>> TwoBowls(double first, double second, double spacing, bool uneven)
    {
        double r = first + 2 * Half, s = second + 2 * Half;
        double x = (spacing * spacing + r * r - s * s) / (2 * spacing);
        double y = Math.Sqrt(r * r - x * x);
        double a = Math.Atan2(y, x), b = Math.Atan2(y, x - spacing);
        var outside = Arc(new P(), r, a, Tau - 2 * a, 150, uneven);
        Append(outside, Arc(new P(spacing, 0), s, -b, 2 * b, 151, !uneven));
        outside.RemoveAt(outside.Count - 1);
        return new List<List<P>> { outside, FullLoop(new P(), first, !uneven), FullLoop(new P(spacing, 0), second, uneven) };
    }

    static P World(P p, double scale, double angle, bool mirror)
    {
        P u = Polar(angle);
        return (new P(13, -7) + u * (mirror ? -p.X : p.X) + Normal(u) * p.Y) * scale;
    }

    static R Face(List<List<P>> source, double scale, double angle, bool mirror, bool shift)
    {
        var loops = new List<List<P>>();
        foreach (List<P> original in source)
        {
            var loop = new List<P>();
            for (int i = 0; i < original.Count; i++)
                loop.Add(World(original[(i + (shift ? original.Count / 3 : 0)) % original.Count], scale, angle, mirror));
            if (shift != mirror) loop.Reverse();
            loops.Add(loop);
        }
        return EngravingCenterlines.Regions(loops)[0];
    }

    static double Distance(List<P> path, P point)
    {
        double best = double.MaxValue;
        for (int i = 1; i < path.Count; i++)
        {
            P segment = path[i] - path[i - 1];
            double t = Math.Max(0, Math.Min(1, P.Dot(point - path[i - 1], segment) / P.Dot(segment, segment)));
            best = Math.Min(best, (point - path[i - 1] - segment * t).Length);
        }
        return best;
    }

    static List<P> Sample(List<B> path)
    {
        var points = new List<P> { path[0].A };
        foreach (B curve in path)
            for (int i = 1; i <= 128; i++) points.Add(curve.At(i / 128.0));
        return points;
    }

    static void StrokeCheck(string shape, bool uneven, double unit, double scale, double angle, bool mirror)
    {
        var spine = Spine(shape, uneven);
        R region = Face(Tube(spine, uneven), scale, angle, mirror, uneven);
        var raw = EngravingCenterlines.Build(region, .002 * unit);
        var routed = EngravingRoutes.Build(raw, region, .02 * unit, .002 * unit);
        Require(raw.MeasuredProfile && raw.BoundarySamples == 0 && routed.WallReconstruction, "did not use the paired walls");
        Require(routed.Curves.Count == 1 && !routed.Strokes[0].Closed, "open stroke topology");
        List<B> path = routed.Curves[0];
        int arcs = path.FindAll(delegate (B c) { return c.Sweep != 0; }).Count;
        Require(arcs >= 1, "lost a circular section");
        if (shape == "arc") Require(path.Count == 1 && arcs == 1, "a single arc was fragmented");
        if (shape == "inflection" && !uneven)
        {
            Require(path.Count == 2 && path[0].Sweep * path[1].Sweep < 0, "two opposing circular spans");
            Require(P.Dot(path[0].EndTangent(), path[1].StartTangent()) > 1 - 1e-8, "inflection tangency");
        }
        var reference = spine.ConvertAll(delegate (P p) { return World(p, scale, angle, mirror); });
        if ((reference[0] - path[0].A).Length > (reference[reference.Count - 1] - path[0].A).Length)
            reference.Reverse();
        // The center of each round cap is the half-width setback from its tip.
        Require((reference[0] - path[0].A).Length < .012 * scale && (reference[reference.Count - 1] - path[path.Count - 1].D).Length < .012 * scale,
            "physical cap setback");
        var measured = Sample(path);
        foreach (P p in reference) Require(Distance(measured, p) < .013 * scale, "missing part of the stroke");
        foreach (P p in measured) Require(Distance(reference, p) < .013 * scale, "lateral excursion");
        EngravingRoutes.Validate(routed, region, .002 * unit, .0002 * unit);
    }

    static void RingCheck(bool uneven, double unit, double scale, double angle, bool mirror)
    {
        var walls = new List<List<P>> { FullLoop(new P(), .8 + Half, uneven), FullLoop(new P(), .8 - Half, !uneven) };
        R region = Face(walls, scale, angle, mirror, uneven);
        var model = EngravingCenterlines.Build(region, .002 * unit);
        var result = EngravingRoutes.Build(model, region, .02 * unit, .002 * unit);
        Require(result.WallReconstruction && result.Curves.Count == 1 && result.Strokes[0].Closed, "closed ring");
        P center = World(new P(), scale, angle, mirror);
        double turn = 0;
        foreach (B arc in result.Curves[0])
        {
            Require(arc.Sweep != 0 && (arc.Center - center).Length < .002 * scale, "circle center");
            Require(Math.Abs((arc.A - arc.Center).Length - .8 * scale) < .002 * scale, "circle radius");
            turn += arc.Sweep;
        }
        Require(Math.Abs(Math.Abs(turn) - Tau) < .01, "full ring coverage");
    }

    static void OvalCheck(bool uneven, double unit, double scale, double angle, bool mirror)
    {
        var walls = new List<List<P>>();
        foreach (int side in new int[] { 1, -1 })
        {
            var loop = new List<P>();
            foreach (P radial in FullLoop(new P(), 1, side == 1 ? uneven : !uneven))
            {
                P spine = new P(1.26 * radial.X, .75 * radial.Y);
                P normal = new P(radial.X / 1.26, radial.Y / .75).Unit();
                loop.Add(spine + normal * (side * Half));
            }
            walls.Add(loop);
        }
        R region = Face(walls, scale, angle, mirror, uneven);
        var result = EngravingRoutes.Build(EngravingCenterlines.Build(region, .002 * unit), region, .02 * unit, .002 * unit);
        Require(result.WallReconstruction && result.Strokes.Count == 1 && result.Strokes[0].Closed, "closed oval");
        var curves = result.Curves[0];
        Require(curves.Count <= 8, "fragmented ellipse");
        for (int i = 0; i < curves.Count; i++)
        {
            B span = curves[i], next = curves[(i + 1) % curves.Count];
            Require(!span.Line && span.Sweep == 0 && P.Dot(span.EndTangent(), next.StartTangent()) > .99999, "oval seam or curvature");
        }
        List<P> measured = Sample(curves);
        for (int i = 0; i < 360; i++)
        {
            P r = Polar(i * Tau / 360);
            Require(Distance(measured, World(new P(1.26*r.X, .75*r.Y),scale,angle,mirror)) < .002 * unit, "oval deviation");
        }
        EngravingRoutes.Validate(result,region,.002*unit,.0002*unit);
    }

    static void BowlCheck(bool uneven, double unit, double scale, double angle, bool mirror, double second)
    {
        double spacing = .878;
        R region = Face(TwoBowls(.247, second, spacing, uneven), scale, angle, mirror, uneven);
        var raw = EngravingCenterlines.Build(region, .002 * unit);
        Require(raw.MeasuredProfile && raw.Curves.Count == 3 && raw.BoundarySamples == 0, "two nodes and three branches");
        for (int i = 0; i < 2; i++) for (int j = 1; j < raw.Curves[i].Count; j++)
                Require(P.Dot(raw.Curves[i][j - 1].EndTangent(), raw.Curves[i][j].StartTangent()) > .99999, "shoulder tangency");
        var routed = EngravingRoutes.Build(raw, region, .02 * unit, .002 * unit);
        Require(routed.WallReconstruction && routed.Curves.Count == 1 && !routed.Strokes[0].Closed, "routed branches");
        Require(routed.SeparatedJunctions == 2 && Math.Abs(routed.JunctionGap - .02 * unit) < 1e-9, "junction gaps");
        var arcs = routed.Curves[0].FindAll(delegate (B c) { return c.Sweep != 0; });
        Require(arcs.Count == 2 && Math.Abs(arcs[0].Sweep) > Math.PI && Math.Abs(arcs[1].Sweep) > Math.PI, "exposed bowl arcs");
        foreach (B arc in arcs)
        {
            var reverse = arc.Reversed();
            for (int k = 0; k <= 10; k++) Require((reverse.At(k / 10.0) - arc.At(1 - k / 10.0)).Length < 1e-9, "native arc reversal");
        }
        EngravingRoutes.Validate(routed, region, .002 * unit, .0002 * unit);
    }

    static void DistinctWalls()
    {
        for (int kind = 0; kind < 2; kind++)
        {
            var loops = TwoBowls(.247, .313, .878, true);
            if (kind == 0) for (int i = 0; i < loops[1].Count; i++) loops[1][i] += new P(.061, .044);
            else for (int i = 0; i < loops[0].Count; i++)
                {
                    P p = loops[0][i];
                    if (p.X < -.45 && Math.Abs(p.Y) < .12) loops[0][i] += new P(-.035 * (1 + Math.Cos(p.Y * Math.PI / .12)), 0);
                }
            R region = Face(loops, 1, .83, true, false);
            var raw = EngravingCenterlines.Build(region, .002);
            Require(!raw.MeasuredProfile, "an eccentric hole or a protruding wall was replaced by two regular bowls");
            var routed = EngravingRoutes.Build(raw, region, .02, .002);
            EngravingRoutes.Validate(routed, region, .002, .0002);
            cases++;
        }
    }

    static void Run()
    {
        foreach (bool uneven in new bool[] { false, true })
            foreach (double unit in new double[] { 1, 1 / 25.4 })
                foreach (bool mirror in new bool[] { false, true })
                    foreach (double size in new double[] { .8, 2.1 })
                    {
                        double angle = mirror ? .91 : -.27, scale = size * unit;
                        foreach (string shape in new string[] { "arc", "arc-diagonal-base", "angled-stem-bowl", "inflection", "ring", "oval", "equal bowls", "unequal bowls" })
                        {
                            try
                            {
                                if (shape == "oval") OvalCheck(uneven, unit, scale, angle, mirror);
                                else if (shape == "ring") RingCheck(uneven, unit, scale, angle, mirror);
                                else if (shape == "equal bowls" || shape == "unequal bowls") BowlCheck(uneven, unit, scale, angle, mirror, shape == "equal bowls" ? .247 : .313);
                                else StrokeCheck(shape, uneven, unit, scale, angle, mirror);
                            }
                            catch (Exception e) { throw new Exception(shape + " scale=" + scale + " unit=" + unit + " uneven=" + uneven + " mirror=" + mirror, e); }
                            cases++;
                        }
                    }
        DistinctWalls();
        Console.WriteLine(cases + " measured wall profile scenarios passed");
    }

    public static int Main() { return ManagedTestHost.Run(delegate { Run(); return 0; }); }
}
