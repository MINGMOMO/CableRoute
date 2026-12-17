using System;
using System.Collections.Generic;

namespace CableRoute.Core
{
    public sealed class FittingPathSegment
    {
        public double LengthM { get; set; }
        public List<Point3D> Polyline { get; set; } = new List<Point3D>();
        public string Method { get; set; } = "Chord";
    }

    /// <summary>
    /// Computes accurate 3D centerline length and sampled curve between two connectors of a cable tray fitting
    /// (horizontal elbows, vertical riser elbows, tees, crosses, transitions/reducers).
    /// </summary>
    public static class FittingLengthCalculator
    {
        public static FittingPathSegment Compute(
            Point3D p1, Point3D outward1,
            Point3D p2, Point3D outward2,
            Point3D centerPoint,
            int arcSampleCount = 8)
        {
            if (arcSampleCount < 2) arcSampleCount = 2;

            double chord = p1.DistanceTo(p2);
            if (chord < 1e-6)
            {
                return new FittingPathSegment
                {
                    LengthM = 0.0,
                    Polyline = new List<Point3D> { p1 },
                    Method = "Zero"
                };
            }

            Point3D u1 = (-outward1).Normalize(); // into fitting from port 1
            Point3D u2 = (-outward2).Normalize(); // into fitting from port 2

            if (!u1.IsZero && !u2.IsZero)
            {
                double dot = u1.Dot(u2);

                // Case 1: Straight-through ports (u1 and u2 point toward each other, dot ~= -1)
                if (dot < -0.995)
                {
                    Point3D chordDir = (p2 - p1).Normalize();
                    if (chordDir.Dot(u1) > 0.995)
                    {
                        return new FittingPathSegment
                        {
                            LengthM = chord,
                            Polyline = new List<Point3D> { p1, p2 },
                            Method = "Straight"
                        };
                    }

                    // Eccentric offset/reducer: smooth cubic Hermite curve between parallel opposite ports
                    return ComputeCubicHermite(p1, u1, p2, -u2, chord, arcSampleCount);
                }

                // Case 2: Turning / bending ports (elbows, vertical risers, tee/cross turns)
                // Solve closest approach between rays P1(s) = p1 + s*u1 and P2(t) = p2 + t*u2
                double denom = 1.0 - dot * dot;
                if (denom > 1e-4)
                {
                    Point3D w0 = p1 - p2;
                    double d = u1.Dot(w0);
                    double e = u2.Dot(w0);
                    double s = (dot * e - d) / denom;
                    double t = (e - dot * d) / denom;

                    if (s > 1e-4 && t > 1e-4)
                    {
                        Point3D q1 = p1 + u1 * s;
                        Point3D q2 = p2 + u2 * t;
                        double skew = q1.DistanceTo(q2);

                        // Coplanar within 25 mm tolerance
                        if (skew <= 0.025)
                        {
                            Point3D corner = (q1 + q2) * 0.5;
                            Point3D exitDir = -u2;
                            double cosTheta = Clamp(u1.Dot(exitDir), -1.0, 1.0);
                            double theta = Math.Acos(cosTheta); // bend deflection angle in (0, pi)

                            if (theta > 0.01 && theta < Math.PI - 0.01)
                            {
                                double lt = Math.Min(s, t);
                                double halfTan = Math.Tan(theta * 0.5);
                                if (halfTan > 1e-6)
                                {
                                    double radius = lt / halfTan;
                                    double stub1 = Math.Max(0.0, s - lt);
                                    double stub2 = Math.Max(0.0, t - lt);
                                    double arcLen = radius * theta;
                                    double totalLen = stub1 + arcLen + stub2;

                                    List<Point3D> poly = SampleTangentArc(
                                        p1, p2, corner, u1, u2, s, t, lt, radius, theta, arcSampleCount);

                                    return new FittingPathSegment
                                    {
                                        LengthM = totalLen,
                                        Polyline = poly,
                                        Method = "TangentArc"
                                    };
                                }
                            }
                        }
                    }
                }
            }

            // Case 3: Fallback via fitting geometric center if reasonable, else chord
            Point3D mid = (p1 + p2) * 0.5;
            double centerDist = centerPoint.DistanceTo(mid);
            double viaCenterLen = p1.DistanceTo(centerPoint) + centerPoint.DistanceTo(p2);
            if (centerDist > 1e-4 && viaCenterLen <= chord * 1.8 && viaCenterLen >= chord)
            {
                return new FittingPathSegment
                {
                    LengthM = viaCenterLen,
                    Polyline = new List<Point3D> { p1, centerPoint, p2 },
                    Method = "ViaCenter"
                };
            }

            return new FittingPathSegment
            {
                LengthM = chord,
                Polyline = new List<Point3D> { p1, p2 },
                Method = "Chord"
            };
        }

        private static List<Point3D> SampleTangentArc(
            Point3D p1, Point3D p2, Point3D corner,
            Point3D u1, Point3D u2,
            double s, double t, double lt,
            double radius, double theta, int sampleCount)
        {
            var pts = new List<Point3D>(sampleCount + 3);
            Point3D t1 = corner - u1 * lt;
            Point3D t2 = corner - u2 * lt;

            pts.Add(p1);
            if (p1.DistanceTo(t1) > 1e-4)
                pts.Add(t1);

            Point3D exitDir = -u2;
            Point3D perp = exitDir - u1 * exitDir.Dot(u1);
            Point3D e2 = perp.Normalize();

            if (!e2.IsZero)
            {
                Point3D arcCenter = t1 + e2 * radius;
                Point3D r0 = -e2; // unit vector from arcCenter to t1
                Point3D t0 = u1;  // unit tangent at t1

                for (int i = 1; i < sampleCount; i++)
                {
                    double phi = theta * i / sampleCount;
                    Point3D pt = arcCenter + (r0 * Math.Cos(phi) + t0 * Math.Sin(phi)) * radius;
                    pts.Add(pt);
                }
            }

            if (p2.DistanceTo(t2) > 1e-4)
                pts.Add(t2);
            pts.Add(p2);
            return pts;
        }

        private static FittingPathSegment ComputeCubicHermite(
            Point3D p1, Point3D tan1, Point3D p2, Point3D tan2, double chord, int sampleCount)
        {
            double scale = chord * 0.5;
            Point3D m1 = tan1 * scale;
            Point3D m2 = tan2 * scale;
            var pts = new List<Point3D>(sampleCount + 1);
            double total = 0.0;
            Point3D prev = p1;
            pts.Add(p1);

            for (int i = 1; i <= sampleCount; i++)
            {
                double u = (double)i / sampleCount;
                double u2 = u * u;
                double u3 = u2 * u;
                double h00 = 2 * u3 - 3 * u2 + 1;
                double h10 = u3 - 2 * u2 + u;
                double h01 = -2 * u3 + 3 * u2;
                double h11 = u3 - u2;

                Point3D pt = p1 * h00 + m1 * h10 + p2 * h01 + m2 * h11;
                total += prev.DistanceTo(pt);
                pts.Add(pt);
                prev = pt;
            }

            return new FittingPathSegment
            {
                LengthM = total,
                Polyline = pts,
                Method = "HermiteOffset"
            };
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
