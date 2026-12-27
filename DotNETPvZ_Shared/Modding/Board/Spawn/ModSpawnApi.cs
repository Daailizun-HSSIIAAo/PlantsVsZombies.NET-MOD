// ============================================================================
// P1-14 出怪注入点：Board.AddZombieInRow 创建僵尸前派发，可修改类型/行/来源波次或取消。
// 观察/精英化既有实例可在创建后通过 ModLevelEventApi.ZombieAdded + ApplyZombieArchetype 完成。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>生成僵尸时的精英化策略：默认可随机精英化，也可强制必为精英或必为非精英。</summary>
	public enum ModZombieElitePolicy
	{
		/// <summary>可能为精英（沿用当前精英系统规则）。</summary>
		MayBeElite = 0,
		/// <summary>必为精英（无视随机概率，必定尝试转换为同基础原型的可用精英）。</summary>
		MustBeElite = 1,
		/// <summary>必为非精英（不参与精英化，保持普通僵尸）。</summary>
		MustNotBeElite = 2
	}

	public sealed class ModZombieSpawningEventArgs : EventArgs
	{
		public object Board;
		public int Row { get; set; }
		public int ZombieType { get; set; }
		public int FromWave { get; set; }
		public ModZombieElitePolicy ElitePolicy { get; set; }
		public bool Cancelled { get; private set; }
		public void Cancel() { this.Cancelled = true; }
	}

	public static class ModSpawnApi
	{
		private sealed class Entry
		{
			internal string OwnerId;
			internal Action<ModZombieSpawningEventArgs> Handler;
		}
		private sealed class Subscription : IDisposable
		{
			private Entry mEntry;
			internal Subscription(Entry e) { this.mEntry = e; }
			public void Dispose()
			{
				Entry e = this.mEntry; this.mEntry = null;
				if (e != null) lock (sLock) sEntries.Remove(e);
			}
		}
		private static readonly object sLock = new object();
		private static readonly List<Entry> sEntries = new List<Entry>();

		/// <summary>订阅原版出怪前事件；dispose 或所属 MOD 卸载时自动注销。</summary>
		public static IDisposable OnSpawning(Action<ModZombieSpawningEventArgs> theHandler)
		{
			if (theHandler == null) return null;
			Assembly asm = theHandler.Method != null && theHandler.Method.DeclaringType != null ? theHandler.Method.DeclaringType.Assembly : null;
			string owner = ModContext.ResolveOwner(asm).Id;
			Entry e = new Entry { OwnerId = owner, Handler = theHandler };
			lock (sLock) sEntries.Add(e);
			return new Subscription(e);
		}

		public static int RemoveHandlersByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock) return sEntries.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
		}

		internal static bool RaiseBeforeSpawning(Board theBoard, ref ZombieType theType, ref int theRow, ref int theFromWave, ref ModZombieElitePolicy theElitePolicy)
		{
			Entry[] arr;
			lock (sLock) { if (sEntries.Count == 0) return false; arr = sEntries.ToArray(); }
			ModZombieSpawningEventArgs args = new ModZombieSpawningEventArgs();
			args.Board = theBoard; args.ZombieType = (int)theType; args.Row = theRow; args.FromWave = theFromWave; args.ElitePolicy = theElitePolicy;
			for (int i = 0; i < arr.Length; i++)
			{
				try { arr[i].Handler(args); }
				catch (Exception ex) { Console.WriteLine("[mod_spawn] OnSpawning 订阅者异常（已隔离）: " + ex.Message); }
				if (args.Cancelled) return true;
			}
			if (args.Row < 0 || (theBoard != null && args.Row >= theBoard.ActiveGridRows)) throw new InvalidOperationException("ModSpawnApi: 出怪行号越界 " + args.Row);
			theType = (ZombieType)args.ZombieType;
			theRow = args.Row; theFromWave = args.FromWave; theElitePolicy = args.ElitePolicy;
			return args.Cancelled;
		}
	}
}
