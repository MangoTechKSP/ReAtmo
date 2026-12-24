using System;
using System.Collections.Generic;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    public sealed partial class SunFlareView
    {
        // A transformed tangent cone clips the source disc. In unit disc coordinates
        // p, the occulted region satisfies Q(p) <= 0 and F(p) >= 0 (forward rays).
        // Q = dot(limb.xy,p) + limb.z + limb.w*dot(p,p) + p.y*dot(extra.xy,p).
        internal readonly Vector4[] Curves = new Vector4[8];
        internal readonly Vector4[] Fronts = new Vector4[8];
        internal bool HasCurves;
        struct Mask { public Vector4 Limb, Curve, Front; }
        struct Interval { public double Left, Right; }
        List<Mask> overflow;
        Interval[] intervals;
        Mask[] sweep;

        void AppendMask(Vector4 limb, Vector4 curve, Vector4 front)
        {
            if (LimbCount < Limbs.Length)
            {
                Limbs[LimbCount] = limb;
                Curves[LimbCount] = curve;
                Fronts[LimbCount] = front;
            }
            else
            {
                if (overflow == null) overflow = new List<Mask>(4);
                overflow.Add(new Mask { Limb=limb, Curve=curve, Front=front });
            }
            LimbCount++;
        }

        // Keep metre-scale height until after normalization, even for a
        // 70,000 km gas giant. Unity's Vector3 cannot retain that altitude.
        struct Point
        {
            public double X,Y,Z;
            public Point(double x,double y,double z) { X=x; Y=y; Z=z; }
            public static Point Map(Matrix4x4 m,double x,double y,double z) => new Point(
                m.m00*x+m.m01*y+m.m02*z, m.m10*x+m.m11*y+m.m12*z, m.m20*x+m.m21*y+m.m22*z);
            public static double Dot(Point a,Point b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
            public static Point Cross(Point a,Point b) => new Point(
                a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        }

        // Both the projected photosphere and conic masks use this angular basis.
        internal static void DiscAxes(Vector3 axis, Vector3 cameraUp, out Vector3 right, out Vector3 up)
        {
            right = Vector3.Cross(cameraUp, axis).normalized;
            up = Vector3.Cross(axis, right);
        }

        internal bool AddSpheroid(Vector3 center, float radius, Matrix4x4 frame,
            Vector3 axis, Vector3 cameraUp, float angularRadius) =>
            AddSpheroid(center.x,center.y,center.z,radius,frame,axis,cameraUp,angularRadius);

        // Return true only for guaranteed complete coverage. For a crossing
        // collect the conic, then integrate its union with all other limbs.
        internal bool AddSpheroid(double x, double y, double z, double radius, Matrix4x4 frame,
            Vector3 axis, Vector3 cameraUp, double angularRadius)
        {
            if (!(radius>0)) return false;
            DiscAxes(axis, cameraUp, out Vector3 right, out Vector3 up);
            double tangent = Math.Tan(angularRadius);
            Point c = Point.Map(frame,x/radius,y/radius,z/radius);
            Point d = Point.Map(frame,axis.x,axis.y,axis.z);
            Point u = Point.Map(frame,right.x*tangent,right.y*tangent,right.z*tangent);
            Point v = Point.Map(frame,up.x*tangent,up.y*tangent,up.z*tangent);
            double fx=Point.Dot(c,u), fy=Point.Dot(c,v), fz=Point.Dot(c,d);
            double spread = Math.Abs(fx) + Math.Abs(fy);
            if (fz + spread <= 0) return false;
            // When inside the nominal surface use the tangent horizon.
            if (Point.Dot(c,c)<=1)
            {
                if (fz >= spread) return true;
                HasCurves = true;
                double norm = 1/Math.Max(1e-20,Math.Sqrt(fx*fx+fy*fy));
                AppendMask(new Vector4((float)(-fx*norm),(float)(-fy*norm),(float)(-fz*norm),0),
                    Vector4.zero,Vector4.zero);
                return false;
            }
            // Compute transverse distances before squaring. Subtracting large
            // squared ranges loses small, distant occulting bodies.
            Point a=Point.Cross(c,d), b=Point.Cross(c,u), h=Point.Cross(c,v);
            double q0=Point.Dot(a,a)-Point.Dot(d,d);
            double qx=2*(Point.Dot(a,b)-Point.Dot(d,u));
            double qy=2*(Point.Dot(a,h)-Point.Dot(d,v));
            double xx=Point.Dot(b,b)-Point.Dot(u,u), yy=Point.Dot(h,h)-Point.Dot(v,v);
            double xy=2*(Point.Dot(b,h)-Point.Dot(u,v));
            double variation=Math.Abs(qx)+Math.Abs(qy)+Math.Abs(xx)+Math.Abs(xy)+Math.Abs(yy);
            if (q0 > variation) return false;
            if (q0 < -variation && fz >= spread) return true;
            double scale=1/Math.Max(1e-20,Math.Sqrt(qx*qx+qy*qy+2*Math.Abs(q0)*(Math.Abs(xx)+Math.Abs(yy))));
            HasCurves = true;
            double forward=1/Math.Max(1e-20,spread);
            AppendMask(new Vector4((float)(qx*scale),(float)(qy*scale),(float)(q0*scale),(float)(xx*scale)),
                new Vector4((float)(xy*scale),(float)((yy-xx)*scale),0,0),
                new Vector4((float)(fx*forward),(float)(fy*forward),(float)(fz*forward),0));
            return false;
        }

        static bool Clip(Mask m, double y, ref double lo, ref double hi)
        {
            var f=m.Front;
            double offset=f.y*y+f.z;
            if (f.x>0) lo=Math.Max(lo,-offset/f.x);
            else if (f.x<0) hi=Math.Min(hi,-offset/f.x);
            else if (offset<0) return false;
            if (lo>=hi) return false;
            var q=m.Limb;
            double a=q.w, b=q.x+m.Curve.x*y, c=q.z+(q.y+(a+m.Curve.y)*y)*y;
            if (Math.Abs(a)<1e-12)
            {
                if (b>0) hi=Math.Min(hi,-c/b);
                else if (b<0) lo=Math.Max(lo,-c/b);
                else if (c>0) return false;
                return lo<hi;
            }
            double disc=b*b-4*a*c;
            if (disc<=0) return a<0;
            double root=Math.Sqrt(disc);
            double m0=-.5*(b+(b>=0 ? root : -root));
            double left=m0/a, right=c/m0;
            if (left>right) { double tmp=left; left=right; right=tmp; }
            if (a>0) { lo=Math.Max(lo,left); hi=Math.Min(hi,right); }
            // After the forward clip the projected solid is convex.
            else if (lo<left) hi=Math.Min(hi,left);
            else lo=Math.Max(lo,right);
            return lo<hi;
        }

        // Only used during a partial non-spherical transit. Spherical systems
        // keep their analytic arc integral. Reuse scratch across every strip.
        internal float TransitVisibility()
        {
            if (LimbCount==0) return 1;
            if (intervals==null || intervals.Length<LimbCount)
            {
                intervals=new Interval[Mathf.Max(8,LimbCount)];
                sweep=new Mask[intervals.Length];
            }
            // Integrate across the steepest limb. A horizontal horizon
            // parallel to the strips would otherwise advance one row at a time.
            Vector4 first=Limbs[0];
            bool transpose=Math.Abs(first.y)+Math.Abs(first.w+Curves[0].y)>Math.Abs(first.x)+Math.Abs(first.w);
            for (int i=0;i<LimbCount;i++)
            {
                Mask m=i<Limbs.Length ? new Mask { Limb=Limbs[i],Curve=Curves[i],Front=Fronts[i] }
                    : overflow[i-Limbs.Length];
                if (transpose)
                {
                    var q=m.Limb;
                    m.Limb=new Vector4(q.y,q.x,q.z,q.w+m.Curve.y);
                    m.Curve.y=-m.Curve.y;
                    m.Front=new Vector4(m.Front.y,m.Front.x,m.Front.z,0);
                }
                sweep[i]=m;
            }
            const int rows=256;
            double total=0, hidden=0;
            for (int j=0;j<rows;j++)
            {
                double y=(2*j+1)/(double)rows-1;
                double side=Math.Sqrt(1-y*y);
                total+=2*side;
                int count=0;
                for (int i=0;i<LimbCount;i++)
                {
                    double lo=-side,hi=side;
                    if (!Clip(sweep[i],y,ref lo,ref hi)) continue;
                    int k=count++;
                    while (k>0 && intervals[k-1].Left>lo) { intervals[k]=intervals[k-1]; k--; }
                    intervals[k]=new Interval { Left=lo,Right=hi };
                }
                double edge=-side;
                for (int i=0;i<count;i++)
                {
                    var span=intervals[i];
                    hidden+=Math.Max(0,span.Right-Math.Max(span.Left,edge));
                    edge=Math.Max(edge,span.Right);
                }
            }
            return Mathf.Clamp01((float)(1-hidden/total));
        }
    }
}
