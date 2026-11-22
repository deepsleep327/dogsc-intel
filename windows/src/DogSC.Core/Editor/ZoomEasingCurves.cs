namespace DogSC.Core.Editor;

/// <summary>
/// 缓动曲线求值。贝塞尔控制点与求值算法移植自 macOS 版 ZoomBezierCurve
/// （牛顿迭代处理常规情况，二分保证极平控制柄下仍有稳定结果），
/// 弹簧使用归一化阻尼弹簧并在窗口末端精确收敛到 1。
/// </summary>
public static class ZoomEasingCurves
{
    public static readonly ZoomBezierCurve LinearCurve = new(0, 0, 1, 1);

    public static readonly ZoomBezierCurve QuadraticCurve = new(0.45, 0, 0.55, 1);

    public static readonly ZoomBezierCurve CubicCurve = new(0.65, 0, 0.35, 1);

    public static readonly ZoomBezierCurve QuinticCurve = new(0.82, 0, 0.18, 1);

    /// <summary>曲线在归一化时间上的进度值；弹簧起步快、窗口末端精确收敛。</summary>
    public static double Evaluate(double progress, ZoomEasing easing)
    {
        double clamped = Math.Clamp(progress, 0, 1);
        return easing switch
        {
            ZoomEasing.Linear => clamped,
            ZoomEasing.EaseIn => clamped * clamped,
            ZoomEasing.EaseOut => 1 - (1 - clamped) * (1 - clamped),
            ZoomEasing.Quadratic => QuadraticCurve.Value(clamped),
            ZoomEasing.Cubic => CubicCurve.Value(clamped),
            ZoomEasing.Quintic => QuinticCurve.Value(clamped),
            ZoomEasing.Spring => Spring(clamped),
            _ => SmootherStep(clamped),
        };
    }

    /// <summary>
    /// 阻尼比取 macOS 默认屏幕弹簧（质量 2.4 / 刚度 210 / 阻尼 42）的 ζ≈0.935；
    /// 自然频率按「窗口末端位移与速度同时归零」选取，进度 1 处精确到达目标，
    /// 起步快、收敛温和。
    /// </summary>
    public static double Spring(double progress)
    {
        double clamped = Math.Clamp(progress, 0, 1);
        const double zeta = 0.935;
        double dampedOmega = Math.PI - Math.Atan(Math.Sqrt(1 - zeta * zeta) / zeta);
        double omega0 = dampedOmega / Math.Sqrt(1 - zeta * zeta);
        double decay = zeta * omega0;
        double amplitude = decay / dampedOmega;
        double remainder = Math.Exp(-decay * clamped)
            * (Math.Cos(dampedOmega * clamped)
                + amplitude * Math.Sin(dampedOmega * clamped));
        return 1 - remainder;
    }

    private static double SmootherStep(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped * clamped
            * (clamped * (clamped * 6 - 15) + 10);
    }
}

/// <summary>三次贝塞尔缓动曲线，控制柄限制在 0–1。</summary>
public readonly struct ZoomBezierCurve : IEquatable<ZoomBezierCurve>
{
    public ZoomBezierCurve(double x1, double y1, double x2, double y2)
    {
        X1 = Math.Clamp(x1, 0, 1);
        Y1 = Math.Clamp(y1, 0, 1);
        X2 = Math.Clamp(x2, 0, 1);
        Y2 = Math.Clamp(y2, 0, 1);
    }

    public double X1 { get; }

    public double Y1 { get; }

    public double X2 { get; }

    public double Y2 { get; }

    public double Value(double normalizedTime)
    {
        double targetX = Math.Clamp(normalizedTime, 0, 1);
        if (targetX <= 0 || targetX >= 1)
        {
            return targetX;
        }

        double parameter = targetX;
        for (int iteration = 0; iteration < 7; iteration++)
        {
            (double x, double y) = Point(parameter);
            double error = x - targetX;
            if (Math.Abs(error) < 0.000_01)
            {
                return y;
            }

            double derivative = XDerivative(parameter);
            if (Math.Abs(derivative) < 0.000_01)
            {
                break;
            }

            double next = parameter - error / derivative;
            if (next < 0 || next > 1)
            {
                break;
            }

            parameter = next;
        }

        double lower = 0;
        double upper = 1;
        parameter = targetX;
        for (int iteration = 0; iteration < 18; iteration++)
        {
            (double x, double y) = Point(parameter);
            if (Math.Abs(x - targetX) < 0.000_01)
            {
                return y;
            }

            if (x < targetX)
            {
                lower = parameter;
            }
            else
            {
                upper = parameter;
            }

            parameter = (lower + upper) / 2;
        }

        return Point(parameter).Y;
    }

    private (double X, double Y) Point(double parameter)
    {
        double t = Math.Clamp(parameter, 0, 1);
        double inverse = 1 - t;
        double x = 3 * inverse * inverse * t * X1
            + 3 * inverse * t * t * X2
            + t * t * t;
        double y = 3 * inverse * inverse * t * Y1
            + 3 * inverse * t * t * Y2
            + t * t * t;
        return (x, y);
    }

    private double XDerivative(double parameter)
    {
        double t = Math.Clamp(parameter, 0, 1);
        double inverse = 1 - t;
        return 3 * inverse * inverse * X1
            + 6 * inverse * t * (X2 - X1)
            + 3 * t * t * (1 - X2);
    }

    public bool Equals(ZoomBezierCurve other) =>
        X1 == other.X1 && Y1 == other.Y1 && X2 == other.X2 && Y2 == other.Y2;

    public override bool Equals(object? obj) => obj is ZoomBezierCurve other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X1, Y1, X2, Y2);

    public static bool operator ==(ZoomBezierCurve left, ZoomBezierCurve right) => left.Equals(right);

    public static bool operator !=(ZoomBezierCurve left, ZoomBezierCurve right) => !left.Equals(right);
}
