using System;
using System.Collections.Generic;
using P = EngravingCenterlines.P;
using R = EngravingCenterlines.Region;
using B = EngravingCenterlines.Bezier;
using Stroke = EngravingCenterlines.Stroke;

public class EngravingDeviationChecks
{
    private const double Tol = .002;
    private static int scenarios;

    private sealed class Frame
    {
        internal double Unit, Angle;
        internal bool Mirror;
        internal P World(P p)
        {
            double x = Mirror ? -p.X : p.X, c = Math.Cos(Angle), s = Math.Sin(Angle);
            return new P(13 + Unit*(x*c-p.Y*s), -4 + Unit*(x*s+p.Y*c));
        }
        internal P Local(P p)
        {
            double x = (p.X-13)/Unit, y = (p.Y+4)/Unit, c = Math.Cos(Angle), s = Math.Sin(Angle);
            return new P((Mirror?-1:1)*(x*c+y*s), -x*s+y*c);
        }
        internal R Face(List<P> outline) { return new R(new List<List<P>> { outline.ConvertAll(World) }); }
    }
    private static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static double Distance(P p, List<P> line)
    {
        double best = double.MaxValue;
        for (int i=1; i<line.Count; i++)
        {
            P a=line[i-1], v=line[i]-a;
            double t=Math.Max(0,Math.Min(1,P.Dot(p-a,v)/P.Dot(v,v)));
            best=Math.Min(best,(p-a-v*t).Length);
        }
        return best;
    }
    private static List<P> Samples(List<B> curves, Frame frame)
    {
        var points=new List<P> { frame.Local(curves[0].A) };
        foreach (B curve in curves) for (int i=1;i<=192;i++) points.Add(frame.Local(curve.At(i/192.0)));
        return points;
    }
    private static List<P> Box(double x, double halfWidth)
    {
        return new List<P>{new P(-x,-halfWidth),new P(x,-halfWidth),new P(x,halfWidth),new P(-x,halfWidth)};
    }
    private static void Sparse(Frame frame)
    {
        double[] knots={.4245,.4775,.9023,1.0206,1.4721,1.6876,2.6607,3.4796};
        var reference=new List<P>();
        foreach(double x in knots) reference.Add(new P(x,.25*Math.Sin(2*x)+.04*Math.Cos(4*x)));
        var stroke=new Stroke(); stroke.Points.AddRange(reference.ConvertAll(frame.World));
        var curves=EngravingCenterlines.Fit(stroke,frame.Face(Box(5,1)),Tol*frame.Unit);
        var actual=Samples(curves,frame);
        foreach (P p in actual) Require(Distance(p,reference)<=Tol+1e-8,"spline bulged between measured stations");
        foreach (P p in reference) Require(Distance(p,actual)<=Tol+1e-6,"lost a measured station");
        Require((actual[0]-reference[0]).Length<1e-9 && (actual[actual.Count-1]-reference[reference.Count-1]).Length<1e-9,"moved endpoint");
        scenarios++;
    }
    private static void Thin(Frame frame, double halfWidth)
    {
        var reference=new List<P>{new P(-1,0),new P(-.02,0),new P(0,.0017),new P(.02,0),new P(1,0)};
        var stroke=new Stroke(); stroke.Points.AddRange(reference.ConvertAll(frame.World));
        var curves=EngravingCenterlines.Fit(stroke,frame.Face(Box(1.1,halfWidth)),Tol*frame.Unit);
        double limit=Math.Min(Tol,halfWidth*.1);
        var actual=Samples(curves,frame);
        foreach (P p in reference) Require(Distance(p,actual)<=limit+1e-8,"thin stroke lost its width-relative bound");
        foreach (P p in actual) Require(Distance(p,reference)<=limit+1e-8,"thin stroke bulged between stations");
        if (halfWidth>.1) Require(curves.Count==1 && curves[0].Line,"sub-tolerance noise split a wide straight");
        scenarios++;
    }
    private static void Tooth(Frame frame, bool curved, double sign)
    {
        const double r=1.2, w=.16;
        Func<double,double,P> at=delegate(double t,double offset) {
            return curved ? new P((r+offset)*Math.Cos(t),(r+offset)*Math.Sin(t)) : new P(t,offset);
        };
        var outline=new List<P>();
        for (int i=0;i<=96;i++) outline.Add(at(-1+2*i/96.0,w));
        for (int i=96;i>=0;i--) outline.Add(at(-1+2*i/96.0,-w));
        var region=frame.Face(outline); var stroke=new Stroke();
        double end=.80;
        for (int i=-16;i<=16;i++) stroke.Points.Add(frame.World(at(i*end/16,i==0?sign*.045:0)));
        P first=stroke.Points[0],last=stroke.Points[stroke.Points.Count-1];
        EngravingCenterlines.CenterWallExcursions(stroke,region,Tol*frame.Unit);
        var actual=Samples(EngravingCenterlines.Fit(stroke,region,Tol*frame.Unit),frame);
        foreach(P p in actual)
            Require((curved?Math.Abs(p.Length-r):Math.Abs(p.Y))<=Tol+1e-5,"tooth remained between two measured walls");
        Require(first.Equals(stroke.Points[0]) && last.Equals(stroke.Points[stroke.Points.Count-1]),"moved shared or free end");
        scenarios++;
    }
    private static void Protected(Frame frame)
    {
        var p=new List<P>{new P(-.6,0),new P(-.20,0),new P(0,.04),new P(.20,0),new P(.6,0)};
        var s=new Stroke(); s.Points.AddRange(p.ConvertAll(frame.World)); s.Corners.Add(2);
        EngravingCenterlines.CenterWallExcursions(s,frame.Face(Box(1,.15)),Tol*frame.Unit);
        Require(s.Points[2].Equals(frame.World(p[2])),"wall-backed protected vertex moved");
        // A T opens one side of the band. A cap across that opening is not the far wall of the through-stroke.
        var tee=new List<P>{new P(-1,-.15),new P(1,-.15),new P(1,.15),new P(.12,.15),
            new P(.12,1.2),new P(-.12,1.2),new P(-.12,.15),new P(-1,.15)};
        s.Corners.Clear(); EngravingCenterlines.CenterWallExcursions(s,frame.Face(tee),Tol*frame.Unit);
        Require(s.Points[2].Equals(frame.World(p[2])),"junction pulled towards a distant cap"); scenarios++;
    }
    private static void RingSeam(Frame frame)
    {
        var loops=new List<List<P>>();
        foreach (double radius in new double[]{1.16,.84})
        {
            var loop=new List<P>();
            for (int i=0;i<180;i++) {
                double a=2*Math.PI*i/180; loop.Add(frame.World(new P(radius*Math.Cos(a),radius*Math.Sin(a))));
            }
            loops.Add(loop);
        }
        var face=new R(loops);
        var stroke=new Stroke { Closed=true, IndependentLoop=true };
        for (int i=0;i<128;i++)
        {
            double r=i==0?1.045:1, a=2*Math.PI*i/128;
            stroke.Points.Add(frame.World(new P(r*Math.Cos(a),r*Math.Sin(a))));
        }
        stroke.Points.Add(stroke.Points[0]);
        EngravingCenterlines.CenterWallExcursions(stroke,face,Tol*frame.Unit);
        var raw=new EngravingCenterlines.Result();
        raw.AddPath(EngravingCenterlines.Fit(stroke,face,Tol*frame.Unit),true);
        var routed=EngravingRoutes.Build(raw,face,.02*frame.Unit,Tol*frame.Unit);
        Require(routed.Curves.Count==1 && routed.Strokes[0].Closed,"seam correction opened an independent ring");
        foreach (P p in Samples(routed.Curves[0],frame)) Require(Math.Abs(p.Length-1)<Tol+.0003,"seam tooth retained"); scenarios++;
    }
    private static void Backtrack(Frame frame)
    {
        var region=frame.Face(Box(1.2,.16));
        var p=new List<P>{new P(-1,0),new P(-.35,0),new P(-.12,0),new P(-.045,0),new P(.032,.04),
            new P(.012,0),new P(.09,0),new P(.25,0),new P(1,0)};
        var stroke=new Stroke(); stroke.Points.AddRange(p.ConvertAll(frame.World));
        EngravingCenterlines.CenterWallExcursions(stroke,region,Tol*frame.Unit);
        var actual=Samples(EngravingCenterlines.Fit(stroke,region,Tol*frame.Unit),frame);
        for (int i=1;i<actual.Count;i++)
            Require(Math.Abs(actual[i].Y)<=Tol && actual[i].X>actual[i-1].X,"reverse hook retained in a two-wall corridor");
        scenarios++;
    }
    public static int Main()
    {
        return ManagedTestHost.Run(delegate {
            foreach (double angle in new double[]{0,.69,1.91})
            foreach (bool mirror in new bool[]{false,true})
            foreach (double unit in new double[]{1,1/25.4})
            {
                var frame=new Frame { Angle=angle, Mirror=mirror, Unit=unit };
                Sparse(frame); Thin(frame,.011); Thin(frame,.2); Protected(frame); RingSeam(frame); Backtrack(frame);
                foreach (bool curved in new bool[]{false,true})
                    foreach(double sign in new double[]{-1,1}) Tooth(frame,curved,sign);
            }
            Console.WriteLine(scenarios+" engraving-deviation scenarios passed");
            return 0;
        });
    }
}
