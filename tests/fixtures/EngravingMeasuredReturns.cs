using System;
using System.Collections.Generic;
using P = EngravingCenterlines.P;
using R = EngravingCenterlines.Region;

public class MeasuredReturnChecks
{
    // Hand-traced black walls from the reported outline, in image pixels. Each knot
    // stores position and the tangent of the interpolating cubic per unit chord length.
    // The blue axis was not used to construct these boundaries.
    static readonly double[,] Bowl = {
        { 573, 598, 0.999840, -0.006666 }, { 604, 598, 1.000319, 0.013333 },
        { 673, 603, 0.990447, 0.145525 }, { 740, 619, 0.947952, 0.318588 },
        { 804, 646, 0.900054, 0.442327 }, { 863, 680, 0.814899, 0.576833 },
        { 919, 729, 0.703810, 0.714652 }, { 967, 784, 0.599525, 0.800927 },
        { 1003, 842, 0.448256, 0.894481 }, { 1030, 910, 0.302814, 0.955377 },
        { 1046, 975, 0.160115, 0.986750 }, { 1051, 1046, -0.009525, 1.002256 },
        { 1042, 1135, -0.195209, 0.981932 }, { 1017, 1218, -0.379728, 0.926739 },
        { 977, 1294, -0.549163, 0.838050 }, { 920, 1364, -0.711008, 0.704778 },
        { 855, 1417, -0.831592, 0.559380 }, { 775, 1460, -0.926076, 0.379840 },
        { 696, 1484, -0.980790, 0.204421 }, { 604, 1494, -1.001579, 0.008765 },
        { 516, 1486, -0.983076, -0.191528 }, { 433, 1461, -0.925944, -0.381430 },
        { 357, 1421, -0.840081, -0.546032 }, { 287, 1365, -0.713222, -0.702430 },
        { 232, 1299, -0.567025, -0.826195 }, { 188, 1219, -0.389584, -0.922954 },
        { 163, 1137, -0.189193, -0.982887 }, { 155, 1046, 0.001739, -1.002313 },
        { 159, 984, 0.137293, -0.989802 }, { 171, 926, 0.253935, -0.969483 },
        { 190, 868, 0.387570, -0.921251 }, { 199, 848, 0.421762, -0.907257 }
    };
    static readonly double[,] Cap = {
        { 577, 83, 0.550785, -0.839500 }, { 593, 61, 0.662945, -0.747209 },
        { 614, 43, 0.837842, -0.551792 }, { 640, 30, 0.943637, -0.344816 },
        { 669, 23.5, 0.997325, -0.068960 }, { 699, 26, 0.983928, 0.211416 },
        { 730, 37, 0.886151, 0.465954 }, { 756, 56, 0.719430, 0.700989 },
        { 776, 82, 0.489244, 0.876187 }, { 787, 111, 0.209544, 0.981238 },
        { 789, 136, -0.054010, 1.000744 }, { 785, 159, -0.277819, 0.961334 },
        { 777, 181, -0.373705, 0.929023 }
    };
    static readonly double[,] Hole = {
        { 603, 822, 1.003291, -0.000333 }, { 647, 826, 0.981485, 0.193874 },
        { 691, 840, 0.918193, 0.400834 }, { 728, 860, 0.839994, 0.546609 },
        { 762, 887, 0.711605, 0.702750 }, { 791, 923, 0.550483, 0.838702 },
        { 811, 960, 0.388743, 0.921781 }, { 823, 999, 0.200412, 0.981918 },
        { 827.5, 1046, -0.007647, 1.001356 }, { 823, 1091, -0.186660, 0.984039 },
        { 811, 1133, -0.371203, 0.931635 }, { 789, 1173, -0.593715, 0.804321 },
        { 762, 1203, -0.719668, 0.699369 }, { 729, 1231, -0.820146, 0.570954 },
        { 690, 1252, -0.926988, 0.382386 }, { 648, 1265, -0.979414, 0.208212 },
        { 603, 1270, -1.002268, 0.005744 }, { 557, 1265, -0.975550, -0.221622 },
        { 517, 1252, -0.928424, -0.381008 }, { 478, 1232, -0.834179, -0.548184 },
        { 444, 1204, -0.720462, -0.701793 }, { 415, 1170, -0.547199, -0.833618 },
        { 396, 1132, -0.372720, -0.933784 }, { 383, 1090, -0.192323, -0.979763 },
        { 379.5, 1046, 0.016563, -1.003468 }, { 384, 1002, 0.193250, -0.981361 },
        { 397, 959, 0.382300, -0.927442 }, { 418, 920, 0.569271, -0.821424 },
        { 446, 887, 0.706109, -0.714170 }, { 480, 858, 0.828406, -0.557494 },
        { 519, 838, 0.933766, -0.369382 }, { 559, 826, 0.980711, -0.192543 }
    };

    static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static P Knot(double[,] data, int index, int column)
    {
        return new P(data[index,column], data[index,column+1]);
    }

    static List<P> Wall(double[,] data, bool closed, double spacing, bool uneven)
    {
        var points = new List<P>();
        int count = data.GetLength(0), spans = closed ? count : count-1;
        for (int i = 0; i < spans; i++)
        {
            int j = (i+1)%count;
            P a = Knot(data,i,0), b = Knot(data,j,0);
            double length = (a-b).Length;
            P u = Knot(data,i,2)*length, v = Knot(data,j,2)*length;
            int pieces = (int)Math.Ceiling(length/spacing);
            for (int k = 0; k < pieces; k++)
            {
                double t = k/(double)pieces;
                if (uneven) t = Math.Pow(t,1.4);
                double r = 1-t;
                points.Add(a*(r*r*(1+2*t)) + u*(r*r*t) + b*(t*t*(1+2*r)) - v*(r*t*t));
            }
        }
        if (!closed) points.Add(Knot(data,count-1,0));
        return points;
    }

    static void AddFlank(List<P> path, P end)
    {
        P start = path[path.Count-1], direction = (end-start).Unit();
        P normal = new P(-direction.Y,direction.X);
        // A gently bowed wall, broken into unequal lengths, without a long straight CAD edge.
        for (int k = 1; k < 29; k++)
        {
            double t = Math.Pow(k/29.0,1.3);
            path.Add(start*(1-t) + end*t + normal*(0.40*Math.Sin(2*Math.PI*t)));
        }
    }

    static List<List<P>> Outline(bool uneven)
    {
        double spacing = uneven ? 8 : 4;
        var outer = Wall(Bowl,false,spacing,uneven);
        var cap = Wall(Cap,false,spacing,uneven);
        if (uneven) AddFlank(outer,cap[0]);
        outer.AddRange(cap);
        if (uneven) AddFlank(outer,outer[0]);
        return new List<List<P>> { outer, Wall(Hole,true,spacing,uneven) };
    }

    static P World(P p, double scale, double angle, bool mirror)
    {
        double x = (p.X-603.5)*scale, y = (1046-p.Y)*scale;
        if (mirror) x = -x;
        return new P(19+x*Math.Cos(angle)-y*Math.Sin(angle), -7+x*Math.Sin(angle)+y*Math.Cos(angle));
    }

    static R Face(List<List<P>> outlines, double scale, double angle, bool mirror, bool reverse)
    {
        var loops = new List<List<P>>();
        foreach (var wall in outlines)
        {
            var points = new List<P>();
            int first = reverse ? wall.Count/3 : 0;
            for (int i = 0; i < wall.Count; i++)
                points.Add(World(wall[(first+i)%wall.Count],scale,angle,mirror));
            if (reverse) points.Reverse();
            loops.Add(points);
        }
        return new R(loops);
    }

    static void Check(List<List<P>> outlines, double height, double unit, double angle, bool mirror, bool reverse)
    {
        double scale = height*unit/1471, tol = .002*unit;
        R face = Face(outlines,scale,angle,mirror,reverse);
        var result = EngravingRoutes.Build(EngravingCenterlines.Build(face,tol),face,.02*unit,tol);
        Require(result.Strokes.Count == 1 && !result.Strokes[0].Closed && result.Circles.Count == 0, "expected one open pass");
        var path = result.Curves[0];
        Require(path.Count == 2 && path[0].Line && path[1].Sweep != 0, "spurious vertex or non-circular return");
        Require(result.CircularReturn, "missing circle in the operator report");
        var stem = path[0]; var arc = path[1];
        Require((arc.A-stem.D).Length < 1e-10*unit && P.Dot(stem.StartTangent(),arc.StartTangent()) > 1-1e-10,
            "junction is disconnected or not tangent");
        // Independent expectations in the screenshot coordinate system.
        Require((stem.A-World(new P(676,135),scale,angle,mirror)).Length < 4*scale, "free end");
        Require((stem.D-World(new P(302,897),scale,angle,mirror)).Length < 6*scale, "shaft bends before the tangent");
        Require((arc.Center-World(new P(603.5,1046),scale,angle,mirror)).Length < 3*scale, "bowl center");
        double radius = (arc.A-arc.Center).Length/scale;
        Require(radius > 332 && radius < 341 && Math.Abs(arc.Sweep) > Math.PI && Math.Abs(arc.Sweep) < 2*Math.PI, "wrong arc");
        // Measure physical setback by intersecting the outgoing stem ray with the actual cap.
        P outwards = stem.StartTangent()*-1;
        double setback = double.MaxValue;
        foreach (var edge in face.Edges)
        {
            P side = edge.B-edge.A; double det = P.Cross(outwards,side);
            if (Math.Abs(det) < 1e-15) continue;
            double u = P.Cross(edge.A-stem.A,outwards)/det, d = P.Cross(edge.A-stem.A,side)/det;
            if (u >= 0 && u <= 1 && d > 0) setback = Math.Min(setback,d);
        }
        Require(Math.Abs(setback/scale-112) < 3, "wrong physical half-width setback");
        var line = new EngravingCenterlines.Segment(stem.A,stem.D);
        double gap = (arc.D-EngravingCenterlines.Closest(line,arc.D)).Length/unit;
        Require(gap >= .02-1e-8 && gap <= .021 && face.Inside(arc.D), "return gap");
    }

    static void DistinctProfiles()
    {
        foreach (bool eccentric in new bool[] { false,true })
        {
            var loops = Outline(true);
            if (eccentric)
                for (int i = 0; i < loops[1].Count; i++) loops[1][i] += new P(21,11);
            else
                for (int i = 0; i < loops[0].Count; i++)
                {
                    P p = loops[0][i];
                    if (p.X > 1000 && Math.Abs(p.Y-1046) < 56)
                        loops[0][i] = p+new P(26*(1+Math.Cos((p.Y-1046)*Math.PI/56))*0.5,0);
                }
            R face = Face(loops,3/1471.0,.79,true,true);
            var raw = EngravingCenterlines.Build(face,.002);
            Require(raw.Ellipse == null, "unexpected ellipse");
            foreach (var path in raw.Curves) foreach (var curve in path)
                Require(Math.Abs(curve.Sweep) < 2*Math.PI, "a shifted hole or a real protrusion was replaced by a complete circle");
            var routed = EngravingRoutes.Build(raw,face,.02,.002);
            Require(!routed.CircularReturn, "a distinct profile was routed as an ideal circular return");
            EngravingRoutes.Validate(routed,face,.002,.0002);
        }
    }

    static void Run()
    {
        int cases = 0;
        foreach (bool uneven in new bool[] { false,true })
        {
            var loops = Outline(uneven);
            foreach (double height in new double[] { 1.5,3,6 })
            foreach (double unit in new double[] { 1,1/25.4 })
            foreach (double angle in new double[] { 0,.73,Math.PI })
            foreach (bool mirror in new bool[] { false,true })
            {
                try { Check(loops,height,unit,angle,mirror,(angle!=0)!=mirror); }
                catch (Exception e) { throw new Exception("height="+height+" unit="+unit+" angle="+angle+" mirror="+mirror+" uneven="+uneven,e); }
                cases++;
            }
        }
        DistinctProfiles();
        Console.WriteLine((cases+2)+" measured-profile scenarios passed");
    }

    public static int Main() { return ManagedTestHost.Run(delegate { Run(); return 0; }); }
}
