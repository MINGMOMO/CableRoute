using System;

namespace CableRoute.Core
{
    /// <summary>Immutable 3D point/vector in meters (Revit API independent).</summary>
    public struct Point3D : IEquatable<Point3D>
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }

        public Point3D(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static readonly Point3D Zero = new Point3D(0, 0, 0);

        public double LengthSquared => X * X + Y * Y + Z * Z;
        public double Length => Math.Sqrt(LengthSquared);
        public bool IsZero => LengthSquared < 1e-18;

        public Point3D Normalize()
        {
            double len = Length;
            if (len < 1e-12) return Zero;
            return new Point3D(X / len, Y / len, Z / len);
        }

        public double DistanceTo(Point3D other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            double dz = Z - other.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public double Dot(Point3D other) => X * other.X + Y * other.Y + Z * other.Z;

        public Point3D Cross(Point3D other) => new Point3D(
            Y * other.Z - Z * other.Y,
            Z * other.X - X * other.Z,
            X * other.Y - Y * other.X);

        public static Point3D operator +(Point3D a, Point3D b) => new Point3D(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Point3D operator -(Point3D a, Point3D b) => new Point3D(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Point3D operator -(Point3D a) => new Point3D(-a.X, -a.Y, -a.Z);
        public static Point3D operator *(Point3D a, double s) => new Point3D(a.X * s, a.Y * s, a.Z * s);
        public static Point3D operator *(double s, Point3D a) => new Point3D(a.X * s, a.Y * s, a.Z * s);
        public static Point3D operator /(Point3D a, double s) => new Point3D(a.X / s, a.Y / s, a.Z / s);

        public static Point3D Lerp(Point3D a, Point3D b, double t)
        {
            return new Point3D(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }

        /// <summary>Projects this point onto segment [a, b], clamping t to [0, 1].</summary>
        public Point3D ProjectOntoSegment(Point3D a, Point3D b, out double t, out double distance)
        {
            Point3D ab = b - a;
            double abLenSq = ab.LengthSquared;
            if (abLenSq < 1e-18)
            {
                t = 0.0;
                distance = DistanceTo(a);
                return a;
            }

            t = (this - a).Dot(ab) / abLenSq;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;

            Point3D projected = a + ab * t;
            distance = DistanceTo(projected);
            return projected;
        }

        public bool Equals(Point3D other)
        {
            return Math.Abs(X - other.X) < 1e-9
                && Math.Abs(Y - other.Y) < 1e-9
                && Math.Abs(Z - other.Z) < 1e-9;
        }

        public override bool Equals(object obj) => obj is Point3D p && Equals(p);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + Math.Round(X, 6).GetHashCode();
                h = h * 31 + Math.Round(Y, 6).GetHashCode();
                h = h * 31 + Math.Round(Z, 6).GetHashCode();
                return h;
            }
        }

        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }
}
