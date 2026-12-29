// 自定义关卡特性 API（仿原版 Challenge 生命周期钩子）：
//   开发者可为一个或多个关卡注册自己的「玩法特性」，拥有与 Challenge 等价的挂载点：
//   OnLevelStart / OnLevelEnd / Update / Draw / MouseDown(返回 true 拦截原版输入) /
//   MouseUp / MouseMove / OnEvent / CheckWin / CheckLose。
//   这样「锤僵尸」「点杀目标」「限时挑战」等特殊玩法无需修改 GameMode 枚举与原版硬编码分支。
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public interface IModLevelFeature
	{
		string Id { get; }
		int Priority { get; }
		void OnLevelStart(ModLevelFlowContext ctx);
		void OnLevelEnd(ModLevelFlowContext ctx);
		void Update(ModLevelFlowContext ctx);
		void Draw(ModLevelFlowContext ctx);
		/// <summary>返回 true 表示消费本次点击，原版 Board 输入将不再执行。</summary>
		bool MouseDown(ModLevelFlowContext ctx, int x, int y, int clickCount, object hitResult);
		bool MouseUp(ModLevelFlowContext ctx, int x, int y);
		void MouseMove(ModLevelFlowContext ctx, int x, int y);
		void OnEvent(ModLevelFlowContext ctx);
		bool? CheckWin(ModLevelFlowContext ctx);
		bool? CheckLose(ModLevelFlowContext ctx);
	}

	/// <summary>实现自定义特性的便捷基类，只需重写关心的钩子。</summary>
	public abstract class ModLevelFeatureBase : IModLevelFeature
	{
		public abstract string Id { get; }
		public virtual int Priority { get { return 0; } }
		public virtual void OnLevelStart(ModLevelFlowContext ctx) { }
		public virtual void OnLevelEnd(ModLevelFlowContext ctx) { }
		public virtual void Update(ModLevelFlowContext ctx) { }
		public virtual void Draw(ModLevelFlowContext ctx) { }
		public virtual bool MouseDown(ModLevelFlowContext ctx, int x, int y, int clickCount, object hitResult) { return false; }
		public virtual bool MouseUp(ModLevelFlowContext ctx, int x, int y) { return false; }
		public virtual void MouseMove(ModLevelFlowContext ctx, int x, int y) { }
		public virtual void OnEvent(ModLevelFlowContext ctx) { }
		public virtual bool? CheckWin(ModLevelFlowContext ctx) { return null; }
		public virtual bool? CheckLose(ModLevelFlowContext ctx) { return null; }
	}

	/// <summary>用委托快速拼装一个特性，不必新建类。</summary>
	public sealed class ModLevelFeatureCallbacks : ModLevelFeatureBase
	{
		public override string Id { get; }
		public override int Priority { get; }
		public Action<ModLevelFlowContext> Start, End, Tick, Render, Move, Event;
		public Func<ModLevelFlowContext, int, int, int, object, bool> Down;
		public Func<ModLevelFlowContext, int, int, bool> Up;
		public Func<ModLevelFlowContext, bool?> Win, Lose;

		public ModLevelFeatureCallbacks(string theId, int thePriority = 0) { Id = theId; Priority = thePriority; }
		public override void OnLevelStart(ModLevelFlowContext ctx) { if (Start != null) Start(ctx); }
		public override void OnLevelEnd(ModLevelFlowContext ctx) { if (End != null) End(ctx); }
		public override void Update(ModLevelFlowContext ctx) { if (Tick != null) Tick(ctx); }
		public override void Draw(ModLevelFlowContext ctx) { if (Render != null) Render(ctx); }
		public override bool MouseDown(ModLevelFlowContext ctx, int x, int y, int clickCount, object hitResult) { return Down != null && Down(ctx, x, y, clickCount, hitResult); }
		public override bool MouseUp(ModLevelFlowContext ctx, int x, int y) { return Up != null && Up(ctx, x, y); }
		public override void MouseMove(ModLevelFlowContext ctx, int x, int y) { if (Move != null) Move(ctx); }
		public override void OnEvent(ModLevelFlowContext ctx) { if (Event != null) Event(ctx); }
		public override bool? CheckWin(ModLevelFlowContext ctx) { return Win != null ? Win(ctx) : (bool?)null; }
		public override bool? CheckLose(ModLevelFlowContext ctx) { return Lose != null ? Lose(ctx) : (bool?)null; }
	}

	public static class ModLevelFeatureApi
	{
		private sealed class Entry
		{
			public string OwnerId, LevelKey;
			public IModLevelFeature Feature;
			public long Sequence;
		}

		private sealed class Subscription : IDisposable
		{
			private readonly Entry mEntry;
			public Subscription(Entry theEntry) { mEntry = theEntry; }
			public void Dispose()
			{
				lock (sLock) if (sEntries.Remove(mEntry)) { sSnapshot = null; sEntryCount = sEntries.Count; }
			}
		}

		private static readonly object sLock = new object();
		private static readonly List<Entry> sEntries = new List<Entry>();
		private static volatile int sEntryCount;
		private static long sNextSequence;
		private static string sSnapshotLevel;
		private static Entry[] sSnapshot;

		public static int IsolatedExceptionCount;

		public static IDisposable Register(string theLevelKey, IModLevelFeature theFeature)
		{
			if (theFeature == null) throw new ArgumentNullException(nameof(theFeature));
			Entry e = new Entry
			{
				OwnerId = ModContext.ResolveSubscriberOwner() ?? "unknown",
				LevelKey = string.IsNullOrWhiteSpace(theLevelKey) ? ModLevelEventApi.AllLevelsKey : theLevelKey.Trim(),
				Feature = theFeature
			};
			lock (sLock)
			{
				e.Sequence = ++sNextSequence;
				sEntries.Add(e);
				sEntryCount = sEntries.Count;
				sSnapshot = null;
			}
			return new Subscription(e);
		}

		public static void ClearLevel(string theLevelKey)
		{
			if (string.IsNullOrWhiteSpace(theLevelKey)) return;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
					if (string.Equals(sEntries[i].LevelKey, theLevelKey.Trim(), StringComparison.OrdinalIgnoreCase)) { sEntries.RemoveAt(i); sSnapshot = null; }
				sEntryCount = sEntries.Count;
			}
		}

		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = 0;
				for (int i = sEntries.Count - 1; i >= 0; i--)
					if (string.Equals(sEntries[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sEntries.RemoveAt(i); sSnapshot = null; n++; }
				sEntryCount = sEntries.Count;
				return n;
			}
		}

		internal static void RemoveHandlersFromAssembly(System.Reflection.Assembly theAssembly)
		{
			if (theAssembly == null) return;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
				{
					Type t = sEntries[i].Feature.GetType();
					if (t.Assembly == theAssembly) { sEntries.RemoveAt(i); sSnapshot = null; sEntryCount = sEntries.Count; }
				}
			}
		}

		// 仅缓存当前关卡的成员。注册变更只更换快照，不修改正在派发的数组。
		private static Entry[] EntriesForBoard(Board board)
		{
			if (board == null || sEntryCount == 0) return Array.Empty<Entry>();
			lock (sLock)
			{
				if (sEntryCount == 0) return Array.Empty<Entry>();
				string key = ModLevelSpawnApi.GetLevelKeyForBoard(board);
				if (string.IsNullOrEmpty(key)) return Array.Empty<Entry>();
				if (sSnapshot != null && string.Equals(sSnapshotLevel, key, StringComparison.OrdinalIgnoreCase)) return sSnapshot;
				List<Entry> matches = null;
				foreach (var e in sEntries)
				{
					if (!string.Equals(e.LevelKey, ModLevelEventApi.AllLevelsKey, StringComparison.Ordinal)
						&& !string.Equals(e.LevelKey, key, StringComparison.OrdinalIgnoreCase)) continue;
					(matches ??= new List<Entry>()).Add(e);
				}
				sSnapshotLevel = key;
				return sSnapshot = matches?.ToArray() ?? Array.Empty<Entry>();
			}
		}

		internal static bool HasEventListener(Board board) => EntriesForBoard(board).Length != 0;

		private static int CompareEntries(Entry a, Entry b)
		{
			int c = b.Feature.Priority.CompareTo(a.Feature.Priority);
			return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
		}

		private static Entry[] Snapshot(Board board)
		{
			Entry[] snapshot = EntriesForBoard(board);
			// Priority 是 MOD 实现的属性，可动态变化。锁外读取，仅当排序变化时复制。
			for (int i = 1; i < snapshot.Length; i++)
			{
				if (CompareEntries(snapshot[i - 1], snapshot[i]) <= 0) continue;
				Entry[] sorted = (Entry[])snapshot.Clone();
				Array.Sort(sorted, CompareEntries);
				lock (sLock) if (ReferenceEquals(sSnapshot, snapshot)) sSnapshot = sorted;
				return sorted;
			}
			return snapshot;
		}

		private static ModLevelFlowContext MakeContext(Board theBoard, object target = null, int x = 0, int y = 0)
		{
			ModLevelFlowContext c = new ModLevelFlowContext();
			c.Board = theBoard;
			c.LevelKey = ModLevelSpawnApi.GetLevelKeyForBoard(theBoard);
			c.Level = theBoard != null ? theBoard.mLevel : 0;
			c.Frame = theBoard != null ? theBoard.mMainCounter : 0;
			c.Target = target;
			c.IntA = x; c.IntB = y;
			return c;
		}

		private static void Safe(Entry e, Action<IModLevelFeature, ModLevelFlowContext> theCall, ModLevelFlowContext ctx)
		{
			try
			{
				if (!string.IsNullOrEmpty(e.OwnerId) && !string.Equals(e.OwnerId, "unknown", StringComparison.OrdinalIgnoreCase))
				{
					using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerId, null))) theCall(e.Feature, ctx);
				}
				else theCall(e.Feature, ctx);
			}
			catch (Exception ex)
			{
				IsolatedExceptionCount++;
				try { ModDiagnostics.Log("ModLevelFeatureApi.Isolated", e.OwnerId + "/" + e.Feature.Id + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
			}
		}

		internal static void StartLevel(Board theBoard)
		{
			if (theBoard == null) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.OnLevelStart(c); }, ctx);
		}

		internal static void EndLevel(Board theBoard)
		{
			if (theBoard == null) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.OnLevelEnd(c); }, ctx);
		}

		internal static void Update(Board theBoard)
		{
			if (theBoard == null) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.Update(c); }, ctx);
		}

		/// <summary>在 UIDraw 阶段调用（此时 ModDrawApi 可用）。</summary>
		internal static void Draw(Board theBoard)
		{
			if (theBoard == null) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.Draw(c); }, ctx);
		}

		internal static bool MouseDown(Board theBoard, int theX, int theY, int theClickCount, object theHitResult)
		{
			if (theBoard == null) return false;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return false;
			ModLevelFlowContext ctx = MakeContext(theBoard, theHitResult, theX, theY);
			for (int i = 0; i < list.Length; i++)
			{
				bool consumed = false;
				Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { consumed = f.MouseDown(c, theX, theY, theClickCount, theHitResult); }, ctx);
				if (consumed) return true;
			}
			return false;
		}

		internal static bool MouseUp(Board theBoard, int theX, int theY)
		{
			if (theBoard == null) return false;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return false;
			ModLevelFlowContext ctx = MakeContext(theBoard, null, theX, theY);
			for (int i = 0; i < list.Length; i++)
			{
				bool consumed = false;
				Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { consumed = f.MouseUp(c, theX, theY); }, ctx);
				if (consumed) return true;
			}
			return false;
		}

		internal static void MouseMove(Board theBoard, int theX, int theY)
		{
			if (theBoard == null) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard, null, theX, theY);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.MouseMove(c, theX, theY); }, ctx);
		}

		internal static void OnEvent(ModLevelFlowContext theContext)
		{
			if (theContext == null) return;
			Board b = theContext.Board as Board;
			if (b == null) return;
			Entry[] list = Snapshot(b);
			for (int i = 0; i < list.Length; i++) Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { f.OnEvent(c); }, theContext);
		}

		internal static void CheckWinLose(Board theBoard)
		{
			if (theBoard == null || theBoard.ModSettled || theBoard.mApp == null || theBoard.mApp.mGameScene != GameScenes.SCENE_PLAYING) return;
			Entry[] list = Snapshot(theBoard);
			if (list.Length == 0) return;
			ModLevelFlowContext ctx = MakeContext(theBoard);
			for (int i = 0; i < list.Length; i++)
			{
				bool? win = null, lose = null;
				Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { win = f.CheckWin(c); }, ctx);
				if (win.HasValue && win.Value) { Win(ctx); return; }
				Safe(list[i], delegate(IModLevelFeature f, ModLevelFlowContext c) { lose = f.CheckLose(c); }, ctx);
				if (lose.HasValue && lose.Value) { Lose(ctx); return; }
			}
		}

		internal static void Win(ModLevelFlowContext theContext)
		{
			Board b = theContext != null ? theContext.Board as Board : null;
			b?.WinModLevel();
		}

		internal static void Lose(ModLevelFlowContext theContext)
		{
			Board b = theContext != null ? theContext.Board as Board : null;
			if (b != null) b.LoseModLevel();
		}
	}
}
