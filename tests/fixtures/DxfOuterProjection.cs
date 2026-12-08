using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using V = NX_Export_Current_View_To_DXF.Vertex2;
using Ring = NX_Export_Current_View_To_DXF.PlanarRing;
using Journal = NX_Export_Current_View_To_DXF;

internal static class DxfScenarios {
 static int cases=0;
 const double T=0.001;
 static V P(double x,double y){return new V(x,y);}
 static Ring Poly(params V[] vertices){
     var all=vertices.Concat(new[]{vertices[0]}).ToArray();
     return Ring.Join(new List<V[]>{all},T);
 }
 static Ring Rect(double x,double y,double w,double h){return Poly(P(x,y),P(x+w,y),P(x+w,y+h),P(x,y+h));}
 static Ring Ellipse(double x,double y,double a,double b,int n,double offset=0){
     var v=new V[n];for(int i=0;i<n;i++){double k=offset+2*Math.PI*i/n;v[i]=P(x+a*Math.Cos(k),y+b*Math.Sin(k));}return Poly(v);}
 static void Check(bool b,string name){if(!b)throw new Exception("FAIL "+name);cases++;}
 static void Rings(string name,string expected,params Ring[] rings){
     string actual=String.Join("",Ring.Outside(rings,T).Select(b=>b?"1":"0"));Check(actual==expected,name+": "+actual);}
 static int Run(string[] args){
   Ring outer=Rect(0,0,100,50),same=Poly(P(100,0),P(45,0),P(0,0),P(0,50),P(100,50));
   Rings("duplicate silhouette and holes","10000",outer,same,Ellipse(20,15,3,3,150),Ellipse(75,15,3,3,120),Rect(80,25,2,3));
   Rings("single square","1",outer);
   Rings("shuffle / negative winding","001",Ellipse(20,15,3,3,150),Rect(5,5,2,2),same);
   Rings("nested hole and island inside hole omitted","100",outer,Rect(10,10,50,25),Rect(12,12,4,4));
   Rings("two separate outlines / tangent","110",outer,Rect(100,50,7,6),Rect(102,51,1,1));
   Rings("inner tangency / common edge","10",outer,Rect(25,0,15,12));
   Rings("vertices all touch outer but chords do not","10",outer,Poly(P(50,0),P(100,25),P(50,50),P(0,25)));
   Ring concave=Poly(P(0,0),P(30,0),P(30,8),P(7,8),P(7,23),P(30,23),P(30,30),P(0,30));
   Rings("concavity, internal notch accessible from exterior","101",concave,Rect(3,10,1,1),Rect(12,12,2,2));
   Rings("duplicate closed circle phase and sample differences","010",Ellipse(100,100,12,12,900,.1),Ellipse(100,100,12,12,950,.18),Ellipse(100,100,6,6,50));
   Rings("model at distant coordinates","10",Rect(1e8,-1e8,80,30),Ellipse(1e8+20,-1e8+8,4,4,200));
   Rings("both external components despite very different areas","110",Rect(0,0,400,600),Rect(500,200,4,5),Rect(1,2,2,2));
   Rings("two holes touch each other","100",outer,Rect(15,5,4,4),Rect(19,9,4,4));
   Ring joined=Ring.Join(new List<V[]>{new[]{P(10,10),P(10,0)},new[]{P(0,0),P(0,10)},new[]{P(10,10),P(0,10)},new[]{P(0,0),P(10,0)}},T);
   Rings("unordered / reversed segments","10",joined,Rect(3,3,2,2));
   bool rejected=false;try{Ring.Join(new List<V[]>{new[]{P(1,0),P(5,10),P(8,8)}},T);}catch(InvalidOperationException){rejected=true;}Check(rejected,"open boundary rejected");
   // A fixture resembling the stepped plate in the screenshot, including its front/back duplicate.
   var plate=new[]{P(0,0),P(30,0),P(30,1),P(80,1),P(85,4),P(87,8),P(85,12),P(80,15),P(30,15),P(30,16),P(0,16)};
   Rings("stepped plate with bores","1000",Poly(plate),Poly(plate.Reverse().ToArray()),Ellipse(30,8,2,2,75),Ellipse(80,8,2,2,55));
   string[] keys={"AC1009","AC1012","AC1014","AC1015","AC1018","AC1021","AC1024","AC1027","AC1032"};
   foreach(string ac in keys){
     string ascii="0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\n"+ac+"\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n0\nLINE\n8\n0\n10\n0\n20\n0\n11\n12\n21\n0\n0\nENDSEC\n0\nEOF\n";
     File.WriteAllText(args[0],ascii);Journal.CheckDxf(args[0],ac);Check(true,"ASCII "+ac);
     File.WriteAllText(args[0],ascii.Replace("\nEOF\n","\n"));Reject(args[0],ac,"truncated ASCII");
     File.WriteAllText(args[0],ascii.Replace("LINE","POINT"));Reject(args[0],ac,"no curve");
     File.WriteAllText(args[0],ascii);Reject(args[0],"AC9999","wrong ASCII revision");
     var bytes=new List<byte>(Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\u001a\0"));
     bool wide=ac!="AC1009";Action<byte,string> tag=delegate(byte c,string s){bytes.Add(c);if(wide)bytes.Add(0);bytes.AddRange(Encoding.ASCII.GetBytes(s));bytes.Add(0);};
     tag(0,"SECTION");tag(2,"HEADER");tag(9,"$MENU");tag(1,"example");tag(9,"$ACADVER");tag(1,ac);tag(0,"ENDSEC");tag(0,"SECTION");tag(2,"ENTITIES");tag(0,"LINE");tag(8,"0");bytes.Add(10);if(wide)bytes.Add(0);bytes.AddRange(BitConverter.GetBytes(3.5));tag(0,"ENDSEC");tag(0,"EOF");
     File.WriteAllBytes(args[0],bytes.ToArray());Journal.CheckDxf(args[0],ac);Check(true,"binary "+ac);
     Reject(args[0],"AC9999","wrong binary revision");
     var empty=bytes.ToArray();int nameAt=Encoding.ASCII.GetString(empty).IndexOf("LINE",StringComparison.Ordinal);
     Array.Copy(Encoding.ASCII.GetBytes("TEXT"),0,empty,nameAt,4);File.WriteAllBytes(args[0],empty);Reject(args[0],ac,"empty binary geometry");
     bytes.RemoveAt(bytes.Count-1);File.WriteAllBytes(args[0],bytes.ToArray());Reject(args[0],ac,"truncated binary");
   }
   Console.WriteLine(cases+" regression checks passed.");return 0;
 }
 static void Reject(string file,string code,string name){try{Journal.CheckDxf(file,code);}catch(IOException){Check(true,name);return;}throw new Exception("Should reject: "+name);}
 static int Main(string[] args){return ManagedTestHost.Run(delegate{return Run(args);});}
}
