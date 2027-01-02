// ============================================================================
// 确定性数学（跨平台浮点一致性）：
// 模拟层不再直接调用平台 libm 的超越函数（Math.Sin/Cos/Atan2/Pow 在 Windows/Linux/macOS、
// x86/ARM 上可能相差末位 ulp，足以在长局锁步中放大为状态分歧）。
// 本类只使用 IEEE-754 双精度基本四则运算、位运算与取整/取绝对值等精确指令实现
// Sin/Cos/Atan2/Sqrt/Pow/Round：相同输入在所有平台上得到逐位相同的结果。
// 精度目标：double 下误差 ~1e-14 量级（转换为 float 后与 Math.* 基本逐位一致），
// 仅用于模拟与表现层数学，不依赖任何运行时数学库实现细节。
// ============================================================================
using System;

namespace Sexy.TodLib
{
	internal static class DeterministicMath
	{
		public const double Pi = 3.14159265358979323846264338327950288;
		private const double HalfPi = 1.57079632679489661923132169163975144;
		private const double TwoOverPi = 0.636619772367581343075535053490057448;
		// Cody-Waite 三段拆分 π/2：以双精度精确相减完成高精度范围归约。
		private const double PiOver2Hi = 1.57079632673412561417e+00;
		private const double PiOver2Mid = 6.07710050650619224932e-11;
		private const double PiOver2Lo = 2.02226624879595063154e-21;
		private const double Ln2 = 6.93147180559945286227e-01;
		private const double Ln2Hi = 6.93147180369123816490e-01;
		private const double Ln2Lo = 1.90821492927058770002e-10;
		private const double InvLn2 = 1.44269504088896340736;

		/// <summary>确定性正弦（双精度）。</summary>
		public static double Sin(double theX)
		{
			if (double.IsNaN(theX) || double.IsInfinity(theX)) return double.NaN;
			double k = RoundToNearest(theX * TwoOverPi);
			double r = ((theX - k * PiOver2Hi) - k * PiOver2Mid) - k * PiOver2Lo;
			int q = ((int)(long)k) & 3;
			double r2 = r * r;
			double s = r * (1.0 + r2 * (-1.0 / 6.0 + r2 * (1.0 / 120.0 + r2 * (-1.0 / 5040.0 + r2 * (1.0 / 362880.0 + r2 * (-1.0 / 39916800.0 + r2 * (1.0 / 6227020800.0 + r2 * (-1.0 / 1307674368000.0 + r2 * (1.0 / 355687428096000.0)))))))));
			if ((q & 1) == 1)
			{
				double c = 1.0 + r2 * (-0.5 + r2 * (1.0 / 24.0 + r2 * (-1.0 / 720.0 + r2 * (1.0 / 40320.0 + r2 * (-1.0 / 3628800.0 + r2 * (1.0 / 479001600.0 + r2 * (-1.0 / 87178291200.0 + r2 * (1.0 / 20922789888000.0))))))));
				return q == 1 ? c : -c;
			}
			return q == 0 ? s : -s;
		}

		/// <summary>确定性余弦（双精度）。</summary>
		public static double Cos(double theX)
		{
			if (double.IsNaN(theX) || double.IsInfinity(theX)) return double.NaN;
			double k = RoundToNearest(theX * TwoOverPi);
			double r = ((theX - k * PiOver2Hi) - k * PiOver2Mid) - k * PiOver2Lo;
			int q = (((int)(long)k) + 1) & 3;
			double r2 = r * r;
			double s = r * (1.0 + r2 * (-1.0 / 6.0 + r2 * (1.0 / 120.0 + r2 * (-1.0 / 5040.0 + r2 * (1.0 / 362880.0 + r2 * (-1.0 / 39916800.0 + r2 * (1.0 / 6227020800.0 + r2 * (-1.0 / 1307674368000.0 + r2 * (1.0 / 355687428096000.0)))))))));
			if ((q & 1) == 1)
			{
				double c = 1.0 + r2 * (-0.5 + r2 * (1.0 / 24.0 + r2 * (-1.0 / 720.0 + r2 * (1.0 / 40320.0 + r2 * (-1.0 / 3628800.0 + r2 * (1.0 / 479001600.0 + r2 * (-1.0 / 87178291200.0 + r2 * (1.0 / 20922789888000.0))))))));
				return q == 1 ? c : -c;
			}
			return q == 0 ? s : -s;
		}

		/// <summary>确定性反正切（双精度，四象限/DEG 语义与 Math.Atan2 一致）。</summary>
		public static double Atan2(double theY, double theX)
		{
			if (double.IsNaN(theX) || double.IsNaN(theY)) return double.NaN;
			if (theX == 0.0 && theY == 0.0) return 0.0;
			double ax = theX < 0.0 ? -theX : theX;
			double ay = theY < 0.0 ? -theY : theY;
			double a;
			if (ax >= ay) a = Atan01(ay / ax);
			else a = HalfPi - Atan01(ax / ay);
			if (theX < 0.0) a = Pi - a;
			if (theY < 0.0) a = -a;
			return a;
		}

		// atan(t), t ∈ [0,1]：t>0.5 时用 atan(t)=π/4+atan((t-1)/(t+1)) 折到 [-1/3,0.5]，
		// 再用 22 项泰勒级数（误差约 1e-15）。
		private static double Atan01(double theT)
		{
			bool addPi4 = theT > 0.5;
			double u = addPi4 ? (theT - 1.0) / (theT + 1.0) : theT;
			double u2 = u * u;
			double acc = 0.0;
			for (int k = 21; k >= 0; k--)
			{
				double coeff = 1.0 / (2 * k + 1);
				if ((k & 1) != 0) coeff = -coeff;
				acc = acc * u2 + coeff;
			}
			double result = u * acc;
			if (addPi4) result += Pi * 0.25;
			return result;
		}

		/// <summary>确定性平方根（双精度）：位模式初值 + 固定次数牛顿迭代，不使用平台 sqrt 指令实现细节。</summary>
		public static double Sqrt(double theX)
		{
			if (double.IsNaN(theX) || theX < 0.0) return double.NaN;
			if (theX == 0.0 || double.IsPositiveInfinity(theX)) return theX;
			double v = theX;
			int halfShift = 0;
			while (v > 1.0e150) { v *= 0.25; halfShift++; }
			while (v < 1.0e-150) { v *= 4.0; halfShift--; }
			long bits = BitConverter.DoubleToInt64Bits(v);
			bits = (bits >> 1) + 0x1FF7A3BEAEB4C9A8L;
			double g = BitConverter.Int64BitsToDouble(bits);
			g = 0.5 * (g + v / g);
			g = 0.5 * (g + v / g);
			g = 0.5 * (g + v / g);
			g = 0.5 * (g + v / g);
			g = 0.5 * (g + v / g);
			if (halfShift != 0)
			{
				// 2^halfShift 为精确 2 的幂，乘法不引入无关于平台的舍入。
				long expBits = (long)(halfShift + 1023) << 52;
				g *= BitConverter.Int64BitsToDouble(expBits);
			}
			return g;
		}

		/// <summary>确定性幂运算（双精度）：整数指数用平方-乘，其余用确定性 Exp(y*Ln(x))。</summary>
		public static double Pow(double theX, double theY)
		{
			if (double.IsNaN(theX) || double.IsNaN(theY)) return double.NaN;
			if (theY == 0.0) return 1.0;
			if (theX == 1.0) return 1.0;
			if (theX == 0.0) return theY > 0.0 ? 0.0 : double.PositiveInfinity;
			if (theX < 0.0)
			{
				double rounded = Round(theY);
				if (rounded != theY) return double.NaN;
				double result = PowPositive(-theX, theY);
				return (((long)rounded) & 1L) != 0L ? -result : result;
			}
			return PowPositive(theX, theY);
		}

		private static double PowPositive(double theX, double theY)
		{
			double yRounded = Round(theY);
			if (yRounded == theY && yRounded >= -1024.0 && yRounded <= 1024.0)
			{
				long n = (long)yRounded;
				bool invert = n < 0;
				if (invert) n = -n;
				double result = 1.0;
				double b = theX;
				while (n > 0)
				{
					if ((n & 1L) != 0L) result *= b;
					n >>= 1;
					if (n > 0) b *= b;
				}
				return invert ? 1.0 / result : result;
			}
			return Exp(theY * Log(theX));
		}

		/// <summary>确定性自然对数（双精度，仅内部 Pow 使用，x&gt;0）。</summary>
		private static double Log(double theX)
		{
			if (double.IsNaN(theX) || theX < 0.0) return double.NaN;
			if (theX == 0.0) return double.NegativeInfinity;
			if (double.IsPositiveInfinity(theX)) return theX;
			long bits = BitConverter.DoubleToInt64Bits(theX);
			int exp = (int)((bits >> 52) & 0x7FFL) - 1023;
			if (exp == -1023)
			{
				// 次正规数：先放大 2^52 再取指数。
				bits = BitConverter.DoubleToInt64Bits(theX * 4503599627370496.0);
				exp = (int)((bits >> 52) & 0x7FFL) - 1023 - 52;
			}
			double m = BitConverter.Int64BitsToDouble((bits & 0x000FFFFFFFFFFFFFL) | 0x3FF0000000000000L);
			if (m > 1.4142135623730951) { m *= 0.5; exp += 1; }
			double z = (m - 1.0) / (m + 1.0);
			double z2 = z * z;
			double acc = 0.0;
			for (int k = 12; k >= 0; k--) acc = acc * z2 + 1.0 / (2 * k + 1);
			double logm = 2.0 * z * acc;
			return exp * Ln2Hi + (exp * Ln2Lo + logm);
		}

		/// <summary>确定性自然指数（双精度，仅内部 Pow 使用）。</summary>
		private static double Exp(double theX)
		{
			if (double.IsNaN(theX)) return theX;
			if (theX > 709.782712893384) return double.PositiveInfinity;
			if (theX < -745.1332191019411) return 0.0;
			double k = RoundToNearest(theX * InvLn2);
			double r = (theX - k * Ln2Hi) - k * Ln2Lo;
			double term = 1.0;
			double sum = 1.0;
			for (int i = 1; i <= 18; i++)
			{
				term *= r / i;
				sum += term;
			}
			return ScaleByPow2(sum, (int)k);
		}

		private static double ScaleByPow2(double theValue, int thePower)
		{
			if (thePower > 1023)
			{
				theValue *= BitConverter.Int64BitsToDouble(0x7FE0000000000000L);
				thePower -= 1023;
				if (thePower > 1023) return theValue > 0.0 ? double.PositiveInfinity : 0.0;
			}
			if (thePower >= -1022) return theValue * BitConverter.Int64BitsToDouble((long)(thePower + 1023) << 52);
			if (thePower < -1074) return 0.0;
			// 次正规区间：拆成 2^-1022 与 2^(thePower+1022)。
			theValue *= BitConverter.Int64BitsToDouble(1L << 52);
			return theValue * BitConverter.Int64BitsToDouble((long)(thePower + 1022 + 1023) << 52);
		}

		/// <summary>确定性银行家舍入（四舍六入五成双，与 Math.Round(double) 语义一致）。</summary>
		public static double Round(double theX)
		{
			if (double.IsNaN(theX) || double.IsInfinity(theX)) return theX;
			double f = Math.Floor(theX);
			double diff = theX - f;
			if (diff > 0.5) return f + 1.0;
			if (diff < 0.5) return f;
			long fi = (long)f;
			return ((fi & 1L) == 0L) ? f : f + 1.0;
		}

		private static double RoundToNearest(double theX)
		{
			if (theX >= 0.0) return Math.Floor(theX + 0.5);
			return Math.Ceiling(theX - 0.5);
		}
	}
}
