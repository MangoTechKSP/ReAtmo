using System;
using ReAtmo.Atmosphere;

// Standalone geometry checks against the same KSP Vector3d used in flight.
static class Program
{
    const double Range = 1e8;
    static readonly Vector3d Axis = new Vector3d(2,3,5).normalized;
    static readonly Vector3d East = Vector3d.Cross(Axis, new Vector3d(0,1,0)).normalized;
    static readonly Vector3d North = Vector3d.Cross(Axis, East);

    static void Check(double expected, params double[] circles)
    {
        foreach (double unit in new[] { 0.0192, 0.00465, 1e-6 })
        for (int order = 0; order < 2; order++)
        {
            EclipseUnion eclipse = EclipseUnion.Begin(Axis, unit);
            for (int i = 0; i < circles.Length; i += 3)
            {
                int k = order == 0 ? i : circles.Length-i-3;
                double x = circles[k], y = circles[k+1], r = circles[k+2];
                double d = Math.Sqrt(x*x+y*y);
                Vector3d tangent = d == 0 ? East : (East*x + North*y)/d;
                Vector3d offset = (Axis*Math.Cos(d*unit) + tangent*Math.Sin(d*unit))*Range;
                eclipse.Add(offset, Range*Math.Sin(r*unit));
            }
            float visible = eclipse.Visible(1);
            if (!(Math.Abs(visible-expected) < 2e-6))
                throw new Exception($"Expected {expected:R}, got {visible:R} at radius {unit:R}");
        }
    }

    static void Main()
    {
        // Each triple is x, y, radius, in stellar radii. Test both orders.
        Check(0.5, -0.5,0,0.5, 0.5,0,0.5);
        Check(0.75, 0.5,0,0.5, 0.5,0,0.5);
        Check(0.75, 0,0,0.5, 0.25,0,0.25);
        Check(1, -1.25,0,0.25, 1.25,0,0.25);
        Check(0, 0,0.5,1.2, 0,-0.5,1.2);
        Check(1-3.0/16, 0,0,0.25, 0,0.5,0.25, 0,-0.5,0.25);

        // Two equal unit circles separated by one radius.
        double lens = (2*Math.PI/3-Math.Sqrt(3)/2)/Math.PI;
        Check(1-2*lens, -1,0,1, 1,0,1);
        Check(1-lens, 1,0,1, 1,0,1);
        Check(0.5+lens/4, -0.25,0,0.5, 0.25,0,0.5);
        Console.WriteLine("Eclipse geometry passed at three stellar radii in both body orders.");
    }
}
