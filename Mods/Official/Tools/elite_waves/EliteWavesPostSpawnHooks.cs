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
		/// <summary>系统1当前波剩余点数预算（尚未扣除本次钩子返回值）。</summary>
		public int RemainingBudget { get; set; }
	}

	/// <summary>
	/// 外部模组挂载点：Register 返回 IDisposable（Dispose 即注销）。
	/// 回调参数为 EliteWavesPostSpawnContext 对象，返回正整数表示希望从当前波剩余点数预算中扣除的点数（仅系统1生效，系统2忽略返回值）。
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
				if (t != 0) lock (sGate) sHandlers.Remove(t);
			}
		}

		private static readonly object sGate = new object();
		private static readonly Dictionary<int, Func<object, int>> sHandlers = new Dictionary<int, Func<object, int>>();
		private static int sNextToken;

		public static IDisposable Register(Func<object, int> theHandler)
		{
			if (theHandler == null) throw new ArgumentNullException("theHandler");
			lock (sGate)
			{
				int token = ++sNextToken;
				sHandlers[token] = theHandler;
				return new Handle(token);
			}
		}

		public static int Count { get { lock (sGate) return sHandlers.Count; } }

		internal static int InvokeAll(EliteWavesPostSpawnContext theContext)
		{
			KeyValuePair<int, Func<object, int>>[] snapshot;
			lock (sGate)
			{
				if (sHandlers.Count == 0) return 0;
				KeyValuePair<int, Func<object, int>>[] arr = new KeyValuePair<int, Func<object, int>>[sHandlers.Count];
				int i = 0;
				foreach (KeyValuePair<int, Func<object, int>> kv in sHandlers) arr[i++] = kv;
				snapshot = arr;
			}
			Array.Sort(snapshot, delegate(KeyValuePair<int, Func<object, int>> a, KeyValuePair<int, Func<object, int>> b) { return a.Key.CompareTo(b.Key); });
			long total = 0;
			for (int i = 0; i < snapshot.Length; i++)
			{
				try
				{
					int r = snapshot[i].Value(theContext);
					if (r > 0) total += r;
				}
				catch (Exception ex)
				{
					EliteWavesLog.Warn("PostSpawn hook 异常已隔离: " + ex.Message);
				}
			}
			return total > int.MaxValue ? int.MaxValue : (int)total;
		}
	}
}
