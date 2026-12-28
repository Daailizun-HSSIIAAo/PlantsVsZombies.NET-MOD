using System;
using System.Collections.Generic;

namespace EliteWaves
{
	/// <summary>elite_waves 出怪处理完成后的上下文（供魔法版等外部模组订阅做临时强化/法术抽取，不修改全局原型定义）。</summary>
	public sealed class EliteWavesPostSpawnContext
	{
		public object Board { get; set; }
		public object Zombie { get; set; }
		public int Row { get; set; }
		public int Wave { get; set; }
		/// <summary>1 = 系统1预定波次出怪（含未转化普通怪）；2 = 系统2出怪（含系统1下非预定动态怪，按系统2规则）。</summary>
		public int SystemKind { get; set; }
		public bool ConvertedToElite { get; set; }
		/// <summary>生成时僵尸实际类型（原版 ZombieType int）。</summary>
		public int BaseZombieType { get; set; }
		/// <summary>转化前绑定的自定义原型数字 Id（纯原版僵尸为 0）。</summary>
		public int InitialArchetypeId { get; set; }
		/// <summary>系统转化后的精英原型数字 Id（未转化为精英为 0）。</summary>
		public int FinalArchetypeId { get; set; }
		/// <summary>系统1当前波剩余点数预算（已扣除此前监听者的实际花费，当前监听者应在此额度内执行效果）。</summary>
		public int RemainingBudget { get; set; }
		/// <summary>系统1独立的普通僵尸点数预算（与精英点数预算分开；钩子对非精英僵尸抽法术等消耗写入 ZombiePointsSpent，不占用 RemainingBudget）。</summary>
		public int RemainingZombieBudget { get; set; }
		/// <summary>当前监听者希望从僵尸点数预算中扣除的点数；由 InvokeAll 汇总并受 RemainingZombieBudget 限幅。</summary>
		public int ZombiePointsSpent { get; set; }
	}

	/// <summary>
	/// 外部模组挂载点：Register 返回 IDisposable（Dispose 即注销）。
		/// 回调参数为 EliteWavesPostSpawnContext 对象：返回值正整数表示从精英点数预算 RemainingBudget 扣除；通过 ZombiePointsSpent 申报的消耗则从独立的 RemainingZombieBudget（僵尸点数）扣除（仅系统1生效，系统2忽略两类扣费）。
	/// </summary>
	public static class EliteWavesPostSpawnHooks
	{
		private sealed class Handle : IDisposable
		{
			private int mToken;
			public Handle(int token) { this.mToken = token; }
			public void Dispose()
			{
				int t = System.Threading.Interlocked.Exchange(ref this.mToken, 0);
				if (t != 0) lock (sGate) if (sHandlers.Remove(t)) sSnapshot = null;
			}
		}

		private static readonly object sGate = new object();
		private static readonly SortedDictionary<int, Func<object, int>> sHandlers = new SortedDictionary<int, Func<object, int>>();
		private static Func<object, int>[] sSnapshot;
		private static int sNextToken;

		public static IDisposable Register(Func<object, int> theHandler)
		{
			if (theHandler == null) throw new ArgumentNullException("theHandler");
			lock (sGate)
			{
				int token = ++sNextToken;
				sHandlers[token] = theHandler;
				sSnapshot = null;
				return new Handle(token);
			}
		}

		public static int Count { get { lock (sGate) return sHandlers.Count; } }

		internal static int InvokeAll(EliteWavesPostSpawnContext theContext)
		{
			Func<object, int>[] snapshot;
			lock (sGate)
			{
				if (sHandlers.Count == 0) return 0;
				if (sSnapshot == null)
				{
					sSnapshot = new Func<object, int>[sHandlers.Count];
					sHandlers.Values.CopyTo(sSnapshot, 0);
				}
				snapshot = sSnapshot;
			}
			return InvokeSnapshot(theContext, snapshot);
		}

		internal static int InvokeSnapshot(EliteWavesPostSpawnContext theContext, Func<object, int>[] snapshot)
		{
			int system = theContext.SystemKind;
			int available = Math.Max(0, theContext.RemainingBudget);
			int availableZombie = Math.Max(0, theContext.RemainingZombieBudget);
			long total = 0;
			long totalZombie = 0;
			for (int i = 0; i < snapshot.Length; i++)
			{
				try
				{
					theContext.SystemKind = system;
					theContext.RemainingBudget = available;
					theContext.RemainingZombieBudget = availableZombie;
					theContext.ZombiePointsSpent = 0;
					int r = snapshot[i](theContext);
					int zr = Math.Max(0, theContext.ZombiePointsSpent);
					if (r > 0)
					{
						if (system == 1)
						{
							r = Math.Min(available, r);
							available -= r;
						}
						total += r;
					}
					if (zr > 0 && system == 1)
					{
						zr = Math.Min(availableZombie, zr);
						availableZombie -= zr;
						totalZombie += zr;
					}
				}
				catch (Exception ex)
				{
					EliteWavesLog.Warn("PostSpawn hook 异常已隔离: " + ex.Message);
				}
			}
			theContext.SystemKind = system;
			theContext.RemainingBudget = available;
			theContext.RemainingZombieBudget = availableZombie;
			theContext.ZombiePointsSpent = totalZombie > int.MaxValue ? int.MaxValue : (int)totalZombie;
			return total > int.MaxValue ? int.MaxValue : (int)total;
		}
	}
}
