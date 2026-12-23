using System;
using System.Collections.Generic;

namespace ReAtmo.Atmosphere
{
    // A common angular plane in units of the source radius. Only opened on
    // the second partial eclipse. Both callers run synchronously on the main
    // thread, with no nested visibility queries while collecting blockers.
    internal sealed class EclipseUnion
    {
        struct Disc
        {
            public double X, Y, R, D;
            public Disc(double x, double y, double r, double d)
            { X = x; Y = y; R = r; D = d; }
        }

        struct Arc : IComparable<Arc>
        {
            public double Start, End;
            public Arc(double start, double end) { Start = start; End = end; }
            public int CompareTo(Arc other) => Start.CompareTo(other.Start);
        }

        const double Pi = Math.PI;
        static EclipseUnion scratch;
        readonly List<Disc> discs = new List<Disc>(4);
        readonly List<Arc> hidden = new List<Arc>(8);
        Vector3d axis, right, up;
        double unit;

        internal static EclipseUnion Begin(Vector3d axis, double angularRadius)
        {
            var result = scratch ?? (scratch = new EclipseUnion());
            result.discs.Clear();
            result.axis = axis;
            result.unit = Math.Max(1e-10, angularRadius);
            Vector3d pole = Math.Abs(axis.y) < 0.8 ? new Vector3d(0,1,0) : new Vector3d(1,0,0);
            result.right = Vector3d.Cross(axis, pole).normalized;
            result.up = Vector3d.Cross(axis, result.right);
            return result;
        }

        internal void Add(Vector3d offset, double radius)
        {
            double x = Vector3d.Dot(offset, right), y = Vector3d.Dot(offset, up);
            double across = Math.Sqrt(x*x + y*y);
            double d = Math.Atan2(across, Vector3d.Dot(offset, axis)) / unit;
            double r = Math.Asin(Math.Min(1, radius / offset.magnitude)) / unit;
            double scale = across > 0 ? d / across : 0;
            discs.Add(new Disc(x*scale, y*scale, r, d));
        }

        // Compute a+b-c by subtracting the larger terms first. A tiny gap
        // between large limbs can otherwise disappear from Heron's product.
        static double Gap(double a, double b, double c) => a > b ? (a-c)+b : (b-c)+a;

        // Angular half-width on circle r inside circle R. atan2 retains
        // narrow intersections even when their cosine rounds to one.
        static double Half(double d, double r, double R)
        {
            double h = (d+R+r) * Gap(d,R,r) * Gap(d,r,R) * Gap(r,R,d);
            double dot = d < r ? (r-R)*(r+R)+d*d : (d-R)*(d+R)+r*r;
            return Math.Atan2(Math.Sqrt(Math.Max(0,h)), dot);
        }

        // Twice the sector's signed area about the star is r^2*t - D*r*sin(t).
        // Measure t from the inward radius and keep the small residual intact.
        static double Area(Disc c, double t)
        {
            double t2 = t*t;
            double tail = Math.Abs(t) < 0.01 ? t*t2*(1.0/6-t2*(1.0/120-t2/5040)) : t-Math.Sin(t);
            return c.R*((c.R-c.D)*t + c.D*tail);
        }

        // Integrate the exposed star boundary counterclockwise and the exposed
        // blocker boundaries clockwise. For n partial hits the sweep costs
        // O(n² log n) time and O(n) scratch. Never truncate in registry order.
        internal float Visible(float bestSingle)
        {
            double area = 0;
            for (int i = -1; i < discs.Count; i++)
            {
                Disc c = i < 0 ? new Disc(0,0,1,0) : discs[i];
                if (i >= 0 && c.D + 1 <= c.R) return 0;
                if (i >= 0 && c.D >= 1 + c.R) continue;
                double half = c.D + c.R <= 1 ? Pi : Half(c.D,c.R,1);
                hidden.Clear();
                for (int j = 0; j < discs.Count; j++)
                {
                    if (j == i) continue;
                    Disc other = discs[j];
                    double x = other.X-c.X, y = other.Y-c.Y;
                    double d = i < 0 ? other.D : Math.Sqrt(x*x+y*y);
                    if (d >= c.R + other.R) continue;
                    if (d <= Math.Abs(c.R-other.R))
                    {
                        // Integrate a coincident boundary exactly once.
                        if (other.R > c.R || (other.R == c.R && j < i)) { half = 0; break; }
                        continue;
                    }
                    double mid = c.D == 0 ? Math.Atan2(y,x)
                        : Math.Atan2(c.Y*x-c.X*y, -c.X*x-c.Y*y);
                    double extent = Half(d,c.R,other.R);
                    double a = mid-extent, b = mid+extent;
                    hidden.Add(new Arc(a,b));
                    if (a < -Pi) hidden.Add(new Arc(a+2*Pi,Pi));
                    if (b > Pi) hidden.Add(new Arc(-Pi,b-2*Pi));
                }
                if (half == 0) continue;
                hidden.Sort();
                double start = -half;
                double sign = i < 0 ? 1 : -1;
                foreach (Arc interval in hidden)
                {
                    if (interval.Start >= half) break;
                    if (interval.Start > start) area += sign*(Area(c,interval.Start)-Area(c,start));
                    start = Math.Max(start, interval.End);
                    if (start >= half) break;
                }
                if (start < half) area += sign*(Area(c,half)-Area(c,start));
            }
            return (float)Math.Max(0, Math.Min(bestSingle, area/(2*Pi)));
        }
    }
}
