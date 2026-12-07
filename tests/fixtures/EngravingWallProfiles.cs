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

    static void BowlCheck(bool uneven, double unit, double scale, double angle, bool mirror, double second, bool variedWalls = false)
    {
        double spacing = .878;
        var walls = TwoBowls(.247, second, spacing, uneven);
        if (variedWalls)
        {
            // Change perimeter and curvature independently on each outside bowl.
            // The two physical junctions and the circular wall error bound are known.
            List<P> outer = walls[0];
            for (int i = 0; i < outer.Count; i++)
            {
                bool first = i < 150;
                double t = first ? i / 150.0 : (i - 150.0) / 151.0;
                P center = first ? new P() : new P(spacing, 0);
                double bow = Math.Sin(Math.PI * t);
                outer[i] += (outer[i] - center).Unit() * ((first ? 1 : -1) * .044 * Half * bow * bow);
            }
        }
        R region = Face(walls, scale, angle, mirror, uneven);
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

    // Give every long side a small smooth bow and sharply unequal spline spans.
    // The analytic centerline and its physical miter are independent witnesses.
    static List<List<P>> SegmentedFlanks(List<P> boundary, int segments)
    {
        var wall = new List<P>();
        for (int i = 0; i < boundary.Count; i++)
        {
            P a = boundary[i], delta = boundary[(i + 1) % boundary.Count] - a;
            wall.Add(a);
            if (delta.Length < 0.9 * Half) continue;
            for (int j = 1; j < segments; j++)
            {
                double t = (double)j / segments;
                if (segments == 4) t *= t;
                wall.Add(a + delta * t + Normal(delta.Unit()) * (0.013 * Half * Math.Sin(Math.PI * t)));
            }
        }
        return new List<List<P>> { wall };
    }

    static void SampleWall(List<P> wall, P b, P c, P d, int count)
    {
        P a = wall[wall.Count - 1];
        for (int i = 1; i <= count; i++)
        {
            double t = (double)i / count, u = 1 - t;
            wall.Add(a * (u*u*u) + b * (3*u*u*t) + c * (3*u*t*t) + d * (t*t*t));
        }
    }

    // Approximate the visible outside and inside walls independently. This
    // contour was not offset from an ideal centerline. The two straight flank
    // pairs give a separate witness for the diagonal/base intersection.
    static List<P> MeasuredOutline()
    {
        var wall = new List<P> { new P(-0.555, 0.53) };
        SampleWall(wall, new P(-0.55344, 0.62676), new P(-0.53928, 0.72562), new P(-0.4917, 0.81137), 17);
        SampleWall(wall, new P(-0.44577, 0.89675), new P(-0.38075, 0.97274), new P(-0.30053, 1.02763), 17);
        SampleWall(wall, new P(-0.13965, 1.13607), new P(0.07521, 1.16424), new P(0.25668, 1.09332), 34);
        SampleWall(wall, new P(0.34698, 1.05717), new P(0.42798, 0.99873), new P(0.49237, 0.92598), 17);
        SampleWall(wall, new P(0.55802, 0.85332), new P(0.59498, 0.76041), new P(0.62124, 0.66738), 17);
        SampleWall(wall, new P(0.64854, 0.57407), new P(0.64809, 0.47319), new P(0.61986, 0.38017), 17);
        SampleWall(wall, new P(0.59502, 0.29164), new P(0.54402, 0.21346), new P(0.485, 0.144), 16);
        wall.Add(new P(-0.096, -0.602));
        wall.Add(new P(0.518, -0.602));
        SampleWall(wall, new P(0.56375, -0.60571), new P(0.61228, -0.61938), new P(0.64118, -0.65777), 8);
        SampleWall(wall, new P(0.66726, -0.68919), new P(0.68043, -0.73063), new P(0.67843, -0.77132), 7);
        SampleWall(wall, new P(0.67653, -0.81193), new P(0.66022, -0.85261), new P(0.63037, -0.88074), 7);
        SampleWall(wall, new P(0.60061, -0.90958), new P(0.55838, -0.91996), new P(0.518, -0.92), 7);
        wall.Add(new P(-0.447, -0.92));
        SampleWall(wall, new P(-0.51487, -0.91558), new P(-0.58721, -0.87491), new P(-0.59843, -0.80247), 12);
        SampleWall(wall, new P(-0.61205, -0.73958), new P(-0.5897, -0.67527), new P(-0.552, -0.625), 11);
        wall.Add(new P(0.198, 0.338));
        SampleWall(wall, new P(0.24969, 0.41584), new P(0.33901, 0.49207), new P(0.31781, 0.59544), 17);
        SampleWall(wall, new P(0.30947, 0.64049), new P(0.29793, 0.68736), new P(0.268, 0.72342), 8);
        SampleWall(wall, new P(0.23824, 0.75911), new P(0.19718, 0.7842), new P(0.1535, 0.79913), 8);
        SampleWall(wall, new P(0.06134, 0.827), new P(-0.04812, 0.82503), new P(-0.128, 0.76559), 17);
        SampleWall(wall, new P(-0.20739, 0.71283), new P(-0.23852, 0.61602), new P(-0.243, 0.525), 16);
        SampleWall(wall, new P(-0.24783, 0.48486), new P(-0.25733, 0.4412), new P(-0.29056, 0.41445), 7);
        SampleWall(wall, new P(-0.32172, 0.38712), new P(-0.36338, 0.37239), new P(-0.40476, 0.37336), 7);
        SampleWall(wall, new P(-0.44587, 0.37473), new P(-0.48793, 0.38825), new P(-0.51875, 0.41622), 7);
        SampleWall(wall, new P(-0.55, 0.4447), new P(-0.55986, 0.48931), new P(-0.555, 0.53), 7);
        wall.RemoveAt(wall.Count - 1);
        return wall;
    }
    static void OutlineCorner(int segments, double scale, bool mirror)
    {
        R face = Face(SegmentedFlanks(MeasuredOutline(), segments), scale, .57, mirror, segments == 4);
        var route = EngravingRoutes.Build(EngravingCenterlines.Build(face, .002), face, .02, .002);
        Require(route.Curves.Count == 1 && !route.Strokes[0].Closed, "measured diagonal and base form one open stroke");
        P miter = World(new P(-0.43888, -0.761), scale, .57, mirror);
        var path = route.Curves[0];
        bool atMiter = false;
        for (int i = 1; i < path.Count; i++)
            if ((path[i].A - miter).Length < .05 * Half * scale
                && P.Dot(path[i - 1].EndTangent(), path[i].StartTangent()) < .85) atMiter = true;
        Require(atMiter, "measured wall intersection was rounded away");
        EngravingRoutes.Validate(route, face, .002, .0002);
        cases++;
    }

    static void WidenedCorner(int segments, double unit, double scale, bool mirror, double extra)
    {
        var source = MeasuredOutline();
        var wall = SegmentedFlanks(source, segments)[0];
        // Broaden only the outside of the elbow. The opposite sharp wall, the
        // upper bowl, and both true free ends are independent of this bulge.
        bool outside = false;
        for (int i = 0; i < wall.Count; i++)
        {
            P p = wall[i];
            if (p.Equals(new P(.518, -.92))) outside = true;
            if (p.Equals(new P(.198, .338))) outside = false;
            if (outside)
            {
                P from = p - new P(-.47, -.775);
                double bulge = .11 * Math.Exp(-P.Dot(from, from) / .055);
                p += new P(-bulge, -.48 * bulge);
            }
            // An independently thicker or thinner base exercises both offsets.
            p.Y -= extra * Math.Max(0, Math.Min(1, (-p.Y - .65) / .27));
            wall[i] = p;
        }
        const double angle = .39;
        R region = Face(new List<List<P>> { wall }, scale, angle, mirror, segments == 4);
        var route = EngravingRoutes.Build(EngravingCenterlines.Build(region, .002 * unit), region, .02 * unit, .002 * unit);
        Require(route.Curves.Count == 1 && !route.Strokes[0].Closed && route.SeparatedJunctions == 0, "false junction at enlarged elbow");
        var path = route.Curves[0];
        P corner = new P(-.096, -.602), leg = new P(.581, .746).Unit(), normal = Normal(leg);
        double diagonalHalf = P.Dot(new P(.198, .338) - corner, normal) * .5;
        P onLeg = corner + normal * diagonalHalf;
        P expected = onLeg + leg * ((-.761 - extra * .5 - onLeg.Y) / leg.Y);
        P w = World(expected, scale, angle, mirror);
        P diag = (World(expected + leg, scale, angle, mirror) - w).Unit();
        P baseline = (World(expected + new P(1, 0), scale, angle, mirror) - w).Unit();
        bool miter = false;
        for (int i = 1; i < path.Count; i++)
        {
            B a = path[i - 1], b = path[i];
            if ((a.D - w).Length > .075 * Half * scale || !a.Line || !b.Line) continue;
            if (Math.Min((a.D - a.A).Length, (b.D - b.A).Length) < .65 * Half * scale) continue;
            P u = (a.A - a.D).Unit(), v = (b.D - b.A).Unit();
            miter = (P.Dot(u, diag) > .9993 && P.Dot(v, baseline) > .9993)
                || (P.Dot(v, diag) > .9993 && P.Dot(u, baseline) > .9993);
            if (miter) break;
        }
        Require(miter, "two straight offsets must reach their physical intersection at the wall angle");
        P cap = World(new P(.518, -.761 - extra * .5), scale, angle, mirror);
        P start = path[0].A, end = path[path.Count - 1].D;
        Require(Math.Min((start - cap).Length, (end - cap).Length) < .12 * Half * scale, "missing or displaced base terminal");
        EngravingRoutes.Validate(route, region, .002 * unit, .0002 * unit);
        cases++;
    }

    static void SegmentedCorner(string shape, int segments, double scale, double angle, bool mirror, double unit)
    {
        List<P> spine;
        if (shape == "fillet")
        {
            spine = new List<P> { new P(0, 1.6) };
            Append(spine, Arc(new P(.54, .54), .54, Math.PI, Math.PI / 2, 80, true));
            spine.Add(new P(1.75, 0));
        }
        else spine = Spine(shape, false);
        R face = Face(SegmentedFlanks(Tube(spine, true)[0], segments), scale, angle, mirror, segments == 4);
        var route = EngravingRoutes.Build(EngravingCenterlines.Build(face, .002 * unit), face, .02 * unit, .002 * unit);
        Require(route.Strokes.Count == 1 && !route.Strokes[0].Closed, "split a single open stroke");
        var path = route.Curves[0];
        var sharp = new List<P>();
        for (int i = 1; i < path.Count; i++)
        {
            double dot = P.Dot(path[i - 1].EndTangent(), path[i].StartTangent());
            if (dot < .85) sharp.Add(path[i].A);
            if (shape == "fillet") Require(dot > .985, "introduced a corner on a tangent fillet");
        }
        if (shape == "fillet") Require(sharp.Count == 0 && route.OffsetCorners == 0, "unexpected vertex on quarter-round");
        else
        {
            int[] vertices = shape == "arc-diagonal-base" ? new int[] { spine.Count - 2 } : new int[] { 1, 2 };
            foreach (int vertex in vertices)
            {
                P target = World(spine[vertex], scale, angle, mirror);
                Require(sharp.Exists(delegate(P p) { return (p - target).Length < .05 * Half * scale; }),
                    "no tangent break at the intersection of the two shafts");
            }
        }
        var reference = spine.ConvertAll(delegate(P p) { return World(p, scale, angle, mirror); });
        var actual = Sample(path);
        foreach (P p in actual) Require(Distance(reference, p) < .10 * Half * scale, "lateral departure");
        foreach (P p in reference) Require(Distance(actual, p) < .10 * Half * scale, "incomplete coverage");
        P first = actual[0], last = actual[actual.Count - 1], cap1 = reference[0], cap2 = reference[reference.Count - 1];
        double ends = Math.Min(Math.Max((first - cap1).Length, (last - cap2).Length),
            Math.Max((first - cap2).Length, (last - cap1).Length));
        Require(ends < .08 * Half * scale, "half-width setback at the two caps");
        EngravingRoutes.Validate(route, face, .002 * unit, .0002 * unit);
        cases++;
    }

    static void ProtectedOutside(bool branch, bool mirror)
    {
        // Same sharp inner walls as a regular L, with a distinct bevel or an
        // actual third arm on the outside. Each of these must keep its own route.
        var outline = new List<P> { new P(0, 1.5), new P(0, 0), new P(1.5, 0), new P(1.5, -.32) };
        if (branch)
            outline.AddRange(new P[] { new P(.18, -.32), new P(.18, -.77), new P(-.12, -.77), new P(-.12, -.32) });
        outline.AddRange(new P[] { new P(-.20, -.32), new P(-.32, -.20), new P(-.32, 1.5) });
        R face = Face(new List<List<P>> { outline }, 1, -.32, mirror, mirror);
        var route = EngravingRoutes.Build(EngravingCenterlines.Build(face, .002), face, .02, .002);
        Require(route.OffsetCorners == 0 && EngravingCenterlines.OffsetBends(face, .002).Count == 0, "replaced an exterior feature");
        if (branch)
        {
            P end = World(new P(.03, -.62), 1, -.32, mirror);
            double nearest = double.MaxValue;
            foreach (var path in route.Curves)
                nearest = Math.Min(nearest, Math.Min((path[0].A - end).Length, (path[path.Count - 1].D - end).Length));
            Require(nearest < .025 && route.SeparatedJunctions > 0, "lost physical terminal of the third arm");
        }
        EngravingRoutes.Validate(route, face, .002, .0002);
        cases++;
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
        foreach (bool mirror in new bool[] { false, true })
            foreach (int segments in new int[] { 4, 16 })
                foreach (double scale in new double[] { .75, 1.5, 3.0 }) OutlineCorner(segments, scale, mirror);
        foreach (string shape in new string[] { "arc-diagonal-base", "angled-stem-bowl", "fillet" })
            foreach (int segments in new int[] { 4, 16 })
                foreach (double unit in new double[] { 1, 1 / 25.4 })
                    foreach (bool mirror in new bool[] { false, true })
                        try { SegmentedCorner(shape, segments, (mirror ? 1.9 : 1.2) * unit, mirror ? -.91 : .17, mirror, unit); }
                        catch (Exception e) { throw new Exception(shape + " sampled in " + segments + " spans, mirror=" + mirror + ", unit=" + unit, e); }
        foreach (bool uneven in new bool[] { false, true })
            foreach (bool mirror in new bool[] { false, true })
                foreach (double unit in new double[] { 1, 1 / 25.4 })
                {
                    BowlCheck(uneven, unit, (mirror ? 1.7 : 1.2) * unit, .39, mirror, .313, true);
                    cases++;
                }
        foreach (int spans in new int[] { 4, 16 })
            foreach (double unit in new double[] { 1, 1 / 25.4 })
                foreach (bool mirror in new bool[] { true, false })
                    foreach (double extra in new double[] { -.018, 0, .027 })
                    {
                        try { WidenedCorner(spans, unit, unit * (mirror ? 2.1 : 1.2), mirror, extra); }
                        catch (Exception e) { throw new Exception("enlarged bend, spans=" + spans + " mirror=" + mirror + " unit=" + unit + " extra=" + extra, e); }
                    }
        foreach (bool branch in new bool[] { false, true })
            foreach (bool mirror in new bool[] { false, true }) ProtectedOutside(branch, mirror);
        Console.WriteLine(cases + " measured wall profile scenarios passed");
    }

    public static int Main() { return ManagedTestHost.Run(delegate { Run(); return 0; }); }
}
