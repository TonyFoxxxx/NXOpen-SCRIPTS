internal class RBTest : REST_BOUNDARY {
    internal static void Log(string line){System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("RBQA"),line+Environment.NewLine,System.Text.Encoding.UTF8);}
    static void Assert(bool test,string info){if(!test)throw new InvalidOperationException(info);}
    static void Rect(Mesh m,double x1,double y1,double x2,double y2,double z) {
        V a=new V(x1,y1,z),b=new V(x2,y1,z),c=new V(x2,y2,z),d=new V(x1,y2,z);
        m.Add(new Tri[]{new Tri(a,b,c),new Tri(a,c,d)});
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
        var opt=new Options{Source=1,Step=.25,Minimum=.2};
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
        var ctx=new Context(p,op);var custom=new Options{Step=.17};
        custom.Source=ctx.Bodies.FindIndex(delegate(NXObject b){return b.Tag==fixture;})+1;
        Assert(custom.Source!=0,"saved facet source");
        var sample=ctx.Read(custom);
        var selected=Engine.Analyze(sample,custom);
        Log("Synthetic comparison "+selected.Areas.Count+" separate regions on real Part");
        Assert(selected.Areas.Count==2,"crescent and triangle");
        selected.SelectAll(false);
        selected.Areas[0].Selected=true;
        var segments=ctx.Create(selected);
        Assert(p.Curves.ToArray().Length==nc+segments,"selected only");
        Log("selected "+segments+" segments. Saving disposable part.");
        using(var save=p.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False))Assert(save.NumberUnsavedParts==0,"save");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Assert(s.Parts.Work==null,"close");
        p=(Part)s.Parts.OpenBaseDisplay(file,out load);load.Dispose();
        Assert(p.Curves.ToArray().Length==nc+segments,"saved curves persisted");
        Assert(p.FacetedBodies.ToArray().Length==nf+1,"no auxiliary bodies left");
        Log("SAVE CLOSE REOPEN OK");
        var points=new Dictionary<string,int>();
        foreach(Curve curve in p.Curves) {
            var l=curve as NXOpen.Line;
            if(l==null)continue;
            foreach(Point3d v in new[]{l.StartPoint,l.EndPoint}){
                var local=pair.Frame.Local(new V(v));
                if(Math.Abs(local.Z-selected.Z)>1e-7)continue;
                string k=local.X.ToString("F7")+"|"+local.Y.ToString("F7");
                if(!points.ContainsKey(k))points[k]=0;points[k]++;
            }
        }
        Log("vertices in plane "+points.Count);
        Assert(points.Count==segments,"persisted vertex count");
        foreach(int d in points.Values)Assert(d==2,"open chain");
        Log("closed chain confirmed");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Assert(s.Parts.Work==null,"second close");
        Log("QA COMPLETE");
    }
#endif
}
