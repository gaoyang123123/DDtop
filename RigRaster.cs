using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DDtop
{
    // Right-handed character coordinates: x right, y down, z toward the orthographic camera.
    internal struct RigVec
    {
        internal double X, Y, Z;
        internal RigVec(double x, double y, double z) { X=x; Y=y; Z=z; }
        public static RigVec operator +(RigVec a, RigVec b) { return new RigVec(a.X+b.X,a.Y+b.Y,a.Z+b.Z); }
        public static RigVec operator -(RigVec a, RigVec b) { return new RigVec(a.X-b.X,a.Y-b.Y,a.Z-b.Z); }
        public static RigVec operator *(RigVec a,double k) { return new RigVec(a.X*k,a.Y*k,a.Z*k); }
        internal double Length { get { return Math.Sqrt(X*X+Y*Y+Z*Z); } }
        internal RigVec Unit { get { return this * (1.0/Math.Max(1e-8,Length)); } }
        internal static RigVec Cross(RigVec a, RigVec b)
        { return new RigVec(a.Y*b.Z-a.Z*b.Y, a.Z*b.X-a.X*b.Z, a.X*b.Y-a.Y*b.X); }
    }

    internal struct RigBasis
    {
        internal RigVec X,Y,Z;
        internal RigBasis(RigVec x,RigVec y,RigVec z) { X=x; Y=y; Z=z; }
        internal RigVec Map(double x,double y,double z) { return X*x+Y*y+Z*z; }
        internal static RigBasis FromAngles(double yaw,double pitch,double roll)
        {
            double a=Math.Cos(yaw), b=Math.Sin(yaw), c=Math.Cos(pitch), d=Math.Sin(pitch);
            double e=Math.Cos(roll), f=Math.Sin(roll);
            return new RigBasis(new RigVec(e*a+f*d*b,f*a-e*d*b,-c*b),
                new RigVec(-f*c,e*c,-d), new RigVec(e*b-f*d*a,f*b+e*d*a,c*a));
        }
    }

    internal enum RigFinish { Skin, Body, Face, Eye, Cream, Digit, Shadow, Paper, Star }

    // Analytic ray intersections with oriented ellipsoids. Adjacent joint volumes share one
    // depth buffer; arbitrarily bent limbs and front/back eye occlusion need no painter sorting.
    internal sealed class RigRaster : IDisposable
    {
        private readonly int width,height;
        private readonly int[] pixels;
        private readonly int[] resolved;
        private readonly float[] depth;
        internal readonly Bitmap Surface;
        internal readonly double Scale;
        private readonly double cx,cy;
        internal double Gape, EyeX, EyeY, DocGlow;
        private struct Pigment
        {
            internal int R,G,B;
            internal Pigment(int r,int g,int b) { R=r;G=g;B=b; }
        }
        private static readonly Pigment Honey=new Pigment(255,206,67), Custard=new Pigment(255,235,167),
            Apricot=new Pigment(239,166,57), Sclera=new Pigment(247,242,193),
            Leaf=new Pigment(151,196,95), LeafDark=new Pigment(82,128,71), Pupil=new Pigment(36,47,40),
            Glint=new Pigment(255,255,239), Lip=new Pigment(148,84,46),
            Maroon=new Pigment(76,38,46), Tongue=new Pigment(247,132,112),
            Cheek=new Pigment(251,177,91), Paper=new Pigment(255,252,215), Ink=new Pigment(110,147,111);
        internal RigRaster(Size size)
        {
            // Four subpixel samples give soft lips, fingertips and silhouettes on layered windows.
            width=size.Width*2;height=size.Height*2;
            Surface=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
            pixels=new int[width*height];depth=new float[pixels.Length];
            resolved=new int[size.Width*size.Height];
            Scale=Math.Min(width/180.0,height/180.0); cx=width*.5; cy=height*.50;
        }
        internal PointF Project(RigVec p)
        { return new PointF((float)((cx+p.X*Scale)*.5),(float)((cy+p.Y*Scale)*.5)); }
        internal void Clear()
        {
            Array.Clear(pixels,0,pixels.Length);
            for (int i=0;i<depth.Length;i++) depth[i]=-10000;
        }
        internal Bitmap Present()
        {
            int target=0;
            for(int y=0;y<height;y+=2) for(int x=0;x<width;x+=2)
            {
                int i=y*width+x,a=pixels[i],b=pixels[i+1],c=pixels[i+width],d=pixels[i+width+1];
                const int pairs=0x00ff00ff;
                int rb=(a&pairs)+(b&pairs)+(c&pairs)+(d&pairs);
                int ag=((a>>8)&pairs)+((b>>8)&pairs)+((c>>8)&pairs)+((d>>8)&pairs);
                resolved[target++]=((rb>>2)&pairs)|(((ag>>2)&pairs)<<8);
            }
            var bits=Surface.LockBits(new Rectangle(0,0,Surface.Width,Surface.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(resolved,0,bits.Scan0,resolved.Length); } finally { Surface.UnlockBits(bits); }
            return Surface;
        }

        internal void FloorShadow(double x,double y,double radiusX,double opacity)
        {
            double u=cx+x*Scale, v=cy+y*Scale, rx=radiusX*Scale, ry=3.4*Scale;
            for(int j=Math.Max(0,(int)(v-ry));j<Math.Min(height,v+ry);j++)
                for(int i=Math.Max(0,(int)(u-rx));i<Math.Min(width,u+rx);i++)
                {
                    double dx=(i-u)/rx,dy=(j-v)/ry,mask=1-dx*dx-dy*dy;
                    if(mask<=0) continue;
                    int alpha=(int)(62*mask*mask*opacity);
                    pixels[j*width+i]=(alpha<<24)|((alpha/5)<<16)|((alpha/7)<<8)|(alpha/8);
                }
        }

        internal void Ball(RigVec center,RigBasis basis,double rx,double ry,double rz,RigFinish finish)
        {
            RigVec x=basis.X*(1/rx), y=basis.Y*(1/ry), z=basis.Z*(1/rz);
            double axx=x.X*x.X+y.X*y.X+z.X*z.X, ayy=x.Y*x.Y+y.Y*y.Y+z.Y*z.Y;
            double azz=x.Z*x.Z+y.Z*y.Z+z.Z*z.Z, axy=x.X*x.Y+y.X*y.Y+z.X*z.Y;
            double axz=x.X*x.Z+y.X*y.Z+z.X*z.Z, ayz=x.Y*x.Z+y.Y*y.Z+z.Y*z.Z;
            double mxx=axx-axz*axz/azz, myy=ayy-ayz*ayz/azz, mxy=axy-axz*ayz/azz;
            double invDet=1/(mxx*myy-mxy*mxy);
            double bx=Math.Sqrt(myy*invDet), by=Math.Sqrt(mxx*invDet);
            int x0=Math.Max(0,(int)Math.Floor(cx+(center.X-bx)*Scale));
            int x1=Math.Min(width-1,(int)Math.Ceiling(cx+(center.X+bx)*Scale));
            int y0=Math.Max(0,(int)Math.Floor(cy+(center.Y-by)*Scale));
            int y1=Math.Min(height-1,(int)Math.Ceiling(cy+(center.Y+by)*Scale));
            double inverse=1/Scale;
            for(int v=y0;v<=y1;v++)
            {
                double dy=(v+.5-cy)*inverse-center.Y;
                double dx=(x0+.5-cx)*inverse-center.X;
                double row=1-myy*dy*dy, cross=2*mxy*dy;
                for(int u=x0;u<=x1;u++,dx+=inverse)
                {
                    double d=row-(mxx*dx+cross)*dx;
                    if(d<=0) continue;
                    double dz=(-(axz*dx+ayz*dy))/azz+Math.Sqrt(d/azz);
                    int i=v*width+u;
                    double hit=center.Z+dz;
                    if(hit<=depth[i]) continue;
                    double nx=axx*dx+axy*dy+axz*dz, ny=axy*dx+ayy*dy+ayz*dz, nz=axz*dx+ayz*dy+azz*dz;
                    double lx=x.X*dx+x.Y*dy+x.Z*dz, ly=y.X*dx+y.Y*dy+y.Z*dz, lz=z.X*dx+z.Y*dy+z.Z*dz;
                    Pigment color=Honey;
                    double emission=0;
                    double opacity=1;
                    // Subtract an expanding ellipsoidal oral cavity. At the opening a ray travels
                    // past the outer skin and hits the *back* wall. This also changes occlusion.
                    bool cavity=false;
                    if(finish==RigFinish.Face && Gape>.065 && lz>.08)
                    {
                        double h=.036+.54*Gape, mid=.245-.22*lx*lx+.10*Gape;
                        double a=lx/.92,oralY=(ly-mid)/h,c=(lz-.87)/.53;
                        double inside=a*a+oralY*oralY+c*c-1;
                        if(inside<0)
                        {
                            double vx=x.Z/.92,vy=y.Z/h,vz=z.Z/.53;
                            double aa=vx*vx+vy*vy+vz*vz,bb=a*vx+oralY*vy+c*vz;
                            double t=(-bb-Math.Sqrt(bb*bb-aa*inside))/aa;
                            hit+=t;
                            // Skin excludes the overlapping neck from the oral cavity, while following
                            // solids such as the page and the tongue still use the actual recessed depth.
                            lx+=x.Z*t;ly+=y.Z*t;lz+=z.Z*t;
                            if(lx*lx+ly*ly+lz*lz>1.002) continue;
                            a=(a+vx*t)/.92; oralY=(oralY+vy*t)/h; c=(c+vz*t)/.53;
                            nx=-(x.X*a+y.X*oralY+z.X*c);
                            ny=-(x.Y*a+y.Y*oralY+z.Y*c);
                            nz=-(x.Z*a+y.Z*oralY+z.Z*c);
                            cavity=true;
                            double tongue=(lx+.06)*(lx+.06)*2.5+Math.Pow((ly-mid)/h-.83,2)*2.5;
                            color=tongue<1?Tongue:Maroon;
                        }
                    }
                    double normal=1/Math.Sqrt(nx*nx+ny*ny+nz*nz);
                    nx*=normal; ny*=normal; nz*=normal;
                    switch(finish)
                    {
                        case RigFinish.Body:
                            if(lz>.49+.12*ly+.13*ly*ly)
                            {
                                color=Custard;
                                if(DocGlow>.01) color=BellyPaper(lx,ly,ref emission,ref opacity);
                            }
                            break;
                        case RigFinish.Face: if(!cavity) color=FaceColor(lx,ly,lz); break;
                        case RigFinish.Eye: color=EyeColor(lx,ly,lz,ref emission);break;
                        case RigFinish.Cream: color=Custard;break;
                        case RigFinish.Digit: color=Apricot;break;
                        case RigFinish.Shadow: color=Lip;break;
                        case RigFinish.Star: color=Glint;emission=.75;break;
                        case RigFinish.Paper: color=Paper;emission=.5;break;
                    }
                    // Warm softbox with compressed diffuse midtones and a bounced amber shadow.
                    double light=Math.Max(0, -.43*nx-.63*ny+.64*nz);
                    double rim=.07*Math.Max(0,1-4*nz);
                    double shade=.78+.22*light-rim;
                    shade+=emission*(1-shade);
                    int r=(int)(color.R*shade), g=(int)(color.G*(shade-.075*(1-light)*(1-emission))),
                        b=(int)(color.B*(shade-.14*(1-light)*(1-emission)));
                    // Broad waxy highlight makes the yellow volumes readable on dark and light desktops.
                    double spec=Math.Max(0,(-.27*nx-.41*ny+.87*nz-.85)/.15);
                    spec*=spec*(cavity?.075:.15);
                    r+=(int)((255-r)*spec); g+=(int)((248-g)*spec); b+=(int)((226-b)*spec);
                    // Pixel coverage from the projected ellipse gradient, including its tilted axes.
                    double band=inverse*(Math.Abs(mxx*dx+mxy*dy)+Math.Abs(mxy*dx+myy*dy));
                    double coverage=band>.00001 ? Math.Min(1,.5+.5*d/band) : 1;
                    coverage*=opacity;
                    if(coverage<1)
                    {
                        int prev=pixels[i]; double bg=1-coverage;
                        int a=(int)(255*coverage+((uint)prev>>24)*bg);
                        r=(int)(r*coverage+((prev>>16)&255)*bg);
                        g=(int)(g*coverage+((prev>>8)&255)*bg);
                        b=(int)(b*coverage+(prev&255)*bg);
                        pixels[i]=(a<<24)|(r<<16)|(g<<8)|b;
                    }
                    else pixels[i]=unchecked((int)0xff000000)|(r<<16)|(g<<8)|b;
                    depth[i]=(float)hit;
                }
            }
        }

        private Pigment BellyPaper(double x,double y,ref double emission,ref double opacity)
        {
            double u=x+.08*y, v=y-.12*x-.07;
            double distance=u*u/.25+v*v/.14;
            if(distance>1) return Custard;
            emission=DocGlow*(1-distance);
            if(Math.Abs(u)<.232 && Math.Abs(v)<.235 && u-v<.407)
            {
                if(Math.Abs(u)>.202 || Math.Abs(v)>.211 || (u>.065 && v<-.085 && u-v>.257)) return Ink;
                if(u>-.14 && u<.13 && (Math.Abs(v+.028)<.014 || Math.Abs(v-.075)<.014)) return Ink;
                return Paper;
            }
            if ((Math.Abs(u-.31)+Math.Abs(v+.16)*.75 < .052) ||
                (Math.Abs(u+.31)+Math.Abs(v-.08)*.75 < .045)) return Glint;
            opacity=1-.62*emission;
            return new Pigment(255,241,171);
        }
        private Pigment FaceColor(double x,double y,double z)
        {
            if(z<.08) return Honey;
            double ay=.245-.24*x*x+.10*Gape;
            double h=.028+.48*Gape;
            double a=x/.90,b=(y-ay)/h;
            double oval=a*a+b*b;
            if(Gape>.065)
            {
                double lip=(x/.92)*(x/.92)+Math.Pow((y-(.245-.22*x*x+.10*Gape))/(.036+.54*Gape),2)+
                    Math.Pow((z-.87)/.53,2);
                if(lip<1.14) return Lip;
            }
            else if(oval<1) return Lip;
            double cheek=(Math.Abs(x)-.76)/.14, cy=(y-.15)/.13;
            if(cheek*cheek+cy*cy<1 && z>.19) return Cheek;
            double nostril=(Math.Abs(x)-.19)/.037, ny=(y+.045)/.047;
            if(nostril*nostril+ny*ny<1) return Lip;
            return Honey;
        }
        private Pigment EyeColor(double x,double y,double z,ref double emission)
        {
            if(z<.12) return Sclera;
            double u=(x-EyeX)/.77,v=(y-EyeY)/.82;
            double radius=u*u+v*v;
            if(radius>=1) return Sclera;
            emission=.28;
            if((u+.22)*(u+.22)+(v+.25)*(v+.25)<.034 ||
                (u-.22)*(u-.22)+(v-.26)*(v-.26)<.008) { emission=.9;return Glint; }
            if(radius<.29) return Pupil;
            return radius>.84 || v<-.36 ? LeafDark : Leaf;
        }

        internal void Bone(RigVec start,RigVec end,double widthRadius,double depthRadius,RigFinish finish)
        {
            RigVec delta=end-start, axis=delta.Unit;
            if(delta.Length<.001) return;
            RigVec across=RigVec.Cross(axis,Math.Abs(axis.Z)<.95?new RigVec(0,0,1):new RigVec(0,1,0)).Unit;
            var basis=new RigBasis(across,axis,RigVec.Cross(across,axis));
            Ball((start+end)*.5,basis,widthRadius,delta.Length*.5+Math.Min(widthRadius,depthRadius)*.67,depthRadius,finish);
        }

        internal void Page(RigVec center,double size,double angle)
        {
            var plane=RigBasis.FromAngles(-.18,.1,angle);
            var a=center+plane.Map(-6,-8,0)*size; var b=center+plane.Map(2,-8,0)*size;
            var c=center+plane.Map(6,-4,0)*size; var d=center+plane.Map(6,8,0)*size;
            var e=center+plane.Map(-6,8,0)*size; var fold=center+plane.Map(2,-4,1)*size;
            Triangle(a,b,e,0xfffdf1c4); Triangle(b,c,e,0xfffdf1c4); Triangle(c,d,e,0xfffdf1c4);
            Triangle(b,c,fold,0xffbfd3a3);
            double thick=.46*size;
            for(int line=0;line<3;line++)
            {
                var start=center+plane.Map(-3.7,-2+line*2.7,1)*size;
                var end=start+plane.Map(line==2?4.5:7,0,0)*size;
                Bone(start,end,thick,thick,RigFinish.Shadow);
            }
        }
        private void Triangle(RigVec a,RigVec b,RigVec c,uint color)
        {
            double x0=cx+a.X*Scale,y0=cy+a.Y*Scale,x1=cx+b.X*Scale,y1=cy+b.Y*Scale;
            double x2=cx+c.X*Scale,y2=cy+c.Y*Scale;
            double det=(y1-y2)*(x0-x2)+(x2-x1)*(y0-y2);
            if(Math.Abs(det)<1e-7) return;
            int left=Math.Max(0,(int)Math.Floor(Math.Min(x0,Math.Min(x1,x2))));
            int top=Math.Max(0,(int)Math.Floor(Math.Min(y0,Math.Min(y1,y2))));
            int right=Math.Min(width-1,(int)Math.Ceiling(Math.Max(x0,Math.Max(x1,x2))));
            int bottom=Math.Min(height-1,(int)Math.Ceiling(Math.Max(y0,Math.Max(y1,y2))));
            for(int j=top;j<=bottom;j++) for(int i=left;i<=right;i++)
            {
                double u=((y1-y2)*(i+.5-x2)+(x2-x1)*(j+.5-y2))/det;
                double v=((y2-y0)*(i+.5-x2)+(x0-x2)*(j+.5-y2))/det;
                if(u<0||v<0||u+v>1) continue;
                float z=(float)(u*a.Z+v*b.Z+(1-u-v)*c.Z);int index=j*width+i;
                if(z>depth[index]) { pixels[index]=unchecked((int)color);depth[index]=z; }
            }
        }
        public void Dispose() { Surface.Dispose(); }
    }
}
