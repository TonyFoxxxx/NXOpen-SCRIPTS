using System;
using System.Collections.Generic;
using P = EngravingCenterlines.P;
using B = EngravingCenterlines.Bezier;
using R = EngravingCenterlines.Region;

public class TangentReturnChecks
{
    const double Tol = .002;
    static int scenarios;
    static P Radial(double t) { return new P(Math.Cos(t), Math.Sin(t)); }
    static P Tangent(P r) { return new P(-r.Y, r.X); }
    static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }

    static List<P> Arc(P center, double r, double from, double to, int n, bool cubics)
    {
        var points = new List<P>();
        int pieces = (int)Math.Ceiling(Math.Abs(to-from)/(Math.PI/2));
        for (int j=0; j<pieces; j++)
        {
            double a = from + (to-from)*j/pieces, b = from + (to-from)*(j+1)/pieces;
            P u = Radial(a), v = Radial(b);
            double k = r*4.0/3*Math.Tan((b-a)/4);
            var curve = new B { A = center+u*r, B = center+u*r+Tangent(u)*k,
                C = center+v*r-Tangent(v)*k, D = center+v*r };
            for (int i=(j==0?0:1); i<=n; i++)
            {
                double t = cubics ? Math.Pow(i/(double)n, 1.35) : i/(double)n;
                points.Add(cubics ? curve.At(t) : center+Radial(a+(b-a)*t)*r);
            }
        }
        return points;
    }

    // Union of an annulus and a tangent strip. Splines model a CAD outline
    // exported as cubic circle approximations rather than analytic arcs.
    static List<List<P>> Outline(double radius, double halfWidth, double tip, int cap, bool cubics)
    {
        double inner = radius-halfWidth, outer = radius+halfWidth;
        double start = Math.PI/2, stop = start + 2*Math.PI - Math.Acos(inner/outer);
        var loop = Arc(new P(), outer, start, stop, cubics?52:36, cubics);
        if (cap == 0) loop.AddRange(Arc(new P(tip,radius), halfWidth, -Math.PI/2, Math.PI/2, 24, cubics));
        else
        {
            double skew = cap == 1 ? 0 : halfWidth*.42;
            loop.Add(new P(tip+halfWidth-skew, inner));
            loop.Add(new P(tip+halfWidth+skew, outer));
        }
        var hole = Arc(new P(), inner, 0, -2*Math.PI, cubics?48:32, cubics);
        hole.RemoveAt(hole.Count-1);
        return new List<List<P>> { loop, hole };
    }

    static P Transform(P p, double unit, double angle, bool mirror)
    {
        double x = mirror ? -p.X : p.X;
        return new P(17 + unit*(x*Math.Cos(angle) - p.Y*Math.Sin(angle)),
                    -9 + unit*(x*Math.Sin(angle) + p.Y*Math.Cos(angle)));
    }
    static R Face(List<List<P>> loops, double unit, double angle, bool mirror, bool shift)
    {
        var transformed = new List<List<P>>();
        foreach (var loop in loops)
        {
            var p = new List<P>();
            for (int i=0; i<loop.Count; i++)
            {
                int j = (i+(shift?13:0))%loop.Count;
                P a = loop[j], b = loop[(j+1)%loop.Count];
                p.Add(Transform(a, unit, angle, mirror));
                if (shift && (b-a).Length > .12) p.Add(Transform(a*.37+b*.63,unit,angle,mirror));
            }
            if (shift) p.Reverse();
            transformed.Add(p);
        }
        return new R(transformed);
    }

    static void Check(R face, double r, double halfWidth, double tip, double unit, double angle, bool mirror, bool cubics,
        double requestedGap, double expectedGap)
    {
        double tol = Tol*unit;
        var source = EngravingCenterlines.Build(face, tol);
        var routed = EngravingRoutes.Build(source, face, requestedGap*unit, tol);
        EngravingRoutes.Validate(routed, face, tol, .0002*unit);
        Require(routed.Circles.Count == 0 && routed.Curves.Count == 1 && !routed.Strokes[0].Closed, "need one open route");
        var path = routed.Curves[0];
        P center = Transform(new P(),unit,angle,mirror);
        P join = Transform(new P(0,r),unit,angle,mirror), end = Transform(new P(tip,r),unit,angle,mirror);
        // The physical cap projects to tip+halfWidth. Only its free end has this setback.
        Require((path[0].A-end).Length <= tol, "wrong start or free-end half-width setback");
        Require(path[0].Line && (path[0].D-join).Length <= tol, "stem left its straight walls before tangency");
        Require(path.Count == 2 && !path[1].Line, "expected line followed by a single arc");
        B arc = path[1]; P stemDirection = (path[0].D-path[0].A).Unit();
        double error = cubics ? tol : 1e-8*unit;
        Require((arc.A-path[0].D).Length <= 1e-10*unit && (arc.A-join).Length <= error, "displaced join");
        Require(P.Dot((arc.At(1e-6)-arc.A).Unit(),stemDirection) > 1-1e-7, "reverse hook or corner at join");
        P capCenter = Transform(new P(tip+halfWidth,r),unit,angle,mirror);
        double setback = P.Dot(path[0].A-capCenter, stemDirection);
        Require(Math.Abs(setback-halfWidth*unit) <= tol, "physical cap setback "+setback/unit);
        double travelled = 0;
        P previous = arc.A-center;
        for (int i=1; i<=360; i++)
        {
            P q = arc.At(i/360.0), current = q-center;
            Require(Math.Abs(current.Length-r*unit) <= error, "arc left measured middle radius");
            double delta = Math.Atan2(P.Cross(previous,current),P.Dot(previous,current));
            Require((mirror?-1:1)*delta > 0, "reversal on the bowl");
            travelled += Math.Abs(delta); previous = current;
        }
        double actual = (arc.D - EngravingCenterlines.Closest(new EngravingCenterlines.Segment(path[0].A,path[0].D), arc.D)).Length/unit;
        Require(Math.Abs(routed.JunctionGap/unit - expectedGap) < 1e-9, "unexpected fallback gap");
        Require(actual >= expectedGap-1e-9 && actual <= expectedGap+.001, "wrong perpendicular clearance "+actual);
        Require(Math.Abs(travelled-(2*Math.PI-Math.Acos(1-actual/r))) < .005, "missing or extra part of the circle");
        Require(face.Inside(arc.D), "return outside face");
        scenarios++;
    }

    static List<List<P>> Secant()
    {
        const double r = .75, w = .25, h = .65, tip = 1.9;
        double outer = r+w;
        var loop = Arc(new P(),outer,Math.Asin((h+w)/outer),2*Math.PI+Math.Asin((h-w)/outer),40,false);
        loop.AddRange(Arc(new P(tip,h),w,-Math.PI/2,Math.PI/2,24,false));
        return new List<List<P>> { loop, Outline(r,w,tip,0,false)[1] };
    }
    static List<List<P>> DoubleEnded()
    {
        const double r = .75, w = .25, tip = 1.90;
        double a = Math.Asin((r-w)/(r+w));
        var loop = Arc(new P(),r+w,Math.PI-a,2*Math.PI+a,48,false);
        loop.AddRange(Arc(new P(tip,r),w,-Math.PI/2,Math.PI/2,24,false));
        loop.AddRange(Arc(new P(-tip,r),w,Math.PI/2,3*Math.PI/2,24,false));
        return new List<List<P>> { loop, Outline(r,w,tip,0,false)[1] };
    }

    static void GeneralGeometry()
    {
        var loops = Outline(.75,.25,1.90,0,false);
        var hole = loops[1]; var outer = Arc(new P(),1,0,2*Math.PI,48,false); outer.RemoveAt(outer.Count-1);
        var ring = new R(new List<List<P>> { outer, hole });
        var closed = EngravingRoutes.Build(EngravingCenterlines.Build(ring,Tol),ring,.02,Tol);
        Require(closed.Curves.Count == 1 && closed.Strokes[0].Closed, "independent ring opened"); scenarios++;
        foreach (var shape in new string[] { "oval", "eccentric hole", "unequal outer wall", "secant stem", "two ends" })
        {
            loops = Outline(.75,.25,1.90,0,false);
            if (shape == "oval") foreach (var loop in loops) for (int i=0;i<loop.Count;i++) loop[i] = new P(loop[i].X*1.13,loop[i].Y);
            if (shape == "eccentric hole") for (int i=0;i<loops[1].Count;i++) loops[1][i] += new P(.04,.02);
            if (shape == "unequal outer wall") for (int i=0;i<loops[0].Count;i++)
            {
                P p = loops[0][i];
                if (p.Y < -.35) loops[0][i] = new P(p.X,p.Y-.10*Math.Pow(-p.Y-.35,2));
            }
            if (shape == "secant stem") loops = Secant();
            if (shape == "two ends") loops = DoubleEnded();
            var face = new R(loops);
            var raw = EngravingCenterlines.Build(face,Tol);
            foreach(var path in raw.Curves) foreach(var curve in path) Require(Math.Abs(curve.Sweep) < 2*Math.PI, shape+" replaced by an entire circular bowl");
            Require((raw.Ellipse!=null)==(shape=="oval"),shape+" ambiguous tangent band");
            if (shape!="oval")
            {
                foreach (var loop in loops) for (int i=0;i<loop.Count;i++)
                { P p=loop[i]; loop[i]=new P(1.21*p.X+.22*p.Y,p.Y); }
                var stretched=new R(loops);
                var rejectedFit=EngravingCenterlines.Build(stretched,Tol);
                Require(rejectedFit.Ellipse==null,shape+" incorrectly accepted after changing aspect ratio");
            }
            var routed = EngravingRoutes.Build(raw,face,.02,Tol);
            Require(!routed.CircularReturn,shape+" routed as a circular tangent return");
            EngravingRoutes.Validate(routed,face,Tol,.0002); scenarios++;
        }
    }

    static void EllipticPass(double stretch, double shear, double angle, bool mirror, double unit, int cap)
    {
        const double r=.75, w=.25, length=1.9;
        var loops=Outline(r,w,length,cap,true);
        foreach (var loop in loops) for (int i=0;i<loop.Count;i++)
        { P p=loop[i]; loop[i]=new P(stretch*p.X+shear*p.Y,p.Y); }
        var face=Face(loops,unit,angle,mirror,mirror);
        var source=EngravingCenterlines.Build(face,Tol*unit);
        var result=EngravingRoutes.Build(source,face,.02*unit,Tol*unit);
        Require(result.Curves.Count==1 && !result.Strokes[0].Closed,"oval needs one open boundary");
        var path=result.Curves[0];
        P join=Transform(new P(shear*r,r),unit,angle,mirror), center=Transform(new P(),unit,angle,mirror);
        P x=(Transform(new P(1,0),unit,angle,mirror)-center)*(1/unit);
        P y=(Transform(new P(0,1),unit,angle,mirror)-center)*(1/unit);
        Require(path.Count>1 && path[0].Line && (path[0].D-join).Length<=Tol*unit,"oval straight stem bent before tangency");
        P capHit=Transform(new P(stretch*(length+w)+shear*r,r),unit,angle,mirror);
        Require(Math.Abs(P.Dot(capHit-path[0].A,x)/unit-w)<=Tol,"oval physical half-width setback");
        P previous=path[0].D, tangent=(path[0].D-path[0].A).Unit();
        double previousAngle=Math.PI/2;
        for (int j=1;j<path.Count;j++)
        {
            B curve=path[j];
            Require(!curve.Line && curve.Sweep==0 && (previous-curve.A).Length<1e-10*unit,"disconnected or circularized oval");
            Require(P.Dot(tangent,(curve.B-curve.A).Unit())>1-1e-8,"cusp in oval route");
            for (int k=1;k<=48;k++)
            {
                P d=(curve.At(k/48.0)-center)*(1/unit);
                double v=P.Dot(d,y), u=(P.Dot(d,x)-shear*v)/stretch;
                Require(Math.Abs(Math.Sqrt(u*u+v*v)-r)*Math.Max(1,stretch+Math.Abs(shear))<=Tol,"oval left measured walls");
                double a=Math.Atan2(v,u);
                if (a<previousAngle-Math.PI) a+=2*Math.PI;
                Require(a>previousAngle && a-previousAngle<.1,"reversal or omitted interval on oval"); previousAngle=a;
            }
            previous=curve.D; tangent=(curve.D-curve.C).Unit();
        }
        double gap=(previous-EngravingCenterlines.Closest(new EngravingCenterlines.Segment(path[0].A,path[0].D),previous)).Length/unit;
        Require(gap>=.02-1e-9 && gap<=.021 && previousAngle>2*Math.PI,"incorrect physical oval return gap"); scenarios++;
    }
    static void Run()
    {
        foreach (double r in new double[] { .75, 1.40 })
        foreach (double ratio in new double[] { .19, 1.0/3 })
        foreach (int cap in new int[] { 0,1,2 })
        foreach (bool cubics in new bool[] { false,true })
        foreach (bool mirror in new bool[] { false,true })
        foreach (double unit in new double[] { 1,1.0/25.4 })
        {
            bool shift = (unit!=1) != mirror; double angle = shift?.83:-.37;
            double w = ratio*r, tip = 2.53*r;
            try { Check(Face(Outline(r,w,tip,cap,cubics),unit,angle,mirror,shift),r,w,tip,unit,angle,mirror,cubics,.02,.02); }
            catch(Exception e) { throw new Exception("r="+r+" width="+w+" cap="+cap+" cubics="+cubics+" mirror="+mirror+" unit="+unit,e); }
        }
        var small = Face(Outline(.065,.013,.17,0,false),1,0,false,false);
        Check(small,.065,.013,.17,1,0,false,false,.02,.01);
        var raw = EngravingCenterlines.Build(small,Tol);
        bool rejected = false;
        try { EngravingRoutes.Build(raw,small,.10,Tol); } catch (InvalidOperationException) { rejected = true; }
        Require(rejected,"impossible return clearance accepted"); scenarios++;
        GeneralGeometry();
        foreach (double stretch in new double[]{1.13,1.3})
        foreach (double shear in new double[]{0,.23})
        foreach (bool mirror in new bool[]{false,true})
        foreach (double unit in new double[]{1,1/25.4})
        foreach (int cap in new int[]{0,1,2})
            EllipticPass(stretch,shear,mirror?.43:-.82,mirror,unit,cap);
        Console.WriteLine(scenarios+" tangent-return scenarios passed");
    }

    public static int Main() { return ManagedTestHost.Run(delegate { Run(); return 0; }); }
}
