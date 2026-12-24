internal class RBTest : REST_BOUNDARY {
    internal static void Log(string line){System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("RBQA"),line+Environment.NewLine,System.Text.Encoding.UTF8);}
    static void Assert(bool test,string info){if(!test)throw new InvalidOperationException(info);}
    static void Rect(Mesh m,double x1,double y1,double x2,double y2,double z) {
        V a=new V(x1,y1,z),b=new V(x2,y1,z),c=new V(x2,y2,z),d=new V(x1,y2,z);
        m.Add(new Tri[]{new Tri(a,b,c),new Tri(a,c,d)});
    }
    static double RadiusError(Result r,double target){
        double err=0;int n=0;
        P[] pts=r.Areas[0].Loops[0].Points;
        for(int i=0;i<pts.Length;i++) {
            P a=pts[i],b=pts[(i+1)%pts.Length];
            for(int k=0;k<8;k++) {
                double x=r.Grid.X+r.Grid.H*(a.X+(b.X-a.X)*k/8);
                double y=r.Grid.Y+r.Grid.H*(a.Y+(b.Y-a.Y)*k/8);
                double d=Math.Sqrt(x*x+y*y)-target;
                err=Math.Max(err,Math.Abs(d));n++;
            }
        }
        return err;
    }
    // Sample the exact B-spline, independently of the preview polyline.
    static P Evaluate(P[] poles,double[] knots,int deg,int slot,double t) {
        P[] tmp=new P[deg+1];
        for(int i=0;i<=deg;i++)tmp[i]=poles[slot-deg+i];
        for(int k=1;k<=deg;k++)for(int j=deg;j>=k;j--){
            int i=slot-deg+j;
            double u=(t-knots[i])/(knots[i+deg+1-k]-knots[i]);
            tmp[j]=new P(tmp[j-1].X+u*(tmp[j].X-tmp[j-1].X),tmp[j-1].Y+u*(tmp[j].Y-tmp[j-1].Y));
        }
        return tmp[deg];
    }
    static void RingStats(Result smooth){
        Loop loop=smooth.Areas[0].Loops[0];Grid g=smooth.Grid;
        P[] poles=loop.Poles;double[] knots=loop.Knots;int deg=3;
        double min=999,max=-999,err=0,sum=0,weight=0;int count=0;
        for(int i=deg;i<poles.Length;i++){
            int n=64;
            for(int k=0;k<n;k++){
                double u=knots[i]+(knots[i+1]-knots[i])*k/n;
                P a=Evaluate(poles,knots,deg,i,u);
                double x=g.X+g.H*a.X,y=g.Y+g.H*a.Y;
                double d=Math.Sqrt(x*x+y*y)-4.5;
                min=Math.Min(d,min);max=Math.Max(d,max);err=Math.Max(err,Math.Abs(d));
                sum+=d*(knots[i+1]-knots[i])/n;weight+=(knots[i+1]-knots[i])/n;count++;
            }
        }
        Log(String.Format(System.Globalization.CultureInfo.InvariantCulture,
             "R4.5 degree {0}, poles {1}, peak-to-peak {2:F6} mm, max |error| {3:F6} mm, mean {4:F6} mm",
             new object[]{deg,poles.Length,max-min,err,sum/weight}));
        Assert(poles.Length<80 && max-min<.004 && err<.004,"circular smoothness");
    }
    static void Strip(Basis f,double angle) {
        var m=new Pair{Frame=f};
        Rect(m.Part,-12,-12,12,12,0);
        var opt=new Options{Step=.05,Margin=.5,Minimum=0,Smooth=true};
        double co=Math.Cos(angle),si=Math.Sin(angle);
        Func<double,double,V> vertex=delegate(double x,double y){return new V(co*x-si*y,si*x+co*y,.16);};
        V a=vertex(-8,-2),b=vertex(8,-2),c=vertex(8,2),d=vertex(-8,2);
        m.Stock.Add(new[]{new Tri(a,b,c),new Tri(a,c,d)});
        Result r=Engine.Analyze(m,opt);Assert(r.Splines==1,"strip spline");
        Grid g=r.Grid;Loop loop=r.Areas[0].Loops[0];
        P[] poles=loop.Poles;double[] knots=loop.Knots;int deg=3;
        double min=1e9,max=-1e9,all=0,peak=0,negative=0;
        for(int i=deg;i<poles.Length;i++) for(int j=0;j<=60;j++) {
            double t=knots[i]+(knots[i+1]-knots[i])*j/60;
            P pt=Evaluate(poles,knots,deg,i,t);
            const double du=.0005;
            double h=(knots[i+1]-knots[i])*du;
            P left=Evaluate(poles,knots,deg,i,t-h);
            P right=Evaluate(poles,knots,deg,i,t+h);
            double dx=(right.X-left.X)/2,dy=(right.Y-left.Y)/2;
            double d2x=left.X+right.X-2*pt.X,d2y=left.Y+right.Y-2*pt.Y;
            double curve=(dx*d2y-dy*d2x)/Math.Pow(dx*dx+dy*dy,1.5)/g.H;
            peak=Math.Max(curve,peak);negative=Math.Min(curve,negative);
            double x=g.X+g.H*pt.X,y=g.Y+g.H*pt.Y;
            double s=co*x+si*y,distance=-si*x+co*y-2.5;
            if(distance<-.4||Math.Abs(s)>8)continue;
            all=Math.Max(Math.Abs(distance),all);
            if(Math.Abs(s)>7.5)continue;
            min=Math.Min(min,distance);max=Math.Max(max,distance);
        }
        Log("Angle "+angle+", degree "+deg+", poles "+poles.Length+", straight p-p "+(max-min).ToString("0.000000")+
            ", straight/turn max "+all.ToString("0.000000")+" mm curvature "+negative.ToString("0.00")+" .. "+peak.ToString("0.00"));
        Assert(min<=max && max-min<.002 && all<.014,"straight section");
        Assert(negative>-.65 && peak<3.5,"curvature ripple at fillet");
    }
    static void Details(Basis f){
        var pair=new Pair{Frame=f};
        Rect(pair.Part,-10,-10,10,10,0);
        for(int i=0;i<512;i++) {
            double a=2*Math.PI*i/512,b=2*Math.PI*(i+1)/512;
            pair.Stock.Add(new[]{new Tri(new V(0,0,.12),new V(4*Math.Cos(a),4*Math.Sin(a),.12),
                                       new V(4*Math.Cos(b),4*Math.Sin(b),.12))});
        }
        var opt=new Options{Step=.05,Margin=.5,Minimum=0,Smooth=false};
        var raw=Engine.Analyze(pair,opt);
        opt.Smooth=true;
        var smooth=Engine.Analyze(pair,opt);
        Assert(raw.Splines==0 && raw.Segments>3 && smooth.Splines==1 && smooth.Segments==1,"smooth switch");
        RingStats(smooth);
        var error=RadiusError(smooth,4.5);
        Log("R4.5 max radial error in mm, off "+RadiusError(raw,4.5).ToString("0.000000")+" on "+error.ToString("0.000000"));
        Assert(error<.025,"offset error");
        pair.Stock=new Mesh();
        Rect(pair.Stock,-.02,-3,.02,3,.1);
        opt.Margin=0;opt.Minimum=.05;opt.Smooth=false;
        var fine=Engine.Analyze(pair,opt);
        Assert(fine.Areas.Count==1 && fine.Grid.H==.025,"missed 0.04 mm rib between coarse samples");
        pair.Stock=new Mesh();Rect(pair.Stock,-1,-1,1,1,.1);
        opt.Minimum=5;opt.Margin=.50;
        Assert(Engine.Analyze(pair,opt).Areas.Count==0,"minimum before dilation");
        opt.Minimum=0;opt.Margin=.10;
        pair.Stock=new Mesh();Rect(pair.Stock,-2,-1,-.09,1,.1);Rect(pair.Stock,.09,-1,2,1,.1);
        Assert(Engine.Analyze(pair,opt).Areas.Count==1,"disk union");
        opt.Margin=.02;
        Assert(Engine.Analyze(pair,opt).Areas.Count==2,"separate runs");
    }
    static void VerifyRuns(Basis f) {
        // Independent reference: rasterize small random rectangles and compare
        // every expanded cell with the union of disks at the accepted samples.
        var rnd=new Random(2606);
        for(int trial=0;trial<12;trial++) {
            var pair=new Pair{Frame=f};
            Rect(pair.Part,-2,-2,2,2,0);
            Rect(pair.Stock,-2,-2,2,2,0);
            var opt=new Options{Step=.1,Minimum=0,Margin=.017*trial,Smooth=(trial%2==0)};
            var rectangles=new List<double[]>();
            for(int j=0;j<15;j++) {
                double x=-1.8+3.2*rnd.NextDouble(),y=-1.8+3.2*rnd.NextDouble();
                double u=x+.03+.45*rnd.NextDouble(),v=y+.03+.45*rnd.NextDouble();
                Rect(pair.Stock,x,y,u,v,.1);rectangles.Add(new[]{x,y,u,v});
            }
            var r=Engine.Analyze(pair,opt);Grid g=r.Grid;
            bool[,] expected=new bool[g.W,g.D];double radius=.5+opt.Margin/g.H;
            for(int y=0;y<g.D;y++)for(int x=0;x<g.W;x++) {
                double px=g.X+g.H*x,py=g.Y+g.H*y;
                bool raw=false;
                foreach(double[] b in rectangles)if(px>=b[0]&&py>=b[1]&&px<=b[2]&&py<=b[3])raw=true;
                Assert(raw==(Grid.At(g.Raw[y],x)>0),"raw coverage");
                if(!raw)continue;
                int k=(int)radius;
                for(int i=-k;i<=k;i++)for(int j=-k;j<=k;j++)
                    if(i*i+j*j<=radius*radius)expected[x+i,y+j]=true;
            }
            for(int y=0;y<g.D;y++)for(int x=0;x<g.W;x++)
                Assert(expected[x,y]==(g.Hit(x,y)>0),"disk dilation");
        }
        Log("12 independent coverage comparisons passed");
    }
    static void LargeTest(Basis f){
        var pair=new Pair{Frame=f};
        Rect(pair.Part,-210,-140,210,140,0);
        Rect(pair.Stock,-210,-140,210,140,0);
        Rect(pair.Stock,-1.0,-92,1.0,92,.1);
        var opt=new Options{Step=.05,Margin=.5,Minimum=365,Smooth=true};
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var r=Engine.Analyze(pair,opt);
        Assert(r.Grid.H==.025 && r.Areas.Count==1 && r.Splines==1,"continuity over strips and area filter");
        Assert(r.Grid.Hit(r.Grid.W/2,r.Grid.D/2)==1 && r.Grid.Hit(0,0)==0,"preview indexing");
        double lo=999,hi=-999;
        foreach(P pt in r.Areas[0].Loops[0].Points){
            double x=r.Grid.X+pt.X*r.Grid.H;lo=Math.Min(lo,x);hi=Math.Max(hi,x);
        }
        Assert(Math.Abs(lo+1.5)<.026 && Math.Abs(hi-1.5)<.026,"large offset");
        Log("420 x 280, requested 0.05, sample 0.025, "+(r.Grid.W*r.Grid.D)+" samples, "+watch.ElapsedMilliseconds+
            " ms, offset extent "+lo.ToString("0.000")+" .. "+hi.ToString("0.000")+" mm");
    }
    static bool Inside(Result r,Loop loop,double x,double y) {
        x=(x-r.Grid.X)/r.Grid.H;y=(y-r.Grid.Y)/r.Grid.H;
        bool inside=false;
        for(int i=0,k=loop.Points.Length-1;i<loop.Points.Length;k=i++){
            P a=loop.Points[k],b=loop.Points[i];
            if((a.Y>y)!=(b.Y>y) && x<a.X+(b.X-a.X)*(y-a.Y)/(b.Y-a.Y))inside=!inside;
        }
        return inside;
    }
    static void TightFeatures(Basis basis) {
        var opt=new Options{Step=.05,Margin=.05,Minimum=0,Smooth=true};
        var m=new Pair{Frame=basis};
        Rect(m.Part,-6,-6,6,6,0);
        Rect(m.Stock,-3,-1,-1,1,.2);Rect(m.Stock,1,-1,3,1,.2);
        Rect(m.Stock,-1,-.04,1,.04,.2);
        var joined=Engine.Analyze(m,opt);
        Assert(joined.Areas.Count==1 && joined.SelectedLoops==1,"thin neck");
        var bridge=joined.Areas[0].Loops[0];
        for(int k=-9;k<=9;k++){
            Assert(Inside(joined,bridge,k*.1,0),"neck removed");
            Assert(!Inside(joined,bridge,k*.1,.18),"neck distorted");
        }
        m.Stock=new Mesh();
        Rect(m.Stock,-3,-1,-.065,1,.2);Rect(m.Stock,.065,-1,3,1,.2);
        var split=Engine.Analyze(m,opt);
        Assert(split.Areas.Count==2,"gap closed");
        foreach(Region region in split.Areas)
            for(int k=-9;k<=9;k++)Assert(!Inside(split,region.Loops[0],0,k*.1),"gap crossed");
        Log("Narrow bridge and gap preserved");
    }
    static void Tests(){
        var f=new Basis("test",new V(10,20,30),new V(0,1,0),new V(0,0,-1),25.4);
        V pt=f.Local(new V(f.World(-4,6,1)));
        Assert(Math.Abs(pt.X+4)+Math.Abs(pt.Y-6)+Math.Abs(pt.Z-1)<1e-9,"transform");
        var m=new Pair{Frame=f};var opt=new Options();
        Rect(m.Part,-10,-10,10,10,0); Rect(m.Stock,-10,-10,10,10,0);
        Assert(Engine.Analyze(m,opt).Areas.Count==0,"zero");
        Rect(m.Stock,-4,-3,-2,3,.019);Rect(m.Stock,1,2,3,5,.02);
        Assert(Engine.Analyze(m,opt).Areas.Count==0,"threshold");
        Rect(m.Stock,-4,-3,-2,3,.021);Rect(m.Stock,1,2,3,5,.08);
        var r=Engine.Analyze(m,opt);Assert(r.Areas.Count==2,"two areas");
        r.SelectAll(true);Assert(r.SelectedLoops==2,"loops");
        double minX=100,maxX=-100;
        foreach(Region region in r.Areas)foreach(Loop l in region.Loops)foreach(P v in l.Points){double x=r.Grid.X+r.Grid.H*v.X;minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);}
        Log("rectangles "+minX.ToString("0.000")+" .. "+maxX.ToString("0.000"));
        Assert(Math.Abs(minX+4.5)<.051 && Math.Abs(maxX-3.5)<.051,"margin");
        r.Areas[1].Selected=false;Assert(r.SelectedCount==1 && r.SelectedLoops==1,"selection");
        Rect(m.Stock,-3,-.5,2,2.5,.2);
        Assert(Engine.Analyze(m,opt).Areas.Count==1,"join");
        m.Stock=new Mesh();Rect(m.Stock,-9,-9,9,9,0);
        Rect(m.Stock,-5,-5,-4,5,.3); Rect(m.Stock,4,-5,5,5,.3);Rect(m.Stock,-5,-5,5,-4,.3);Rect(m.Stock,-5,4,5,5,.3);
        var ring=Engine.Analyze(m,opt);
        Assert(ring.Areas.Count==1 && ring.SelectedLoops==2,"ring with hole");
        foreach(Loop loop in ring.Areas[0].Loops){
            Assert(Inside(ring,loop,0,0),"center of hole");
            Assert(Inside(ring,loop,4.5,0)==(loop.Area>0),"hole orientation");
        }
        Log("Ring with hole, smooth loops "+ring.Splines);
        opt.Margin=0;Assert(Engine.Analyze(m,opt).SelectedLoops==2,"zero margin");
        m.Stock=new Mesh();Rect(m.Stock,-9,-9,9,9,-.03);
        Assert(Engine.Analyze(m,opt).Areas.Count==0,"undercut");
        m.Stock=new Mesh();m.Part=new Mesh();
        foreach(var mesh in new[]{m.Stock,m.Part}){
            double t=mesh==m.Stock?.10:0;
            mesh.Add(new[]{new Tri(new V(0,0,t),new V(1,0,10+t),new V(0,1,t))});
        }
        opt.Minimum=0;
        Assert(Engine.Analyze(m,opt).Areas.Count==0,"slope nearest distance");
        TightFeatures(f);
        Details(f);
        Strip(f,0);Strip(f,.031);Strip(f,.37);Strip(f,Math.PI/4);Strip(f,1.2);

#if GEOMETRY_ONLY
        VerifyRuns(f);
        LargeTest(f);
#endif
        Log("geometry tests passed");
    }
#if GEOMETRY_ONLY
    public static int Main() {
        return ManagedTestHost.Run(delegate { Tests(); return 0; });
    }
#else
    internal static void Check(){
        Tests();
        Session s=Session.GetSession(); PartLoadStatus load;
        var file=System.IO.Path.Combine(Environment.GetEnvironmentVariable("RBROOT"),"hsm_setup.prt");
        var p=(Part)s.Parts.OpenBaseDisplay(file,out load);load.Dispose();
        if(!s.IsCamSessionInitialized())s.CreateCamSession();
        Operation op=null;foreach(Operation o in p.CAMSetup.CAMOperationCollection)if(o.Name=="ZLEVEL_POSTS")op=o;
        var ct=new Context(p,op);Log("op "+ct.Name+" sources "+ct.Sources.Count);
        int nf=p.FacetedBodies.ToArray().Length,nc=p.Curves.ToArray().Length;
        var opt=new Options{Source=1,Step=.25,Minimum=.2,Smooth=false};
        var sw=System.Diagnostics.Stopwatch.StartNew();
        var pair=ct.Read(opt);
        Log("nominal "+pair.Part.Count+" test facet "+pair.Stock.Count+" read "+sw.ElapsedMilliseconds+" ms. "+pair.Frame.Label);
        Assert(p.FacetedBodies.ToArray().Length==nf,"temporary facets");
        var rr=Engine.Analyze(pair,opt);
        Log("regions "+rr.Areas.Count+" compare total "+sw.ElapsedMilliseconds+" ms");
        Assert(rr.Areas.Count>0,"test stock");
        rr.SelectAll(false);rr.Areas[0].Selected=true;
        Log("selected segments "+rr.Segments+" loops "+rr.SelectedLoops);
        var outer=s.SetUndoMark(Session.MarkVisibility.Visible,"qa");
        int made=ct.Create(rr);
        Assert(p.Curves.ToArray().Length==nc+made,"curves");
        Assert(op.AskPathExists() && op.GetStatus()!=CAMObject.Status.Regen,"no path change");
        s.UndoToMark(outer,null);s.DeleteUndoMark(outer,null);
        Assert(p.Curves.ToArray().Length==nc && p.FacetedBodies.ToArray().Length==nf,"undo");
        Log("undo OK");
        var uf=UFSession.GetUFSession();Tag fixture;uf.Facet.CreateModel(p.Tag,out fixture);
        // Model a known crescent left of an island plus a disconnected second region.
        double z=pair.Part.Max.Z+1.0;
        Action<V,V,V> triangle=delegate(V a,V b,V c) {
            var xyz=new double[3,3];var n=new double[3,3];int j=0;
            foreach(V v in new[]{a,b,c}){
                Point3d d=pair.Frame.World(v.X,v.Y,v.Z);
                xyz[j,0]=d.X;xyz[j,1]=d.Y;xyz[j,2]=d.Z;n[j,2]=1;j++;
            }
            int fid;uf.Facet.AddFacetToModel(fixture,3,xyz,n,new[]{-1,-1,-1},out fid);
        };
        for(int ix=0;ix<64;ix++){
            double a=Math.PI*(.64+.72*ix/64),b=Math.PI*(.64+.72*(ix+1)/64);
            V v0=new V(-43+23*Math.Cos(a),23*Math.Sin(a),z),v1=new V(-43+23*Math.Cos(b),23*Math.Sin(b),z);
            V v2=new V(-43+42*Math.Cos(a),42*Math.Sin(a),z),v3=new V(-43+42*Math.Cos(b),42*Math.Sin(b),z);
            triangle(v0,v2,v3);triangle(v0,v3,v1);
        }
        triangle(new V(62,5,z),new V(82,5,z),new V(70,32,z));
        uf.Facet.ModelEditsDone(fixture);
        var stock=(FacetedBody)NXObjectManager.Get(fixture);stock.SetName("TEST_CRESCENT");
        var ctx=new Context(p,op);var custom=new Options{Step=.05,Smooth=true};
        custom.Source=ctx.Bodies.FindIndex(delegate(NXObject b){return b.Tag==fixture;})+1;
        Assert(custom.Source!=0,"saved facet source");
        var sample=ctx.Read(custom);
        var selected=Engine.Analyze(sample,custom);
        Log("Synthetic comparison "+selected.Areas.Count+" separate regions on real Part");
        Assert(selected.Areas.Count==2,"crescent and triangle");
        selected.SelectAll(false);
        selected.Areas[0].Selected=true;
        Assert(selected.Splines==1 && selected.Segments==1,"expected one smooth curve");
        var segments=ctx.Create(selected);
        Assert(p.Curves.ToArray().Length==nc+segments,"selected only");
        Log("selected "+segments+" curves. Saving disposable part.");
        using(var save=p.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False))Assert(save.NumberUnsavedParts==0,"save");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Assert(s.Parts.Work==null,"close");
        p=(Part)s.Parts.OpenBaseDisplay(file,out load);load.Dispose();
        Assert(p.Curves.ToArray().Length==nc+segments,"saved curves persisted");
        Assert(p.FacetedBodies.ToArray().Length==nf+1,"no auxiliary bodies left");
        Log("SAVE CLOSE REOPEN OK");
        int closed=0;
        foreach(Curve curve in p.Curves) {
            var spline=curve as NXOpen.Spline;
            if(spline==null)continue;
            double[] uv=new double[2];int periodic;
            uf.Curve.AskParameterization(spline.Tag,uv,out periodic);
            var first=new double[12];var last=new double[12];
            uf.Curve.EvaluateCurve(spline.Tag,uv[0],2,first);
            uf.Curve.EvaluateCurve(spline.Tag,uv[1],2,last);
            var position=pair.Frame.Local(new V(first[0],first[1],first[2]));
            if(Math.Abs(position.Z-selected.Z)>1e-7)continue;
            for(int i=0;i<3;i++)Assert(Math.Abs(first[i]-last[i])<1e-7,"spline seam open");
            double dot=0,u=0,v=0;for(int i=3;i<6;i++){dot+=first[i]*last[i];u+=first[i]*first[i];v+=last[i]*last[i];}
            Assert(dot>0 && dot>=.999999*Math.Sqrt(u*v),"spline seam cusp");
            var info=new UFCurve.Spline();uf.Curve.AskSplineData(spline.Tag,out info);
            Assert(info.order==4,"cubic");
            double gap2=0,norm2=0;
            for(int i=6;i<9;i++){gap2+=(first[i]-last[i])*(first[i]-last[i]);norm2+=first[i]*first[i];}
            Assert(gap2<1e-9*(1+norm2),"spline seam curvature");
            Loop expected=selected.Areas[0].Loops[0];
            double maxGap=0;
            for(int j=3;j<expected.Poles.Length;j++)for(int q=0;q<3;q++) {
                double t=expected.Knots[j]+(expected.Knots[j+1]-expected.Knots[j])*q/3;
                P xy=Evaluate(expected.Poles,expected.Knots,3,j,t);
                var world=selected.Basis.World(selected.Grid.X+xy.X*selected.Grid.H,selected.Grid.Y+xy.Y*selected.Grid.H,selected.Z);
                double[] actual=new double[12];uf.Curve.EvaluateCurve(spline.Tag,uv[0]+t*(uv[1]-uv[0]),0,actual);
                var diff=new V(world)-new V(actual[0],actual[1],actual[2]);
                maxGap=Math.Max(maxGap,Math.Sqrt(diff.Dot(diff))*selected.Basis.Scale);
            }
            Log("Reopened NX spline vs formula, maximum difference "+maxGap+" mm");
            Assert(maxGap<1e-6,"persisted cubic changed");
            Log("C2 seam relative second derivative residual "+Math.Sqrt(gap2/(1+norm2)));
            Log("Closed smooth spline, poles="+info.num_poles+" periodic="+periodic);
            for(int i=0;i<info.num_poles;i++){
                var pt=pair.Frame.Local(new V(info.poles[i,0],info.poles[i,1],info.poles[i,2]));
                Assert(Math.Abs(pt.Z-selected.Z)<1e-6,"spline leaves plane");
            }
            closed++;
        }
        Assert(closed==segments,"reopened curves");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Assert(s.Parts.Work==null,"second close");
        Log("QA COMPLETE");
    }
#endif
}
