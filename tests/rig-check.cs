using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace DDtop
{
    internal static class RigCheck
    {
        public static void Main(string[] args)
        {
            string folder=args[0];
            const int cell=224;
            string[] poses={"idle","look","reach","swallow","spit","wave","run","pat"};
            double[] phases={.01,.27,.52,.77,1};
            using(var rig=new PetAnimator(new Size(cell,cell)))
            using(var sheet=new Bitmap(cell*phases.Length,(cell+20)*poses.Length))
            using(var graphics=Graphics.FromImage(sheet))
            using(var caption=new Font(FontFamily.GenericSansSerif,11))
            {
                rig.Render("idle",0,0,0,2).Save(Path.Combine(folder,"idle.png"),ImageFormat.Png);
                graphics.Clear(Color.FromArgb(227,233,230));
                for(int y=0;y<poses.Length;y++)
                    for(int x=0;x<phases.Length;x++)
                    {
                        double t=phases[x];
                        var frame=rig.Render(poses[y],t,-.87,-.23,t+3,y==3||y==7);
                        var m=rig.Mouth;
                        if(m.X<0||m.Y<0||m.X>=cell||m.Y>=cell)
                            throw new Exception("Mouth outside viewport: "+poses[y]);
                        graphics.DrawImageUnscaled(frame,x*cell,y*(cell+20));
                        graphics.DrawString(poses[y]+"  "+t,caption,
                            Brushes.DarkSlateGray,x*cell+5,y*(cell+20)+cell);
                    }
                sheet.Save(Path.Combine(folder,"poses.png"),ImageFormat.Png);
                using(var compass=new Bitmap(cell*4,cell*2))
                using(var board=Graphics.FromImage(compass))
                {
                    board.Clear(Color.FromArgb(31,47,47));
                    for(int i=0;i<8;i++)
                    {
                        double x=Math.Cos(i*Math.PI/4),y=Math.Sin(i*Math.PI/4);
                        var frame=rig.Render("reach",1,x,y,1);
                        board.DrawImageUnscaled(frame,cell*(i%4),cell*(i/4));
                        if(rig.Mouth.X<0||rig.Mouth.Y<0||rig.Mouth.X>cell||rig.Mouth.Y>cell)
                            throw new Exception("Directional mouth projection outside frame.");
                        foreach(string pose in new[]{"reach","swallow","spit"})
                            for(int step=0;step<=10;step++)
                            {
                                var sample=rig.Render(pose,step/10.0,x,y,2);
                                for(int edge=0;edge<2;edge++) for(int j=0;j<cell;j++)
                                    if(sample.GetPixel(edge,j).A!=0 || sample.GetPixel(cell-1-edge,j).A!=0 ||
                                        sample.GetPixel(j,edge).A!=0 || sample.GetPixel(j,cell-1-edge).A!=0)
                                        throw new Exception("Clipped silhouette: "+pose+" dir="+i+" step="+step);
                            }
                    }
                    compass.Save(Path.Combine(folder,"directions.png"),ImageFormat.Png);
                }
                rig.Render("pat",.5,-1,0,2,true); float leftHand=rig.Hand.X;
                rig.Render("pat",.5,1,0,2,true);
                if(rig.Hand.X-leftHand<cell*.45) throw new Exception("Pat hand misses target side.");
                PointF rest=PointF.Empty;
                for(int i=0;i<70;i++)
                {
                    string action=i<10?"look":i<30?"reach":i<51?"swallow":"spit";
                    double p=i<10?i/9.0:i<30?(i-10)/19.0:i<51?(i-30)/20.0:(i-51)/18.0;
                    var frame=rig.Render(action,p,-.94,-.13,1+i/30.0,i>44&&i<56);
                    if(i==0) rest=rig.Mouth;
                    if(i==29 && rest.X-rig.Mouth.X<cell*.20) throw new Exception("Reach movement too small.");
                    if(args.Length>1) frame.Save(Path.Combine(folder,"frame-"+i.ToString("000")+".png"),ImageFormat.Png);
                }
                var timings=new double[180];
                var watch=new Stopwatch();
                for(int i=0;i<timings.Length;i++)
                {
                    watch.Restart();
                    rig.Render(poses[i%poses.Length],(i%29)/28.0,Math.Sin(i*.31),Math.Cos(i*.31),i/30.0,i%2==0);
                    watch.Stop();timings[i]=watch.Elapsed.TotalMilliseconds;
                }
                Array.Sort(timings);
                Console.WriteLine("224px median {0:F2} ms; p95 {1:F2} ms; max {2:F2} ms. {3}",
                    timings[90],timings[171],timings[179],folder);
            }
        }
    }
}
