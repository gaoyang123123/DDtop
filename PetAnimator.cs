using System;
using System.Drawing;

namespace DDtop
{
    // Original volumetric rig. Units are shared by joints, skin volumes and the projected mouth.
    internal sealed class PetAnimator : IDisposable
    {
        private readonly RigRaster view;
        private RigBasis torso,head;
        private RigVec root,skull;
        private double squash,bodyWidth;
        internal PointF Mouth { get; private set; }
        internal PointF Hand { get; private set; }
        internal PetAnimator(Size size) { view=new RigRaster(size); }

        private static double Clamp(double x) { return Math.Max(0,Math.Min(1,x)); }
        private static double Smooth(double t) { t=Clamp(t);return t*t*(3-2*t); }
        private static double Ramp(double t,double a,double b) { return Smooth((t-a)/(b-a)); }
        private static double Pulse(double t,double start,double peak,double end)
        { return t<=peak ? Ramp(t,start,peak) : 1-Ramp(t,peak,end); }
        private RigVec Body(double x,double y,double z) { return root+torso.Map(x*bodyWidth,y*squash,z); }
        private RigVec Face(double x,double y,double z) { return skull+head.Map(x,y,z); }
        private void BodyBall(double x,double y,double z,double rx,double ry,double rz,RigFinish material)
        { view.Ball(Body(x,y,z),torso,rx*bodyWidth,ry*squash,rz,material); }

        internal Bitmap Render(string action,double phase,double lookX,double lookY,double seconds,
                               bool hasFile=false,double speech=0)
        {
            if(double.IsNaN(phase)||double.IsInfinity(phase)) phase=0;
            double p=Clamp(phase), look=Math.Min(1,Math.Sqrt(lookX*lookX+lookY*lookY));
            double ax=look>.01 ? lookX/Math.Max(look,.01) : -.8;
            double ay=look>.01 ? lookY/Math.Max(look,.01) : -.23;
            double d=Math.Sqrt(ax*ax+ay*ay);
            if(d>1){ax/=d;ay/=d;}
            bool grab=action=="reach", watching=action=="look", eat=action=="swallow", eject=action=="spit",
                wave=action=="wave",running=action=="run",pat=action=="pat";
            double stretch=grab ? Smooth(p) : eat ? 1-Ramp(p,.03,.60) :
                eject ? Pulse(p,.07,.30,.81)*.66 : 0;
            double alert=grab ? 1 : watching ? Smooth(p) : eat ? 1-Ramp(p,.15,.80) :
                eject ? Pulse(p,0,.20,.85) : 0;
            double gulp=eat ? Math.Sin((p-.20)*Math.PI*6)*Pulse(p,.20,.43,.98) : 0;
            double mouth=grab ? .17+.83*Ramp(p,.10,.82) : watching ? .17*p : eat ? 1-Ramp(p,.08,.46) :
                eject ? Pulse(p,.03,.26,.76) : (wave?.24:0);
            mouth=Math.Max(mouth,Clamp(speech)*.56);
            double step=2*Math.PI*(running ? p : seconds/1.5);
            double stride=running ? Math.Sin(step) : 0;
            double breath=Math.Sin(seconds*2.1);
            double facing=Math.Max(-1,Math.Min(1,lookX));
            double yaw=(-.52+look*.27+facing*.43)*(1-alert)+ax*1.06*alert;
            double torsoYaw=-.43+facing*(.23+.25*alert);
            if(wave) yaw*=.63;
            if(running) { torsoYaw=.93*(lookX>=0?1:-1);yaw=torsoYaw*1.04; }
            double pitch=(.11+.44*alert)*lookY-.025;
            // In the upward reach the hips crouch and the gaze tilts back before the neck uncoils.
            double high=Math.Max(0,-ay)*stretch;
            double sideLean=ay>.35 ? (ax<0?-1:1)*(1-Math.Abs(ax))*ay*.78 : 0;
            double bounce=running ? -Math.Abs(Math.Cos(step))*4.8 : breath*.68;
            squash=1-.45*high-.10*Math.Abs(gulp);
            bodyWidth=1+.13*high+.14*Math.Max(0,gulp);
            root=new RigVec(-(ax+sideLean)*stretch*28,(1-squash)*51+bounce+6,0);
            torso=RigBasis.FromAngles(torsoYaw,.02,(-stride*.065+ax*stretch*.08));
            head=RigBasis.FromAngles(yaw,pitch,-ax*stretch*.09+(wave?.075*Math.Sin(seconds*8):0));
            RigVec nape=Body(0,-13,-2);
            skull=Body(0,-36,6)+new RigVec((ax+sideLean)*stretch*82,ay*stretch*(ay<0?69:75)+gulp*5,stretch*12);
            // Leave both eye crowns visible at the top of this transparent host window.
            skull.Y=Math.Max(-52,Math.Min(52,skull.Y));
            skull.X=Math.Max(-53,Math.Min(53,skull.X));
            double jawRadius=23.5+mouth*5.5;
            view.Clear();
            view.FloorShadow(root.X,77,27,running?.72:1);
            view.Gape=mouth;
            view.DocGlow=eat ? Ramp(p,.40,.72) : hasFile ? .86+.12*Math.Sin(seconds*3) :
                eject ? 1-Ramp(p,.10,.33) : 0;
            view.EyeX=.17*facing;
            view.EyeY=.22*Math.Max(-1,Math.Min(1,lookY))-.035;

            for(int side=-1;side<=1;side+=2) Leg(side,stride);
            view.Bone(nape,skull+head.Map(0,6,-12),21+gulp*2,21,RigFinish.Skin);
            if(eat && p>.16 && p<.63)
            {
                double ingested=Ramp(p,.16,.63);
                RigVec food=skull*(1-ingested)+nape*ingested+new RigVec(0,3,4);
                double width=14+4*Math.Sin(ingested*Math.PI);
                view.Ball(food,head,width,width*.77,width,RigFinish.Skin);
            }
            BodyBall(0,15,0,39,45,34,RigFinish.Body);
            // The jaw is a broad volume whose lips separate vertically around a recessed oral surface.
            double blinkT=seconds%4.6;
            double openness=1-(1-alert)*Pulse(blinkT,.10,.19,.30)*.96;
            for(int side=-1;side<=1;side+=2)
            {
                double bulge=1+.22*alert;
                var socket=Face(side*17.3,-14.7,3.8);
                view.Ball(socket,head,11.7*bulge,12.6*bulge,12.3,RigFinish.Skin);
                var eye=Face(side*17.7,-14.9,9.2);
                var eyeFrame=RigBasis.FromAngles(.60*yaw+side*.11,pitch*.60,-ax*stretch*.09);
                view.Ball(eye,eyeFrame,10.8*bulge,11.7*bulge*openness,11.6,RigFinish.Eye);
            }
            view.Ball(skull,head,33,jawRadius,25,RigFinish.Face);
            // Far arm/near arm occlusion follows the same z-buffer as the face and belly.
            for(int side=-1;side<=1;side+=2) Arm(side,stride,wave,pat,stretch,seconds,ax,ay);

            double centerV=.245+.10*mouth;
            var lips=Face(0,centerV*jawRadius,25*Math.Sqrt(1-centerV*centerV));
            Mouth=view.Project(lips);
            if(eat && p<.33)
            {
                double travel=Ramp(p,.01,.33);
                RigVec direction=new RigVec(ax,ay,.66);
                var outside=lips+direction*19+new RigVec(0,-17,7);
                outside.X=Math.Max(-77,Math.Min(77,outside.X));
                outside.Y=Math.Max(-77,Math.Min(77,outside.Y));
                var page=outside*(1-travel)+(lips-direction*9)*travel;
                view.Page(page,1.06-.62*travel,ax*(.33-.81*travel));
            }
            if(grab && p>.10 && p<.76)
            {
                double size=Pulse(p,.10,.45,.76);
                for(int i=0;i<2;i++)
                {
                    RigVec mid=skull+new RigVec(-ax*(26+i*3)-ay*(15+i*3),-ay*22+ax*(15+i*3),-7);
                    view.Bone(mid,mid+new RigVec(-ax*(4+i*3)*size,-ay*(4+i*3)*size,0),
                        .9*size,.9*size,RigFinish.Paper);
                }
            }
            if(eject && p>.26 && p<.78)
            {
                double travel=Ramp(p,.26,.78);
                for(int i=0;i<5;i++)
                {
                    double spread=(i-2)*1.9;
                    var mote=lips+new RigVec(ax*(8+28*travel)-ay*spread,ay*(8+28*travel)+ax*spread-6*travel,10);
                    double size=(1-travel)*(i%2==0?1.8:1.1);
                    if(Math.Abs(mote.X)>85||Math.Abs(mote.Y)>85) continue;
                    view.Ball(mote,head,size*.75,size*1.35,size,RigFinish.Star);
                }
            }
            return view.Present();
        }

        private void Leg(int side,double stride)
        {
            double swing=side*stride;
            var hip=Body(side*18,39,-2);
            var knee=Body(side*22,49-Math.Max(0,swing)*6,1+swing*10);
            var heel=Body(side*(19+3*Math.Abs(swing)),66-Math.Max(0,swing)*14,-3+swing*23);
            view.Bone(hip,knee,12,11,RigFinish.Skin);
            view.Bone(knee,heel,8.0,7.2,RigFinish.Skin);
            var foot=heel+torso.Map(0,1.0,5.8);
            view.Ball(foot,torso,8.8,4.1,12,RigFinish.Digit);
            for(int toe=-1;toe<=1;toe++)
            {
                var pad=foot+torso.Map(toe*5.0,1.1,8.0-Math.Abs(toe)*1.9);
                view.Ball(pad,torso,3.1,2.7,5.9,RigFinish.Digit);
            }
        }

        private void Arm(int side,double stride,bool wave,bool pat,double stretch,double time,double ax,double ay)
        {
            var shoulder=Body(side*24,-8,3);
            var elbow=Body(side*34,14,3);
            var palm=Body(side*25,21,26);
            bool raised=wave && side<0;
            double tap=pat ? Math.Sin(time*9+side*.85) : 0;
            if(raised)
            {
                elbow=Body(side*41,-2,5);
                palm=Body(side*(46+5*Math.Sin(time*13)),-21+3*Math.Cos(time*13),17);
            }
            else if(pat && side==(ax<0?-1:1))
            {
                double beat=.5+.5*tap;
                palm=root+new RigVec(side*(49+4*beat),4+13*ay+6*beat,30);
                elbow=root+new RigVec(side*39,6+6*ay,18);
                Hand=view.Project(palm+new RigVec(3*side,3,1));
            }
            else
            {
                elbow=elbow+torso.Map(0,-Math.Abs(stride)*5,-side*stride*13);
                palm=palm+torso.Map(side*(-4*Math.Abs(tap)+3*stretch),-4*Math.Abs(tap)-4*stretch,-side*stride*21+2*stretch);
            }
            view.Bone(shoulder,elbow,7.6,8.5,RigFinish.Skin);
            view.Bone(elbow,palm,6,6.8,RigFinish.Skin);
            view.Ball(palm,torso,5.8,raised?5.3:4.9,4.4,RigFinish.Digit);
            for(int finger=-1;finger<=1;finger++)
            {
                RigVec a,b;
                if(raised)
                {
                    a=palm+torso.Map(finger*2.3,-2,2);
                    b=a+torso.Map(finger*2.6,-5.8+Math.Abs(finger)*1.3,1);
                }
                else
                {
                    a=palm+torso.Map(-side*2.1,finger*2.2,2.2);
                    b=a+torso.Map(-side*(4.7-Math.Abs(finger)),finger*.8,2.1);
                }
                view.Bone(a,b,1.35,1.55,RigFinish.Digit);
                view.Ball(b,torso,1.9,1.55,1.6,RigFinish.Digit);
            }
        }
        public void Dispose() { view.Dispose(); }
    }
}
