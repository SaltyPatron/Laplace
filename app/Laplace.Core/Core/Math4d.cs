using Laplace.Native;

namespace Laplace.Engine.Core;

public static unsafe class Math4d
{
    public static double[] Centroid(ReadOnlySpan<double> points)
    {
        var outv = new double[4];
        int n = points.Length / 4;
        if (n == 0) return outv;

        Span<lp_coord> coords = n <= 64 ? stackalloc lp_coord[n] : new lp_coord[n];
        fixed (double* p = points)
        fixed (lp_coord* pc = coords)
        {
            for (int i = 0; i < n; i++)
                LaplaceNative.lp_coord_trunc(p + i * 4, pc + i);
            lp_coord mean;
            LaplaceNative.lp_coord_centroid(pc, (nuint)n, &mean);
            for (int d = 0; d < 4; d++)
                outv[d] = Math.ScaleB(mean.m[d], -53);
        }
        return outv;
    }

    public static double[] KarcherMean(ReadOnlySpan<double> points, double tol = 1e-12, int maxIters = 64)
    {
        _ = tol;
        _ = maxIters;
        var outv = new double[4];
        nuint n = (nuint)(points.Length / 4);
        if (n == 0) return outv;
        fixed (double* p = points)
        fixed (double* o = outv)
            LaplaceNative.lp_karcher_mean4(p, n, o);
        return outv;
    }

    public static double Frechet(ReadOnlySpan<double> p, ReadOnlySpan<double> q)
    {
        nuint np = (nuint)(p.Length / 4);
        nuint nq = (nuint)(q.Length / 4);
        if (np == 0 || nq == 0) return double.PositiveInfinity;
        fixed (double* pp = p)
        fixed (double* pq = q)
            return LaplaceNative.lp_frechet4(pp, np, pq, nq);
    }

    public static double Hausdorff(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        nuint na = (nuint)(a.Length / 4);
        nuint nb = (nuint)(b.Length / 4);
        if (na == 0 || nb == 0) return double.PositiveInfinity;
        fixed (double* pa = a)
        fixed (double* pb = b)
            return LaplaceNative.lp_hausdorff4(pa, na, pb, nb);
    }

    public static double Dtw(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        nuint na = (nuint)(a.Length / 4);
        nuint nb = (nuint)(b.Length / 4);
        if (na == 0 || nb == 0) return double.PositiveInfinity;
        nuint steps = 0;
        fixed (double* pa = a)
        fixed (double* pb = b)
            return LaplaceNative.lp_dtw4(pa, na, pb, nb, &steps);
    }

    public static nuint Edr(ReadOnlySpan<double> a, ReadOnlySpan<double> b, double eps)
    {
        nuint na = (nuint)(a.Length / 4);
        nuint nb = (nuint)(b.Length / 4);
        fixed (double* pa = a)
        fixed (double* pb = b)
            return LaplaceNative.lp_edr4(pa, na, pb, nb, eps);
    }

    public static double Distance(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        if (a.Length < 4 || b.Length < 4) return double.PositiveInfinity;
        fixed (double* pa = a)
        fixed (double* pb = b)
            return LaplaceNative.lp_distance4(pa, pb);
    }

    public static void Slerp(ReadOnlySpan<double> p0, ReadOnlySpan<double> p1, double t, Span<double> out4)
    {
        if (p0.Length < 4 || p1.Length < 4 || out4.Length < 4)
            throw new ArgumentException("4D point spans must hold at least 4 doubles.");
        fixed (double* a = p0)
        fixed (double* b = p1)
        fixed (double* o = out4)
            LaplaceNative.lp_slerp4(a, b, t, o);
    }

    public static double UnitCentroidDistance(
        double x1, double y1, double z1, double m1,
        double x2, double y2, double z2, double m2)
    {
        Span<double> p1 = [x1, y1, z1, m1];
        Span<double> p2 = [x2, y2, z2, m2];
        double r1 = Math.Sqrt(x1 * x1 + y1 * y1 + z1 * z1 + m1 * m1);
        double r2 = Math.Sqrt(x2 * x2 + y2 * y2 + z2 * z2 + m2 * m2);
        if (r1 > 1e-12) for (int d = 0; d < 4; d++) p1[d] /= r1;
        if (r2 > 1e-12) for (int d = 0; d < 4; d++) p2[d] /= r2;
        return Distance(p1, p2);
    }

    public static double FrechetOutliers(ReadOnlySpan<double> p, ReadOnlySpan<double> q, uint maxOutliers)
    {
        nuint np = (nuint)(p.Length / 4);
        nuint nq = (nuint)(q.Length / 4);
        if (np == 0 || nq == 0) return double.PositiveInfinity;
        fixed (double* pp = p)
        fixed (double* pq = q)
            return LaplaceNative.lp_frechet4_outliers(pp, np, pq, nq, maxOutliers);
    }

    public static double SubTrajectoryFrechet(ReadOnlySpan<double> query, ReadOnlySpan<double> target)
    {
        int m = query.Length / 4;
        int n = target.Length / 4;
        if (m == 0 || n == 0) return double.PositiveInfinity;
        if (m == 1 && n == 1) return Distance(query, target);

        double best = Frechet(query, target);
        if (best <= 1e-12) return best;
        if (n >= m)
        {
            int maxExtra = Math.Min(n - m, 2);
            for (int start = 0; start <= n - m; start++)
            {
                for (int extra = 0; extra <= maxExtra && start + m + extra <= n; extra++)
                {
                    var win = target.Slice(start * 4, (m + extra) * 4);
                    double d = extra == 0 ? Frechet(query, win) : FrechetOutliers(query, win, (uint)extra);
                    if (d < best) best = d;
                }
            }
        }
        else
        {
            for (int start = 0; start <= m - n; start++)
            {
                var win = query.Slice(start * 4, n * 4);
                double d = Frechet(target, win);
                if (d < best) best = d;
            }
        }
        return best;
    }

    public static int ComputeSparseEigenmap(
        ReadOnlySpan<int> rows,
        ReadOnlySpan<int> cols,
        ReadOnlySpan<double> weights,
        int nodeCount,
        int dimensions,
        Span<double> outputCoords)
    {
        if (nodeCount <= 0 || dimensions <= 0 || dimensions >= nodeCount)
            return -1;
        if (rows.Length != cols.Length || rows.Length != weights.Length)
            return -1;
        if (outputCoords.Length < checked(nodeCount * dimensions))
            return -1;

        var matrix = new double[checked(nodeCount * nodeCount)];
        for (int i = 0; i < rows.Length; i++)
        {
            int r = rows[i], c = cols[i];
            if ((uint)r >= (uint)nodeCount || (uint)c >= (uint)nodeCount || r == c) continue;
            double w = weights[i];
            if (!double.IsFinite(w) || w <= 0.0) continue;
            matrix[r * nodeCount + c] += w;
            matrix[c * nodeCount + r] += w;
        }

        Span<double> lambda = dimensions <= 32 ? stackalloc double[dimensions] : new double[dimensions];
        fixed (double* pW = matrix)
        fixed (double* pY = outputCoords)
        fixed (double* pL = lambda)
            return LaplaceNative.lp_eigenmap(pW, (nuint)nodeCount, (nuint)dimensions, pY, pL);
    }

    /// <summary>
    /// Gauge-locks an arbitrary spectral coordinate matrix <paramref name="coords"/> (n x d) onto canonical
    /// S^3/B^4 <paramref name="anchors"/> (n x d) via proper Orthogonal Procrustes (det R = +1).
    /// </summary>
    public static bool AlignToAnchors(Span<double> coords, ReadOnlySpan<double> anchors, int nodeCount, int dimensions)
    {
        if (nodeCount < dimensions || dimensions <= 0 || dimensions > 4)
            return false;
        if (coords.Length < checked(nodeCount * dimensions) || anchors.Length < checked(nodeCount * dimensions))
            return false;

        Span<double> rot = stackalloc double[dimensions * dimensions];
        double scale = 1.0;
        int rc;
        fixed (double* pA = coords)
        fixed (double* pB = anchors)
        fixed (double* pR = rot)
            rc = LaplaceNative.lp_procrustes(pA, pB, (nuint)nodeCount, (nuint)dimensions, pR, &scale);
        if (rc != 0 || !double.IsFinite(scale) || scale <= 0.0)
            return false;

        Span<double> rowTmp = stackalloc double[dimensions];
        for (int i = 0; i < nodeCount; i++)
        {
            for (int d = 0; d < dimensions; d++)
            {
                double sum = 0.0;
                for (int k = 0; k < dimensions; k++)
                    sum += coords[i * dimensions + k] * rot[k * dimensions + d];
                rowTmp[d] = scale * sum;
            }
            for (int d = 0; d < dimensions; d++)
                coords[i * dimensions + d] = rowTmp[d];
        }
        return true;
    }

    /// <summary>
    /// Computes iterative orthogonal residual norms ||v_i^perp||_2 over ordered candidate vectors (count x dim)
    /// backed by Householder QR (<c>lp_gram_schmidt</c>).
    /// </summary>
    public static void GramSchmidtNovelty(ReadOnlySpan<double> vectors, int count, int dim, Span<double> residuals)
    {
        if (count <= 0 || dim <= 0 || vectors.Length < checked(count * dim) || residuals.Length < count)
            return;

        var basis = new double[checked(dim * dim)];
        var work = new double[checked(dim * dim)];
        Span<double> rvec = dim <= 64 ? stackalloc double[dim] : new double[dim];
        int rank = 0;

        for (int i = 0; i < count; i++)
        {
            vectors.Slice(i * dim, dim).CopyTo(rvec);
            for (int j = 0; j < rank; j++)
            {
                double dot = 0.0;
                int bOff = j * dim;
                for (int d = 0; d < dim; d++) dot += basis[bOff + d] * rvec[d];
                for (int d = 0; d < dim; d++) rvec[d] -= dot * basis[bOff + d];
            }
            double norm2 = 0.0;
            for (int d = 0; d < dim; d++) norm2 += rvec[d] * rvec[d];
            double resid = Math.Sqrt(norm2);
            if (resid > 1e-12 && rank < dim)
            {
                rvec.CopyTo(basis.AsSpan(rank * dim, dim));
                Array.Copy(basis, work, (rank + 1) * dim);
                int rc;
                fixed (double* pW = work)
                    rc = LaplaceNative.lp_gram_schmidt(pW, (nuint)(rank + 1), (nuint)dim);
                if (rc == 0)
                {
                    Array.Copy(work, basis, (rank + 1) * dim);
                    rank++;
                }
                else
                {
                    resid = 0.0;
                }
            }
            else if (resid <= 1e-12)
            {
                resid = 0.0;
            }
            residuals[i] = resid;
        }
    }
}
